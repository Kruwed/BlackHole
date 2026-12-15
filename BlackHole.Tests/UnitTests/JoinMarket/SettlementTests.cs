using System.Linq;
using NBitcoin;
using BlackHole.JoinMarket;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

/// <summary>The rules of the four kinds of offers: who pays which mining fee, and what points cost.</summary>
public class SettlementTests
{
	private static readonly FeeRate FeeRate = new(2m);
	private static readonly Money Buy = Money.Satoshis(40);
	private static readonly Money Sell = Money.Satoshis(90);

	/// <summary>What the taker pays for a maker, in virtual bytes of mining fee.</summary>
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
		// 4 inputs and 6 outputs: 10.5 + 4 * 57.5 + 6 * 43.
		Assert.Equal(498.5m, Settlement.TransactionVBytes(4, 6));
		Assert.Equal(Money.Satoshis(997), Settlement.TransactionFee(4, 6, FeeRate));

		// From 253 inputs or outputs on, their number takes 2 bytes more.
		Assert.Equal(Settlement.TransactionVBytes(252, 252) + 57.5m + 43m + 4m, Settlement.TransactionVBytes(253, 253));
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

	[Fact]
	public void EntryMaker()
	{
		CoinjoinInput[] coin = [Input(1m, 0, matched: false)];

		// Two private outputs: the maker pays the 57.5 vB of its input (115 sats) and 26 points at 40 sats.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 1040),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(0.6m, 10), Output(0.4m, 50)], Buy, Sell, FeeRate));

		// One private output for all of it.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(115 + 400),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(1m, 10)], Buy, Sell, FeeRate));

		// A private output and a change output: the cost of the input is given back, and only 6 points were gained.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(240),
			Settlement.MakerEntitlement(OfferKind.Entry, coin, [Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)], Buy, Sell, FeeRate));
	}

	[Fact]
	public void ExitMaker()
	{
		CoinjoinInput[] coin = [Input(1m, 5)];

		// The payment and the change are both private: the maker pays the 43 vB of one output (86 sats)
		// and the 3 points it gains.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(86 + 120),
			Settlement.MakerEntitlement(OfferKind.Exit, coin, [Output(0.3m, 8), Output(0.7m, 8)], Buy, Sell, FeeRate));

		// One of the two is not private: the cost of the output is given back. The maker lost points and an Exit offer
		// has no price for that.
		Assert.Equal(
			Money.Coins(1m),
			Settlement.MakerEntitlement(OfferKind.Exit, coin, [Output(0.3m, 8), Output(0.7m, 0, isPrivate: false)], Buy, Sell, FeeRate));
	}

	[Fact]
	public void MergeMaker()
	{
		// The two coins bring 26 points across their value. The taker pays all the mining fees.
		CoinjoinInput[] coins = [Input(0.6m, 10), Input(0.4m, 50)];

		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(4 * 40),
			Settlement.MakerEntitlement(OfferKind.Merge, coins, [Output(1m, 30)], Buy, Sell, FeeRate));
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis(6 * 90),
			Settlement.MakerEntitlement(OfferKind.Merge, coins, [Output(1m, 20)], Buy, Sell, FeeRate));
	}

	[Fact]
	public void SplitMaker()
	{
		CoinjoinInput[] coin = [Input(1m, 20)];

		// Two private outputs with 26 points across them: 6 points gained.
		Assert.Equal(
			Money.Coins(1m) - Money.Satoshis(6 * 40),
			Settlement.MakerEntitlement(OfferKind.Split, coin, [Output(0.6m, 10), Output(0.4m, 50)], Buy, Sell, FeeRate));

		// A private output and a change output: 14 points lost at 90 sats, and the penalty of 57.5 vB (115 sats).
		Assert.Equal(
			Money.Coins(1m) + Money.Satoshis((14 * 90) + 115),
			Settlement.MakerEntitlement(OfferKind.Split, coin, [Output(0.6m, 10), Output(0.4m, 0, isPrivate: false)], Buy, Sell, FeeRate));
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

	private static uint _counter;

	private static CoinjoinInput Input(decimal btc, decimal points, bool matched = true) =>
		new(new OutPoint(new uint256(77_000 + System.Threading.Interlocked.Increment(ref _counter)), 0), Money.Coins(btc), matched ? 1 : 0, points);

	private static CoinjoinOutput Output(decimal btc, decimal points, bool isPrivate = true) =>
		new(Money.Coins(btc), points, isPrivate);
}
