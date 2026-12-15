using System.Linq;
using NBitcoin;
using BlackHole.JoinMarket;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

/// <summary>The rules of the five kinds of offers: who pays which mining fee, and what points cost.</summary>
public class SettlementTests
{
	private static readonly FeeRate FeeRate = new(2m);

	/// <summary>
	/// What the maker of the examples pays and asks for the first point of a coin: 20 and 45 virtual bytes, which are
	/// 40 and 90 sats at the fee rate of 2 sat/vB.
	/// </summary>
	private static readonly decimal Buy = Settlement.PointPrice(20m, FeeRate);

	private static readonly decimal Sell = Settlement.PointPrice(45m, FeeRate);

	/// <summary>
	/// What the taker pays for a maker, in virtual bytes of mining fee, when the coinjoin pays the fee rate of the offer.
	/// </summary>
	[Theory]
	[InlineData(OfferKind.Entry, 1, true, 43)] // One private output: the maker pays the 57.5 of its input.
	[InlineData(OfferKind.Entry, 2, true, 86)] // Two private outputs.
	[InlineData(OfferKind.Entry, 2, false, 143.5)] // A private output and a change output: the maker gets its 57.5 back.
	[InlineData(OfferKind.Exit, 2, true, 57.5)] // A payment and a change: the maker pays the 86 of them, the taker the input.
	[InlineData(OfferKind.Merge, 1, true, 158)] // Two inputs and one private output.
	[InlineData(OfferKind.Split, 1, true, 100.5)] // One private output.
	[InlineData(OfferKind.Split, 2, true, 143.5)] // Two private outputs.
	[InlineData(OfferKind.Split, 2, false, 201)] // A private output and a change output: 57.5 are a penalty for the maker.
	[InlineData(OfferKind.Clone, 1, true, 100.5)] // One input and one private output.
	public void MiningFeeOfTheTaker(OfferKind kind, int outputCount, bool allPrivate, decimal expectedVBytes)
	{
		Assert.Equal(expectedVBytes, Settlement.TakerVBytes(kind, outputCount, allPrivate));

		// In sats, at 2 sats for a virtual byte.
		Assert.Equal(Money.Satoshis(expectedVBytes * 2), Settlement.TakerFee(kind, outputCount, allPrivate, offerFeeRate: FeeRate, FeeRate));

		// A coinjoin that pays 10 sat/vB where the maker posted 2: the maker pays its own virtual bytes at 2, and
		// the penalty that it is paid is counted at 2 as well. Everything else the taker pays at 10.
		var higher = new FeeRate(10m);
		var makerFee = Settlement.MakerFee(kind, outputCount, allPrivate, offerFeeRate: FeeRate);
		var penalty = Settlement.Penalty(kind, allPrivate, offerFeeRate: FeeRate);
		var takerFee = Settlement.TakerFee(kind, outputCount, allPrivate, offerFeeRate: FeeRate, higher);
		var ownVBytes = Settlement.MakerVBytes(kind, outputCount, allPrivate);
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

		// Entry: the 57.5 vB of its input at 2 sat/vB (115 sats), and 10 points, which count 2.929 at 40 sats.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 117),
			Settlement.MakerEntitlement(OfferKind.Entry, unmatched, [Output(1m, 10)], Buy, Sell, posted));

		// Exit: the 86 vB of its two outputs at 2 sat/vB (172 sats), and the points from 5 to 8, which count 0.435.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(172 + 17),
			Settlement.MakerEntitlement(OfferKind.Exit, matched, [Output(0.3m, 8), Output(0.7m, 8)], Buy, Sell, posted));

		// An Entry maker that is left with a change output pays no mining fee. An Exit maker is never left with one:
		// it does not sign unless every output it has is private.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(70),
			Settlement.MakerEntitlement(OfferKind.Entry, unmatched, [Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)], Buy, Sell, posted));

		// Merge, Split and Clone makers pay no mining fee.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(17),
			Settlement.MakerEntitlement(OfferKind.Split, matched, [Output(1m, 8)], Buy, Sell, posted));
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(17),
			Settlement.MakerEntitlement(OfferKind.Clone, matched, [Output(1m, 8)], Buy, Sell, posted));
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(17),
			Settlement.MakerEntitlement(OfferKind.Merge, [Input(0.5m, 5), Input(0.5m, 5)], [Output(1m, 8)], Buy, Sell, posted));

		// A Split maker that is left with a change output is paid the penalty of 57.5 vB at the rate it posted (115 sats),
		// and here the points it lost at 90 sats: it came with 5, which count 2.283, and a fifth of its coin has 10,
		// which count 0.586 across the coin. A maker that posted more is paid a higher penalty.
		CoinjoinOutput[] withChange = [Output(0.2m, 10), Output(0.8m, 0, isPrivate: false)];
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(115 + 152),
			Settlement.MakerEntitlement(OfferKind.Split, matched, withChange, Buy, Sell, posted));
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(575 + 152),
			Settlement.MakerEntitlement(OfferKind.Split, matched, withChange, Buy, Sell, new FeeRate(10m)));

		foreach (var paid in new[] { 2m, 2.001m, 3m, 10m, 500m })
		{
			var feeRate = new FeeRate(paid);

			// Entry with one private output: of its 100.5 vB at the rate of the coinjoin the maker pays 115 sats.
			Assert.Equal(
				Settlement.Fee(100.5m, feeRate) - Money.Satoshis(115),
				Settlement.TakerFee(OfferKind.Entry, 1, allPrivate: true, posted, feeRate));

			// Exit with a private payment and a private change: of its 143.5 vB the maker pays 172 sats.
			Assert.Equal(
				Settlement.Fee(143.5m, feeRate) - Money.Satoshis(172),
				Settlement.TakerFee(OfferKind.Exit, 2, allPrivate: true, posted, feeRate));

			// Merge: the taker pays all the 158 vB. Clone: all the 100.5 vB.
			Assert.Equal(Settlement.Fee(158m, feeRate), Settlement.TakerFee(OfferKind.Merge, 1, allPrivate: true, posted, feeRate));
			Assert.Equal(Settlement.Fee(100.5m, feeRate), Settlement.TakerFee(OfferKind.Clone, 1, allPrivate: true, posted, feeRate));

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
		Assert.Equal(Settlement.Fee(Settlement.InputVBytes, posted), Settlement.Penalty(OfferKind.Split, allPrivate: false, posted));
		Assert.Equal(Money.Zero, Settlement.Penalty(OfferKind.Split, allPrivate: true, posted));

		foreach (var kind in new[] { OfferKind.Entry, OfferKind.Exit, OfferKind.Merge, OfferKind.Clone })
		{
			Assert.Equal(Money.Zero, Settlement.Penalty(kind, allPrivate: false, posted));
		}

		// It is about what the maker pays to bring the change output into the pool again as an Entry offer at that rate.
		var entryFee = Settlement.MakerFee(OfferKind.Entry, 1, allPrivate: true, posted);
		Assert.InRange((Settlement.Penalty(OfferKind.Split, allPrivate: false, posted) - entryFee).Satoshi, 0, 1);
	}

	/// <summary>A part of a sat does not make the maker pay more than the rate it posted: its part is rounded down.</summary>
	[Theory]
	[InlineData(OfferKind.Entry, 1, "0.1", 5)] // 57.5 vB at the lowest rate there is: 5.75 sats.
	[InlineData(OfferKind.Entry, 1, "1", 57)] // 57.5 vB at 1 sat/vB.
	[InlineData(OfferKind.Entry, 2, "1", 57)] // With two private outputs the maker pays its input all the same.
	[InlineData(OfferKind.Entry, 1, "1.5", 86)] // 86.25 sats.
	[InlineData(OfferKind.Entry, 2, "3", 172)] // 172.5 sats.
	[InlineData(OfferKind.Entry, 1, "2.999", 172)] // 172.4425 sats.
	[InlineData(OfferKind.Entry, 1, "3.479", 200)] // 200.0425 sats.
	[InlineData(OfferKind.Entry, 1, "3.478", 199)] // 199.985 sats.
	[InlineData(OfferKind.Exit, 2, "0.1", 8)] // 86 vB for the payment and the change: 8.6 sats.
	[InlineData(OfferKind.Exit, 2, "1", 86)]
	[InlineData(OfferKind.Exit, 2, "1.5", 129)]
	[InlineData(OfferKind.Exit, 2, "1.999", 171)] // 171.914 sats.
	[InlineData(OfferKind.Exit, 2, "2.001", 172)] // 172.086 sats.
	[InlineData(OfferKind.Merge, 1, "7", 0)]
	[InlineData(OfferKind.Split, 2, "7", 0)]
	[InlineData(OfferKind.Clone, 1, "7", 0)]
	public void MiningFeeOfTheMakerInSats(OfferKind kind, int outputCount, string postedFeeRate, long expectedSats)
	{
		var posted = FeeRateOf(postedFeeRate);
		var fee = Settlement.MakerFee(kind, outputCount, allPrivate: true, posted);
		Assert.Equal(Money.Satoshis(expectedSats), fee);
		Assert.True(fee.Satoshi <= Settlement.MakerVBytes(kind, outputCount, allPrivate: true) * posted.SatoshiPerByte);

		// An Entry maker with a change output pays nothing. An Exit maker has no output without a match.
		if (kind != OfferKind.Exit)
		{
			Assert.Equal(Money.Zero, Settlement.MakerFee(kind, outputCount, allPrivate: false, posted));
		}

		// What the maker does not pay of its own virtual bytes, the taker pays: here at 20 sat/vB.
		var feeRate = new FeeRate(20m);
		var allVBytes = (Settlement.InputCount(kind) * Settlement.InputVBytes) + (outputCount * Settlement.OutputVBytes);
		Assert.Equal(
			Money.Satoshis(allVBytes * 20) - fee,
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
		// An Entry maker pays for its input, however many outputs it gets. It gets that back with a change output.
		Assert.Equal(57.5m, Settlement.MakerVBytes(OfferKind.Entry, 1, allPrivate: true));
		Assert.Equal(57.5m, Settlement.MakerVBytes(OfferKind.Entry, 2, allPrivate: true));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Entry, 2, allPrivate: false));

		// An Exit maker pays for its two outputs, the payment and the change. There is nothing it gets back:
		// every output it has must be private, as the one output of a Merge or Clone maker.
		Assert.Equal(86m, Settlement.MakerVBytes(OfferKind.Exit, 2, allPrivate: true));
		Assert.Equal((2, 2), (Settlement.MinOutputCount(OfferKind.Exit), Settlement.MaxOutputCount(OfferKind.Exit)));
		Assert.True(Settlement.NeedsEveryOutputPrivate(OfferKind.Exit));
		Assert.True(Settlement.NeedsEveryOutputPrivate(OfferKind.Merge));
		Assert.True(Settlement.NeedsEveryOutputPrivate(OfferKind.Clone));
		Assert.False(Settlement.NeedsEveryOutputPrivate(OfferKind.Entry));
		Assert.False(Settlement.NeedsEveryOutputPrivate(OfferKind.Split));

		// Merge, Split and Clone makers pay none of the mining fee. A Merge maker brings two coins and a Clone maker one,
		// and each has one output.
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Merge, 1, allPrivate: true));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Split, 1, allPrivate: true));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Split, 2, allPrivate: true));
		Assert.Equal(0m, Settlement.MakerVBytes(OfferKind.Clone, 1, allPrivate: true));
		Assert.Equal((1, 1, 1), (Settlement.InputCount(OfferKind.Clone), Settlement.MinOutputCount(OfferKind.Clone), Settlement.MaxOutputCount(OfferKind.Clone)));
		Assert.Equal((2, 1, 1), (Settlement.InputCount(OfferKind.Merge), Settlement.MinOutputCount(OfferKind.Merge), Settlement.MaxOutputCount(OfferKind.Merge)));

		// Every maker but an Entry maker asks a price for the points it loses. The coin of an Entry maker has none to lose.
		Assert.Equal(
			[OfferKind.Exit, OfferKind.Merge, OfferKind.Split, OfferKind.Clone],
			System.Enum.GetValues<OfferKind>().Where(Settlement.HasSellRate));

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

	/// <summary>
	/// What points cost: the first point of a coin its whole price, the second half of it, the third a third.
	/// So a point that somebody adds to a large coinjoin costs every maker little, and the first matches of a coin count most.
	/// </summary>
	[Fact]
	public void EachFurtherPointOfACoinCostsLess()
	{
		Assert.Equal(0m, Settlement.PricedPoints(0));
		Assert.Equal(1m, Settlement.PricedPoints(1));
		Assert.Equal(1.5m, Settlement.PricedPoints(2));
		Assert.Equal(1m + 0.5m + (1m / 3), Settlement.PricedPoints(3));
		Assert.Equal(2.928968m, decimal.Round(Settlement.PricedPoints(10), 6));
		Assert.Equal(4.499205m, decimal.Round(Settlement.PricedPoints(50), 6));
		Assert.Equal(5.187378m, decimal.Round(Settlement.PricedPoints(100), 6));

		// All the points a coin can carry count 7.123 and not 696. More than that no coin carries.
		Assert.Equal(7.123284m, decimal.Round(Settlement.PricedPoints(AnonymityPoints.MaxScore), 6));
		Assert.Equal(Settlement.PricedPoints(AnonymityPoints.MaxScore), Settlement.PricedPoints(AnonymityPoints.MaxScore + 5));
		Assert.Equal(0m, Settlement.PricedPoints(-1));

		// The k-th point counts 1/k.
		for (var k = 1; k <= AnonymityPoints.MaxScore; k++)
		{
			Assert.Equal(decimal.Round(1m / k, 20), decimal.Round(Settlement.PricedPoints(k) - Settlement.PricedPoints(k - 1), 20));
		}

		// A part of a point is a part of what the next point costs.
		Assert.Equal(1.5m + (0.5m / 3), Settlement.PricedPoints(2.5m));

		// Across a balance every coin counts by its value, as for the points themselves: 0.6 BTC with 10 points
		// and 0.4 BTC with 50 points count 0.6 * 2.929 + 0.4 * 4.499.
		Assert.Equal(3.557063m, decimal.Round(Settlement.PricedPoints([(Money.Coins(0.6m), 10m), (Money.Coins(0.4m), 50m)]), 6));
		Assert.Equal(3.557063m, decimal.Round(Settlement.PricedContributedPoints([Input(0.6m, 10), Input(0.4m, 50)]), 6));
		Assert.Equal(3.557063m, decimal.Round(Settlement.PricedReceivedPoints([Output(0.6m, 10), Output(0.4m, 50)]), 6));

		// That is less than 20 points on the whole balance count, though 26 points across the balance are more than 20.
		Assert.True(Settlement.PricedPoints(20) > Settlement.PricedPoints([(Money.Coins(0.6m), 10m), (Money.Coins(0.4m), 50m)]));
	}

	[Fact]
	public void PointsArePaidAtThePricesOfTheMaker()
	{
		// A maker that gains points pays its buying price, whatever its kind of offer. The points are counted
		// as they are paid for: from 1 point to 3 is 0.833.
		var one = Settlement.PricedPoints(1);
		var three = Settlement.PricedPoints(3);
		foreach (var kind in System.Enum.GetValues<OfferKind>())
		{
			Assert.Equal(Money.Satoshis(-33), Settlement.PointsPayment(kind, one, three, Buy, Sell));
			Assert.Equal(Money.Satoshis(-140), Settlement.PointsPayment(kind, pricedContributed: 1.5m, pricedReceived: 5m, Buy, Sell));
			Assert.Equal(Money.Zero, Settlement.PointsPayment(kind, 5m, 5m, Buy, Sell));
		}

		// A maker that loses points is paid its selling price, in every kind of offer but Entry: from 4 points to 1
		// is 1.083, which at 90 sats is 97.5 sats.
		var four = Settlement.PricedPoints(4);
		Assert.Equal(Money.Satoshis(97), Settlement.PointsPayment(OfferKind.Exit, four, one, Buy, Sell));
		Assert.Equal(Money.Satoshis(97), Settlement.PointsPayment(OfferKind.Merge, four, one, Buy, Sell));
		Assert.Equal(Money.Satoshis(97), Settlement.PointsPayment(OfferKind.Split, four, one, Buy, Sell));
		Assert.Equal(Money.Satoshis(97), Settlement.PointsPayment(OfferKind.Clone, four, one, Buy, Sell));
		Assert.Equal(Money.Satoshis(234), Settlement.PointsPayment(OfferKind.Split, pricedContributed: 7.6m, pricedReceived: 5m, Buy, Sell));
		Assert.Equal(Money.Zero, Settlement.PointsPayment(OfferKind.Entry, four, one, Buy, Sell));

		// Parts of a sat are not paid.
		Assert.Equal(Money.Satoshis(-13), Settlement.PointsPayment(OfferKind.Split, 0m, 1m / 3, Buy, Sell));
		Assert.Equal(Money.Satoshis(29), Settlement.PointsPayment(OfferKind.Split, 1m / 3, 0m, Buy, Sell));
	}

	/// <summary>
	/// Makers name their prices in virtual bytes of mining fee for the first point of a coin. A price is counted
	/// at the fee rate that the maker posted with its offer, so it follows the fee rate by itself.
	/// </summary>
	[Theory]
	[InlineData("7", "1", 1, 7)] // The first point.
	[InlineData("7", "1", 3, 12)] // 12.83 sats.
	[InlineData("7", "1", 10, 20)] // 20.5 sats.
	[InlineData("7", "1", 100, 36)]
	[InlineData("7", "1", 696, 49)] // All the points a coin can carry: 49.86 sats.
	[InlineData("7", "0.1", 696, 4)]
	[InlineData("7", "2", 696, 99)]
	[InlineData("14", "1", 696, 99)]
	[InlineData("14", "2.5", 696, 249)]
	[InlineData("20", "2", 10, 117)] // 10 points at 40 sats for the first: 117.16 sats.
	[InlineData("0.061", "1", 696, 0)] // Parts of a sat are not paid: these are 0.43 sats.
	[InlineData("0", "50", 696, 0)]
	public void PriceOfPointsFollowsTheFeeRateOfTheOffer(string rate, string offerFeeRate, int points, long expectedSats)
	{
		var price = Settlement.PointPrice(decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture), FeeRateOf(offerFeeRate));
		var priced = Settlement.PricedPoints(points);

		Assert.Equal(Money.Satoshis(expectedSats), Settlement.PointsValue(priced, price));
		Assert.Equal(Money.Satoshis(-expectedSats), Settlement.PointsPayment(OfferKind.Entry, pricedContributed: 0, priced, price, sellPrice: 0));
		Assert.Equal(Money.Satoshis(expectedSats), Settlement.PointsPayment(OfferKind.Split, priced, pricedReceived: 0, buyPrice: 0, price));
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
				OfferKind.Entry, coin, outputs, Settlement.PointPrice(10m, posted), Settlement.PointPrice(20m, posted), posted);
		}

		// 100 points count 5.187, which at 10 vB for the first is 51.87 vB, and the input of the maker is 57.5 vB.
		Assert.Equal(Money.Satoshis(57 + 51), Paid(1m));
		Assert.Equal(Money.Satoshis(115 + 103), Paid(2m));
		Assert.Equal(Money.Satoshis(5 + 5), Paid(0.1m));
	}

	/// <summary>
	/// Why a wallet pays and asks what it does unless its owner says otherwise.
	/// </summary>
	[Fact]
	public void DefaultRates()
	{
		var allPoints = Settlement.PricedPoints(AnonymityPoints.MaxScore);

		// What points cost that somebody makes alone: an input weighs the matches it had, so one coin with 696 matches is
		// enough to give 696 equal outputs all their points. Each of them then costs little more than its 43 vB.
		Assert.Equal(AnonymityPoints.MaxScore, AnonymityPoints.MaximumScore([AnonymityPoints.MaxScore]));
		var madeAlone = Settlement.TransactionVBytes(2, AnonymityPoints.MaxScore) / AnonymityPoints.MaxScore;
		Assert.InRange(madeAlone, Settlement.OutputVBytes, Settlement.OutputVBytes + 0.2m);

		// Selling: all the points a coin can carry sell for a little less than that, so points that were made alone
		// are not worth selling.
		Assert.True(allPoints * MakerSettings.DefaultSellRate < Settlement.OutputVBytes);
		Assert.False(allPoints * (MakerSettings.DefaultSellRate + 1) < madeAlone);

		// Buying: half of that. All the points a coin can carry cost it half of what its output costs.
		Assert.Equal(2 * MakerSettings.DefaultBuyRate, MakerSettings.DefaultSellRate);
		Assert.True(allPoints * MakerSettings.DefaultBuyRate < Settlement.OutputVBytes / 2);

		// A second output of the taker's own with an amount is never worth its 43 vB, however many makers have the amount:
		// the makers of the group pay less than one price for it together.
		for (var makers = 1; makers + 2 <= AnonymityPoints.MaxScore; makers++)
		{
			var before = Settlement.PricedPoints(AnonymityPoints.GroupScore(makers + 1));
			var after = Settlement.PricedPoints(AnonymityPoints.GroupScore(makers + 2));
			Assert.True(makers * MakerSettings.DefaultBuyRate * (after - before) < MakerSettings.DefaultBuyRate);
		}

		Assert.True(MakerSettings.DefaultBuyRate < Settlement.OutputVBytes);

		Assert.Equal(MakerSettings.DefaultBuyRate, MakerSettings.Default.BuyRate);
		Assert.Equal(MakerSettings.DefaultSellRate, MakerSettings.Default.SellRate);
		Assert.True(MakerSettings.IsValidRate(MakerSettings.DefaultBuyRate));
		Assert.True(MakerSettings.IsValidRate(MakerSettings.DefaultSellRate));

		// In sats: at the fee rate the wallet posts.
		Assert.Equal(3m, MakerSettings.Default.BuyPrice);
		Assert.Equal(15m, (MakerSettings.Default with { FeeRate = 2.5m }).SellPrice);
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

		// Two private outputs: the maker pays the 57.5 vB of its input (115 sats), and for 10 points on 0.6 of its coin
		// and 50 on 0.4 of it, which count 3.557 at 40 sats.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 142),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(0.6m, 10), Output(0.4m, 50)], Buy, Sell, offerFeeRate: FeeRate));

		// One private output for all of it: 10 points count 2.929.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 117),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(1m, 10)], Buy, Sell, offerFeeRate: FeeRate));

		// A private output and a change output: the cost of the input is given back, and only 0.6 of the coin gained points.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(70),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)], Buy, Sell, offerFeeRate: FeeRate));
	}

	[Fact]
	public void ExitMaker()
	{
		CoinjoinInput[] coin = [Input(1m, 5)];

		// The payment and the change are both private: the maker pays the 86 vB of the two (172 sats)
		// and for the points from 5 to 8, which count 0.435.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(172 + 17),
			Settlement.MakerEntitlement(OfferKind.Exit, coin, [Output(0.3m, 8), Output(0.7m, 8)], Buy, Sell, offerFeeRate: FeeRate));

		// Fewer points on the two than the coin had: the 5 points of the coin count 2.283, and 3 points on 0.3 of it
		// with 1 point on the rest count 1.25. The 1.033 lost are paid to the maker at 90 sats.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(172) + Money.Satoshis(93),
			Settlement.MakerEntitlement(OfferKind.Exit, coin, [Output(0.3m, 3), Output(0.7m, 1)], Buy, Sell, offerFeeRate: FeeRate));

		// Points that a coin gathered pay for its way out: with a coin of 696 points that leaves in two pairs, the maker sells
		// 6.123 times its price for the first point. At 14 vB that is 85.7 vB, and the two outputs cost it 86.
		var sellAt14 = Settlement.PointPrice(14m, FeeRate);
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(172) + Money.Satoshis(171),
			Settlement.MakerEntitlement(OfferKind.Exit, [Input(1m, 696)], [Output(0.3m, 1), Output(0.7m, 1)], Buy, sellAt14, offerFeeRate: FeeRate));
	}

	[Fact]
	public void CloneMaker()
	{
		// A coin with 5 points comes back as one output. The taker pays all the mining fees.
		CoinjoinInput[] coin = [Input(1m, 5)];

		// 8 points on it: the points from 5 to 8 count 0.435 and are paid for at 40 sats.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(17),
			Settlement.MakerEntitlement(OfferKind.Clone, coin, [Output(1m, 8)], Buy, Sell, offerFeeRate: FeeRate));

		// 3 points on it: the fourth and the fifth point are lost, which count 0.45 and are paid to the maker at 90 sats.
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(40),
			Settlement.MakerEntitlement(OfferKind.Clone, coin, [Output(1m, 3)], Buy, Sell, offerFeeRate: FeeRate));

		// As many points as it had: the coin comes back as it was.
		Assert.Equal(
			Money.Coins(1m),
			Settlement.MakerEntitlement(OfferKind.Clone, coin, [Output(1m, 5)], Buy, Sell, offerFeeRate: FeeRate));

		// The fee rate that the maker posted is no part of it but for its prices.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(17),
			Settlement.MakerEntitlement(OfferKind.Clone, coin, [Output(1m, 8)], Buy, Sell, offerFeeRate: new FeeRate(50m)));
		Assert.False(Settlement.IsSettledAtOwnFeeRate(OfferKind.Clone));
	}

	[Fact]
	public void MergeMaker()
	{
		// The two coins bring 26 points across their value, which count 3.557. The taker pays all the mining fees.
		CoinjoinInput[] coins = [Input(0.6m, 10), Input(0.4m, 50)];

		// 30 points on the one output count 3.995: the maker gained.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(17),
			Settlement.MakerEntitlement(OfferKind.Merge, coins, [Output(1m, 30)], Buy, Sell, offerFeeRate: FeeRate));

		// 20 points on the whole balance count 3.598, which is still a little more than it came with: 1.6 sats to pay.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(1),
			Settlement.MakerEntitlement(OfferKind.Merge, coins, [Output(1m, 20)], Buy, Sell, offerFeeRate: FeeRate));

		// 10 points count 2.929: the maker lost 0.628 and is paid for it at 90 sats.
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(56),
			Settlement.MakerEntitlement(OfferKind.Merge, coins, [Output(1m, 10)], Buy, Sell, offerFeeRate: FeeRate));
	}

	[Fact]
	public void SplitMaker()
	{
		// 20 points on the coin count 3.598.
		CoinjoinInput[] coin = [Input(1m, 20)];

		// Two private outputs with 30 and 50 points count 4.197: the maker gained 0.599.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(23),
			Settlement.MakerEntitlement(OfferKind.Split, coin, [Output(0.6m, 30), Output(0.4m, 50)], Buy, Sell, offerFeeRate: FeeRate));

		// With 10 and 50 points they count 3.557, a little less than the coin came with: the maker is paid 3 sats.
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(3),
			Settlement.MakerEntitlement(OfferKind.Split, coin, [Output(0.6m, 10), Output(0.4m, 50)], Buy, Sell, offerFeeRate: FeeRate));

		// A private output and a change output: 1.84 lost at 90 sats, and the penalty of 57.5 vB (115 sats).
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(165 + 115),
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

		// What the inputs of the coinjoin weigh together limits what an output carries. It stays private.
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
