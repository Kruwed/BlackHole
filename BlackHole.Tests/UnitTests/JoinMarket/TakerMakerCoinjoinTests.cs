using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using NNostr.Client;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Crypto.Randomness;
using BlackHole.JoinMarket;
using BlackHole.Models;
using BlackHole.Services;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

/// <summary>A taker and makers make a coinjoin: real keys and signatures, real requests over HTTP on this computer.</summary>
public class TakerMakerCoinjoinTests
{
	private static readonly FeeRate FeeRate = new(2m);

	/// <summary>
	/// What the wallets here pay and ask for the first point of a coin unless a test says otherwise: 50 and 100 virtual
	/// bytes, many times what a wallet pays unless its owner says otherwise. So the points decide what the taker plans,
	/// and not the mining fees. In sats that is 50 and 100 for a wallet that posts 1 sat/vB, and more for one that posts more.
	/// </summary>
	private static readonly MakerSettings Settings = MakerSettings.Default with { BuyRate = 50m, SellRate = 100m };

	[Fact]
	public async Task TakerAndOneMakerOfEveryKindAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();
		// The coinjoin will pay 2 sat/vB. The Entry maker posts 1.5 sat/vB with its offer, the Exit maker 2,
		// the Merge maker 1, the Split maker 1.25 and the Clone maker 1.75.
		var onlyEntry = Settings with { Enabled = true, OfferSplit = false, FeeRate = 1.5m };
		var onlySplit = Settings with { Enabled = true, OfferEntry = false, FeeRate = 1.25m };

		// A coin without a match that enters the pool.
		var entryWallet = new KeyWallet(onlyEntry);
		entryWallet.AddCoin(0.25m, matches: 0, points: 0);

		// A payment of 0.11 BTC from a matched coin of 0.4 BTC.
		using var payeeKey = new Key();
		var payee = payeeKey.GetAddress(ScriptPubKeyType.TaprootBIP86, Network.RegTest);
		var exitWallet = new KeyWallet(onlySplit with { OfferSplit = false, FeeRate = 2m, Payment = new ExitPayment(payee.ToString(), Money.Coins(0.11m)) });
		var exitCoin = exitWallet.AddCoin(0.4m, matches: 2, points: 2);

		// Two matched coins that become one, and a matched coin that the taker may make two outputs of.
		var mergeWallet = new KeyWallet(onlySplit with { OfferSplit = false, OfferMerge = true, FeeRate = 1m });
		mergeWallet.AddCoin(0.2m, matches: 1, points: 1);
		mergeWallet.AddCoin(0.3m, matches: 5, points: 6);
		var splitWallet = new KeyWallet(onlySplit);
		splitWallet.AddCoin(0.9m, matches: 7, points: 8);

		// A matched coin that comes back as one output.
		var cloneWallet = new KeyWallet(onlySplit with { OfferSplit = false, OfferClone = true, FeeRate = 1.75m });
		var cloneCoin = cloneWallet.AddCoin(0.6m, matches: 3, points: 3);

		var takerWallet = new KeyWallet(Settings);
		var takerCoins = new[] { takerWallet.AddCoin(3m, matches: 1, points: 1), takerWallet.AddCoin(0.7m, matches: 0, points: 0) };

		KeyWallet[] makerWallets = [entryWallet, exitWallet, mergeWallet, splitWallet, cloneWallet];
		var makers = makerWallets.Select(x => NewMaker(board, x, eventBus)).ToArray();
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		foreach (var maker in makers)
		{
			await maker.StartAsync(cts.Token);
		}

		await book.StartAsync(cts.Token);

		try
		{
			foreach (var maker in makers)
			{
				await maker.FreshRoundAsync(cts.Token);
				Assert.Equal(MakerState.Listed, maker.Status.State);
			}

			await book.FreshRoundAsync(cts.Token);
			Assert.Equal([OfferKind.Entry, OfferKind.Exit, OfferKind.Merge, OfferKind.Split, OfferKind.Clone], book.Offers.Select(x => x.Kind));
			// An Exit offer is listed for the larger of its two outputs, a Merge offer for the larger of its two coins.
			Assert.Equal([0.25m, 0.29m, 0.3m, 0.9m, 0.6m], book.Offers.Select(x => x.Value.ToDecimal(MoneyUnit.BTC)));
			Assert.Equal([1.5m, 2m, 1m, 1.25m, 1.75m], book.Offers.Select(x => x.FeeRate.SatoshiPerByte));

			var verifier = new KnownCoinsVerifier(makerWallets.SelectMany(x => x.Coins));
			var transport = new HttpMakerTransport(() => new HttpClient());
			var taker = new TakerClient(transport, verifier, Network.RegTest, RandomnessProviders.Secure);

			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, FeeRate, dropCostly: false, cts.Token);
			var transaction = result.Transaction;
			Assert.Empty(result.LeftOut);
			Assert.Equal(5, result.Plan.Makers.Count());

			// The taker checked every signature. Here the sums: 8 inputs, 6 of them matched. Those weigh the matches they had:
			// that of the taker 1, that of the Exit maker 3, those of the Merge maker 1 and 6, that of the Split maker 8
			// and that of the Clone maker 4.
			Assert.Equal(8, transaction.Inputs.Count);
			Assert.Equal(23m, result.Plan.MaximumScore);
			var totalIn = Money.Coins(3m + 0.7m + 0.25m + 0.4m + 0.2m + 0.3m + 0.9m + 0.6m);
			Assert.Equal(result.Plan.MiningFee, totalIn - transaction.TotalOut);
			Assert.True(result.Plan.MiningFee >= Settlement.TransactionFee(8, transaction.Outputs.Count, FeeRate));

			// The payment is made with its exact amount, and it is private: another output has its value.
			var paid = Assert.Single(transaction.Outputs, x => x.ScriptPubKey == payee.ScriptPubKey);
			Assert.Equal(Money.Coins(0.11m), paid.Value);
			Assert.Equal(2, transaction.Outputs.Count(x => x.Value == paid.Value));

			// The coinjoin is signed, not broadcast. Until it is, the wallet keeps asking for the payment, but only
			// with the coin it signed away: a second coinjoin for it could not be valid together with this one.
			Assert.Equal(exitCoin.Outpoint, exitWallet.MakerSettings.Payment!.Coin);

			// The Merge maker has one output, the Entry and Split makers one or two, and no two of the same value.
			Assert.Single(transaction.Outputs, x => mergeWallet.OwnsScript(x.ScriptPubKey));
			Assert.Single(transaction.Outputs, x => exitWallet.OwnsScript(x.ScriptPubKey));

			// The coin of the Clone maker comes back as one output, which has a match: it would not have signed otherwise.
			// It pays no mining fee, so it is owed its coin and what the points cost that it gained or lost.
			var clonePlan = result.Plan.Makers.Single(x => x.Participant.Kind == OfferKind.Clone);
			var cloned = Assert.Single(transaction.Outputs, x => cloneWallet.OwnsScript(x.ScriptPubKey));
			Assert.Contains(transaction.Inputs, x => x.PrevOut == cloneCoin.Outpoint);
			Assert.True(transaction.Outputs.Count(x => x.Value == cloned.Value) >= 2);
			Assert.True(Assert.Single(clonePlan.Outputs).IsPrivate);
			Assert.Equal(Money.Coins(0.6m) + clonePlan.PointsPayment, clonePlan.Entitlement);
			Assert.True(cloned.Value >= clonePlan.Entitlement);
			foreach (var wallet in new[] { entryWallet, splitWallet })
			{
				var own = transaction.Outputs.Where(x => wallet.OwnsScript(x.ScriptPubKey)).Select(x => x.Value).ToArray();
				Assert.InRange(own.Length, 1, 2);
				Assert.Equal(own.Length, own.Distinct().Count());
				Assert.Contains(own, value => transaction.Outputs.Count(x => x.Value == value) > 1);
			}

			// The Entry maker paid the mining fee of its input at the 1.5 sat/vB it posted (86 sats of the 115 that
			// the input costs in this coinjoin) and for the points it gained.
			var entryPlan = result.Plan.Makers.Single(x => x.Participant.Kind == OfferKind.Entry);
			Money entryReceived = transaction.Outputs.Where(x => entryWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			Assert.True(entryPlan.Outputs.All(x => x.IsPrivate));
			Assert.Equal(Money.Satoshis(86), CoinjoinPlanner.MakerFee(entryPlan));
			Assert.Equal(Money.Coins(0.25m) - Money.Satoshis(86) + entryPlan.PointsPayment, entryPlan.Entitlement);
			Assert.True(entryPlan.PointsPayment < Money.Zero);
			Assert.True(entryReceived >= entryPlan.Entitlement);

			// The payment and the change of the Exit maker both have a match: it would not have signed otherwise.
			// It posted what the coinjoin pays and paid the mining fee of its two outputs in full (172 sats).
			// The Merge, Split and Clone makers pay no mining fee.
			var exitPlan = result.Plan.Makers.Single(x => x.Participant.Kind == OfferKind.Exit);
			Money exitReceived = transaction.Outputs.Where(x => exitWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value) + paid.Value;
			Assert.All(exitPlan.Outputs, x => Assert.True(x.IsPrivate));
			Assert.All(exitPlan.Outputs, x => Assert.True(transaction.Outputs.Count(o => o.Value == x.Amount) >= 2));
			Assert.Equal(Money.Satoshis(172), CoinjoinPlanner.MakerFee(exitPlan));
			Assert.Equal(Money.Coins(0.4m) - CoinjoinPlanner.MakerFee(exitPlan) + exitPlan.PointsPayment, exitPlan.Entitlement);
			Assert.True(exitReceived >= exitPlan.Entitlement);
			Assert.All(result.Plan.Makers.Where(x => x.Participant.Kind is OfferKind.Merge or OfferKind.Split or OfferKind.Clone), x => Assert.Equal(Money.Zero, CoinjoinPlanner.MakerFee(x)));

			// The coins of the makers are kept for this coinjoin: a second taker is turned away.
			Assert.All(makerWallets.SelectMany(x => x.Coins), x => Assert.True(x.CoinJoinInProgress));
			var second = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [book.Offers[3]], FeeRate, dropCostly: false, cts.Token));
			Assert.Contains("busy", second.Message);

			// The coinjoin arrives and spends the coin: the payment is made, and the wallet does not ask for it any more.
			exitCoin.SpenderTransaction = new SmartTransaction(transaction, Height.Mempool);
			await makers[1].FreshRoundAsync(cts.Token);
			Assert.Null(exitWallet.MakerSettings.Payment);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			foreach (var maker in makers)
			{
				await maker.StopAsync(CancellationToken.None);
				maker.Dispose();
			}
		}
	}

	[Fact]
	public async Task TakerLeavesOutWhatDoesNotFitAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();
		var onlySplit = Settings with { Enabled = true, OfferEntry = false };

		// A maker with an ordinary coin, one whose coin comes from 600 matches and that asks 10,000 vB for the first point
		// of a coin, the most an offer can name, which is 10,000 sats at the 1 sat/vB it posts, and one that posted
		// 5 sat/vB with its offer. The coinjoin will pay 2.
		var cheapWallet = new KeyWallet(onlySplit);
		cheapWallet.AddCoin(1m, matches: 2, points: 1);
		var dearWallet = new KeyWallet(onlySplit with { SellRate = MakerSettings.HighestRate });
		dearWallet.AddCoin(1m, matches: 599, points: 600);
		var highWallet = new KeyWallet(onlySplit with { FeeRate = 5m });
		highWallet.AddCoin(0.5m, matches: 2, points: 1);

		// Two matched coins that add up to more than the taker has: nobody can match their one output.
		var mergeWallet = new KeyWallet(onlySplit with { OfferSplit = false, OfferMerge = true });
		mergeWallet.AddCoin(3m, matches: 2, points: 1);
		mergeWallet.AddCoin(2m, matches: 2, points: 1);

		var takerWallet = new KeyWallet(Settings);
		var takerCoins = new[] { takerWallet.AddCoin(1m, matches: 2, points: 1), takerWallet.AddCoin(0.01m, matches: 0, points: 0) };

		KeyWallet[] makerWallets = [cheapWallet, dearWallet, highWallet, mergeWallet];
		var makers = makerWallets.Select(x => NewMaker(board, x, eventBus)).ToArray();
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		foreach (var maker in makers)
		{
			await maker.StartAsync(cts.Token);
		}

		await book.StartAsync(cts.Token);

		try
		{
			foreach (var maker in makers)
			{
				await maker.FreshRoundAsync(cts.Token);
			}

			await book.FreshRoundAsync(cts.Token);
			Assert.Equal(4, book.Offers.Length);
			string KeyOf(int index) => book.Offers.Single(x => x.MakerId == makers[index].MakerId).Key;

			var verifier = new KnownCoinsVerifier(makerWallets.SelectMany(x => x.Coins));
			var transport = new HttpMakerTransport(() => new HttpClient());
			var taker = new TakerClient(transport, verifier, Network.RegTest, RandomnessProviders.Secure);

			// The taker chooses: of all the listed offers only the ordinary one is worth it.
			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, FeeRate, dropCostly: true, cts.Token);
			Assert.Equal(KeyOf(0), Assert.Single(result.Plan.Makers).Participant.Id);
			Assert.Equal(3, result.LeftOut.Count);
			Assert.Contains("worth more", result.LeftOut[KeyOf(1)]);
			Assert.Contains("below 5 sat/vB", result.LeftOut[KeyOf(2)]);
			Assert.Contains("match", result.LeftOut[KeyOf(3)]);

			// The maker that was not asked kept its coin free. The ones that were asked and left out are told so
			// and have their coins back at once.
			Assert.All(highWallet.Coins, x => Assert.False(x.CoinJoinInProgress));
			await WaitUntilAsync(() => dearWallet.Coins.Concat(mergeWallet.Coins).All(x => !x.CoinJoinInProgress), cts.Token);
			Assert.All(cheapWallet.Coins, x => Assert.True(x.CoinJoinInProgress));

			// A taker that ignores the fee rate of an offer is turned away by the maker itself: the maker joins no coinjoin
			// that pays less than it posted.
			var splitOffer = book.Offers.Single(x => x.Key == KeyOf(2));
			Assert.Equal(new FeeRate(5m), splitOffer.FeeRate);
			var tooLow = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [splitOffer with { FeeRate = new FeeRate(1m) }], FeeRate, dropCostly: false, cts.Token));
			Assert.Contains("below 5 sat/vB", tooLow.Message);
			var almost = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [splitOffer with { FeeRate = new FeeRate(1m) }], new FeeRate(4.999m), dropCostly: false, cts.Token));
			Assert.Contains("below 5 sat/vB", almost.Message);
			Assert.All(highWallet.Coins, x => Assert.False(x.CoinJoinInProgress));

			// A taker that read another fee rate than the maker posts does not go on: the two would not agree on what
			// the maker pays for its part of the mining fee.
			var otherRate = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [splitOffer with { FeeRate = new FeeRate(3m) }], new FeeRate(5m), dropCostly: false, cts.Token));
			Assert.Contains("does not stand by its offer", otherRate.Message);
			await WaitUntilAsync(() => highWallet.Coins.All(x => !x.CoinJoinInProgress), cts.Token);

			// An offer that is listed with another value than the coin of the maker has.
			var stale = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [splitOffer with { Value = Money.Coins(0.6m) }], new FeeRate(5m), dropCostly: false, cts.Token));
			Assert.Contains("not listed any more", stale.Message);

			// Asked for the dear offer by name, the taker takes it and pays: the coin is left with 1 point of its 600,
			// which counted 6.975. That is 5.975 at 10,000 sats, and the mining fee of 624 sats.
			var paid = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, [book.Offers.Single(x => x.Key == KeyOf(1))], FeeRate, dropCostly: false, cts.Token);
			Assert.Empty(paid.LeftOut);
			Assert.Equal(Money.Satoshis(59_749), Assert.Single(paid.Plan.Makers).PointsPayment);
			Assert.Equal(Money.Satoshis(-(59_749 + 624)), paid.Plan.TakerBalance);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			foreach (var maker in makers)
			{
				await maker.StopAsync(CancellationToken.None);
				maker.Dispose();
			}
		}
	}

	[Fact]
	public async Task MakersPayTheFeeRateTheyPostedAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();

		// An Entry maker that posted 1 sat/vB, an Exit maker that posted 3, and a Split maker that posted 4.
		var entryWallet = new KeyWallet(Settings with { Enabled = true, OfferSplit = false, FeeRate = 1m });
		entryWallet.AddCoin(0.25m, matches: 0, points: 0);
		using var payeeKey = new Key();
		var payee = payeeKey.GetAddress(ScriptPubKeyType.TaprootBIP86, Network.RegTest);
		var exitWallet = new KeyWallet(Settings with
		{
			Enabled = true,
			OfferEntry = false,
			OfferSplit = false,
			FeeRate = 3m,
			Payment = new ExitPayment(payee.ToString(), Money.Coins(0.11m))
		});
		exitWallet.AddCoin(0.4m, matches: 2, points: 2);
		var splitWallet = new KeyWallet(Settings with { Enabled = true, OfferEntry = false, FeeRate = 4m });
		splitWallet.AddCoin(0.9m, matches: 7, points: 8);

		var takerWallet = new KeyWallet(Settings);
		var takerCoins = new[] { takerWallet.AddCoin(3m, matches: 1, points: 1), takerWallet.AddCoin(0.7m, matches: 0, points: 0) };

		KeyWallet[] makerWallets = [entryWallet, exitWallet, splitWallet];
		var makers = makerWallets.Select(x => NewMaker(board, x, eventBus)).ToArray();
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		foreach (var maker in makers)
		{
			await maker.StartAsync(cts.Token);
		}

		await book.StartAsync(cts.Token);

		try
		{
			foreach (var maker in makers)
			{
				await maker.FreshRoundAsync(cts.Token);
			}

			await book.FreshRoundAsync(cts.Token);
			Assert.Equal([1m, 3m, 4m], book.Offers.Select(x => x.FeeRate.SatoshiPerByte));

			var verifier = new KnownCoinsVerifier(makerWallets.SelectMany(x => x.Coins));
			var taker = new TakerClient(new HttpMakerTransport(() => new HttpClient()), verifier, Network.RegTest, RandomnessProviders.Secure);

			// A coinjoin that pays 3.999 sat/vB: the Split maker posted more and is not asked. The other two would join.
			var split = book.Offers.Single(x => x.Kind == OfferKind.Split);
			var below = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [split], new FeeRate(3.999m), dropCostly: false, cts.Token));
			Assert.Contains("below 4 sat/vB", below.Message);
			Assert.All(makerWallets.SelectMany(x => x.Coins), x => Assert.False(x.CoinJoinInProgress));

			// A coinjoin that pays 8 sat/vB: all of them join, and every one of them signs.
			var feeRate = new FeeRate(8m);
			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, feeRate, dropCostly: false, cts.Token);
			var transaction = result.Transaction;
			Assert.Empty(result.LeftOut);
			Assert.Equal(3, result.Plan.Makers.Count());

			// The transaction pays the miners 8 sat/vB for all of its size.
			var totalIn = Money.Coins(3m + 0.7m + 0.25m + 0.4m + 0.9m);
			Assert.Equal(result.Plan.MiningFee, totalIn - transaction.TotalOut);
			Assert.True(result.Plan.MiningFee >= Settlement.TransactionFee(5, transaction.Outputs.Count, feeRate));

			// Each maker paid the rate it posted for its own part: the Entry maker 57.5 vB at 1 sat/vB, unless it was left
			// with a change output, the Exit maker the 86 vB of its two outputs at 3. The Split maker pays no mining fee.
			var entryPlan = result.Plan.Makers.Single(x => x.Participant.Kind == OfferKind.Entry);
			var exitPlan = result.Plan.Makers.Single(x => x.Participant.Kind == OfferKind.Exit);
			var splitPlan = result.Plan.Makers.Single(x => x.Participant.Kind == OfferKind.Split);
			Assert.Equal(Money.Satoshis(entryPlan.Outputs.All(x => x.IsPrivate) ? 57 : 0), CoinjoinPlanner.MakerFee(entryPlan));
			Assert.All(exitPlan.Outputs, x => Assert.True(x.IsPrivate));
			Assert.Equal(Money.Satoshis(258), CoinjoinPlanner.MakerFee(exitPlan));
			Assert.Equal(Money.Zero, CoinjoinPlanner.MakerFee(splitPlan));

			// What the outputs of each maker add up to in the signed transaction: its coin, less that mining fee,
			// with its payment for points, and for the Split maker the penalty for a change output, which is 57.5 vB
			// at the 4 sat/vB it posted and not at the 8 that the coinjoin pays.
			Money entryReceived = transaction.Outputs.Where(x => entryWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			Money exitReceived = transaction.Outputs.Where(x => exitWallet.OwnsScript(x.ScriptPubKey) || x.ScriptPubKey == payee.ScriptPubKey).Sum(x => x.Value);
			Money splitReceived = transaction.Outputs.Where(x => splitWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			var splitPenalty = splitPlan.Outputs.All(x => x.IsPrivate) ? Money.Zero : Money.Satoshis(230);
			Assert.Equal(splitPenalty, CoinjoinPlanner.Penalty(splitPlan));
			Assert.Equal(Money.Coins(0.25m) - CoinjoinPlanner.MakerFee(entryPlan) + entryPlan.PointsPayment, entryPlan.Entitlement);
			Assert.Equal(Money.Coins(0.4m) - CoinjoinPlanner.MakerFee(exitPlan) + exitPlan.PointsPayment, exitPlan.Entitlement);
			Assert.Equal(Money.Coins(0.9m) + splitPenalty + splitPlan.PointsPayment, splitPlan.Entitlement);
			Assert.True(entryReceived >= entryPlan.Entitlement);
			Assert.True(exitReceived >= exitPlan.Entitlement);
			Assert.True(splitReceived >= splitPlan.Entitlement);

			// What the makers do not pay of the mining fee, the taker pays.
			Money makersNet = (entryReceived - Money.Coins(0.25m)) + (exitReceived - Money.Coins(0.4m)) + (splitReceived - Money.Coins(0.9m));
			Assert.Equal(-result.Plan.MiningFee - makersNet, result.Plan.TakerBalance);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			foreach (var maker in makers)
			{
				await maker.StopAsync(CancellationToken.None);
				maker.Dispose();
			}
		}
	}

	[Fact]
	public async Task CoinjoinAtTheLowestFeeRateAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();

		// An Entry maker that posted 0.1 sat/vB, the lowest there is, and a Split maker that posted 0.101.
		var entryWallet = new KeyWallet(Settings with { Enabled = true, OfferSplit = false, FeeRate = 0.1m });
		entryWallet.AddCoin(0.25m, matches: 0, points: 0);
		var splitWallet = new KeyWallet(Settings with { Enabled = true, OfferEntry = false, FeeRate = 0.101m });
		splitWallet.AddCoin(0.9m, matches: 7, points: 8);

		var takerWallet = new KeyWallet(Settings);
		var takerCoins = new[] { takerWallet.AddCoin(3m, matches: 1, points: 1) };

		KeyWallet[] makerWallets = [entryWallet, splitWallet];
		var makers = makerWallets.Select(x => NewMaker(board, x, eventBus)).ToArray();
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		foreach (var maker in makers)
		{
			await maker.StartAsync(cts.Token);
		}

		await book.StartAsync(cts.Token);

		try
		{
			foreach (var maker in makers)
			{
				await maker.FreshRoundAsync(cts.Token);
			}

			await book.FreshRoundAsync(cts.Token);
			Assert.Equal([0.1m, 0.101m], book.Offers.Select(x => x.FeeRate.SatoshiPerByte));

			var verifier = new KnownCoinsVerifier(makerWallets.SelectMany(x => x.Coins));
			var taker = new TakerClient(new HttpMakerTransport(() => new HttpClient()), verifier, Network.RegTest, RandomnessProviders.Secure);

			// A coinjoin that pays 0.1 sat/vB: the Entry maker joins, the Split maker posted a little more and is left out.
			var lowest = new FeeRate(MakerSettings.LowestFeeRate);
			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, lowest, dropCostly: false, cts.Token);
			var entryPlan = Assert.Single(result.Plan.Makers);
			Assert.Equal(OfferKind.Entry, entryPlan.Participant.Kind);
			Assert.Contains("below 0.101 sat/vB", Assert.Single(result.LeftOut).Value);
			Assert.All(splitWallet.Coins, x => Assert.False(x.CoinJoinInProgress));

			// The size that is paid for is the size of the signed transaction, and it pays 0.1 sat/vB for all of it:
			// 2 inputs and 3 outputs are 254.5 vB, which a node counts as 255, so 26 sats.
			var transaction = result.Transaction;
			Assert.Equal(2, transaction.Inputs.Count);
			Assert.Equal(3, transaction.Outputs.Count);
			Assert.Equal(255, transaction.GetVirtualSize());
			Assert.Equal(Money.Satoshis(26), result.Plan.MiningFee);
			Assert.Equal(Money.Coins(3m + 0.25m) - transaction.TotalOut, result.Plan.MiningFee);

			// The maker pays the 57.5 vB of its input at the rate it posted: 5.75 sats, of which the part of a sat is not paid.
			Assert.True(entryPlan.Outputs.All(x => x.IsPrivate));
			Assert.Equal(Money.Satoshis(5), CoinjoinPlanner.MakerFee(entryPlan));
			Assert.Equal(Money.Coins(0.25m) - Money.Satoshis(5) + entryPlan.PointsPayment, entryPlan.Entitlement);
			Money entryReceived = transaction.Outputs.Where(x => entryWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			Assert.Equal(entryPlan.Entitlement, entryReceived);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			foreach (var maker in makers)
			{
				await maker.StopAsync(CancellationToken.None);
				maker.Dispose();
			}
		}
	}

	/// <summary>
	/// A Clone offer: a matched coin comes back to its wallet as one output, so the wallet has a coin that was mixed
	/// once more and no coin more than before. The taker pays all the mining fees.
	/// </summary>
	[Fact]
	public async Task CloneOfferAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();

		// Matched coins of 0.9 BTC with 6 points and of 0.4 BTC with 3 points. The wallet posts 2 sat/vB.
		var cloneWallet = new KeyWallet(Settings with { Enabled = true, OfferEntry = false, OfferSplit = false, OfferClone = true, FeeRate = 2m });
		cloneWallet.AddCoin(0.9m, matches: 5, points: 6);
		var cloneCoin = cloneWallet.AddCoin(0.4m, matches: 2, points: 3);

		var takerWallet = new KeyWallet(Settings);
		var takerCoins = new[] { takerWallet.AddCoin(3m, matches: 1, points: 1) };

		using var maker = NewMaker(board, cloneWallet, eventBus);
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		await maker.StartAsync(cts.Token);
		await book.StartAsync(cts.Token);

		try
		{
			await maker.FreshRoundAsync(cts.Token);
			await book.FreshRoundAsync(cts.Token);

			// The wallet offers the coin with the fewest points, with a price for points gained and one for points lost.
			var offer = Assert.Single(book.Offers);
			Assert.Equal((OfferKind.Clone, Money.Coins(0.4m)), (offer.Kind, offer.Value));
			Assert.Equal((50m, 100m), (offer.BuyRate, offer.SellRate));

			var verifier = new KnownCoinsVerifier(cloneWallet.Coins);
			var taker = new TakerClient(new HttpMakerTransport(() => new HttpClient()), verifier, Network.RegTest, RandomnessProviders.Secure);
			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, FeeRate, dropCostly: false, cts.Token);
			var transaction = result.Transaction;
			var plan = Assert.Single(result.Plan.Makers);

			// The coin of 0.4 BTC is spent and comes back as one output of its wallet. The taker matched it with an output
			// of its own.
			Assert.Contains(transaction.Inputs, x => x.PrevOut == cloneCoin.Outpoint);
			Assert.Equal(2, transaction.Inputs.Count);
			var cloned = Assert.Single(transaction.Outputs, x => cloneWallet.OwnsScript(x.ScriptPubKey));
			Assert.Equal(2, transaction.Outputs.Count(x => x.Value == cloned.Value));
			Assert.Single(plan.Outputs);

			// The maker pays none of the mining fee. Its output is one of a pair, which is worth 1 point where the coin
			// had 3: the two points lost count 0.833. The maker asks 100 vB for the first point at the 2 sat/vB it posted,
			// which is 200 sats: it is paid 166 sats.
			Assert.Equal(Money.Zero, CoinjoinPlanner.MakerFee(plan));
			Assert.Equal(Money.Satoshis(166), plan.PointsPayment);
			Assert.Equal(Money.Coins(0.4m) + Money.Satoshis(166), plan.Entitlement);
			Assert.Equal(plan.Entitlement, cloned.Value);

			// The taker paid for the two inputs and the three outputs, and for the points.
			Assert.Equal(Settlement.TransactionFee(2, 3, FeeRate), result.Plan.MiningFee);
			Assert.Equal(-result.Plan.MiningFee - Money.Satoshis(166), result.Plan.TakerBalance);
			Assert.Equal(Settlement.Fee(100.5m, FeeRate) + Money.Satoshis(166), CoinjoinPlanner.DirectCost(plan, FeeRate));

			// The other coin of the wallet is no part of it.
			Assert.All(cloneWallet.Coins, x => Assert.Equal(x == cloneCoin, x.CoinJoinInProgress));
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			await maker.StopAsync(CancellationToken.None);
		}
	}

	/// <summary>
	/// Makers name their prices for points in virtual bytes of mining fee for the first point of a coin. Two makers with
	/// the same coin and the same rates that posted different fee rates pay different sats for the same points:
	/// each its rate at its own fee rate, whatever the coinjoin pays.
	/// </summary>
	[Fact]
	public async Task MakersPayForPointsAtTheFeeRateTheyPostedAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();

		// Two Split makers, each with a matched coin of 1 BTC that carries 1 point, that pay 15 vB for the first point
		// of a coin. One posted 1 sat/vB with its offer, the other 3.
		var rates = MakerSettings.Default with { Enabled = true, OfferEntry = false, BuyRate = 15m, SellRate = 30m };
		var lowWallet = new KeyWallet(rates with { FeeRate = 1m });
		lowWallet.AddCoin(1m, matches: 2, points: 1);
		var highWallet = new KeyWallet(rates with { FeeRate = 3m });
		highWallet.AddCoin(1m, matches: 2, points: 1);

		var takerWallet = new KeyWallet(Settings);
		var takerCoins = new[] { takerWallet.AddCoin(1m, matches: 2, points: 1), takerWallet.AddCoin(0.01m, matches: 0, points: 0) };

		KeyWallet[] makerWallets = [lowWallet, highWallet];
		var makers = makerWallets.Select(x => NewMaker(board, x, eventBus)).ToArray();
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		foreach (var maker in makers)
		{
			await maker.StartAsync(cts.Token);
		}

		await book.StartAsync(cts.Token);

		try
		{
			foreach (var maker in makers)
			{
				await maker.FreshRoundAsync(cts.Token);
			}

			// The listings name the same two rates. In sats they are three times as much for the one as for the other.
			await book.FreshRoundAsync(cts.Token);
			Assert.All(book.Offers, x => Assert.Equal((15m, 30m), (x.BuyRate, x.SellRate)));
			Assert.Equal([(1m, 15m, 30m), (3m, 45m, 90m)], book.Offers.OrderBy(x => x.FeeRate).Select(x => (x.FeeRate.SatoshiPerByte, x.BuyPrice, x.SellPrice)));

			var verifier = new KnownCoinsVerifier(makerWallets.SelectMany(x => x.Coins));
			var taker = new TakerClient(new HttpMakerTransport(() => new HttpClient()), verifier, Network.RegTest, RandomnessProviders.Secure);

			// A coinjoin that pays 3 sat/vB. Three matched coins, which weigh 3 each, make three equal outputs: 3 points for each.
			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, new FeeRate(3m), dropCostly: false, cts.Token);
			var transaction = result.Transaction;
			Assert.Empty(result.LeftOut);
			Assert.Equal(9m, result.Plan.MaximumScore);
			var low = result.Plan.Makers.Single(x => x.Participant.OfferFeeRate == new FeeRate(1m));
			var high = result.Plan.Makers.Single(x => x.Participant.OfferFeeRate == new FeeRate(3m));
			Assert.Equal((1m, 3m), (low.ContributedPoints, low.ReceivedPoints));
			Assert.Equal((1m, 3m), (high.ContributedPoints, high.ReceivedPoints));

			// The second and the third point of a coin count a half and a third: 0.833 at 15 vB are 12.5 vB.
			// That is 12 sats at 1 sat/vB and 37 sats at 3.
			Assert.Equal(Money.Satoshis(-12), low.PointsPayment);
			Assert.Equal(Money.Satoshis(-37), high.PointsPayment);

			// Both makers signed, so each arrived at the same sats by itself, from its own listing.
			Assert.Equal(Money.Coins(1m) - Money.Satoshis(12) + CoinjoinPlanner.Penalty(low), low.Entitlement);
			Assert.Equal(Money.Coins(1m) - Money.Satoshis(37) + CoinjoinPlanner.Penalty(high), high.Entitlement);
			Money lowReceived = transaction.Outputs.Where(x => lowWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			Money highReceived = transaction.Outputs.Where(x => highWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			Assert.True(lowReceived >= low.Entitlement);
			Assert.True(highReceived >= high.Entitlement);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			foreach (var maker in makers)
			{
				await maker.StopAsync(CancellationToken.None);
				maker.Dispose();
			}
		}
	}

	[Fact]
	public void SplitMakerChecksWhatItSigns()
	{
		// A matched coin of 0.05 BTC with 4 points, and somebody else with a matched coin of 0.2 BTC.
		var maker = new KeyWallet(Settings);
		var coin = maker.AddCoin(0.05m, matches: 3, points: 4);
		var check = new MakerCheck(maker, OfferKind.Split, [coin], scriptCount: 3);

		// One output that somebody else matches: the two are a pair, worth 1 point. The maker lost its second, third
		// and fourth point, which count a half, a third and a quarter: it is owed 1.083 * 90 sats on top of its coin.
		Assert.Equal(Money.Satoshis(5_000_097), check.Verify([5_000_097], others: [5_000_097]));
		Assert.Contains("owed", check.Refusal([5_000_096], others: [5_000_096]));

		// Two private outputs: 1 point across the balance as well.
		Assert.Equal(Money.Satoshis(5_000_097), check.Verify([3_000_000, 2_000_097], others: [3_000_000, 2_000_097]));

		// A private output and a change output: 1 point on 0.6 of the balance is left of what counted 2.083 (133 sats),
		// and the penalty of 57.5 vB (115 sats) is paid to the maker.
		Assert.Equal(Money.Satoshis(5_000_248), check.Verify([3_000_000, 2_000_248], others: [3_000_000]));
		Assert.Contains("owed", check.Refusal([3_000_000, 2_000_247], others: [3_000_000]));

		// No private output, two outputs of the same value, three outputs.
		Assert.Contains("no private output", check.Refusal([5_100_000], others: [4_000_000]));
		Assert.Contains("same value", check.Refusal([2_600_000, 2_600_000], others: [2_600_000]));
		Assert.Contains("one or two outputs", check.Refusal([2_000_000, 2_000_001, 1_500_000], others: [2_000_000]));
		Assert.Contains("one or two outputs", check.Refusal([], others: [2_000_000]));

		// A mining fee below the agreed rate.
		Assert.Contains("mining fee", check.Refusal([5_000_097], others: [5_000_097], takerChange: 14_999_500));

		// A coinjoin that pays 10 sat/vB where the maker posted 2: a Split maker pays no mining fee at any rate, and the
		// penalty for its change output stays 57.5 vB at the rate it posted (115 sats). What the maker is owed does not
		// depend on the fee rate that the taker names.
		var higher = new FeeRate(10m);
		Assert.Equal(Money.Satoshis(5_000_097), check.Verify([5_000_097], others: [5_000_097], feeRate: higher));
		Assert.Equal(Money.Satoshis(5_000_248), check.Verify([3_000_000, 2_000_248], others: [3_000_000], feeRate: higher));
		Assert.Contains("owed", check.Refusal([3_000_000, 2_000_247], others: [3_000_000], feeRate: higher));
		Assert.Equal(Money.Satoshis(5_000_248), check.Verify([3_000_000, 2_000_248], others: [3_000_000], feeRate: new FeeRate(500m)));

		// A maker that posted 5 sat/vB is paid 288 sats for its change output (287.5, rounded up), also in a coinjoin
		// that pays more.
		var other = new KeyWallet(Settings);
		var posted5 = new MakerCheck(other, OfferKind.Split, [other.AddCoin(0.05m, matches: 3, points: 4)], scriptCount: 3, offerFeeRate: new FeeRate(5m));
		Assert.Equal(Money.Satoshis(5_000_421), posted5.Verify([3_000_000, 2_000_421], others: [3_000_000], feeRate: new FeeRate(5m)));
		Assert.Equal(Money.Satoshis(5_000_421), posted5.Verify([3_000_000, 2_000_421], others: [3_000_000], feeRate: new FeeRate(9m)));
		Assert.Contains("owed", posted5.Refusal([3_000_000, 2_000_420], others: [3_000_000], feeRate: new FeeRate(9m)));

		// Another coin of the wallet that was not offered.
		var extra = maker.AddCoin(0.01m, matches: 2, points: 1);
		Assert.Contains("other coins", check.Refusal([5_000_097], others: [5_000_097], extraInputs: [extra]));

		// An origin transaction that is not there.
		Assert.Throws<InvalidOperationException>(() => check.Verify([5_000_097], others: [5_000_097], withOrigins: false));
	}

	[Fact]
	public void EntryMakerChecksWhatItSigns()
	{
		var maker = new KeyWallet(Settings);
		var coin = maker.AddCoin(0.05m, matches: 0, points: 0);
		var check = new MakerCheck(maker, OfferKind.Entry, [coin], scriptCount: 2);

		// The output and its match are a pair, worth 1 point.
		// The maker pays the 57.5 vB of its input (115 sats) and 40 sats for the point.
		Assert.Equal(Money.Satoshis(4_999_845), check.Verify([4_999_845], others: [4_999_845]));
		Assert.Contains("owed", check.Refusal([4_999_844], others: [4_999_844]));

		// The coin of the maker has no match, so the other input is the only one that weighs something: it was one of 3 equal
		// outputs. With 3 others of its amount, the output of the maker has 4 matches and carries 3 points, which count 1.833:
		// the maker pays 73 sats for them, and not the 83 that 4 points would cost it.
		Assert.Equal(Money.Satoshis(4_999_812), check.Verify([4_999_812], others: [4_999_812, 4_999_812, 4_999_812]));
		Assert.Contains("owed", check.Refusal([4_999_811], others: [4_999_811, 4_999_811, 4_999_811]));

		// With a change output the cost of the input is given back, and 1 point on 0.6 of the balance costs 24 sats.
		Assert.Equal(Money.Satoshis(4_999_976), check.Verify([3_000_000, 1_999_976], others: [3_000_000]));
		Assert.Contains("owed", check.Refusal([3_000_000, 1_999_975], others: [3_000_000]));

		Assert.Contains("no private output", check.Refusal([5_000_000], others: [4_000_000]));
		Assert.Contains("same value", check.Refusal([2_500_000, 2_500_000], others: [2_500_000]));

		// A coinjoin that pays 10 sat/vB, or 500: the maker posted 2 and still pays 115 sats for its input.
		Assert.Equal(Money.Satoshis(4_999_845), check.Verify([4_999_845], others: [4_999_845], feeRate: new FeeRate(10m)));
		Assert.Equal(Money.Satoshis(4_999_845), check.Verify([4_999_845], others: [4_999_845], feeRate: new FeeRate(500m)));
		Assert.Contains("owed", check.Refusal([4_999_844], others: [4_999_844], feeRate: new FeeRate(10m)));

		// A coinjoin that pays less than the maker posted is none it signs, whatever it is given.
		Assert.Contains("lower fee rate", check.Refusal([5_000_000], others: [5_000_000], feeRate: new FeeRate(1.999m)));

		// A maker that posted 3 sat/vB pays 172 sats for its 57.5 vB: the half sat is not paid.
		var other = new KeyWallet(Settings);
		var posted3 = new MakerCheck(other, OfferKind.Entry, [other.AddCoin(0.05m, matches: 0, points: 0)], scriptCount: 2, offerFeeRate: new FeeRate(3m));
		Assert.Equal(Money.Satoshis(4_999_788), posted3.Verify([4_999_788], others: [4_999_788], feeRate: new FeeRate(3m)));
		Assert.Equal(Money.Satoshis(4_999_788), posted3.Verify([4_999_788], others: [4_999_788], feeRate: new FeeRate(40m)));
		Assert.Contains("owed", posted3.Refusal([4_999_787], others: [4_999_787], feeRate: new FeeRate(3m)));
		Assert.Contains("lower fee rate", posted3.Refusal([4_999_788], others: [4_999_788]));
	}

	[Fact]
	public void MergeMakerChecksWhatItSigns()
	{
		// 0.03 BTC with 10 points and 0.02 BTC with 50 points: 26 points across the balance, which count 3.557.
		var maker = new KeyWallet(Settings);
		var coins = new[] { maker.AddCoin(0.03m, matches: 9, points: 10), maker.AddCoin(0.02m, matches: 49, points: 50) };
		var check = new MakerCheck(maker, OfferKind.Merge, coins, scriptCount: 2);

		// The one output and its match are a pair, worth 1 point: 2.557 lost at 90 sats.
		Assert.Equal(Money.Satoshis(5_000_230), check.Verify([5_000_230], others: [5_000_230]));
		Assert.Contains("owed", check.Refusal([5_000_229], others: [5_000_229]));

		// With two more outputs of its value the output carries 4 points: the inputs weigh far more than that.
		// They count 2.083: 1.474 lost.
		Assert.Equal(Money.Satoshis(5_000_132), check.Verify([5_000_132], others: [5_000_132, 5_000_132, 5_000_132]));
		Assert.Contains("owed", check.Refusal([5_000_131], others: [5_000_131, 5_000_131, 5_000_131]));

		Assert.Contains("no private output", check.Refusal([5_002_500], others: [4_000_000]));
		Assert.Contains("exactly one output", check.Refusal([3_000_000, 2_000_230], others: [3_000_000, 2_000_230]));

		// Only one of the two coins is spent.
		Assert.Contains("all the coins", check.Refusal([5_000_230], others: [5_000_230], withoutOwnInput: 1));
	}

	[Fact]
	public void ExitMakerChecksWhatItSigns()
	{
		// A matched coin of 0.05 BTC with 4 points pays 0.02 BTC.
		var maker = new KeyWallet(Settings);
		var coin = maker.AddCoin(0.05m, matches: 3, points: 4);
		using var payeeKey = new Key();
		var payment = new TxOut(Money.Coins(0.02m), payeeKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86));
		var check = new MakerCheck(maker, OfferKind.Exit, [coin], scriptCount: 2, payment);

		// The payment and the change both have a match: the maker pays the 86 vB of its two outputs (172 sats).
		// It leaves with 1 point where it came with 4. The points lost count 1.083, which at 90 sats is 97.5 sats
		// that the maker is paid.
		Assert.Equal(Money.Satoshis(4_999_925), check.Verify([2_999_925], others: [2_000_000, 2_999_925], paid: 2_000_000));
		Assert.Contains("owed", check.Refusal([2_999_924], others: [2_000_000, 2_999_924], paid: 2_000_000));

		// The points of both outputs count, by their value: two more outputs of the amount of the payment make 4 points on 0.4
		// of the coin. Across the coin that counts 1.433, so 0.65 are lost (58 sats).
		Assert.Equal(Money.Satoshis(4_999_886), check.Verify([2_999_886], others: [2_000_000, 2_000_000, 2_000_000, 2_999_886], paid: 2_000_000));
		Assert.Contains("owed", check.Refusal([2_999_885], others: [2_000_000, 2_000_000, 2_000_000, 2_999_885], paid: 2_000_000));

		// A coin with 1 point that leaves with 1 has nothing to sell.
		var plain = new KeyWallet(Settings);
		var nothingLost = new MakerCheck(plain, OfferKind.Exit, [plain.AddCoin(0.05m, matches: 1, points: 1)], scriptCount: 2, payment);
		Assert.Equal(Money.Satoshis(4_999_828), nothingLost.Verify([2_999_828], others: [2_000_000, 2_999_828], paid: 2_000_000));
		Assert.Contains("owed", nothingLost.Refusal([2_999_827], others: [2_000_000, 2_999_827], paid: 2_000_000));

		// Only the payment has a match, or only the change: the maker does not sign, whatever it is paid.
		// The taker must provide a match for both.
		Assert.Contains("must both be private", check.Refusal([3_000_000], others: [2_000_000], paid: 2_000_000));
		Assert.Contains("must both be private", check.Refusal([3_000_000], others: [3_000_000], paid: 2_000_000));
		Assert.Contains("must both be private", check.Refusal([2_999_925], others: [2_999_925], paid: 2_000_000));

		// A coinjoin that pays 10 sat/vB: the maker posted 2 and still pays 172 sats for its outputs.
		Assert.Equal(Money.Satoshis(4_999_925), check.Verify([2_999_925], others: [2_000_000, 2_999_925], paid: 2_000_000, feeRate: new FeeRate(10m)));
		Assert.Contains("owed", check.Refusal([2_999_924], others: [2_000_000, 2_999_924], paid: 2_000_000, feeRate: new FeeRate(10m)));

		// Neither has one.
		Assert.Contains("no private output", check.Refusal([3_000_000], others: [1_000_000], paid: 2_000_000));

		// The payment is missing, has another amount, or there is no change.
		Assert.Contains("payment", check.Refusal([5_000_000], others: [5_000_000], paid: null));
		Assert.Contains("payment", check.Refusal([3_000_001], others: [3_000_001], paid: 1_999_999));
		Assert.Contains("payment", check.Refusal([2_900_000], others: [2_900_000], paid: 2_100_000));
		Assert.Contains("change", check.Refusal([], others: [2_000_000], paid: 2_000_000));
		Assert.Contains("change", check.Refusal([1_500_000, 1_500_001], others: [2_000_000], paid: 2_000_000));

		// A change of the value of the payment would be two outputs of the maker that pass for a match.
		Assert.Contains("same value", check.Refusal([2_000_000], others: [2_000_000], paid: 2_000_000));
	}

	[Fact]
	public void CloneMakerChecksWhatItSigns()
	{
		// A matched coin of 0.05 BTC with 4 points that comes back as one output.
		var maker = new KeyWallet(Settings);
		var coin = maker.AddCoin(0.05m, matches: 3, points: 4);
		var check = new MakerCheck(maker, OfferKind.Clone, [coin], scriptCount: 1);

		// The output and its match are a pair, worth 1 point where the coin had 4: the points lost count 1.083,
		// which at 90 sats is 97.5 sats that the maker is paid. It pays none of the mining fee.
		Assert.Equal(Money.Satoshis(5_000_097), check.Verify([5_000_097], others: [5_000_097]));
		Assert.Contains("owed", check.Refusal([5_000_096], others: [5_000_096]));

		// More than that may arrive: a taker that makes amounts equal adds the difference itself.
		Assert.Equal(Money.Satoshis(5_000_097), check.Verify([5_000_150], others: [5_000_150]));

		// No other output has the value of its output: that is why a maker of a Clone offer does not sign,
		// whatever it would be paid.
		Assert.Contains("no private output", check.Refusal([5_100_000], others: [4_000_000]));
		Assert.Contains("no private output", check.Refusal([5_000_097], others: [5_000_098]));

		// Two outputs are not the coin that it offered to clone, and neither is none.
		Assert.Contains("exactly one output", check.Refusal([3_000_000, 2_000_097], others: [3_000_000, 2_000_097]));
		Assert.Contains("exactly one output", check.Refusal([], others: [5_000_097]));

		// What the coinjoin pays the miners changes nothing of what the maker is owed, and neither does the fee rate
		// it posted, but for the coinjoins it joins: it pays no mining fee and is paid no penalty.
		Assert.Equal(Money.Satoshis(5_000_097), check.Verify([5_000_097], others: [5_000_097], feeRate: new FeeRate(10m)));
		Assert.Contains("lower fee rate", check.Refusal([5_000_097], others: [5_000_097], feeRate: new FeeRate(1.999m)));
		var other = new KeyWallet(Settings);
		var posted3 = new MakerCheck(other, OfferKind.Clone, [other.AddCoin(0.05m, matches: 3, points: 4)], scriptCount: 1, offerFeeRate: new FeeRate(3m));
		Assert.Equal(Money.Satoshis(5_000_097), posted3.Verify([5_000_097], others: [5_000_097], feeRate: new FeeRate(3m)));
		Assert.Contains("owed", posted3.Refusal([5_000_096], others: [5_000_096], feeRate: new FeeRate(3m)));

		// A coin without points, from a pair, that comes back in a group of three: the two inputs weigh 1 and 3, so the output
		// carries 3 points, which count 1.833. At 40 sats the maker pays 73 sats for them.
		var fresh = new KeyWallet(Settings);
		var gains = new MakerCheck(fresh, OfferKind.Clone, [fresh.AddCoin(0.05m, matches: 1, points: 0)], scriptCount: 1);
		Assert.Equal(Money.Satoshis(4_999_927), gains.Verify([4_999_927], others: [4_999_927, 4_999_927]));
		Assert.Contains("owed", gains.Refusal([4_999_926], others: [4_999_926, 4_999_926]));

		// A coin that comes back with the points it had is owed its amount, to the sat.
		var same = new KeyWallet(Settings);
		var keeps = new MakerCheck(same, OfferKind.Clone, [same.AddCoin(0.05m, matches: 2, points: 3)], scriptCount: 1);
		Assert.Equal(Money.Coins(0.05m), keeps.Verify([5_000_000], others: [5_000_000, 5_000_000]));
		Assert.Contains("owed", keeps.Refusal([4_999_999], others: [4_999_999, 4_999_999]));
	}

	private static MakerService NewMaker(IOfferBoard board, IMarketWallet wallet, EventBus eventBus) =>
		new(board, Network.RegTest, () => wallet, (port, _) => Task.FromResult<string?>($"127.0.0.1:{port}"), eventBus, TimeSpan.FromHours(1));

	private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
	{
		while (!condition())
		{
			await Task.Delay(50, cancellationToken);
		}
	}

	/// <summary>
	/// A coinjoin as a maker sees it when it is asked to sign: its own coins and outputs, and those of somebody else
	/// who has a coin of 0.2 BTC that was one of 3 equal outputs.
	/// </summary>
	private sealed class MakerCheck
	{
		private readonly KeyWallet _maker;
		private readonly KeyWallet _other = new(Settings);
		private readonly OfferKind _kind;
		private readonly SmartCoin[] _coins;
		private readonly SmartCoin _otherCoin;
		private readonly Script[] _scripts;
		private readonly Script[] _otherScripts;
		private readonly TxOut? _payment;
		private readonly FeeRate _offerFeeRate;

		/// <param name="offerFeeRate">The fee rate the maker posted with its offer. By default what the coinjoin usually pays here.</param>
		public MakerCheck(KeyWallet maker, OfferKind kind, SmartCoin[] coins, int scriptCount, TxOut? payment = null, FeeRate? offerFeeRate = null)
		{
			_maker = maker;
			_kind = kind;
			_coins = coins;
			_payment = payment;
			_offerFeeRate = offerFeeRate ?? FeeRate;
			_otherCoin = _other.AddCoin(0.2m, matches: 2, points: 0);
			_scripts = maker.GetOutputScripts(scriptCount + 1);
			_otherScripts = _other.GetOutputScripts(8);
		}

		/// <param name="own">The outputs to the addresses the maker gave.</param>
		/// <param name="others">Outputs of somebody else.</param>
		/// <param name="paid">Exit: what is paid to the address of the payment, <c>null</c> for nothing.</param>
		/// <param name="takerChange">What the other one keeps. By default all that is left after the mining fee.</param>
		/// <param name="feeRate">What the coinjoin pays the miners. By default 2 sat/vB.</param>
		public Money Verify(
			long[] own,
			long[] others,
			long? paid = null,
			long? takerChange = null,
			SmartCoin[]? extraInputs = null,
			bool withOrigins = true,
			int? withoutOwnInput = null,
			FeeRate? feeRate = null)
		{
			feeRate ??= FeeRate;
			var inputs = _coins.Where((_, i) => i != withoutOwnInput).Append(_otherCoin).Concat(extraInputs ?? []).ToArray();
			var tx = Network.RegTest.CreateTransaction();
			foreach (var input in inputs)
			{
				tx.Inputs.Add(input.Outpoint);
			}

			for (var i = 0; i < own.Length; i++)
			{
				tx.Outputs.Add(Money.Satoshis(own[i]), _scripts[i]);
			}

			for (var i = 0; i < others.Length; i++)
			{
				tx.Outputs.Add(Money.Satoshis(others[i]), _otherScripts[i]);
			}

			if (paid is { } paidAmount)
			{
				tx.Outputs.Add(Money.Satoshis(paidAmount), _payment!.ScriptPubKey);
			}

			// The rest goes to the other one, less the mining fee of the transaction with that output.
			var fee = Settlement.TransactionFee(inputs.Length, tx.Outputs.Count + 1, feeRate);
			var rest = inputs.Sum(x => x.Amount.Satoshi) - tx.Outputs.Sum(x => x.Value.Satoshi) - fee.Satoshi;
			tx.Outputs.Add(Money.Satoshis(takerChange ?? rest), _otherScripts[^1]);

			var origins = CoinjoinTransaction.IndexOrigins(inputs.Where(x => withOrigins || x != _otherCoin).Select(x => x.Transaction.Transaction));
			CoinjoinInput[] ownInputs = [.. _coins.Select(x => new CoinjoinInput(x.Outpoint, x.Amount, AnonymityPoints.InputWeight(x.Transaction.Transaction, x.Index), x.AnonymityPoints!.Value))];

			return CoinjoinTransaction.VerifyAsMaker(
				tx, origins, _kind, ownInputs, _scripts.ToHashSet(), _payment, _maker.OwnsScript,
				buyPrice: 40m, sellPrice: 90m, _offerFeeRate, feeRate);
		}

		/// <summary>Why the maker does not sign.</summary>
		public string Refusal(
			long[] own,
			long[] others,
			long? paid = null,
			long? takerChange = null,
			SmartCoin[]? extraInputs = null,
			int? withoutOwnInput = null,
			FeeRate? feeRate = null) =>
			Assert.Throws<InvalidOperationException>(() => Verify(own, others, paid, takerChange, extraInputs, withOrigins: true, withoutOwnInput, feeRate)).Message;
	}

	/// <summary>A wallet of plain keys.</summary>
	private class KeyWallet(MakerSettings settings) : IMarketWallet
	{
		private static long _counter = 70_000;
		private readonly Dictionary<Script, Key> _keys = [];
		private readonly List<SmartCoin> _coins = [];

		public MakerSettings MakerSettings { get; private set; } = settings;
		public IEnumerable<SmartCoin> Coins => _coins;
		public bool CanSign => true;

		public void ReplacePayment(ExitPayment current, ExitPayment? replacement)
		{
			if (MakerSettings.Payment == current)
			{
				MakerSettings = MakerSettings with { Payment = replacement };
			}
		}

		public Transaction? GetSpendingTransaction(OutPoint coin) =>
			_coins.FirstOrDefault(x => x.Outpoint == coin)?.SpenderTransaction?.Transaction;

		public bool OwnsScript(Script script) => _keys.ContainsKey(script);

		private Script NewScript()
		{
			var key = new Key();
			var script = key.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86);
			_keys[script] = key;
			return script;
		}

		public Script[] GetOutputScripts(int count) => Enumerable.Range(0, count).Select(_ => NewScript()).ToArray();

		/// <summary>A confirmed coin from a transaction in which so many other outputs have its amount.</summary>
		public SmartCoin AddCoin(decimal btc, int matches, decimal points)
		{
			var tx = Network.RegTest.CreateTransaction();
			tx.Inputs.Add(new OutPoint(new uint256((ulong)Interlocked.Increment(ref _counter)), 0));
			tx.Outputs.Add(Money.Coins(btc), NewScript());
			for (var i = 0; i < matches; i++)
			{
				using var key = new Key();
				tx.Outputs.Add(Money.Coins(btc), key.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86));
			}

			var coin = new SmartCoin(new SmartTransaction(tx, new Height.ChainHeight(100)), 0, null!) { AnonymityPoints = points };
			_coins.Add(coin);
			return coin;
		}

		public IReadOnlyDictionary<int, WitScript> Sign(Transaction transaction, IReadOnlyList<TxOut> spentOutputs) =>
			MarketWallet.SignWith(
				transaction,
				spentOutputs,
				Network.RegTest,
				psbt =>
				{
					foreach (var input in psbt.Inputs)
					{
						if (input.GetTxOut() is { } utxo && _keys.TryGetValue(utxo.ScriptPubKey, out var key))
						{
							input.Sign(key);
						}
					}

					return psbt;
				},
				OwnsScript);
	}

	/// <summary>Stands for the full node of the taker: it knows the coins of the makers and what they carry.</summary>
	private class KnownCoinsVerifier(IEnumerable<SmartCoin> coins) : IMakerInputVerifier
	{
		private readonly Dictionary<OutPoint, SmartCoin> _coins = coins.ToDictionary(x => x.Outpoint);

		public Task<CoinjoinInput?> VerifyAsync(OutPoint outpoint, Transaction origin, CancellationToken cancellationToken) =>
			Task.FromResult(_coins.TryGetValue(outpoint, out var coin)
				? new CoinjoinInput(outpoint, coin.Amount, AnonymityPoints.InputWeight(origin, outpoint.N), coin.AnonymityPoints!.Value)
				: null);
	}

	private class MemoryBoard : IOfferBoard
	{
		private readonly List<NostrEvent> _events = [];

		public Task PublishAsync(NostrEvent signedEvent, CancellationToken cancellationToken)
		{
			lock (_events)
			{
				_events.RemoveAll(x => x.PublicKey == signedEvent.PublicKey);
				if (signedEvent.Kind != 5)
				{
					_events.Add(signedEvent);
				}
			}

			return Task.CompletedTask;
		}

		public Task<IReadOnlyList<NostrEvent>> FetchOffersAsync(DateTimeOffset since, CancellationToken cancellationToken)
		{
			lock (_events)
			{
				return Task.FromResult<IReadOnlyList<NostrEvent>>(_events.ToArray());
			}
		}
	}
}
