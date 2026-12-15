using System.Linq;
using NBitcoin;
using BlackHole.JoinMarket;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

/// <summary>The rules of the four kinds of offers: who pays which mining fee, and what points cost.</summary>
public class SettlementTests
{
	private static readonly FeeRate FeeRate = new(2m);

	/// <summary>
	/// What the maker of the examples pays and asks for a point: 20 and 45 virtual bytes, which are 40 and 90 sats
	/// at the fee rate of 2 sat/vB.
	/// </summary>
	private static readonly decimal Buy = Settlement.PointPrice(20m, FeeRate);

	private static readonly decimal Sell = Settlement.PointPrice(45m, FeeRate);

	/// <summary>
	/// What the taker pays for a maker, in virtual bytes of mining fee, when the coinjoin pays the fee rate of the offer.
	/// </summary>
	[Theory]
	[InlineData(OfferKind.Entry, 1, true, 43)] // One private output.
	[InlineData(OfferKind.Entry, 2, true, 86)] // Two private outputs.
	[InlineData(OfferKind.Entry, 2, false, 143.5)] // A private output and a change output: the maker gets its 57.5 back.
	[InlineData(OfferKind.Exit, 2, true, 100.5)] // Two private outputs.
	[InlineData(OfferKind.Exit, 2, false, 143.5)] // A private output and a change output: the maker gets its 43 back.
	[InlineData(OfferKind.Merge, 1, true, 158)] // Two inputs and one private output.
	[InlineData(OfferKind.Split, 1, true, 100.5)] // One private output.
	[InlineData(OfferKind.Split, 2, true, 143.5)] // Two private outputs.
	[InlineData(OfferKind.Split, 2, false, 201)] // A private output and a change output: 57.5 are a penalty for the maker.
	public void MiningFeeOfTheTaker(OfferKind kind, int outputCount, bool allPrivate, decimal expectedVBytes)
	{
		Assert.Equal(expectedVBytes, Settlement.TakerVBytes(kind, outputCount, allPrivate));

		// In sats, at 2 sats for a virtual byte.
		Assert.Equal(Money.Satoshis(expectedVBytes * 2), Settlement.TakerFee(kind, outputCount, allPrivate, offerFeeRate: FeeRate, FeeRate));

		// A coinjoin that pays 10 sat/vB where the maker posted 2: the maker pays its own virtual bytes at 2, and
		// the penalty that it is paid is counted at 2 as well. Everything else the taker pays at 10.
		var higher = new FeeRate(10m);
		var makerFee = Settlement.MakerFee(kind, allPrivate, offerFeeRate: FeeRate);
		var penalty = Settlement.Penalty(kind, allPrivate, offerFeeRate: FeeRate);
		var takerFee = Settlement.TakerFee(kind, outputCount, allPrivate, offerFeeRate: FeeRate, higher);
		var ownVBytes = Settlement.MakerVBytes(kind, allPrivate);
		var penaltyVBytes = Settlement.PenaltyVBytes(kind, allPrivate);
		Assert.Equal(Money.Satoshis(ownVBytes * 2), makerFee);
		Assert.Equal(Money.Satoshis(penaltyVBytes * 2), penalty);
		Assert.Equal(Money.Satoshis(((expectedVBytes - penaltyVBytes) * 10) + (penaltyVBytes * 2) + (ownVBytes * 8)), takerFee);
	}

	/// <summary>
	/// A maker posts a fee rate with its offer. What it is owed is counted at that rate and at no other: the fee rate
	/// of the coinjoin is no part of it. In a coinjoin that pays more, the taker pays the rest of the mining fee.
	/// </summary>
	[Fact]
	public void MakerIsSettledAtTheFeeRateItPosted()
	{
		var posted = new FeeRate(2m);
		CoinjoinInput[] unmatched = [Input(1m, 0, matched: false)];
		CoinjoinInput[] matched = [Input(1m, 5)];

		// Entry: the 57.5 vB of the input at 2 sat/vB (115 sats) and 10 points at 40 sats.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 400),
			Settlement.MakerEntitlement(OfferKind.Entry, unmatched, [Output(1m, 10)], Buy, Sell, posted));

		// Exit: the 43 vB of one output at 2 sat/vB (86 sats) and 3 points.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(86 + 120),
			Settlement.MakerEntitlement(OfferKind.Exit, matched, [Output(0.3m, 8), Output(0.7m, 8)], Buy, Sell, posted));

		// With a change output neither of them pays a mining fee.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(240),
			Settlement.MakerEntitlement(OfferKind.Entry, unmatched, [Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)], Buy, Sell, posted));
		Assert.Equal(
			Money.Coins(1m),
			Settlement.MakerEntitlement(OfferKind.Exit, matched, [Output(0.3m, 8), Output(0.7m, 0, isPrivate: false)], Buy, Sell, posted));

		// Merge and Split makers pay no mining fee.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(3 * 40),
			Settlement.MakerEntitlement(OfferKind.Split, matched, [Output(1m, 8)], Buy, Sell, posted));
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(3 * 40),
			Settlement.MakerEntitlement(OfferKind.Merge, [Input(0.5m, 5), Input(0.5m, 5)], [Output(1m, 8)], Buy, Sell, posted));

		// A Split maker that is left with a change output is paid the penalty of 57.5 vB at the rate it posted (115 sats),
		// and here 3 of its 5 points at 90 sats. A maker that posted more is paid more.
		CoinjoinOutput[] withChange = [Output(0.2m, 10), Output(0.8m, 0, isPrivate: false)];
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(115 + 270),
			Settlement.MakerEntitlement(OfferKind.Split, matched, withChange, Buy, Sell, posted));
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(575 + 270),
			Settlement.MakerEntitlement(OfferKind.Split, matched, withChange, Buy, Sell, new FeeRate(10m)));

		foreach (var paid in new[] { 2m, 2.001m, 3m, 10m, 500m })
		{
			var feeRate = new FeeRate(paid);

			// Entry with one private output: of its 100.5 vB at the rate of the coinjoin the maker pays 115 sats.
			Assert.Equal(
				Settlement.Fee(100.5m, feeRate) - Money.Satoshis(115),
				Settlement.TakerFee(OfferKind.Entry, 1, allPrivate: true, posted, feeRate));

			// Exit with two private outputs: of its 143.5 vB the maker pays 86 sats.
			Assert.Equal(
				Settlement.Fee(143.5m, feeRate) - Money.Satoshis(86),
				Settlement.TakerFee(OfferKind.Exit, 2, allPrivate: true, posted, feeRate));

			// Merge: the taker pays all the 158 vB.
			Assert.Equal(Settlement.Fee(158m, feeRate), Settlement.TakerFee(OfferKind.Merge, 1, allPrivate: true, posted, feeRate));

			// Split with a change output: the taker pays all the 143.5 vB at the rate of the coinjoin, and the penalty
			// of 115 sats, which stays what it is whatever the coinjoin pays.
			Assert.Equal(
				Settlement.Fee(143.5m, feeRate) + Money.Satoshis(115),
				Settlement.TakerFee(OfferKind.Split, 2, allPrivate: false, posted, feeRate));
		}
	}

	/// <summary>
	/// The penalty for the change output of a Split maker: 57.5 vB at the fee rate the maker posted, rounded up
	/// to the whole sat. No other kind of offer has one.
	/// </summary>
	[Theory]
	[InlineData("0.1", 6)] // 5.75 sats.
	[InlineData("1", 58)] // 57.5 sats.
	[InlineData("1.5", 87)] // 86.25 sats.
	[InlineData("2", 115)]
	[InlineData("2.001", 116)] // 115.0575 sats.
	[InlineData("40", 2300)]
	public void PenaltyOfASplitMaker(string postedFeeRate, long expectedSats)
	{
		var posted = FeeRateOf(postedFeeRate);
		Assert.Equal(Money.Satoshis(expectedSats), Settlement.Penalty(OfferKind.Split, allPrivate: false, posted));
		Assert.Equal(Money.Zero, Settlement.Penalty(OfferKind.Split, allPrivate: true, posted));

		foreach (var kind in new[] { OfferKind.Entry, OfferKind.Exit, OfferKind.Merge })
		{
			Assert.Equal(Money.Zero, Settlement.Penalty(kind, allPrivate: false, posted));
		}

		// It is about what the maker pays to bring the change output into the pool again as an Entry offer at that rate.
		var entryFee = Settlement.MakerFee(OfferKind.Entry, allPrivate: true, posted);
		Assert.InRange((Settlement.Penalty(OfferKind.Split, allPrivate: false, posted) - entryFee).Satoshi, 0, 1);
	}

	/// <summary>Half a virtual byte does not make the maker pay more than the rate it posted: its part is rounded down.</summary>
	[Theory]
	[InlineData(OfferKind.Entry, "0.1", 5)] // 57.5 vB at the lowest rate there is: 5.75 sats.
	[InlineData(OfferKind.Entry, "1", 57)] // 57.5 vB at 1 sat/vB.
	[InlineData(OfferKind.Entry, "1.5", 86)] // 86.25 sats.
	[InlineData(OfferKind.Entry, "3", 172)] // 172.5 sats.
	[InlineData(OfferKind.Entry, "2.999", 172)] // 172.4425 sats.
	[InlineData(OfferKind.Entry, "3.479", 200)] // 200.0425 sats.
	[InlineData(OfferKind.Entry, "3.478", 199)] // 199.985 sats.
	[InlineData(OfferKind.Exit, "0.1", 4)] // 4.3 sats.
	[InlineData(OfferKind.Exit, "1", 43)]
	[InlineData(OfferKind.Exit, "1.5", 64)] // 64.5 sats.
	[InlineData(OfferKind.Exit, "1.999", 85)] // 85.957 sats.
	[InlineData(OfferKind.Exit, "2.001", 86)] // 86.043 sats.
	[InlineData(OfferKind.Merge, "7", 0)]
	[InlineData(OfferKind.Split, "7", 0)]
	public void MiningFeeOfTheMakerInSats(OfferKind kind, string postedFeeRate, long expectedSats)
	{
		var posted = FeeRateOf(postedFeeRate);
		var fee = Settlement.MakerFee(kind, allPrivate: true, posted);
		Assert.Equal(Money.Satoshis(expectedSats), fee);
		Assert.True(fee.Satoshi <= Settlement.MakerVBytes(kind, allPrivate: true) * posted.SatoshiPerByte);
		Assert.Equal(Money.Zero, Settlement.MakerFee(kind, allPrivate: false, posted));

		// What the maker does not pay of its own virtual bytes, the taker pays: here for one input and two outputs
		// at 20 sat/vB, 143.5 vB or 158 vB for the two inputs and the output of a Merge offer.
		var feeRate = new FeeRate(20m);
		var outputCount = kind == OfferKind.Merge ? 1 : 2;
		Assert.Equal(
			Money.Satoshis(kind == OfferKind.Merge ? 3160 : 2870) - fee,
			Settlement.TakerFee(kind, outputCount, allPrivate: true, posted, feeRate));
	}

	[Fact]
	public void FeeRatesThatCanBePosted()
	{
		// From 0.1 sat/vB, the lowest that nodes relay, to 10,000.
		Assert.True(MakerSettings.IsValidFeeRate(0.1m));
		Assert.True(MakerSettings.IsValidFeeRate(0.101m));
		Assert.True(MakerSettings.IsValidFeeRate(0.5m));
		Assert.True(MakerSettings.IsValidFeeRate(1m));
		Assert.True(MakerSettings.IsValidFeeRate(1.001m));
		Assert.True(MakerSettings.IsValidFeeRate(2.50m));
		Assert.True(MakerSettings.IsValidFeeRate(10_000m));

		// Below what an offer can name, above what any coinjoin pays, and finer than a fee rate is counted.
		Assert.False(MakerSettings.IsValidFeeRate(0.099m));
		Assert.False(MakerSettings.IsValidFeeRate(0m));
		Assert.False(MakerSettings.IsValidFeeRate(-2m));
		Assert.False(MakerSettings.IsValidFeeRate(10_000.001m));
		Assert.False(MakerSettings.IsValidFeeRate(1.0005m));
		Assert.False(MakerSettings.IsValidFeeRate(0.1005m));

		// A wallet posts 1 sat/vB unless its owner says otherwise.
		Assert.Equal(1m, MakerSettings.Default.FeeRate);

		// The text of a fee rate in a listing and in a request.
		Assert.Equal(new FeeRate(2.5m), CoinjoinMessages.TryParseFeeRate("2.5"));
		Assert.Equal(new FeeRate(2m), CoinjoinMessages.TryParseFeeRate("2.000"));
		Assert.Equal(new FeeRate(0.1m), CoinjoinMessages.TryParseFeeRate("0.1"));
		Assert.Equal("0.1", CoinjoinMessages.FeeRateToString(new FeeRate(0.1m)));
		Assert.Equal("2.5", CoinjoinMessages.FeeRateToString(new FeeRate(2.5m)));
		Assert.Equal("12.345", CoinjoinMessages.FeeRateToString(new FeeRate(12.345m)));
		foreach (var text in new[] { "", "abc", "-2", "+2", " 2", "2e1", "2,5", "0.09", "1.0005", "10001" })
		{
			Assert.Null(CoinjoinMessages.TryParseFeeRate(text));
		}
	}

	[Fact]
	public void MiningFeeOfTheMaker()
	{
		// An Entry maker pays for its input, an Exit maker for one output. Both get that back with a change output.
		Assert.Equal(57.5m, Settlement.MakerVBytes(OfferKind.Entry, allPrivate: true));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Entry, allPrivate: false));
		Assert.Equal(43m, Settlement.MakerVBytes(OfferKind.Exit, allPrivate: true));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Exit, allPrivate: false));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Merge, allPrivate: true));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Split, allPrivate: true));

		// Only a Split maker is paid a penalty.
		Assert.Equal(57.5m, Settlement.PenaltyVBytes(OfferKind.Split, allPrivate: false));
		Assert.Equal(0m, Settlement.PenaltyVBytes(OfferKind.Split, allPrivate: true));
		Assert.Equal(0m, Settlement.PenaltyVBytes(OfferKind.Entry, allPrivate: false));
		Assert.Equal(0m, Settlement.PenaltyVBytes(OfferKind.Exit, allPrivate: false));
	}

	[Fact]
	public void TransactionSize()
	{
		// 4 inputs and 6 outputs: 10.5 + 4 * 57.5 + 6 * 43 = 498.5. A node counts the half as a whole virtual byte,
		// so that is what is paid for: the transaction then pays the fee rate by the measure of a node too.
		Assert.Equal(499m, Settlement.TransactionVBytes(4, 6));
		Assert.Equal(Money.Satoshis(998), Settlement.TransactionFee(4, 6, FeeRate));

		// An odd number of inputs makes whole virtual bytes: 10.5 + 3 * 57.5 + 4 * 43.
		Assert.Equal(355m, Settlement.TransactionVBytes(3, 4));

		// From 253 inputs or outputs on, their number takes 2 bytes more: 10.5 + 252 * 100.5 = 25,336.5,
		// and 14.5 + 253 * 100.5 = 25,441.
		Assert.Equal(25_337m, Settlement.TransactionVBytes(252, 252));
		Assert.Equal(25_441m, Settlement.TransactionVBytes(253, 253));
	}

	[Fact]
	public void PointsAreWeightedByValue()
	{
		// 0.6 BTC with 10 matches and 0.4 BTC with 50 matches: 26 points across the balance.
		Assert.Equal(26m, Settlement.WeightedPoints([(Money.Coins(0.6m), 10m), (Money.Coins(0.4m), 50m)]));
		Assert.Equal(26m, Settlement.ContributedPoints([Input(0.6m, 10), Input(0.4m, 50)]));
		Assert.Equal(26m, Settlement.ReceivedPoints([Output(0.6m, 10), Output(0.4m, 50)]));

		// A change output carries nothing and counts by its value all the same.
		Assert.Equal(6m, Settlement.ReceivedPoints([Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)]));
		Assert.Equal(0m, Settlement.WeightedPoints([]));
	}

	[Fact]
	public void PointsArePaidAtTheRatesOfTheMaker()
	{
		// A maker that gains points pays its buying rate, whatever its kind of offer.
		foreach (var kind in System.Enum.GetValues<OfferKind>())
		{
			Assert.Equal(Money.Satoshis(-140), Settlement.PointsPayment(kind, contributed: 1.5m, received: 5m, Buy, Sell));
			Assert.Equal(Money.Zero, Settlement.PointsPayment(kind, 5m, 5m, Buy, Sell));
		}

		// A maker that loses points is paid its selling rate in a Merge or Split offer. Entry and Exit offers have none.
		Assert.Equal(Money.Satoshis(234), Settlement.PointsPayment(OfferKind.Merge, contributed: 7.6m, received: 5m, Buy, Sell));
		Assert.Equal(Money.Satoshis(234), Settlement.PointsPayment(OfferKind.Split, 7.6m, 5m, Buy, Sell));
		Assert.Equal(Money.Zero, Settlement.PointsPayment(OfferKind.Entry, 7.6m, 5m, Buy, Sell));
		Assert.Equal(Money.Zero, Settlement.PointsPayment(OfferKind.Exit, 7.6m, 5m, Buy, Sell));

		// Parts of a sat are not paid.
		Assert.Equal(Money.Satoshis(-13), Settlement.PointsPayment(OfferKind.Split, 0m, 1m / 3, Buy, Sell));
		Assert.Equal(Money.Satoshis(29), Settlement.PointsPayment(OfferKind.Split, 1m / 3, 0m, Buy, Sell));
	}

	/// <summary>
	/// Makers name their prices in virtual bytes of mining fee for a point. A price is counted at the fee rate that
	/// the maker posted with its offer, so it follows the fee rate by itself.
	/// </summary>
	[Theory]
	[InlineData("0.061", "1", 696, 42)] // All the points a coinjoin can give cost less than the 43 vB of an output.
	[InlineData("0.061", "0.1", 696, 4)]
	[InlineData("0.061", "2", 696, 84)]
	[InlineData("0.144", "1", 696, 100)]
	[InlineData("0.144", "0.1", 696, 10)]
	[InlineData("0.144", "2.5", 696, 250)]
	[InlineData("20", "2", 26, 1040)] // The 26 points of the examples at 40 sats.
	[InlineData("0.061", "1", 16, 0)] // Parts of a sat are not paid: these are 0.976 sats.
	[InlineData("0.061", "1", 17, 1)]
	[InlineData("0", "50", 696, 0)]
	public void PriceOfPointsFollowsTheFeeRateOfTheOffer(string rate, string offerFeeRate, int points, long expectedSats)
	{
		var price = Settlement.PointPrice(decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture), FeeRateOf(offerFeeRate));

		Assert.Equal(Money.Satoshis(expectedSats), Settlement.PointsValue(points, price));
		Assert.Equal(Money.Satoshis(-expectedSats), Settlement.PointsPayment(OfferKind.Entry, contributed: 0, received: points, price, sellPrice: 0));
		Assert.Equal(Money.Satoshis(expectedSats), Settlement.PointsPayment(OfferKind.Split, contributed: points, received: 0, buyPrice: 0, price));
	}

	/// <summary>
	/// The same rates in offers of different fee rates: what a maker pays for points differs with the fee rate it posted,
	/// like its part of the mining fee. What the coinjoin pays is no part of it.
	/// </summary>
	[Fact]
	public void MakerThatPostsAHigherFeeRatePaysMoreForAPoint()
	{
		CoinjoinInput[] coin = [Input(1m, 0, matched: false)];
		CoinjoinOutput[] outputs = [Output(1m, 100)];

		Money Paid(decimal feeRate)
		{
			var posted = new FeeRate(feeRate);
			return Money.Coins(1m) - Settlement.MakerEntitlement(
				OfferKind.Entry, coin, outputs, Settlement.PointPrice(0.5m, posted), Settlement.PointPrice(1m, posted), posted);
		}

		// 100 points at 0.5 vB are 50 vB, and the input of the maker is 57.5 vB.
		Assert.Equal(Money.Satoshis(57 + 50), Paid(1m));
		Assert.Equal(Money.Satoshis(115 + 100), Paid(2m));
		Assert.Equal(Money.Satoshis(5 + 5), Paid(0.1m));
	}

	/// <summary>
	/// Why a wallet pays and asks what it does unless its owner says otherwise: no number of makers makes a point
	/// worth faking, and a point that its owner made alone is not worth selling.
	/// </summary>
	[Fact]
	public void DefaultRatesMakeNoPointWorthFaking()
	{
		// The cheapest a taker can add to a coinjoin is an output of its own, and every maker with its amount pays for
		// the point it adds: at the most all the other outputs that count.
		var payers = AnonymityPoints.MaxScore - 1;
		Assert.True(payers * MakerSettings.DefaultBuyRate < Settlement.OutputVBytes);
		Assert.False(payers * (MakerSettings.DefaultBuyRate + 0.001m) < Settlement.OutputVBytes);

		// A coin that its owner gave points alone was an output first, and then an input and an output.
		var aloneVBytes = Settlement.OutputVBytes + Settlement.InputVBytes + Settlement.OutputVBytes;
		Assert.True(AnonymityPoints.MaxScore * MakerSettings.DefaultSellRate < aloneVBytes);
		Assert.Equal(2 * MakerSettings.DefaultBuyRate, MakerSettings.DefaultSellRate);

		Assert.Equal(MakerSettings.DefaultBuyRate, MakerSettings.Default.BuyRate);
		Assert.Equal(MakerSettings.DefaultSellRate, MakerSettings.Default.SellRate);
		Assert.True(MakerSettings.IsValidRate(MakerSettings.DefaultBuyRate));
		Assert.True(MakerSettings.IsValidRate(MakerSettings.DefaultSellRate));

		// In sats: at the fee rate the wallet posts.
		Assert.Equal(0.061m, MakerSettings.Default.BuyPrice);
		Assert.Equal(0.305m, (MakerSettings.Default with { FeeRate = 2.5m }).SellPrice);
	}

	/// <summary>A price for points is a number of virtual bytes from 0 up, with up to 3 decimals.</summary>
	[Theory]
	[InlineData("0", true)]
	[InlineData("0.001", true)]
	[InlineData("0.061", true)]
	[InlineData("25", true)]
	[InlineData("10000", true)]
	[InlineData("0.0001", false)] // More than 3 decimals.
	[InlineData("10000.001", false)]
	[InlineData("-1", false)]
	[InlineData("1e3", false)]
	[InlineData("1,5", false)]
	[InlineData(" 1", false)]
	[InlineData("", false)]
	public void RatesThatCanBePosted(string text, bool expected)
	{
		var rate = CoinjoinMessages.TryParseRate(text);

		Assert.Equal(expected, rate is not null);
		if (rate is { } valid)
		{
			Assert.True(MakerSettings.IsValidRate(valid));
			Assert.Equal(text, CoinjoinMessages.RateToString(valid));
		}

		// Zeros that say nothing are not written.
		Assert.Equal("0.061", CoinjoinMessages.RateToString(0.0610m));
		Assert.Equal(0.061m, CoinjoinMessages.TryParseRate("0.0610"));
	}

	[Fact]
	public void EntryMaker()
	{
		CoinjoinInput[] coin = [Input(1m, 0, matched: false)];

		// Two private outputs: the maker pays the 57.5 vB of its input (115 sats) and 26 points at 40 sats.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 1040),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(0.6m, 10), Output(0.4m, 50)], Buy, Sell, offerFeeRate: FeeRate));

		// One private output for all of it.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 400),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(1m, 10)], Buy, Sell, offerFeeRate: FeeRate));

		// A private output and a change output: the cost of the input is given back, and only 6 points were gained.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(240),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)], Buy, Sell, offerFeeRate: FeeRate));
	}

	[Fact]
	public void ExitMaker()
	{
		CoinjoinInput[] coin = [Input(1m, 5)];

		// The payment and the change are both private: the maker pays the 43 vB of one output (86 sats)
		// and the 3 points it gains.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(86 + 120),
			Settlement.MakerEntitlement(OfferKind.Exit, coin, [Output(0.3m, 8), Output(0.7m, 8)], Buy, Sell, offerFeeRate: FeeRate));

		// One of the two is not private: the cost of the output is given back. The maker lost points and an Exit offer
		// has no price for that.
		Assert.Equal(
			Money.Coins(1m),
			Settlement.MakerEntitlement(OfferKind.Exit, coin, [Output(0.3m, 8), Output(0.7m, 0, isPrivate: false)], Buy, Sell, offerFeeRate: FeeRate));
	}

	[Fact]
	public void MergeMaker()
	{
		// The two coins bring 26 points across their value. The taker pays all the mining fees.
		CoinjoinInput[] coins = [Input(0.6m, 10), Input(0.4m, 50)];

		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(4 * 40),
			Settlement.MakerEntitlement(OfferKind.Merge, coins, [Output(1m, 30)], Buy, Sell, offerFeeRate: FeeRate));
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(6 * 90),
			Settlement.MakerEntitlement(OfferKind.Merge, coins, [Output(1m, 20)], Buy, Sell, offerFeeRate: FeeRate));
	}

	[Fact]
	public void SplitMaker()
	{
		CoinjoinInput[] coin = [Input(1m, 20)];

		// Two private outputs with 26 points across them: 6 points gained.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(6 * 40),
			Settlement.MakerEntitlement(OfferKind.Split, coin, [Output(0.6m, 10), Output(0.4m, 50)], Buy, Sell, offerFeeRate: FeeRate));

		// A private output and a change output: 14 points lost at 90 sats, and the penalty of 57.5 vB (115 sats).
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis((14 * 90) + 115),
			Settlement.MakerEntitlement(OfferKind.Split, coin, [Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)], Buy, Sell, offerFeeRate: FeeRate));
	}

	[Fact]
	public void OutputsAreDescribedByTheMatchesOfTheirAmounts()
	{
		Money[] all = [.. new[] { 5m, 5m, 5m, 3m, 3m, 2m, 2m }.Select(Money.Coins)];

		// One of three equal outputs, one of a pair, and an output whose only match is another output of the same owner.
		var own = Settlement.DescribeOutputs([Money.Coins(5m), Money.Coins(3m), Money.Coins(2m), Money.Coins(2m)], all, maximumScore: 10);
		Assert.Equal([3m, 1m, 1m, 1m], own.Select(x => x.Points));
		Assert.Equal([true, true, false, false], own.Select(x => x.IsPrivate));

		// The matched inputs of the coinjoin limit what an output carries. It stays private.
		var limited = Settlement.DescribeOutputs([Money.Coins(5m)], all, maximumScore: 2);
		Assert.Equal(2m, limited[0].Points);
		Assert.True(limited[0].IsPrivate);
	}

	/// <summary>A fee rate from its text, exactly as it is written: 2.999 as a floating point number is a little less.</summary>
	private static FeeRate FeeRateOf(string satoshiPerByte)
	{
		var feeRate = new FeeRate(decimal.Parse(satoshiPerByte, System.Globalization.CultureInfo.InvariantCulture));
		Assert.Equal(satoshiPerByte, CoinjoinMessages.FeeRateToString(feeRate));
		return feeRate;
	}

	private static uint _counter;

	private static CoinjoinInput Input(decimal btc, decimal points, bool matched = true) =>
		new(new OutPoint(new uint256(77_000 + System.Threading.Interlocked.Increment(ref _counter)), 0), Money.Coins(btc), matched ? 1 : 0, points);

	private static CoinjoinOutput Output(decimal btc, decimal points, bool isPrivate = true) =>
		new(Money.Coins(btc), points, isPrivate);
}
