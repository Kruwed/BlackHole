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
using BlackHole.Bases;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.FeeRateEstimation;
using BlackHole.JoinMarket;
using BlackHole.Models;
using BlackHole.Serialization;
using BlackHole.Services;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

internal static class PeriodicRunnerExtensions
{
	/// <summary>
	/// Waits for a round of the service that started after this call. The first round that ends may have been under way
	/// already, and then it has not seen what the test did right before: so a second one is waited for.
	/// </summary>
	public static async Task FreshRoundAsync(this PeriodicRunner runner, CancellationToken cancellationToken)
	{
		await runner.TriggerAndWaitRoundAsync(cancellationToken);
		await runner.TriggerAndWaitRoundAsync(cancellationToken);
	}
}

public class MarketTests
{
	private const string Onion = "pg6mmjiyjmcrsslvykfwnntlaru7p5svn6y2ymmju6nubxndf4pscryd.onion:5222";

	[Fact]
	public async Task ListingSurvivesTheBoardAsync()
	{
		using var key = NewKey();
		var offers = NewOffers(key, Network.Main);

		// Every offer names a mining fee rate of its own.
		offers[1] = offers[1] with { FeeRate = new FeeRate(2.5m) };
		offers[3] = offers[3] with { FeeRate = new FeeRate(12.345m) };
		var signed = await MakerOffer.ToNostrEvent(offers).ComputeIdAndSignAsync(key);

		Assert.True(MakerOffer.TryFromNostrEvent(signed, Network.Main, out var read));
		Assert.Equal(offers, read);
		Assert.Equal([OfferKind.Entry, OfferKind.Exit, OfferKind.Merge, OfferKind.Split, OfferKind.Clone], read.Select(x => x.Kind));
		Assert.Equal([2m, 2.5m, 2m, 12.345m, 2m], read.Select(x => x.FeeRate.SatoshiPerByte));

		// The fee rate is a part of the offer like its prices: name, kind, value, the two prices, the fee rate.
		var offerTags = signed.Tags.Where(x => x.TagIdentifier == "offer").ToArray();
		// The prices are virtual bytes of mining fee for the first point of a coin, at the fee rate next to them.
		// Every kind of offer but Entry has a price for the points that its maker loses.
		Assert.Equal(["entry", "entry", "40000000", "7.5", "0", "2"], offerTags[0].Data);
		Assert.Equal(["exit", "exit", "70000000", "7.5", "14.25", "2.5"], offerTags[1].Data);
		Assert.Equal(["split", "split", "100000000", "7.5", "14.25", "12.345"], offerTags[3].Data);
		Assert.Equal(["clone", "clone", "60000000", "7.5", "14.25", "2"], offerTags[4].Data);
		Assert.Equal("joinmarket-ap-7", signed.Tags.Single(x => x.TagIdentifier == "type").Data[0]);
		Assert.Equal((18.75m, 35.625m), (read[1].BuyPrice, read[1].SellPrice));
		Assert.Equal((92.5875m, 175.91625m), (read[3].BuyPrice, read[3].SellPrice));
		Assert.DoesNotContain(signed.Tags, x => x.TagIdentifier is "minfeerate" or "maxfeerate");

		// The maker joins a coinjoin that pays the fee rate of the offer or more, and none that pays less.
		Assert.True(read[1].AcceptsFeeRate(new FeeRate(2.5m)));
		Assert.True(read[1].AcceptsFeeRate(new FeeRate(5000m)));
		Assert.False(read[1].AcceptsFeeRate(new FeeRate(2.499m)));
		Assert.True(read[0].AcceptsFeeRate(new FeeRate(2.499m)));

		// A listing of another network is no listing here.
		Assert.False(MakerOffer.TryFromNostrEvent(signed, Network.RegTest, out _));

		// Whoever changes a listing on the way breaks its signature.
		signed.Tags.First(x => x.TagIdentifier == "offer").Data[3] = "1";
		Assert.False(MakerOffer.TryFromNostrEvent(signed, Network.Main, out _));
	}

	[Fact]
	public async Task ListingIsCheckedAsync()
	{
		using var key = NewKey();
		var offers = NewOffers(key, Network.Main);
		var split = offers[3];
		var entry = offers[0];

		Assert.True(await IsAcceptedAsync([split]));
		Assert.True(await IsAcceptedAsync([split with { FidelityBond = "reserved" }]));
		Assert.True(await IsAcceptedAsync([.. NewOffers(key, Network.RegTest).Select(x => x with { Endpoint = "127.0.0.1:5222" })]));

		Assert.False(await IsAcceptedAsync([split with { Value = Money.Satoshis(329) }]));
		Assert.False(await IsAcceptedAsync([split with { Endpoint = "example.com:5222" }]));
		Assert.False(await IsAcceptedAsync([split with { Endpoint = "127.0.0.1:5222" }]));
		Assert.False(await IsAcceptedAsync([split with { Endpoint = "short.onion:5222" }]));
		Assert.False(await IsAcceptedAsync([split with { Endpoint = Onion[..^5] }]));
		Assert.False(await IsAcceptedAsync([split with { OfferId = "Not An Id" }]));
		Assert.False(await IsAcceptedAsync([split with { OfferId = "" }]));

		// Two offers of one listing with the same name.
		Assert.False(await IsAcceptedAsync([split, split with { Value = Money.Coins(2) }]));
		Assert.True(await IsAcceptedAsync([split, split with { OfferId = "split2", Value = Money.Coins(2) }]));

		// More offers than a listing may have.
		Assert.False(await IsAcceptedAsync([.. Enumerable.Range(0, MakerOffer.MaxOffersPerMaker + 1).Select(i => split with { OfferId = $"split{i}" })]));

		// Every offer names its mining fee rate, within what is possible.
		Assert.True(await IsAcceptedAsync([split with { FeeRate = new FeeRate(0.1m) }]));
		Assert.True(await IsAcceptedAsync([split with { FeeRate = new FeeRate(10_000m) }]));
		Assert.False(await IsAcceptedAsync([split with { FeeRate = new FeeRate(0.099m) }]));
		Assert.False(await IsAcceptedAsync([split with { FeeRate = new FeeRate(10_000.001m) }]));

		// A maker that has no price for points it loses does not name one.
		Assert.False(await IsAcceptedAsync([entry with { SellRate = 1m }]));

		// A price is a number of virtual bytes from 0 up, with up to 3 decimals.
		Assert.True(await IsAcceptedAsync([split with { BuyRate = 0m, SellRate = MakerSettings.HighestRate }]));
		Assert.True(await IsAcceptedAsync([split with { BuyRate = 0.001m }]));
		Assert.False(await IsAcceptedAsync([split with { BuyRate = 0.0001m }]));
		Assert.False(await IsAcceptedAsync([split with { SellRate = MakerSettings.HighestRate + 0.001m }]));
		Assert.False(await IsAcceptedAsync([split with { BuyRate = -1m }]));

		// A listing under earlier rules of this protocol is no listing here: one that named its prices in sats for a point,
		// one whose makers paid one price for every point and other shares of the mining fee, one whose Exit offers
		// could pay out a whole coin as one output, which is a Clone offer now, and one whose Exit offers had no price for
		// points lost and whose matched inputs all weighed the same.
		foreach (var earlier in new[] { "joinmarket-ap-2", "joinmarket-ap-3", "joinmarket-ap-4", "joinmarket-ap-5", "joinmarket-ap-6" })
		{
			var underEarlierRules = MakerOffer.ToNostrEvent([split]);
			underEarlierRules.Tags.First(x => x.TagIdentifier == "type").Data[0] = earlier;
			Assert.False(MakerOffer.TryFromNostrEvent(await underEarlierRules.ComputeIdAndSignAsync(key), Network.Main, out _));
		}

		// An offer without a fee rate, as listings were when a maker named one lowest rate for all its offers.
		var withoutFeeRate = MakerOffer.ToNostrEvent([split]);
		withoutFeeRate.Tags.First(x => x.TagIdentifier == "offer").Data.RemoveAt(5);
		withoutFeeRate.Tags.Add(new NostrEventTag { TagIdentifier = "minfeerate", Data = ["2"] });
		Assert.False(MakerOffer.TryFromNostrEvent(await withoutFeeRate.ComputeIdAndSignAsync(key), Network.Main, out _));

		// A fee rate that is no number, has a sign, or is finer than a fee rate is counted.
		foreach (var text in new[] { "", "two", "-2", "2.0005", "2e1", "0.09" })
		{
			var badFeeRate = MakerOffer.ToNostrEvent([split]);
			badFeeRate.Tags.First(x => x.TagIdentifier == "offer").Data[5] = text;
			Assert.False(MakerOffer.TryFromNostrEvent(await badFeeRate.ComputeIdAndSignAsync(key), Network.Main, out _));
		}

		var withoutOffers = MakerOffer.ToNostrEvent([split]);
		withoutOffers.Tags.RemoveAll(x => x.TagIdentifier == "offer");
		Assert.False(MakerOffer.TryFromNostrEvent(await withoutOffers.ComputeIdAndSignAsync(key), Network.Main, out _));

		var unknownKind = MakerOffer.ToNostrEvent([split]);
		unknownKind.Tags.First(x => x.TagIdentifier == "offer").Data[1] = "swap";
		Assert.False(MakerOffer.TryFromNostrEvent(await unknownKind.ComputeIdAndSignAsync(key), Network.Main, out _));

		// The listing of the protocol with one kind of offer is not a listing of this one.
		var olderProtocol = MakerOffer.ToNostrEvent([split]);
		olderProtocol.Tags.First(x => x.TagIdentifier == "type").Data[0] = "joinmarket-ap";
		Assert.False(MakerOffer.TryFromNostrEvent(await olderProtocol.ComputeIdAndSignAsync(key), Network.Main, out _));

		// Another kind of event with the same tags is not a listing.
		var note = MakerOffer.ToNostrEvent([split]);
		note.Kind = 1;
		Assert.False(MakerOffer.TryFromNostrEvent(await note.ComputeIdAndSignAsync(key), Network.Main, out _));

		async Task<bool> IsAcceptedAsync(MakerOffer[] listing) =>
			MakerOffer.TryFromNostrEvent(await MakerOffer.ToNostrEvent(listing).ComputeIdAndSignAsync(key), listing[0].Network, out _);
	}

	[Fact]
	public async Task OfferBookKeepsTheNewestListingOfEveryMakerAsync()
	{
		var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
		using var key1 = NewKey();
		using var key2 = NewKey();
		using var key3 = NewKey();
		using var key4 = NewKey();

		MakerOffer[] At(ECPrivKey key, int minutesAgo, params (OfferKind Kind, decimal Btc)[] offers) =>
			[.. offers.Select(x => NewOffer(key, Network.Main, x.Kind, x.Btc) with { CreatedAt = now.AddMinutes(-minutesAgo) })];

		var old = At(key1, 20, (OfferKind.Split, 9m), (OfferKind.Entry, 4m));
		var newest = At(key1, 1, (OfferKind.Split, 1m));
		var other = At(key2, 5, (OfferKind.Split, 2m), (OfferKind.Entry, 0.5m), (OfferKind.Merge, 3m), (OfferKind.Clone, 6m));
		var expired = At(key3, 31, (OfferKind.Split, 7m));
		var fromTheFuture = At(key4, -6, (OfferKind.Split, 8m));

		var events = new List<NostrEvent>();
		foreach (var (listing, key) in new[] { (old, key1), (newest, key1), (other, key2), (expired, key3), (fromTheFuture, key4) })
		{
			events.Add(await MakerOffer.ToNostrEvent(listing).ComputeIdAndSignAsync(key));
		}

		// One kind after the other, the largest value first. The old listing of the first maker is gone as a whole.
		var offers = OfferBook.Read(events, Network.Main, now);
		Assert.Equal([other[1], other[2], other[0], newest[0], other[3]], offers);
	}

	[Fact]
	public void WalletOffersOneCoinOfEveryKind()
	{
		var settings = MakerSettings.Default with { Enabled = true, OfferMerge = true };
		var payTo = NewAddress(Network.RegTest);

		// Coins without a match, and matched coins of four transactions, one of them as a pair.
		var unmatched = Coins(100, [0.8m, 0.3m, 0.1m], own: [0, 1]);
		var five = Coins(100, [5m, 5m, 5m], own: [0]);
		var three = Coins(100, [3m, 3m, 0.7m], own: [1]);
		var two = Coins(100, [2m, 2m, 2m, 2m], own: [3]);
		var one = Coins(100, [1m, 1m, 1m], own: [2]);

		// Not confirmed yet, the points not known yet, already in a coinjoin, and too small to pay its fees and points.
		var pending = Coins(null, [8m, 8m, 8m], own: [0]);
		var unknown = Coins(100, [7m, 7m, 7m], own: [0]);
		unknown[0].AnonymityPoints = null;
		var busy = Coins(100, [6m, 6m, 6m], own: [0]);
		busy[0].CoinJoinInProgress = true;
		var tiny = Coins(100, [0.00000429m, 0.00000429m], own: [0]);

		// The smallest coin that is offered leaves an output after the most a maker pays of the mining fee at the fee rate
		// the wallet posts (two outputs, 86 vB at 1 sat/vB) and the most points at its buying rate (all 696 count 7.123,
		// which at 3 vB is 21.37 vB). Both follow the fee rate the wallet posts.
		Assert.Equal(Money.Satoshis(330 + 86 + 21), MakerLiquidity.MinCoinValue(settings));
		Assert.Equal(Money.Satoshis(330 + 8600 + 2136), MakerLiquidity.MinCoinValue(settings with { FeeRate = 100m }));
		Assert.Equal(Money.Satoshis(330 + 86 + 356), MakerLiquidity.MinCoinValue(settings with { BuyRate = 50m }));
		Assert.Equal(Money.Satoshis(330 + 9 + 35), MakerLiquidity.MinCoinValue(settings with { BuyRate = 50m, FeeRate = 0.1m }));

		SmartCoin[] all = [.. unmatched, .. five, .. three, .. two, .. one, .. pending, .. unknown, .. busy, .. tiny];

		// Split: the largest matched coin. Merge: the two smallest, listed for the larger of them.
		// Entry: the largest coin without a match.
		var offers = MakerLiquidity.SelectOffers(all, settings, Network.RegTest);
		Assert.Equal(["split", "merge", "entry"], offers.Select(x => x.Id));
		Assert.Equal([five[0]], offers[0].Coins);
		Assert.Equal(Money.Coins(5m), offers[0].Value);
		Assert.Equal([one[0], two[0]], offers[1].Coins);
		Assert.Equal(Money.Coins(2m), offers[1].Value);
		Assert.Equal([unmatched[0]], offers[2].Coins);
		Assert.Equal(Money.Coins(0.8m), offers[2].Value);

		// Exit: the smallest matched coin that pays for the payment and keeps a change. It is listed for the larger
		// of its two outputs, the payment or the change.
		var withPayment = settings with { Payment = new ExitPayment(payTo, Money.Coins(1.2m)) };
		offers = MakerLiquidity.SelectOffers(all, withPayment, Network.RegTest);
		Assert.Equal(["exit", "split", "merge", "entry"], offers.Select(x => x.Id));
		Assert.Equal([two[0]], offers[0].Coins);
		Assert.Equal(Money.Coins(1.2m), offers[0].Value);
		Assert.Equal(withPayment.Payment, offers[0].Payment);
		Assert.Equal([one[0], three[0]], offers[2].Coins);
		Assert.Equal(Money.Coins(3m), offers[2].Value);

		// An Exit offer has a payment and a change. A payment of exactly the amount of a matched coin, or of little less,
		// is made from the next larger coin, or from none if there is no larger one: a coin that is to come back
		// as one output is a Clone offer.
		foreach (var payment in new[] { Money.Coins(2m), Money.Coins(2m) - Money.Satoshis(1) })
		{
			offers = MakerLiquidity.SelectOffers(all, settings with { Payment = new ExitPayment(payTo, payment) }, Network.RegTest);
			Assert.Equal((OfferKind.Exit, payment), (offers[0].Kind, offers[0].Value));
			Assert.Equal([three[0]], offers[0].Coins);
		}

		foreach (var payment in new[] { Money.Coins(5m), Money.Coins(5m) - Money.Satoshis(1) })
		{
			Assert.DoesNotContain(MakerLiquidity.SelectOffers(all, settings with { Payment = new ExitPayment(payTo, payment) }, Network.RegTest), x => x.Kind == OfferKind.Exit);
		}

		offers = MakerLiquidity.SelectOffers(all, settings with { Payment = new ExitPayment(payTo, Money.Coins(0.3m)) }, Network.RegTest);
		Assert.Equal([one[0]], offers[0].Coins);
		Assert.Equal(Money.Coins(0.7m), offers[0].Value);

		// A payment that the wallet signed into a coinjoin once is made from the coin of that coinjoin and no other:
		// not from a smaller one that would do, and not at all while that coin is not free.
		var signedWith = new ExitPayment(payTo, Money.Coins(0.3m), three[0].Outpoint);
		offers = MakerLiquidity.SelectOffers(all, settings with { Payment = signedWith }, Network.RegTest);
		Assert.Equal((OfferKind.Exit, Money.Coins(2.7m)), (offers[0].Kind, offers[0].Value));
		Assert.Equal([three[0]], offers[0].Coins);
		Assert.DoesNotContain(MakerLiquidity.SelectOffers(all, settings with { Payment = signedWith with { Coin = busy[0].Outpoint } }, Network.RegTest), x => x.Kind == OfferKind.Exit);
		Assert.DoesNotContain(MakerLiquidity.SelectOffers(all, settings with { Payment = signedWith with { Coin = new OutPoint(uint256.One, 0) } }, Network.RegTest), x => x.Kind == OfferKind.Exit);

		// A payment that no coin can make, or that does not go to a Taproot address, is not offered.
		Assert.DoesNotContain(MakerLiquidity.SelectOffers(all, settings with { Payment = new ExitPayment(payTo, Money.Coins(6m)) }, Network.RegTest), x => x.Kind == OfferKind.Exit);
		using var segwitKey = new Key();
		var segwit = segwitKey.GetAddress(ScriptPubKeyType.Segwit, Network.RegTest).ToString();
		Assert.DoesNotContain(MakerLiquidity.SelectOffers(all, settings with { Payment = new ExitPayment(segwit, Money.Coins(0.3m)) }, Network.RegTest), x => x.Kind == OfferKind.Exit);
		Assert.DoesNotContain(MakerLiquidity.SelectOffers(all, settings with { Payment = new ExitPayment(NewAddress(Network.Main), Money.Coins(0.3m)) }, Network.RegTest), x => x.Kind == OfferKind.Exit);

		// Clone: a matched coin that is left when the other offers have theirs. Here that is one coin.
		var withClone = settings with { OfferClone = true };
		offers = MakerLiquidity.SelectOffers(all, withClone, Network.RegTest);
		Assert.Equal(["split", "merge", "clone", "entry"], offers.Select(x => x.Id));
		Assert.Equal((OfferKind.Clone, Money.Coins(3m)), (offers[2].Kind, offers[2].Value));
		Assert.Equal([three[0]], offers[2].Coins);
		Assert.Null(offers[2].Payment);

		// With a payment that takes that coin, the Merge offer has the two smallest of the rest and nothing is left to clone.
		offers = MakerLiquidity.SelectOffers(all, withClone with { Payment = new ExitPayment(payTo, Money.Coins(2.5m)) }, Network.RegTest);
		Assert.Equal(["exit", "split", "merge", "entry"], offers.Select(x => x.Id));
		Assert.Equal(["clone"], MakerLiquidity.SelectOffers(five, withClone with { OfferSplit = false }, Network.RegTest).Select(x => x.Id));
		Assert.Equal(["split"], MakerLiquidity.SelectOffers(five, withClone, Network.RegTest).Select(x => x.Id));

		// The owner decides which kinds are listed. Merge and Clone are off unless asked for.
		Assert.Equal(["split", "entry"], MakerLiquidity.SelectOffers(all, MakerSettings.Default, Network.RegTest).Select(x => x.Id));
		Assert.Equal(["merge"], MakerLiquidity.SelectOffers(all, settings with { OfferEntry = false, OfferSplit = false }, Network.RegTest).Select(x => x.Id));
		Assert.Equal([one[0], two[0]], MakerLiquidity.SelectOffers(all, settings with { OfferEntry = false, OfferSplit = false }, Network.RegTest)[0].Coins);
		Assert.Empty(MakerLiquidity.SelectOffers(all, settings with { OfferEntry = false, OfferSplit = false, OfferMerge = false }, Network.RegTest));

		// One matched coin is not enough for a Merge offer.
		Assert.Equal(["split"], MakerLiquidity.SelectOffers(five, settings, Network.RegTest).Select(x => x.Id));
		Assert.Empty(MakerLiquidity.SelectOffers(tiny, settings, Network.RegTest));
	}

	[Fact]
	public void WalletClonesTheCoinThatHasTheMostToGain()
	{
		// A coin is cloned to be mixed again: the one with the fewest points gains the most by that.
		var settings = MakerSettings.Default with { Enabled = true, OfferEntry = false, OfferSplit = false, OfferClone = true };
		var four = Coins(100, [4m, 4m], own: [0]);
		var two = Coins(100, [2m, 2m], own: [0]);
		var one = Coins(100, [1m, 1m], own: [0]);
		var half = Coins(100, [0.5m, 0.5m], own: [0]);
		four[0].AnonymityPoints = 9;
		two[0].AnonymityPoints = 3;
		one[0].AnonymityPoints = 3;
		half[0].AnonymityPoints = 40;
		SmartCoin[] all = [.. half, .. one, .. two, .. four];

		// Of the two coins with 3 points, the larger one.
		var clone = Assert.Single(MakerLiquidity.SelectOffers(all, settings, Network.RegTest));
		Assert.Equal(("clone", OfferKind.Clone, Money.Coins(2m)), (clone.Id, clone.Kind, clone.Value));
		Assert.Equal([two[0]], clone.Coins);

		// The Split offer has the largest matched coin and the Merge offer the two smallest of the rest, whatever their
		// points are. The Clone offer takes from what they leave.
		var offers = MakerLiquidity.SelectOffers(all, settings with { OfferSplit = true }, Network.RegTest);
		Assert.Equal(["split", "clone"], offers.Select(x => x.Id));
		Assert.Equal([four[0]], offers[0].Coins);
		Assert.Equal([two[0]], offers[1].Coins);

		offers = MakerLiquidity.SelectOffers(all, settings with { OfferSplit = true, OfferMerge = true }, Network.RegTest);
		Assert.Equal(["split", "merge", "clone"], offers.Select(x => x.Id));
		Assert.Equal([four[0]], offers[0].Coins);
		Assert.Equal([half[0], one[0]], offers[1].Coins);
		Assert.Equal([two[0]], offers[2].Coins);

		// A coin without a match is no coin to clone: it enters the pool with an Entry offer.
		var unmatched = Coins(100, [3m, 0.7m], own: [0]);
		Assert.Empty(MakerLiquidity.SelectOffers(unmatched, settings, Network.RegTest));
		Assert.Equal(["entry"], MakerLiquidity.SelectOffers(unmatched, settings with { OfferEntry = true }, Network.RegTest).Select(x => x.Id));
	}

	[Fact]
	public async Task MakerListsItsOffersAndAnswersTakersAsync()
	{
		var board = new FakeBoard();
		var eventBus = new EventBus();
		var wallet = new FakeWallet
		{
			MakerSettings = new MakerSettings(Enabled: true, BuyRate: 7.5m, SellRate: 14.25m, FeeRate: 2.5m),
			Coins = [.. Coins(100, [5m, 5m, 5m], own: [0]), .. Coins(100, [0.4m, 0.1m], own: [0])]
		};
		int? serverPort = null;

		using var maker = new MakerService(
			board,
			Network.RegTest,
			() => wallet,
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
			await maker.FreshRoundAsync(cts.Token);
			Assert.Equal(MakerState.Listed, maker.Status.State);

			// An Entry offer for the coin without a match and a Split offer for the matched one.
			await book.FreshRoundAsync(cts.Token);
			Assert.Equal(2, book.Offers.Length);
			var entry = book.Offers[0];
			var split = book.Offers[1];
			Assert.All(book.Offers, x => Assert.Equal(maker.MakerId, x.MakerId));
			Assert.All(book.Offers, x => Assert.Equal($"127.0.0.1:{serverPort}", x.Endpoint));
			Assert.All(book.Offers, x => Assert.Equal(7.5m, x.BuyRate));
			Assert.All(book.Offers, x => Assert.Equal(new FeeRate(2.5m), x.FeeRate));

			// In sats the prices are those rates at the fee rate of the offers.
			Assert.All(book.Offers, x => Assert.Equal(18.75m, x.BuyPrice));
			Assert.Equal(35.625m, split.SellPrice);

			Assert.Equal((OfferKind.Entry, Money.Coins(0.4m), 0m), (entry.Kind, entry.Value, entry.SellRate));
			Assert.Equal((OfferKind.Split, Money.Coins(5m), 14.25m), (split.Kind, split.Value, split.SellRate));
			Assert.Equal($"{maker.MakerId}:split", split.Key);
			Assert.True(MakerStatus.SameOffers([.. maker.Status.Offers!.OrderBy(x => x.Kind)], book.Offers));

			// The address in the listing leads to the maker that signed it.
			using var http = new HttpClient();
			using var hello = new StringContent("""{"method":"hello"}""", Encoding.UTF8, "application/json");
			using var response = await http.PostAsync($"http://{split.Endpoint}/", hello, cts.Token);
			var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(cts.Token))!;
			Assert.True(response.IsSuccessStatusCode);
			Assert.Equal(maker.MakerId, answer["makerId"]!.GetValue<string>());
			Assert.Equal(MakerServer.ProtocolVersion, answer["version"]!.GetValue<int>());

			using var unknown = new StringContent("""{"method":"nonsense"}""", Encoding.UTF8, "application/json");
			using var refused = await http.PostAsync($"http://{split.Endpoint}/", unknown, cts.Token);
			Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);

			// The owner changes what is offered: the listing follows.
			wallet.MakerSettings = wallet.MakerSettings with { OfferEntry = false, SellRate = 0.5m };
			await maker.FreshRoundAsync(cts.Token);
			await book.FreshRoundAsync(cts.Token);
			Assert.Equal((OfferKind.Split, 0.5m), (Assert.Single(book.Offers).Kind, book.Offers[0].SellRate));

			// Another fee rate alone is another listing too.
			wallet.MakerSettings = wallet.MakerSettings with { FeeRate = 4m };
			await maker.FreshRoundAsync(cts.Token);
			await book.FreshRoundAsync(cts.Token);
			Assert.Equal(new FeeRate(4m), Assert.Single(book.Offers).FeeRate);

			// The owner turns the offers off: the board is asked to forget them.
			wallet.MakerSettings = wallet.MakerSettings with { Enabled = false };
			await maker.FreshRoundAsync(cts.Token);
			Assert.Equal(MakerState.Off, maker.Status.State);
			await book.FreshRoundAsync(cts.Token);
			Assert.Empty(book.Offers);

			// Without a coin for a kind that is turned on there is nothing to offer.
			wallet.MakerSettings = wallet.MakerSettings with { Enabled = true };
			wallet.Coins = Coins(100, [5m, 4m], own: [0]);
			await maker.FreshRoundAsync(cts.Token);
			Assert.Equal(MakerState.NothingToOffer, maker.Status.State);

			// A wallet that is locked cannot sign for takers, so it lists nothing.
			wallet.Coins = Coins(100, [5m, 5m], own: [0]);
			wallet.CanSign = false;
			await maker.FreshRoundAsync(cts.Token);
			Assert.Equal(MakerState.Locked, maker.Status.State);
		}
		finally
		{
			await book.StopAsync(CancellationToken.None);
			await maker.StopAsync(CancellationToken.None);
		}
	}

	[Fact]
	public void TakerNamesNoFeeRateBelowWhatAnOfferCanName()
	{
		// What the node estimates for a confirmation within about an hour, also when that is less than 1 sat/vB.
		var quiet = new FeeRateEstimations(new Dictionary<int, FeeRate> { [2] = new FeeRate(0.9m), [6] = new FeeRate(0.6m), [144] = new FeeRate(0.5m) });
		Assert.Equal(new FeeRate(0.6m), TakerService.GetDefaultFeeRate(quiet));
		var busy = new FeeRateEstimations(new Dictionary<int, FeeRate> { [2] = new FeeRate(12m), [6] = new FeeRate(7.5m), [144] = new FeeRate(2m) });
		Assert.Equal(new FeeRate(7.5m), TakerService.GetDefaultFeeRate(busy));

		// Never less than 0.1 sat/vB, the lowest fee rate an offer can name: every maker would refuse such a coinjoin.
		var tiny = new FeeRateEstimations(new Dictionary<int, FeeRate> { [6] = new FeeRate(0.05m) });
		Assert.Equal(new FeeRate(MakerSettings.LowestFeeRate), TakerService.GetDefaultFeeRate(tiny));

		// While nothing is estimated yet there is no fee rate.
		Assert.Null(TakerService.GetDefaultFeeRate(null));
		Assert.Null(TakerService.GetDefaultFeeRate(FeeRateEstimations.Empty));
	}

	[Fact]
	public void SettingsSurviveTheWalletFile()
	{
		var settings = new MakerSettings(
			Enabled: true,
			BuyRate: 7.5m,
			SellRate: 14.25m,
			FeeRate: 2.5m,
			OfferEntry: false,
			OfferMerge: true,
			Payment: new ExitPayment(NewAddress(Network.Main), Money.Coins(0.3m), new OutPoint(uint256.One, 2)),
			OfferClone: true);

		var json = JsonEncoder.ToString(settings, Encode.MakerSettings);
		Assert.Equal(settings, JsonDecoder.FromString(json, Decode.MakerSettings));

		// The two prices are saved as what they are: virtual bytes for the first point of a coin.
		var saved = JsonNode.Parse(json)!.AsObject();
		Assert.Equal(7.5m, saved["BuyRateVBytesFirstPoint"]!.GetValue<decimal>());
		Assert.Equal(14.25m, saved["SellRateVBytesFirstPoint"]!.GetValue<decimal>());
		Assert.False(saved.ContainsKey("BuyRate"));
		Assert.False(saved.ContainsKey("BuyRateVBytes"));

		// A wallet that was saved when the prices were sats for a point, or virtual bytes for every point alike: its numbers
		// are not taken for prices of the first point. It pays and asks what a new wallet does, and keeps everything else.
		var startsAgain = settings with { BuyRate = MakerSettings.DefaultBuyRate, SellRate = MakerSettings.DefaultSellRate };
		var inSats = JsonNode.Parse(json)!.AsObject();
		inSats.Remove("BuyRateVBytesFirstPoint");
		inSats.Remove("SellRateVBytesFirstPoint");
		inSats["BuyRate"] = 50;
		inSats["SellRate"] = 100;
		Assert.Equal(startsAgain, JsonDecoder.FromString(inSats.ToJsonString(), Decode.MakerSettings));

		var forEveryPoint = JsonNode.Parse(json)!.AsObject();
		forEveryPoint.Remove("BuyRateVBytesFirstPoint");
		forEveryPoint.Remove("SellRateVBytesFirstPoint");
		forEveryPoint["BuyRateVBytes"] = 0.061m;
		forEveryPoint["SellRateVBytes"] = 0.122m;
		Assert.Equal(startsAgain, JsonDecoder.FromString(forEveryPoint.ToJsonString(), Decode.MakerSettings));

		// A price that no offer can name, in a file that somebody changed by hand, is not taken over either.
		var byHand = JsonNode.Parse(json)!.AsObject();
		byHand["BuyRateVBytesFirstPoint"] = 0.0615m;
		byHand["SellRateVBytesFirstPoint"] = -1m;
		Assert.Equal(startsAgain, JsonDecoder.FromString(byHand.ToJsonString(), Decode.MakerSettings));

		// A wallet that was saved before there were Clone offers lists none until its owner asks for one.
		var beforeClone = JsonNode.Parse(json)!.AsObject();
		Assert.True(beforeClone.Remove("OfferClone"));
		Assert.Equal(settings with { OfferClone = false }, JsonDecoder.FromString(beforeClone.ToJsonString(), Decode.MakerSettings));

		// A wallet that was saved when an Exit offer could pay out a whole coin as one output, and that had signed such
		// a coinjoin: less than the amount of the payment arrives with it, so the payment would pass for one that was not
		// made and would be made again. It is not asked for any more. A payment that was not signed that way stays.
		var signedWholeCoin = JsonNode.Parse(json)!.AsObject();
		signedWholeCoin["Payment"]!["IsWholeCoin"] = true;
		Assert.Equal(settings with { Payment = null }, JsonDecoder.FromString(signedWholeCoin.ToJsonString(), Decode.MakerSettings));
		signedWholeCoin["Payment"]!["IsWholeCoin"] = false;
		Assert.Equal(settings, JsonDecoder.FromString(signedWholeCoin.ToJsonString(), Decode.MakerSettings));
		Assert.False(saved["Payment"]!.AsObject().ContainsKey("IsWholeCoin"));

		// A wallet that was saved when a maker named a lowest and a highest fee rate keeps the lowest as its fee rate.
		var earlier = JsonNode.Parse(json)!.AsObject();
		earlier.Remove("FeeRate");
		earlier["MinFeeRate"] = 3.5m;
		earlier["MaxFeeRate"] = 100m;
		Assert.Equal(settings with { FeeRate = 3.5m }, JsonDecoder.FromString(earlier.ToJsonString(), Decode.MakerSettings));

		// One that was saved before makers named any fee rate posts what a new wallet posts.
		earlier.Remove("MinFeeRate");
		earlier.Remove("MaxFeeRate");
		Assert.Equal(settings with { FeeRate = MakerSettings.DefaultFeeRate }, JsonDecoder.FromString(earlier.ToJsonString(), Decode.MakerSettings));

		// The lowest fee rate there is survives too.
		var lowest = settings with { FeeRate = MakerSettings.LowestFeeRate };
		Assert.Equal(lowest, JsonDecoder.FromString(JsonEncoder.ToString(lowest, Encode.MakerSettings), Decode.MakerSettings));
	}

	[Fact]
	public async Task PaymentStaysWithItsCoinUntilTheCoinIsSpentAsync()
	{
		var board = new FakeBoard();
		var eventBus = new EventBus();
		using var payeeKey = new Key();
		var payee = payeeKey.GetAddress(ScriptPubKeyType.TaprootBIP86, Network.RegTest);
		var small = Coins(100, [1m, 1m, 1m], own: [0])[0];
		var large = Coins(100, [5m, 5m, 5m], own: [0])[0];

		// The wallet signed a coinjoin that makes the payment from its large coin. Whether that coinjoin ever arrives
		// is not known.
		var wallet = new FakeWallet
		{
			MakerSettings = MakerSettings.Default with
			{
				Enabled = true,
				OfferEntry = false,
				OfferSplit = false,
				Payment = new ExitPayment(payee.ToString(), Money.Coins(0.3m), large.Outpoint)
			},
			Coins = [small, large]
		};

		using var maker = new MakerService(board, Network.RegTest, () => wallet, (port, _) => Task.FromResult<string?>($"127.0.0.1:{port}"), eventBus, TimeSpan.FromHours(1));
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
		await maker.StartAsync(cts.Token);
		try
		{
			// The payment is still asked for, with the same coin: a second coinjoin for it cannot be valid with the first.
			await maker.FreshRoundAsync(cts.Token);
			Assert.Equal((OfferKind.Exit, Money.Coins(4.7m)), (Assert.Single(maker.Status.Offers!).Kind, maker.Status.Offers![0].Value));

			// While the coin waits for a coinjoin, the payment is not offered with another coin.
			large.CoinJoinInProgress = true;
			await maker.FreshRoundAsync(cts.Token);
			Assert.Equal(MakerState.NothingToOffer, maker.Status.State);
			Assert.Equal(large.Outpoint, wallet.MakerSettings.Payment!.Coin);
			large.CoinJoinInProgress = false;

			// The coin is spent by a transaction that does not make the payment: no coinjoin that was signed can make it
			// any more, so any coin may make it now.
			var elsewhere = Network.RegTest.CreateTransaction();
			elsewhere.Inputs.Add(large.Outpoint);
			elsewhere.Outputs.Add(Money.Coins(4.9m), payee.ScriptPubKey);
			wallet.Spenders[large.Outpoint] = elsewhere;
			wallet.Coins = [small];
			await maker.FreshRoundAsync(cts.Token);
			Assert.Equal(new ExitPayment(payee.ToString(), Money.Coins(0.3m)), wallet.MakerSettings.Payment);
			Assert.Equal((OfferKind.Exit, Money.Coins(0.7m)), (Assert.Single(maker.Status.Offers!).Kind, maker.Status.Offers![0].Value));

			// A coinjoin with the small coin is signed, and this one arrives: the payment is made and not asked for again.
			wallet.MakerSettings = wallet.MakerSettings with { Payment = wallet.MakerSettings.Payment! with { Coin = small.Outpoint } };
			var coinjoin = Network.RegTest.CreateTransaction();
			coinjoin.Inputs.Add(small.Outpoint);
			coinjoin.Outputs.Add(Money.Coins(0.3m), payee.ScriptPubKey);
			using var changeKey = new Key();
			coinjoin.Outputs.Add(Money.Coins(0.69m), changeKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86));
			wallet.Spenders[small.Outpoint] = coinjoin;
			wallet.Coins = [];
			await maker.FreshRoundAsync(cts.Token);
			Assert.Null(wallet.MakerSettings.Payment);
			Assert.Equal(MakerState.NothingToOffer, maker.Status.State);
		}
		finally
		{
			await maker.StopAsync(CancellationToken.None);
		}
	}

	private static ECPrivKey NewKey()
	{
		using var key = new Key();
		return ECPrivKey.Create(key.ToBytes());
	}

	private static string NewAddress(Network network)
	{
		using var key = new Key();
		return key.GetAddress(ScriptPubKeyType.TaprootBIP86, network).ToString();
	}

	/// <summary>A listing with one offer of every kind.</summary>
	private static MakerOffer[] NewOffers(ECPrivKey key, Network network) =>
	[
		NewOffer(key, network, OfferKind.Entry, 0.4m),
		NewOffer(key, network, OfferKind.Exit, 0.7m),
		NewOffer(key, network, OfferKind.Merge, 1.5m),
		NewOffer(key, network, OfferKind.Split, 1m),
		NewOffer(key, network, OfferKind.Clone, 0.6m)
	];

	private static MakerOffer NewOffer(ECPrivKey key, Network network, OfferKind kind, decimal btc) =>
		new(
			key.CreateXOnlyPubKey().ToHex(),
			network,
			Onion,
			MakerOffer.KindName(kind),
			kind,
			Money.Coins(btc),
			BuyRate: 7.5m,
			SellRate: Settlement.HasSellRate(kind) ? 14.25m : 0m,
			FeeRate: new FeeRate(2m),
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

	private class FakeWallet : IMarketWallet
	{
		public MakerSettings MakerSettings { get; set; } = MakerSettings.Default;
		public IEnumerable<SmartCoin> Coins { get; set; } = [];
		public bool CanSign { get; set; } = true;
		public Dictionary<OutPoint, Transaction> Spenders { get; } = [];

		public void ReplacePayment(ExitPayment current, ExitPayment? replacement)
		{
			if (MakerSettings.Payment == current)
			{
				MakerSettings = MakerSettings with { Payment = replacement };
			}
		}

		public Transaction? GetSpendingTransaction(OutPoint coin) => Spenders.GetValueOrDefault(coin);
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
