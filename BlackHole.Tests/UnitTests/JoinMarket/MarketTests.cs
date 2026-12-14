using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using NBitcoin.Secp256k1;
using NNostr.Client;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.JoinMarket;
using BlackHole.Models;
using BlackHole.Services;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

public class MarketTests
{
	private const string Onion = "pg6mmjiyjmcrsslvykfwnntlaru7p5svn6y2ymmju6nubxndf4pscryd.onion:5222";

	[Fact]
	public async Task OfferSurvivesTheBoardAsync()
	{
		using var key = NewKey();
		var offer = NewOffer(key, Network.Main);
		var signed = await offer.ToNostrEvent().ComputeIdAndSignAsync(key);

		Assert.True(MakerOffer.TryFromNostrEvent(signed, Network.Main, out var read));
		Assert.Equal(offer, read);

		// An offer of another network is not an offer here.
		Assert.False(MakerOffer.TryFromNostrEvent(signed, Network.RegTest, out _));

		// Whoever changes an offer on the way breaks its signature.
		signed.Tags.First(x => x.TagIdentifier == "sellrate").Data[0] = "1";
		Assert.False(MakerOffer.TryFromNostrEvent(signed, Network.Main, out _));
	}

	[Fact]
	public async Task OfferIsCheckedAsync()
	{
		using var key = NewKey();

		Assert.False(await IsAcceptedAsync(NewOffer(key, Network.Main) with { MaxAmount = Money.Zero }, key));
		Assert.False(await IsAcceptedAsync(NewOffer(key, Network.Main) with { Endpoint = "example.com:5222" }, key));
		Assert.False(await IsAcceptedAsync(NewOffer(key, Network.Main) with { Endpoint = "127.0.0.1:5222" }, key));
		Assert.False(await IsAcceptedAsync(NewOffer(key, Network.Main) with { Endpoint = "short.onion:5222" }, key));
		Assert.False(await IsAcceptedAsync(NewOffer(key, Network.Main) with { Endpoint = Onion[..^5] }, key));
		Assert.True(await IsAcceptedAsync(NewOffer(key, Network.RegTest) with { Endpoint = "127.0.0.1:5222" }, key));
		Assert.True(await IsAcceptedAsync(NewOffer(key, Network.Main) with { FidelityBond = "reserved" }, key));

		// The lowest mining fee rate of the maker is part of the offer.
		var withFeeRate = NewOffer(key, Network.Main) with { MinFeeRate = 2.5m };
		Assert.True(MakerOffer.TryFromNostrEvent(await withFeeRate.ToNostrEvent().ComputeIdAndSignAsync(key), Network.Main, out var readFeeRate));
		Assert.Equal(2.5m, readFeeRate.MinFeeRate);
		Assert.False(await IsAcceptedAsync(NewOffer(key, Network.Main) with { MinFeeRate = 0.5m }, key));
		Assert.False(await IsAcceptedAsync(NewOffer(key, Network.Main) with { MinFeeRate = 10_001m }, key));
		var withoutFeeRate = NewOffer(key, Network.Main).ToNostrEvent();
		withoutFeeRate.Tags.RemoveAll(x => x.TagIdentifier == "minfeerate");
		Assert.False(MakerOffer.TryFromNostrEvent(await withoutFeeRate.ComputeIdAndSignAsync(key), Network.Main, out _));

		// Another kind of event with the same tags is not an offer.
		var note = NewOffer(key, Network.Main).ToNostrEvent();
		note.Kind = 1;
		Assert.False(MakerOffer.TryFromNostrEvent(await note.ComputeIdAndSignAsync(key), Network.Main, out _));

		static async Task<bool> IsAcceptedAsync(MakerOffer offer, ECPrivKey key) =>
			MakerOffer.TryFromNostrEvent(await offer.ToNostrEvent().ComputeIdAndSignAsync(key), offer.Network, out _);
	}

	[Fact]
	public async Task OfferBookKeepsTheNewestOfferOfEveryMakerAsync()
	{
		var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
		using var key1 = NewKey();
		using var key2 = NewKey();
		using var key3 = NewKey();
		using var key4 = NewKey();

		var old = NewOffer(key1, Network.Main) with { CreatedAt = now.AddMinutes(-20), MaxAmount = Money.Coins(9) };
		var newest = NewOffer(key1, Network.Main) with { CreatedAt = now.AddMinutes(-1), MaxAmount = Money.Coins(1) };
		var larger = NewOffer(key2, Network.Main) with { CreatedAt = now.AddMinutes(-5), MaxAmount = Money.Coins(2) };
		var expired = NewOffer(key3, Network.Main) with { CreatedAt = now.AddMinutes(-31) };
		var fromTheFuture = NewOffer(key4, Network.Main) with { CreatedAt = now.AddMinutes(6) };

		var events = new List<NostrEvent>();
		foreach (var (offer, key) in new[] { (old, key1), (newest, key1), (larger, key2), (expired, key3), (fromTheFuture, key4) })
		{
			events.Add(await offer.ToNostrEvent().ComputeIdAndSignAsync(key));
		}

		var offers = OfferBook.Read(events, Network.Main, now);
		Assert.Equal([larger, newest], offers);
	}

	[Fact]
	public void MakerOffersItsThreeLargestMatchedCoinsFromDifferentTransactions()
	{
		// Matched coins of the same transaction: only the largest one counts.
		var first = Coins(100, [5m, 5m, 5m, 3m, 3m, 0.9m], own: [0, 3, 5]);

		// A coin matched as a pair is matched too.
		var second = Coins(100, [2m, 2m, 7m], own: [0, 2]);
		var third = Coins(100, [1m, 1m, 1m], own: [1]);
		var fourth = Coins(100, [0.5m, 0.5m, 0.5m], own: [2]);

		// Not confirmed yet.
		var pending = Coins(null, [8m, 8m, 8m], own: [0]);

		var all = first.Concat(second).Concat(third).Concat(fourth).Concat(pending).ToArray();
		var selected = MakerLiquidity.SelectCoins(all);

		Assert.Equal([first[0], second[0], third[0]], selected);
		Assert.Equal(Money.Coins(8m), MakerLiquidity.MaxAmount(all));

		// A coin that is in a coinjoin already is not offered. The next matched coin of its transaction takes its place.
		first[0].CoinJoinInProgress = true;
		Assert.Equal([first[1], second[0], third[0]], MakerLiquidity.SelectCoins(all));

		Assert.Equal(Money.Zero, MakerLiquidity.MaxAmount(Coins(100, [4m, 1m], own: [0, 1])));
	}

	[Fact]
	public async Task MakerListsItsOfferAndAnswersTakersAsync()
	{
		var board = new FakeBoard();
		var eventBus = new EventBus();
		var settings = new MakerSettings(Enabled: true, BuyRate: Money.Satoshis(40), SellRate: Money.Satoshis(90));
		var coins = Coins(100, [5m, 5m, 5m], own: [0]);
		int? serverPort = null;

		using var maker = new MakerService(
			board,
			Network.RegTest,
			() => new FakeWallet(settings, coins),
			(port, _) =>
			{
				serverPort = port;
				return Task.FromResult<string?>($"127.0.0.1:{port}");
			},
			eventBus,
			TimeSpan.FromHours(1));
		using var book = new OfferBook(board, Network.RegTest, eventBus, TimeSpan.FromHours(1));

		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
		await maker.StartAsync(cts.Token);
		await book.StartAsync(cts.Token);
		try
		{
			await maker.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Equal(MakerState.Listed, maker.Status.State);

			await book.TriggerAndWaitRoundAsync(cts.Token);
			var offer = Assert.Single(book.Offers);
			Assert.Equal(maker.MakerId, offer.MakerId);
			Assert.Equal($"127.0.0.1:{serverPort}", offer.Endpoint);
			Assert.Equal(Money.Satoshis(40), offer.BuyRate);
			Assert.Equal(Money.Satoshis(90), offer.SellRate);
			Assert.Equal(Money.Coins(5), offer.MaxAmount);

			// The address in the offer leads to the maker that signed it.
			using var http = new HttpClient();
			using var hello = new StringContent("""{"method":"hello"}""", Encoding.UTF8, "application/json");
			using var response = await http.PostAsync($"http://{offer.Endpoint}/", hello, cts.Token);
			var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(cts.Token))!;
			Assert.True(response.IsSuccessStatusCode);
			Assert.Equal(maker.MakerId, answer["makerId"]!.GetValue<string>());
			Assert.Equal(MakerServer.ProtocolVersion, answer["version"]!.GetValue<int>());

			using var unknown = new StringContent("""{"method":"nonsense"}""", Encoding.UTF8, "application/json");
			using var refused = await http.PostAsync($"http://{offer.Endpoint}/", unknown, cts.Token);
			Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);

			// The owner turns the offer off: the board is asked to forget it.
			settings = settings with { Enabled = false };
			await maker.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Equal(MakerState.Off, maker.Status.State);
			await book.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Empty(book.Offers);

			// Without a matched coin there is nothing to offer.
			settings = settings with { Enabled = true };
			coins = Coins(100, [5m, 4m], own: [0]);
			await maker.TriggerAndWaitRoundAsync(cts.Token);
			Assert.Equal(MakerState.NoMatchedCoins, maker.Status.State);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			await maker.StopAsync(CancellationToken.None);
		}
	}

	private static ECPrivKey NewKey()
	{
		using var key = new Key();
		return ECPrivKey.Create(key.ToBytes());
	}

	private static MakerOffer NewOffer(ECPrivKey key, Network network) =>
		new(
			key.CreateXOnlyPubKey().ToHex(),
			network,
			Onion,
			BuyRate: Money.Satoshis(50),
			SellRate: Money.Satoshis(120),
			MaxAmount: Money.Coins(1.5m),
			CreatedAt: DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

	private static long _counter = 5000;

	/// <summary>The coins of the wallet in a transaction with the given outputs.</summary>
	private static SmartCoin[] Coins(uint? height, decimal[] outputsBtc, int[] own)
	{
		var tx = Network.RegTest.CreateTransaction();
		tx.Inputs.Add(new OutPoint(new uint256((ulong)Interlocked.Increment(ref _counter)), 0));
		foreach (var value in outputsBtc)
		{
			using var key = new Key();
			tx.Outputs.Add(Money.Coins(value), key.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86));
		}

		var stx = new SmartTransaction(tx, height is { } h ? new Height.ChainHeight(h) : Height.Mempool);
		return own.Select(index => new SmartCoin(stx, (uint)index, null!) { AnonymityPoints = 0 }).ToArray();
	}

	private class FakeWallet(MakerSettings settings, SmartCoin[] coins) : IMarketWallet
	{
		public MakerSettings MakerSettings => settings;
		public IEnumerable<SmartCoin> Coins => coins;
		public bool CanSign => true;
		public Script[] GetOutputScripts(int count) => throw new NotSupportedException();
		public IReadOnlyDictionary<int, WitScript> Sign(Transaction transaction, IReadOnlyList<TxOut> spentOutputs) => throw new NotSupportedException();
	}

	/// <summary>A board in memory that does what a relay does with replaceable events and deletions.</summary>
	private class FakeBoard : IOfferBoard
	{
		private readonly List<NostrEvent> _events = [];

		public Task PublishAsync(NostrEvent signedEvent, CancellationToken cancellationToken)
		{
			Assert.True(signedEvent.Verify());
			lock (_events)
			{
				if (signedEvent.Kind == 5)
				{
					var deleted = signedEvent.Tags.Where(x => x.TagIdentifier == "e").Select(x => x.Data[0]).ToHashSet();
					_events.RemoveAll(x => x.PublicKey == signedEvent.PublicKey && deleted.Contains(x.Id));
				}
				else
				{
					_events.RemoveAll(x => x.PublicKey == signedEvent.PublicKey && x.Kind == signedEvent.Kind);
					_events.Add(signedEvent);
				}
			}

			return Task.CompletedTask;
		}

		public Task<IReadOnlyList<NostrEvent>> FetchOffersAsync(DateTimeOffset since, CancellationToken cancellationToken)
		{
			lock (_events)
			{
				return Task.FromResult<IReadOnlyList<NostrEvent>>(_events.Where(x => x.CreatedAt >= since).ToArray());
			}
		}
	}
}
