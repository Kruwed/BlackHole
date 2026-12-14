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

/// <summary>A taker and two makers make a coinjoin: real keys and signatures, real requests over HTTP on this computer.</summary>
public class TakerMakerCoinjoinTests
{
	private static readonly FeeRate FeeRate = new(2m);

	[Fact]
	public async Task TakerAndTwoMakersAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();

		// Maker 1 has a coin of a coinjoin worth 5 points. Maker 2 has two coins, of transactions worth 2 points and 1 point.
		var wallet1 = new KeyWallet(new MakerSettings(true, Money.Satoshis(40), Money.Satoshis(90)));
		wallet1.AddCoin(0.071m, matches: 4, points: 5);
		var wallet2 = new KeyWallet(new MakerSettings(true, Money.Satoshis(50), Money.Satoshis(100)));
		wallet2.AddCoin(0.04m, matches: 1, points: 2);
		wallet2.AddCoin(0.031m, matches: 2, points: 1);

		// The taker has an ordinary coin.
		var takerWallet = new KeyWallet(MakerSettings.Default);
		var takerCoin = takerWallet.AddCoin(0.08m, matches: 0, points: 0);

		using var maker1 = NewMaker(board, wallet1, eventBus);
		using var maker2 = NewMaker(board, wallet2, eventBus);
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		await maker1.StartAsync(cts.Token);
		await maker2.StartAsync(cts.Token);
		await book.StartAsync(cts.Token);

		try
		{
			await maker1.TriggerAndWaitRoundAsync(cts.Token);
			await maker2.TriggerAndWaitRoundAsync(cts.Token);
			await book.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Equal(2, book.Offers.Length);

			var verifier = new KnownCoinsVerifier(wallet1.Coins.Concat(wallet2.Coins));
			var transport = new HttpMakerTransport(() => new HttpClient());
			var taker = new TakerClient(transport, verifier, Network.RegTest, RandomnessProviders.Secure);

			var result = await taker.CreateCoinjoinAsync(takerWallet, [takerCoin], book.Offers, FeeRate, cts.Token);
			var transaction = result.Transaction;
			Assert.Empty(result.FailedMakers);

			// The taker checked every signature. Here the sums: 4 inputs, 3 of them matched.
			Assert.Equal(4, transaction.Inputs.Count);
			Assert.Equal(3m, result.Plan.Points);
			var scores = AnonymityPoints.OutputScores(transaction);
			Assert.Equal(1, scores.Count(x => x == 0));

			var totalIn = Money.Coins(0.08m + 0.071m + 0.04m + 0.031m);
			Assert.Equal(result.Plan.MiningFee, totalIn - transaction.TotalOut);
			Assert.True(result.Plan.MiningFee >= Settlement.TransactionFee(4, transaction.Outputs.Count, FeeRate));

			// Maker 1 came with 5 points and leaves with 3: it earns 2 * 90 sats on top of its coin.
			Money received1 = transaction.Outputs.Where(x => wallet1.OwnsScript(x.ScriptPubKey)).Sum(x => x.Value);
			// It gets more only for an output without a match, or where the taker evened out amounts that were too close.
			Assert.InRange(received1.Satoshi - Money.Coins(0.071m).Satoshi, 180, 180 + 115 + (2 * 329));

			// The coins of the makers are kept for this coinjoin: a second taker is turned away.
			Assert.All(wallet1.Coins.Concat(wallet2.Coins), x => Assert.True(x.CoinJoinInProgress));
			var second = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, [takerCoin], book.Offers, FeeRate, cts.Token));
			Assert.Contains("busy", second.Message);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			await maker1.StopAsync(CancellationToken.None);
			await maker2.StopAsync(CancellationToken.None);
		}
	}

	/// <summary>The taker asks a maker for as much as it brings itself, not for all the maker offers.</summary>
	[Fact]
	public async Task TakerAsksOnlyForWhatItNeedsAsync()
	{
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var board = new MemoryBoard();
		var eventBus = new EventBus();

		// The maker offers three coins, 0.15 BTC in all. The smallest alone covers what the taker brings.
		var makerWallet = new KeyWallet(new MakerSettings(true, Money.Satoshis(40), Money.Satoshis(90)));
		var small = makerWallet.AddCoin(0.031m, matches: 2, points: 1);
		makerWallet.AddCoin(0.04m, matches: 2, points: 2);
		makerWallet.AddCoin(0.079m, matches: 2, points: 6);

		// A maker that joins no coinjoin below 5 sat/vB. The fee rate of this one is 2.
		var pickyWallet = new KeyWallet(new MakerSettings(true, Money.Satoshis(40), Money.Satoshis(90), MinFeeRate: 5m));
		pickyWallet.AddCoin(0.05m, matches: 2, points: 1);

		var takerWallet = new KeyWallet(MakerSettings.Default);
		var takerCoin = takerWallet.AddCoin(0.03m, matches: 2, points: 0);

		using var maker = NewMaker(board, makerWallet, eventBus);
		using var picky = NewMaker(board, pickyWallet, eventBus);
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));
		await maker.StartAsync(cts.Token);
		await picky.StartAsync(cts.Token);
		await book.StartAsync(cts.Token);

		try
		{
			await maker.TriggerAndWaitRoundAsync(cts.Token);
			await picky.TriggerAndWaitRoundAsync(cts.Token);
			await book.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Equal(Money.Coins(0.15m), book.Offers.Single(x => x.MakerId == maker.MakerId).MaxAmount);
			var pickyOffer = book.Offers.Single(x => x.MakerId == picky.MakerId);
			Assert.Equal(5m, pickyOffer.MinFeeRate);

			var verifier = new KnownCoinsVerifier(makerWallet.Coins.Concat(pickyWallet.Coins));
			var transport = new HttpMakerTransport(() => new HttpClient());
			var taker = new TakerClient(transport, verifier, Network.RegTest, RandomnessProviders.Secure);

			var result = await taker.CreateCoinjoinAsync(takerWallet, [takerCoin], book.Offers, FeeRate, cts.Token);

			// One coin of the maker and the coin of the taker. The maker's points are those of that one coin.
			Assert.Equal(2, result.Transaction.Inputs.Count);
			Assert.Contains(result.Transaction.Inputs, x => x.PrevOut == small.Outpoint);
			var makerPlan = result.Plan.Participants.Single(x => !x.Participant.IsTaker);
			Assert.Equal(Money.Coins(0.03m), makerPlan.Participant.ValueTarget);
			Assert.Equal(1m, makerPlan.OriginPoints);

			// The maker that wants a higher fee rate was not asked: its coins are free.
			Assert.Contains("5 sat/vB", result.FailedMakers[picky.MakerId]);
			Assert.All(pickyWallet.Coins, x => Assert.False(x.CoinJoinInProgress));

			// A taker that asks it anyway is turned away by the maker itself.
			var ignoring = await Assert.ThrowsAsync<InvalidOperationException>(
				() => taker.CreateCoinjoinAsync(takerWallet, [takerCoin], [pickyOffer with { MinFeeRate = 1m }], FeeRate, cts.Token));
			Assert.Contains("5 sat/vB", ignoring.Message);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			await maker.StopAsync(CancellationToken.None);
			await picky.StopAsync(CancellationToken.None);
		}
	}

	[Fact]
	public void MakerRefusesATransactionThatPaysItTooLittle()
	{
		var maker = new KeyWallet(new MakerSettings(true, Money.Satoshis(40), Money.Satoshis(90)));
		var coin = maker.AddCoin(0.05m, matches: 2, points: 4);
		var other = new KeyWallet(MakerSettings.Default);
		var otherCoin = other.AddCoin(0.06m, matches: 2, points: 0);
		var origins = CoinjoinTransaction.IndexOrigins([coin.Transaction.Transaction, otherCoin.Transaction.Transaction]);

		CoinjoinInput[] ownInputs = [new(coin.Outpoint, coin.Amount, 1, 4)];
		var ownScripts = maker.GetOutputScripts(2).ToHashSet();
		var otherScripts = other.GetOutputScripts(2);

		Transaction Build(long makerAmount, long otherAmount)
		{
			var tx = Network.RegTest.CreateTransaction();
			tx.Inputs.Add(coin.Outpoint);
			tx.Inputs.Add(otherCoin.Outpoint);
			tx.Outputs.Add(Money.Satoshis(makerAmount), ownScripts.First());
			tx.Outputs.Add(Money.Satoshis(otherAmount), otherScripts[0]);
			return tx;
		}

		Money Verify(Transaction tx, FeeRate? feeRate = null) =>
			CoinjoinTransaction.VerifyAsMaker(tx, origins, ownInputs, ownScripts, maker.OwnsScript, coin.Amount, Money.Satoshis(40), Money.Satoshis(90), feeRate ?? FeeRate);

		// Two equal outputs are a pair: half a point each, so the coinjoin is worth 1 point.
		// The maker came with 4 points and is owed 3 * 90 sats on top of its coin.
		Assert.Equal(Money.Satoshis(5_000_270), Verify(Build(5_000_270, 5_000_270)));
		Assert.Contains("owed", Assert.Throws<InvalidOperationException>(() => Verify(Build(5_000_269, 5_000_269))).Message);

		// Without a match the coinjoin is worth nothing: 4 * 90 sats, and 115 sats for the output without a match.
		Assert.Equal(Money.Satoshis(5_000_475), Verify(Build(5_000_475, 4_990_000)));
		Assert.Contains("owed", Assert.Throws<InvalidOperationException>(() => Verify(Build(5_000_474, 4_990_000))).Message);

		// A mining fee below the agreed rate.
		Assert.Contains("mining fee", Assert.Throws<InvalidOperationException>(() => Verify(Build(5_000_475, 5_999_400))).Message);

		// Another coin of the wallet that was not offered.
		var extra = maker.AddCoin(0.01m, matches: 2, points: 1);
		var fair = Build(5_000_475, 4_990_000);
		var withExtra = Build(5_000_475, 4_990_000);
		withExtra.Inputs.Add(extra.Outpoint);
		var moreOrigins = CoinjoinTransaction.IndexOrigins(origins.Values.Append(extra.Transaction.Transaction));
		Assert.Contains("other coins", Assert.Throws<InvalidOperationException>(
			() => CoinjoinTransaction.VerifyAsMaker(withExtra, moreOrigins, ownInputs, ownScripts, maker.OwnsScript, coin.Amount, Money.Satoshis(40), Money.Satoshis(90), FeeRate)).Message);

		// An origin transaction that is not there.
		Assert.Throws<InvalidOperationException>(
			() => CoinjoinTransaction.VerifyAsMaker(fair, CoinjoinTransaction.IndexOrigins([coin.Transaction.Transaction]), ownInputs, ownScripts, maker.OwnsScript, coin.Amount, Money.Satoshis(40), Money.Satoshis(90), FeeRate));
	}

	private static MakerService NewMaker(IOfferBoard board, IMarketWallet wallet, EventBus eventBus) =>
		new(board, Network.RegTest, () => wallet, (port, _) => Task.FromResult<string?>($"127.0.0.1:{port}"), eventBus, TimeSpan.FromHours(1));

	/// <summary>A wallet of plain keys.</summary>
	private class KeyWallet(MakerSettings settings) : IMarketWallet
	{
		private static long _counter = 70_000;
		private readonly Dictionary<Script, Key> _keys = [];
		private readonly List<SmartCoin> _coins = [];

		public MakerSettings MakerSettings => settings;
		public IEnumerable<SmartCoin> Coins => _coins;
		public bool CanSign => true;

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
