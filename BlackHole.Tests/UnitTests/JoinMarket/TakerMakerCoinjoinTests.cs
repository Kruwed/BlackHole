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

	[Fact]
	public async Task TakerAndOneMakerOfEveryKindAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();
		var onlyEntry = MakerSettings.Default with { Enabled = true, OfferSplit = false };
		var onlySplit = MakerSettings.Default with { Enabled = true, OfferEntry = false };

		// A coin without a match that enters the pool.
		var entryWallet = new KeyWallet(onlyEntry);
		entryWallet.AddCoin(0.25m, matches: 0, points: 0);

		// A payment of 0.11 BTC from a matched coin of 0.4 BTC.
		using var payeeKey = new Key();
		var payee = payeeKey.GetAddress(ScriptPubKeyType.TaprootBIP86, Network.RegTest);
		var exitWallet = new KeyWallet(onlySplit with { OfferSplit = false, Payment = new ExitPayment(payee.ToString(), Money.Coins(0.11m)) });
		var exitCoin = exitWallet.AddCoin(0.4m, matches: 2, points: 2);

		// Two matched coins that become one, and a matched coin that the taker may make two outputs of.
		var mergeWallet = new KeyWallet(onlySplit with { OfferSplit = false, OfferMerge = true });
		mergeWallet.AddCoin(0.2m, matches: 1, points: 1);
		mergeWallet.AddCoin(0.3m, matches: 5, points: 6);
		var splitWallet = new KeyWallet(onlySplit);
		splitWallet.AddCoin(0.9m, matches: 7, points: 8);

		var takerWallet = new KeyWallet(MakerSettings.Default);
		var takerCoins = new[] { takerWallet.AddCoin(3m, matches: 1, points: 1), takerWallet.AddCoin(0.7m, matches: 0, points: 0) };

		KeyWallet[] makerWallets = [entryWallet, exitWallet, mergeWallet, splitWallet];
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
				await maker.TriggerAndWaitRoundAsync(cts.Token);
				Assert.Equal(MakerState.Listed, maker.Status.State);
			}

			await book.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Equal([OfferKind.Entry, OfferKind.Exit, OfferKind.Merge, OfferKind.Split], book.Offers.Select(x => x.Kind));
			Assert.Equal([0.25m, 0.29m, 0.5m, 0.9m], book.Offers.Select(x => x.Value.ToDecimal(MoneyUnit.BTC)));

			var verifier = new KnownCoinsVerifier(makerWallets.SelectMany(x => x.Coins));
			var transport = new HttpMakerTransport(() => new HttpClient());
			var taker = new TakerClient(transport, verifier, Network.RegTest, RandomnessProviders.Secure);

			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, FeeRate, dropCostly: false, cts.Token);
			var transaction = result.Transaction;
			Assert.Empty(result.LeftOut);
			Assert.Equal(4, result.Plan.Makers.Count());

			// The taker checked every signature. Here the sums: 7 inputs, 5 of them matched.
			Assert.Equal(7, transaction.Inputs.Count);
			Assert.Equal(5m, result.Plan.MaximumScore);
			var totalIn = Money.Coins(3m + 0.7m + 0.25m + 0.4m + 0.2m + 0.3m + 0.9m);
			Assert.Equal(result.Plan.MiningFee, totalIn - transaction.TotalOut);
			Assert.True(result.Plan.MiningFee >= Settlement.TransactionFee(7, transaction.Outputs.Count, FeeRate));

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
			foreach (var wallet in new[] { entryWallet, splitWallet })
			{
				var own = transaction.Outputs.Where(x => wallet.OwnsScript(x.ScriptPubKey)).Select(x => x.Value).ToArray();
				Assert.InRange(own.Length, 1, 2);
				Assert.Equal(own.Length, own.Distinct().Count());
				Assert.Contains(own, value => transaction.Outputs.Count(x => x.Value == value) > 1);
			}

			// The Entry maker paid the mining fee of its input (115 sats) and for the points it gained.
			var entryPlan = result.Plan.Makers.Single(x => x.Participant.Kind == OfferKind.Entry);
			Money entryReceived = transaction.Outputs.Where(x => entryWallet.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			Assert.True(entryPlan.Outputs.All(x => x.IsPrivate));
			Assert.Equal(Money.Coins(0.25m) - Money.Satoshis(115) + entryPlan.PointsPayment, entryPlan.Entitlement);
			Assert.True(entryPlan.PointsPayment < Money.Zero);
			Assert.True(entryReceived >= entryPlan.Entitlement);

			// The coins of the makers are kept for this coinjoin: a second taker is turned away.
			Assert.All(makerWallets.SelectMany(x => x.Coins), x => Assert.True(x.CoinJoinInProgress));
			var second = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [book.Offers[3]], FeeRate, dropCostly: false, cts.Token));
			Assert.Contains("busy", second.Message);

			// The coinjoin arrives and spends the coin: the payment is made, and the wallet does not ask for it any more.
			exitCoin.SpenderTransaction = new SmartTransaction(transaction, Height.Mempool);
			await makers[1].TriggerAndWaitRoundAsync(cts.Token);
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
		var onlySplit = MakerSettings.Default with { Enabled = true, OfferEntry = false };

		// A maker with an ordinary coin, one whose coin comes from 600 matches and that asks 1,000 sats for a point,
		// one that enters only up to 1.5 sat/vB, and one that joins nothing below 5 sat/vB. The fee rate will be 2.
		var cheapWallet = new KeyWallet(onlySplit);
		cheapWallet.AddCoin(1m, matches: 2, points: 1);
		var dearWallet = new KeyWallet(onlySplit with { SellRate = Money.Satoshis(1000) });
		dearWallet.AddCoin(1m, matches: 2, points: 600);
		var lowWallet = new KeyWallet(MakerSettings.Default with { Enabled = true, OfferSplit = false, MaxFeeRate = 1.5m });
		lowWallet.AddCoin(0.5m, matches: 0, points: 0);
		var highWallet = new KeyWallet(onlySplit with { MinFeeRate = 5m });
		highWallet.AddCoin(0.5m, matches: 2, points: 1);

		// Two matched coins that add up to more than the taker has: nobody can match their one output.
		var mergeWallet = new KeyWallet(onlySplit with { OfferSplit = false, OfferMerge = true });
		mergeWallet.AddCoin(3m, matches: 2, points: 1);
		mergeWallet.AddCoin(2m, matches: 2, points: 1);

		var takerWallet = new KeyWallet(MakerSettings.Default);
		var takerCoins = new[] { takerWallet.AddCoin(1m, matches: 2, points: 1), takerWallet.AddCoin(0.01m, matches: 0, points: 0) };

		KeyWallet[] makerWallets = [cheapWallet, dearWallet, lowWallet, highWallet, mergeWallet];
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
				await maker.TriggerAndWaitRoundAsync(cts.Token);
			}

			await book.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Equal(5, book.Offers.Length);
			string KeyOf(int index) => book.Offers.Single(x => x.MakerId == makers[index].MakerId).Key;

			var verifier = new KnownCoinsVerifier(makerWallets.SelectMany(x => x.Coins));
			var transport = new HttpMakerTransport(() => new HttpClient());
			var taker = new TakerClient(transport, verifier, Network.RegTest, RandomnessProviders.Secure);

			// The taker chooses: of all the listed offers only the ordinary one is worth it.
			var result = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, book.Offers, FeeRate, dropCostly: true, cts.Token);
			Assert.Equal(KeyOf(0), Assert.Single(result.Plan.Makers).Participant.Id);
			Assert.Equal(4, result.LeftOut.Count);
			Assert.Contains("worth more", result.LeftOut[KeyOf(1)]);
			Assert.Contains("above 1.5 sat/vB", result.LeftOut[KeyOf(2)]);
			Assert.Contains("below 5 sat/vB", result.LeftOut[KeyOf(3)]);
			Assert.Contains("match", result.LeftOut[KeyOf(4)]);

			// The makers that were not asked kept their coins free. The ones that were asked and left out are told so
			// and have their coins back at once.
			Assert.All(lowWallet.Coins.Concat(highWallet.Coins), x => Assert.False(x.CoinJoinInProgress));
			await WaitUntilAsync(() => dearWallet.Coins.Concat(mergeWallet.Coins).All(x => !x.CoinJoinInProgress), cts.Token);
			Assert.All(cheapWallet.Coins, x => Assert.True(x.CoinJoinInProgress));

			// A taker that ignores what a listing says about fee rates is turned away by the maker itself.
			var entryOffer = book.Offers.Single(x => x.Key == KeyOf(2));
			var tooHigh = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [entryOffer with { MaxFeeRate = 100m }], FeeRate, dropCostly: false, cts.Token));
			Assert.Contains("above 1.5 sat/vB", tooHigh.Message);
			var splitOffer = book.Offers.Single(x => x.Key == KeyOf(3));
			var tooLow = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [splitOffer with { MinFeeRate = 1m }], FeeRate, dropCostly: false, cts.Token));
			Assert.Contains("below 5 sat/vB", tooLow.Message);

			// An offer that is listed with another value than the coin of the maker has.
			var stale = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, takerCoins, [splitOffer with { MinFeeRate = 1m, Value = Money.Coins(0.6m) }], new FeeRate(5m), dropCostly: false, cts.Token));
			Assert.Contains("not listed any more", stale.Message);

			// Asked for the dear offer by name, the taker takes it and pays.
			var paid = await taker.CreateCoinjoinAsync(takerWallet, takerCoins, [book.Offers.Single(x => x.Key == KeyOf(1))], FeeRate, dropCostly: false, cts.Token);
			Assert.Empty(paid.LeftOut);
			Assert.True(paid.Plan.TakerBalance < Money.Satoshis(-500_000));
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
		var maker = new KeyWallet(MakerSettings.Default);
		var coin = maker.AddCoin(0.05m, matches: 2, points: 4);
		var check = new MakerCheck(maker, OfferKind.Split, [coin], scriptCount: 3);

		// One output that somebody else matches: the two are a pair, worth 1 point. The maker lost 3 points
		// and is owed 3 * 90 sats on top of its coin.
		Assert.Equal(Money.Satoshis(5_000_270), check.Verify([5_000_270], others: [5_000_270]));
		Assert.Contains("owed", check.Refusal([5_000_269], others: [5_000_269]));

		// Two private outputs: 1 point across the balance as well.
		Assert.Equal(Money.Satoshis(5_000_270), check.Verify([3_000_000, 2_000_270], others: [3_000_000, 2_000_270]));

		// A private output and a change output: 0.6 points are left, 3.4 are lost (306 sats), and the penalty
		// of 57.5 vB (115 sats) is paid to the maker.
		Assert.Equal(Money.Satoshis(5_000_421), check.Verify([3_000_000, 2_000_421], others: [3_000_000]));
		Assert.Contains("owed", check.Refusal([3_000_000, 2_000_420], others: [3_000_000]));

		// No private output, two outputs of the same value, three outputs.
		Assert.Contains("no private output", check.Refusal([5_100_000], others: [4_000_000]));
		Assert.Contains("same value", check.Refusal([2_600_000, 2_600_000], others: [2_600_000]));
		Assert.Contains("one or two outputs", check.Refusal([2_000_000, 2_000_001, 1_500_000], others: [2_000_000]));
		Assert.Contains("one or two outputs", check.Refusal([], others: [2_000_000]));

		// A mining fee below the agreed rate.
		Assert.Contains("mining fee", check.Refusal([5_000_270], others: [5_000_270], takerChange: 14_999_500));

		// Another coin of the wallet that was not offered.
		var extra = maker.AddCoin(0.01m, matches: 2, points: 1);
		Assert.Contains("other coins", check.Refusal([5_000_270], others: [5_000_270], extraInputs: [extra]));

		// An origin transaction that is not there.
		Assert.Throws<InvalidOperationException>(() => check.Verify([5_000_270], others: [5_000_270], withOrigins: false));
	}

	[Fact]
	public void EntryMakerChecksWhatItSigns()
	{
		var maker = new KeyWallet(MakerSettings.Default);
		var coin = maker.AddCoin(0.05m, matches: 0, points: 0);
		var check = new MakerCheck(maker, OfferKind.Entry, [coin], scriptCount: 2);

		// The coin of the maker has no match, so the other input is the only matched one: an output carries 1 point at most.
		// The maker pays the 57.5 vB of its input (115 sats) and 40 sats for the point.
		Assert.Equal(Money.Satoshis(4_999_845), check.Verify([4_999_845], others: [4_999_845]));
		Assert.Contains("owed", check.Refusal([4_999_844], others: [4_999_844]));

		// With a change output the cost of the input is given back, and 0.6 points cost 24 sats.
		Assert.Equal(Money.Satoshis(4_999_976), check.Verify([3_000_000, 1_999_976], others: [3_000_000]));
		Assert.Contains("owed", check.Refusal([3_000_000, 1_999_975], others: [3_000_000]));

		Assert.Contains("no private output", check.Refusal([5_000_000], others: [4_000_000]));
		Assert.Contains("same value", check.Refusal([2_500_000, 2_500_000], others: [2_500_000]));
	}

	[Fact]
	public void MergeMakerChecksWhatItSigns()
	{
		// 0.03 BTC with 10 points and 0.02 BTC with 50 points: 26 points across the balance.
		var maker = new KeyWallet(MakerSettings.Default);
		var coins = new[] { maker.AddCoin(0.03m, matches: 2, points: 10), maker.AddCoin(0.02m, matches: 2, points: 50) };
		var check = new MakerCheck(maker, OfferKind.Merge, coins, scriptCount: 2);

		// The one output and its match are a pair, worth 1 point: 25 points lost at 90 sats.
		Assert.Equal(Money.Satoshis(5_002_250), check.Verify([5_002_250], others: [5_002_250]));
		Assert.Contains("owed", check.Refusal([5_002_249], others: [5_002_249]));

		// With two more outputs of its value the output carries 3 points, as many as there are matched inputs.
		Assert.Equal(Money.Satoshis(5_002_070), check.Verify([5_002_070], others: [5_002_070, 5_002_070, 5_002_070]));

		Assert.Contains("no private output", check.Refusal([5_002_500], others: [4_000_000]));
		Assert.Contains("exactly one output", check.Refusal([3_000_000, 2_002_250], others: [3_000_000, 2_002_250]));

		// Only one of the two coins is spent.
		Assert.Contains("all the coins", check.Refusal([5_002_250], others: [5_002_250], withoutOwnInput: 1));
	}

	[Fact]
	public void ExitMakerChecksWhatItSigns()
	{
		// A matched coin of 0.05 BTC with 4 points pays 0.02 BTC.
		var maker = new KeyWallet(MakerSettings.Default);
		var coin = maker.AddCoin(0.05m, matches: 2, points: 4);
		using var payeeKey = new Key();
		var payment = new TxOut(Money.Coins(0.02m), payeeKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86));
		var check = new MakerCheck(maker, OfferKind.Exit, [coin], scriptCount: 2, payment);

		// The payment and the change both have a match: the maker pays the 43 vB of one output (86 sats).
		// It leaves with 1 point where it came with 4, and an Exit offer has no price for that.
		Assert.Equal(Money.Satoshis(4_999_914), check.Verify([2_999_914], others: [2_000_000, 2_999_914], paid: 2_000_000));
		Assert.Contains("owed", check.Refusal([2_999_913], others: [2_000_000, 2_999_913], paid: 2_000_000));

		// Only the payment has a match: the cost of the output is given back.
		Assert.Equal(Money.Satoshis(5_000_000), check.Verify([3_000_000], others: [2_000_000], paid: 2_000_000));
		Assert.Contains("owed", check.Refusal([2_999_999], others: [2_000_000], paid: 2_000_000));

		// Only the change has a match.
		Assert.Equal(Money.Satoshis(5_000_000), check.Verify([3_000_000], others: [3_000_000], paid: 2_000_000));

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
	/// who has a matched coin of 0.2 BTC.
	/// </summary>
	private sealed class MakerCheck
	{
		private readonly KeyWallet _maker;
		private readonly KeyWallet _other = new(MakerSettings.Default);
		private readonly OfferKind _kind;
		private readonly SmartCoin[] _coins;
		private readonly SmartCoin _otherCoin;
		private readonly Script[] _scripts;
		private readonly Script[] _otherScripts;
		private readonly TxOut? _payment;

		public MakerCheck(KeyWallet maker, OfferKind kind, SmartCoin[] coins, int scriptCount, TxOut? payment = null)
		{
			_maker = maker;
			_kind = kind;
			_coins = coins;
			_payment = payment;
			_otherCoin = _other.AddCoin(0.2m, matches: 2, points: 0);
			_scripts = maker.GetOutputScripts(scriptCount + 1);
			_otherScripts = _other.GetOutputScripts(8);
		}

		/// <param name="own">The outputs to the addresses the maker gave.</param>
		/// <param name="others">Outputs of somebody else.</param>
		/// <param name="paid">Exit: what is paid to the address of the payment, <c>null</c> for nothing.</param>
		/// <param name="takerChange">What the other one keeps. By default all that is left after the mining fee.</param>
		public Money Verify(
			long[] own,
			long[] others,
			long? paid = null,
			long? takerChange = null,
			SmartCoin[]? extraInputs = null,
			bool withOrigins = true,
			int? withoutOwnInput = null)
		{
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
			var fee = Settlement.TransactionFee(inputs.Length, tx.Outputs.Count + 1, FeeRate);
			var rest = inputs.Sum(x => x.Amount.Satoshi) - tx.Outputs.Sum(x => x.Value.Satoshi) - fee.Satoshi;
			tx.Outputs.Add(Money.Satoshis(takerChange ?? rest), _otherScripts[^1]);

			var origins = CoinjoinTransaction.IndexOrigins(inputs.Where(x => withOrigins || x != _otherCoin).Select(x => x.Transaction.Transaction));
			CoinjoinInput[] ownInputs = [.. _coins.Select(x => new CoinjoinInput(x.Outpoint, x.Amount, AnonymityPoints.InputScore(x.Transaction.Transaction, x.Index), x.AnonymityPoints!.Value))];

			return CoinjoinTransaction.VerifyAsMaker(
				tx, origins, _kind, ownInputs, _scripts.ToHashSet(), _payment, _maker.OwnsScript,
				Money.Satoshis(40), Money.Satoshis(90), FeeRate);
		}

		/// <summary>Why the maker does not sign.</summary>
		public string Refusal(
			long[] own,
			long[] others,
			long? paid = null,
			long? takerChange = null,
			SmartCoin[]? extraInputs = null,
			int? withoutOwnInput = null) =>
			Assert.Throws<InvalidOperationException>(() => Verify(own, others, paid, takerChange, extraInputs, withOrigins: true, withoutOwnInput)).Message;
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
				? new CoinjoinInput(outpoint, coin.Amount, AnonymityPoints.InputScore(origin, outpoint.N), coin.AnonymityPoints!.Value)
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
