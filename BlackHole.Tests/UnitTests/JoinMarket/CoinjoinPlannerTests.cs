using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NBitcoin;
using BlackHole.Crypto.Randomness;
using BlackHole.JoinMarket;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

public class CoinjoinPlannerTests(ITestOutputHelper output)
{
	private static readonly FeeRate FeeRate = new(2m);

	[Fact]
	public void SmallTakerWithThreeSplitMakers()
	{
		// The taker has less than every maker, so the amount it keeps is the amount everyone gets one output of.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(0.1m, matched: false, points: 0));
		var makers = Enumerable.Range(1, 3).Select(i => coins.Maker($"split{i}", OfferKind.Split, buy: 50, sell: 100, coins.Input(1m, matched: true, points: 5))).ToArray();
		CoinjoinParticipant[] participants = [taker, .. makers];

		var plan = CoinjoinPlanner.Plan(participants, FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// 4 inputs and 7 outputs: 541.5 vB, which a node counts as 542. The three coins had 5 matches each.
		Assert.Equal(15m, plan.MaximumScore);
		Assert.Equal(Money.Satoshis(1084), plan.MiningFee);

		// The whole coin of the taker comes back as one output with 4 of its amount.
		var own = Assert.Single(plan.Taker.Outputs);
		Assert.True(own.IsPrivate);
		Assert.Equal(4m, own.Points);
		Assert.Equal(Money.Satoshis(9_998_790), own.Amount);

		// Every maker gets that amount, with 4 points, and the rest of its coin, which the other makers match, with 3.
		// It came with 5 points, which count 2.283, and leaves with a tenth of its coin at 2.083 and the rest at 1.833:
		// it earns 0.425 * 100 sats, and the taker pays the mining fee of its input and both outputs.
		foreach (var maker in plan.Makers)
		{
			Assert.Equal([Money.Satoshis(9_998_790), Money.Satoshis(90_001_252)], maker.Outputs.Select(x => x.Amount));
			Assert.All(maker.Outputs, x => Assert.True(x.IsPrivate));
			Assert.Equal([4m, 3m], maker.Outputs.Select(x => x.Points));
			Assert.Equal(Money.Satoshis(42), maker.PointsPayment);
			Assert.Equal(Settlement.Fee(143.5m, FeeRate) + Money.Satoshis(42), CoinjoinPlanner.DirectCost(maker, FeeRate));
		}

		Assert.Equal(Money.Satoshis(-(1084 + (3 * 42))), plan.TakerBalance);

		// The same with coins that come from pairs. They weigh 1 each, 3 together, and that is the most an output carries,
		// also one of the 4 of the amount of the taker. Each maker goes from 1 point to 3 and pays 0.833 * 50 sats for that.
		var fromPairs = Enumerable.Range(1, 3).Select(i => coins.Maker($"split{i}", OfferKind.Split, buy: 50, sell: 100, coins.Input(1m, matched: true, points: 1))).ToArray();
		plan = CoinjoinPlanner.Plan([taker, .. fromPairs], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);
		Assert.Equal(3m, plan.MaximumScore);
		Assert.Equal((Money.Satoshis(9_999_039), 3m), (plan.Taker.Outputs[0].Amount, plan.Taker.Outputs[0].Points));
		foreach (var maker in plan.Makers)
		{
			Assert.Equal([Money.Satoshis(9_999_039), Money.Satoshis(90_000_920)], maker.Outputs.Select(x => x.Amount));
			Assert.Equal((3m, Money.Satoshis(-41)), (maker.ReceivedPoints, maker.PointsPayment));
		}

		Assert.Equal(Money.Satoshis(-(1084 - (3 * 41))), plan.TakerBalance);
	}

	[Fact]
	public void TakerMatchesTheOutputOfAMergeOffer()
	{
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(2m, matched: true, points: 3));
		var merge = coins.Maker("merge", OfferKind.Merge, buy: 40, sell: 90, coins.Input(0.6m, true, 10), coins.Input(0.4m, true, 50));

		var plan = CoinjoinPlanner.Plan([taker, merge], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// The maker brings 26 points across its two coins: 10 on 0.6 of its balance and 50 on 0.4 of it, which count
		// 3.557 as they are paid for. Its one output and the output of the taker are a pair, which is worth 1 point:
		// it is paid for 2.557 at 90 sats.
		var maker = Assert.Single(plan.Makers);
		Assert.Equal(26m, maker.ContributedPoints);
		Assert.Equal(1m, maker.ReceivedPoints);
		Assert.Equal(Money.Satoshis(230), maker.PointsPayment);
		var merged = Assert.Single(maker.Outputs);
		Assert.Equal(Money.Coins(1m) + Money.Satoshis(230), merged.Amount);
		Assert.True(merged.IsPrivate);

		// The taker pays the 158 vB of the maker and its own 154 vB, and the points.
		Assert.Contains(plan.Taker.Outputs, x => x.Amount == merged.Amount && x.IsPrivate);
		Assert.Equal(Money.Satoshis(624), plan.MiningFee);
		Assert.Equal(Settlement.Fee(158m, FeeRate) + Money.Satoshis(230), CoinjoinPlanner.DirectCost(maker, FeeRate));
		Assert.Equal(Money.Satoshis(-(624 + 230)), plan.TakerBalance);
	}

	[Fact]
	public void TakerMatchesThePaymentAndTheChangeOfAnExitOffer()
	{
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: false, points: 0));
		var exit = coins.Maker("exit", OfferKind.Exit, buy: 40, sell: 90, paymentBtc: 0.2m, coins.Input(0.5m, true, 4));

		var plan = CoinjoinPlanner.Plan([taker, exit], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// The payment has its exact amount. Both outputs of the maker are private, so it pays the 86 vB of the two
		// itself (172 sats). It came with 4 points and leaves with 1 on both outputs: the three points lost count 1.083,
		// which at 90 sats is 97.5 sats that the maker is paid. The change takes both.
		var maker = Assert.Single(plan.Makers);
		Assert.Equal([Money.Coins(0.2m), Money.Coins(0.3m) - Money.Satoshis(172) + Money.Satoshis(97)], maker.Outputs.Select(x => x.Amount));
		Assert.All(maker.Outputs, x => Assert.True(x.IsPrivate));
		Assert.Equal(Money.Satoshis(97), maker.PointsPayment);
		Assert.Equal(Money.Satoshis(172), CoinjoinPlanner.MakerFee(maker));

		// The taker pays the 57.5 vB of the maker's input and the points, and 197 vB for its own input and 3 outputs,
		// and the half virtual byte that makes the 340.5 of the transaction a whole number, as nodes count.
		Assert.Equal(Settlement.Fee(57.5m, FeeRate) + Money.Satoshis(97), CoinjoinPlanner.DirectCost(maker, FeeRate));
		Assert.Equal(Money.Satoshis(682), plan.MiningFee);
		Assert.Equal(Money.Satoshis(-(682 - 172 + 97)), plan.TakerBalance);
	}

	[Theory]
	[InlineData("a", "b")]
	[InlineData("b", "a")]
	public void TwoExitOffersOfTheSameValueWithDifferentSellingPricesAreNotTheSameMaker(string cheapId, string dearId)
	{
		// Two Exit makers bring coins of the same value and the same 600 points for a payment of the same amount.
		// One asks 90 sats for the first point and the other 100,000, so the change of the one is about 0.3 BTC and
		// that of the other about 0.306. The taker has enough for a match of the smaller change only. The Split maker must get
		// the amount of the larger one, whichever of the two comes first.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(0.308m, matched: true, points: 1));
		var cheap = coins.Maker(cheapId, OfferKind.Exit, 50, 90, paymentBtc: 0.2m, coins.Input(0.5m, true, 600));
		var dear = coins.Maker(dearId, OfferKind.Exit, 50, 100_000, paymentBtc: 0.2m, coins.Input(0.5m, true, 600));
		var split = coins.Maker("split", OfferKind.Split, 50, 100, coins.Input(1m, true, 1));

		foreach (var participants in new CoinjoinParticipant[][] { [taker, cheap, dear, split], [taker, dear, split, cheap] })
		{
			var plan = CoinjoinPlanner.Plan(participants, FeeRate);
			Assert.NotNull(plan);
			Print(plan);
			coins.AssertEveryMakerSigns(plan, FeeRate);

			var dearChange = plan.Makers.Single(x => x.Participant.Id == dearId).Outputs[1].Amount;
			Assert.InRange(dearChange, Money.Coins(0.305m), Money.Coins(0.307m));
			Assert.Contains(plan.Makers.Single(x => x.Participant.Id == "split").Outputs, x => x.Amount == dearChange);
			Assert.Contains(plan.Taker.Outputs, x => x.Amount == plan.Makers.Single(x => x.Participant.Id == cheapId).Outputs[1].Amount);
		}
	}

	[Fact]
	public void ACoinWithManyMatchesLetsEveryOutputCarryMore()
	{
		// Five makers enter the pool and pay 500 sats for the first point of a coin. The coin of the taker comes from a pair:
		// it weighs 1, so without another matched input none of the six equal outputs carries more than 1 point.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(3m, true, 1));
		var entries = Enumerable.Range(1, 5).Select(i => coins.Maker($"entry{i}", OfferKind.Entry, 500, 0, coins.Input(0.3m, false, 0))).ToArray();
		var without = CoinjoinPlanner.Plan([taker, .. entries], FeeRate);
		Assert.NotNull(without);
		Print(without);
		coins.AssertEveryMakerSigns(without, FeeRate);
		Assert.Equal(1m, without.MaximumScore);
		Assert.All(without.Makers, x => Assert.Equal((1m, Money.Satoshis(-500)), (x.ReceivedPoints, x.PointsPayment)));

		// A maker pays 0.4 BTC from a coin that had 50 matches. The coin weighs 50, so now the six equal outputs carry 6 points
		// each, which count 2.45: every one of the five makers pays 1,225 sats.
		var exit = coins.Maker("exit", OfferKind.Exit, 40, 90, paymentBtc: 0.4m, coins.Input(1m, true, 50));
		var plan = CoinjoinPlanner.PlanBest([taker, .. entries, exit], FeeRate, dropCostly: true, out var leftOut);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);
		Assert.Equal(51m, plan.MaximumScore);
		Assert.All(plan.Makers.Where(x => x.Participant.Kind == OfferKind.Entry), x => Assert.Equal((6m, Money.Satoshis(-1225)), (x.ReceivedPoints, x.PointsPayment)));

		// The Exit maker leaves with 1 point on both outputs. The 49 points lost count 3.499, which at 90 sats is 314 sats.
		// That and the mining fee for it are less than the 3,625 sats more that the taker has from the others, so a taker
		// that chooses keeps the Exit maker.
		Assert.Empty(leftOut);
		Assert.Equal(Money.Satoshis(314), plan.Makers.Single(x => x.Participant.Id == "exit").PointsPayment);
		Assert.True(plan.TakerBalance > without.TakerBalance + Money.Satoshis(2_500));

		// A coin of a pair in the same offer raises the limit by 1 only.
		var light = exit with { Inputs = [coins.Input(1m, true, 1)] };
		var withLight = CoinjoinPlanner.Plan([taker, .. entries, light], FeeRate);
		Assert.NotNull(withLight);
		coins.AssertEveryMakerSigns(withLight, FeeRate);
		Assert.Equal(2m, withLight.MaximumScore);
		Assert.True(withLight.TakerBalance < plan.TakerBalance);
	}

	[Fact]
	public void TakerMatchesTheOutputOfACloneOffer()
	{
		// A matched coin that comes back as one output: a coin is mixed again, and there is no coin more for it.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: false, points: 0));
		var clone = coins.Maker("clone", OfferKind.Clone, buy: 40, sell: 90, coins.Input(0.5m, true, 4));

		var plan = CoinjoinPlanner.Plan([taker, clone], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// The maker pays none of the mining fee. Its coin came with 4 points and comes back in a pair, with 1 point:
		// the three points lost count 1.083, which at 90 sats is 97.5 sats that the maker is paid.
		var maker = Assert.Single(plan.Makers);
		var output = Assert.Single(maker.Outputs);
		Assert.Equal(Money.Coins(0.5m) + Money.Satoshis(97), output.Amount);
		Assert.True(output.IsPrivate);
		Assert.Equal(Money.Zero, CoinjoinPlanner.MakerFee(maker));
		Assert.Equal(Money.Satoshis(97), maker.PointsPayment);
		Assert.Equal(output.Amount, maker.Entitlement);

		// The taker pays the 100.5 vB of the maker's input and output, and matches the output with one of its own:
		// 2 inputs and 3 outputs are 254.5 vB, which a node counts as 255.
		Assert.Contains(plan.Taker.Outputs, x => x.Amount == output.Amount && x.IsPrivate);
		Assert.Equal(Settlement.Fee(100.5m, FeeRate) + Money.Satoshis(97), CoinjoinPlanner.DirectCost(maker, FeeRate));
		Assert.Equal(Money.Satoshis(510), plan.MiningFee);
		Assert.Equal(Money.Satoshis(-(510 + 97)), plan.TakerBalance);

		// The fee rate that the maker posted changes nothing of that: it pays no mining fee and gets no penalty.
		var cheap = CoinjoinPlanner.Plan([taker, clone with { OfferFeeRate = new FeeRate(0.5m) }], FeeRate);
		Assert.NotNull(cheap);
		coins.AssertEveryMakerSigns(cheap, FeeRate);
		Assert.Equal(plan.TakerBalance, cheap.TakerBalance);

		// A maker of a Clone offer signs only if its output has a match. A taker that cannot give it one cannot be served.
		var small = coins.Taker(coins.Input(0.25m, matched: false, points: 0));
		Assert.Null(CoinjoinPlanner.Plan([small, clone], FeeRate));
		Assert.Null(CoinjoinPlanner.PlanBest([small, clone], FeeRate, dropCostly: false, out _));
	}

	[Fact]
	public void CloneMakersThatGainPointsPayForThem()
	{
		// Two makers bring a coin of 0.5 BTC with 1 point each, and the taker has a matched coin: three matched inputs.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1));
		var first = coins.Maker("clone1", OfferKind.Clone, buy: 40, sell: 90, coins.Input(0.5m, true, 1));
		var second = coins.Maker("clone2", OfferKind.Clone, buy: 40, sell: 90, coins.Input(0.5m, true, 1));

		var plan = CoinjoinPlanner.Plan([taker, first, second], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// The outputs of the two makers and one of the taker are a group of three, so each carries 3 points.
		// From 1 point to 3 counts 0.833, which at 40 sats is 33.3 sats that each maker pays.
		var owed = Money.Coins(0.5m) - Money.Satoshis(33);
		Assert.Equal(3m, plan.MaximumScore);
		Assert.All(plan.Makers, maker =>
		{
			var output = Assert.Single(maker.Outputs);
			Assert.Equal((owed, 3m, true), (output.Amount, output.Points, output.IsPrivate));
			Assert.Equal(Money.Satoshis(-33), maker.PointsPayment);
			Assert.Equal(Money.Zero, CoinjoinPlanner.MakerFee(maker));
			Assert.Equal(Settlement.Fee(100.5m, FeeRate) - Money.Satoshis(33), CoinjoinPlanner.DirectCost(maker, FeeRate));
		});
		Assert.Contains(plan.Taker.Outputs, x => x.Amount == owed && x.Points == 3m);

		// 3 inputs and 4 outputs are 355 vB. The taker pays all of it and is paid 66 sats for the points.
		Assert.Equal(Money.Satoshis(710), plan.MiningFee);
		Assert.Equal(Money.Satoshis(-(710 - 66)), plan.TakerBalance);
	}

	[Fact]
	public void ExitMakerGetsAMatchForItsPaymentAndForItsChangeOrIsNotServed()
	{
		// The Exit offer with a payment and a change, posted at 0.5 sat/vB where the coinjoin pays 2.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: false, points: 0));
		var exit = coins.Maker("exit", OfferKind.Exit, buy: 40, sell: 90, paymentBtc: 0.2m, coins.Input(0.5m, true, 4)) with { OfferFeeRate = new FeeRate(0.5m) };

		var plan = CoinjoinPlanner.Plan([taker, exit], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// A maker of an Exit offer signs only if both its outputs are private. So the taker matches both, though the second
		// match costs it 86 sats of mining fee and this maker pays only 43 sats for its two outputs. For the points from
		// 4 to 1 the maker is paid 97 sats.
		var maker = Assert.Single(plan.Makers);
		Assert.Equal([Money.Coins(0.2m), Money.Coins(0.3m) + Money.Satoshis(97 - 43)], maker.Outputs.Select(x => x.Amount));
		Assert.All(maker.Outputs, x => Assert.True(x.IsPrivate));
		Assert.Equal(Money.Satoshis(43), CoinjoinPlanner.MakerFee(maker));
		Assert.Equal(3, plan.Taker.Outputs.Count);
		Assert.Equal(Money.Satoshis(-(682 - 43 + 97)), plan.TakerBalance);

		// A taker that can match the payment and not the change as well cannot be served by this maker at all.
		var small = coins.Taker(coins.Input(0.25m, matched: false, points: 0));
		Assert.Null(CoinjoinPlanner.Plan([small, exit], FeeRate));
		Assert.Null(CoinjoinPlanner.PlanBest([small, exit], FeeRate, dropCostly: false, out _));

		// With an Entry maker whose coin gives the change its match, it can.
		var entry = coins.Maker("entry", OfferKind.Entry, buy: 40, sell: 0, coins.Input(0.3m, false, 0));
		var together = CoinjoinPlanner.Plan([small, exit, entry], FeeRate);
		Assert.NotNull(together);
		Print(together);
		coins.AssertEveryMakerSigns(together, FeeRate);
		Assert.All(together.Makers.Single(x => x.Participant.Id == "exit").Outputs, x => Assert.True(x.IsPrivate));
	}

	[Fact]
	public void EntryMakersPayForTheirInputAndForTheirPoints()
	{
		// The taker brings the only matched input, and it comes from a pair: no output can carry more than 1 point.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(2m, matched: true, points: 1));
		var entry1 = coins.Maker("entry1", OfferKind.Entry, buy: 40, sell: 0, coins.Input(0.3m, false, 0));
		var entry2 = coins.Maker("entry2", OfferKind.Entry, buy: 60, sell: 0, coins.Input(0.3m, false, 0));

		var plan = CoinjoinPlanner.Plan([taker, entry1, entry2], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		Assert.Equal(1m, plan.MaximumScore);

		// The coins are of the same value, so both makers get the same amount, the taker too: one output each,
		// all private. Each maker pays the 57.5 vB of its input (115 sats) and its own price for the 1 point.
		Assert.All(plan.Makers, x => Assert.True(Assert.Single(x.Outputs).IsPrivate));
		Assert.Single(plan.Makers.Select(x => x.Outputs[0].Amount).Distinct());
		Assert.Equal(Money.Satoshis(-40), plan.Makers.Single(x => x.Participant.Id == "entry1").PointsPayment);
		Assert.Equal(Money.Satoshis(-60), plan.Makers.Single(x => x.Participant.Id == "entry2").PointsPayment);
		Assert.Equal(Money.Coins(0.3m) - Money.Satoshis(115 + 40), plan.Makers.Single(x => x.Participant.Id == "entry1").Entitlement);
		Assert.All(plan.Makers, x => Assert.Equal(Money.Satoshis(115), CoinjoinPlanner.MakerFee(x)));

		// The taker pays the 43 vB of the output of each of them.
		Assert.All(plan.Makers, x => Assert.Equal(Settlement.Fee(43m, FeeRate) + x.PointsPayment, CoinjoinPlanner.DirectCost(x, FeeRate)));

		// With a coin of the taker that had 3 matches, the three equal outputs carry 3 points each, which count 1.833.
		var heavier = coins.Taker(coins.Input(2m, matched: true, points: 1, equalOutputs: 3));
		plan = CoinjoinPlanner.Plan([heavier, entry1, entry2], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);
		Assert.Equal(3m, plan.MaximumScore);
		Assert.Equal(Money.Satoshis(-73), plan.Makers.Single(x => x.Participant.Id == "entry1").PointsPayment);
		Assert.Equal(Money.Satoshis(-110), plan.Makers.Single(x => x.Participant.Id == "entry2").PointsPayment);
	}

	[Fact]
	public void OneOfEveryKind()
	{
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(3m, matched: true, points: 1), coins.Input(0.7m, matched: false, points: 0));
		CoinjoinParticipant[] participants =
		[
			taker,
			coins.Maker("entry", OfferKind.Entry, 50, 0, coins.Input(0.25m, false, 0)),
			coins.Maker("exit", OfferKind.Exit, 50, 100, paymentBtc: 0.11m, coins.Input(0.4m, true, 2)),
			coins.Maker("merge", OfferKind.Merge, 50, 100, coins.Input(0.2m, true, 1), coins.Input(0.3m, true, 6)),
			coins.Maker("split", OfferKind.Split, 50, 100, coins.Input(0.9m, true, 8))
		];

		var plan = CoinjoinPlanner.Plan(participants, FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// What the matched inputs weigh: that of the taker 1, that of the Exit maker 3, those of the Merge maker 1 and 6,
		// and that of the Split maker 8.
		Assert.Equal(19m, plan.MaximumScore);
		Assert.Equal(4, plan.Makers.Count());
		Assert.True(plan.IsTakerPrivate);
	}

	[Fact]
	public void MakersThatCannotBeServedAreLeftOut()
	{
		// Nobody has an output as large as what the two coins of the Merge maker add up to.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1));
		var merge = coins.Maker("merge", OfferKind.Merge, 50, 100, coins.Input(3m, true, 1), coins.Input(2m, true, 1));
		var split = coins.Maker("split", OfferKind.Split, 50, 100, coins.Input(0.5m, true, 1));
		CoinjoinParticipant[] participants = [taker, merge, split];

		Assert.Null(CoinjoinPlanner.Plan(participants, FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, merge], FeeRate));

		var plan = CoinjoinPlanner.PlanBest(participants, FeeRate, dropCostly: false, out var leftOut);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);
		Assert.Equal([("merge", false)], leftOut);
		Assert.Equal("split", Assert.Single(plan.Makers).Participant.Id);

		// With nobody left there is no coinjoin.
		Assert.Null(CoinjoinPlanner.PlanBest([taker, merge], FeeRate, dropCostly: false, out _));
	}

	[Fact]
	public void TakerThatChoosesLeavesOutAMakerThatCostsMoreThanItBrings()
	{
		// One maker comes from a transaction with 600 matches, which count 6.97, and asks 100,000 sats for the first point
		// of a coin that loses points.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1), coins.Input(0.01m, matched: false, points: 0));
		var cheap = coins.Maker("cheap", OfferKind.Split, 50, 100, coins.Input(1m, true, 1));
		var dear = coins.Maker("dear", OfferKind.Split, 50, 100_000, coins.Input(1m, true, 600));
		CoinjoinParticipant[] participants = [taker, cheap, dear];

		// Asked for both, the taker takes both and pays.
		var both = CoinjoinPlanner.PlanBest(participants, FeeRate, dropCostly: false, out var none);
		Assert.NotNull(both);
		Print(both);
		coins.AssertEveryMakerSigns(both, FeeRate);
		Assert.Empty(none);
		Assert.True(both.TakerBalance < Money.Satoshis(-500_000));

		// Left to choose, it takes the one that is worth it.
		var chosen = CoinjoinPlanner.PlanBest(participants, FeeRate, dropCostly: true, out var leftOut);
		Assert.NotNull(chosen);
		Print(chosen);
		coins.AssertEveryMakerSigns(chosen, FeeRate);
		Assert.Equal([("dear", true)], leftOut);
		Assert.True(chosen.TakerBalance > Money.Satoshis(-2_000));
		Assert.True(chosen.Objective > both.Objective);
	}

	[Theory]
	[InlineData("a", "b")]
	[InlineData("b", "a")]
	public void TwoCoinsOfTheSameValueAreNotTheSameMaker(string cheapId, string dearId)
	{
		// Two makers bring coins of the same value, and one is owed far more than the other. Whichever of them
		// comes first, there is a plan, and it is the same one.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1), coins.Input(0.01m, matched: false, points: 0));
		var cheap = coins.Maker(cheapId, OfferKind.Split, 50, 100, coins.Input(1m, true, 1));
		var dear = coins.Maker(dearId, OfferKind.Split, 50, 100_000, coins.Input(1m, true, 600));

		foreach (var participants in new CoinjoinParticipant[][] { [taker, cheap, dear], [taker, dear, cheap] })
		{
			var plan = CoinjoinPlanner.Plan(participants, FeeRate);
			Assert.NotNull(plan);
			coins.AssertEveryMakerSigns(plan, FeeRate);
			// The one gains 2 points on its one point and pays 41 sats. The other is left with 3 points on most of its coin
			// and is paid 515,104 sats, and the penalty for its change output.
			Assert.Equal(Money.Satoshis(-516_090), plan.TakerBalance);
			Assert.Equal([Money.Satoshis(99_999_959)], plan.Makers.Single(x => x.Participant.Id == cheapId).Outputs.Select(x => x.Amount));
			Assert.Equal([Money.Satoshis(99_999_959), Money.Satoshis(515_260)], plan.Makers.Single(x => x.Participant.Id == dearId).Outputs.Select(x => x.Amount));
		}
	}

	[Theory]
	[InlineData(1, 57)] // 57.5 vB at 1 sat/vB, and no part of a sat more.
	[InlineData(3, 172)]
	[InlineData(5, 287)]
	public void MakerPaysTheFeeRateItPostedWhenTheCoinjoinPaysMore(int postedFeeRate, long ownFee)
	{
		// An Entry maker posted 1, 3 or 5 sat/vB. The coinjoin pays 5.
		var feeRate = new FeeRate(5m);
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(2m, matched: true, points: 2));
		var entry = coins.Maker("entry", OfferKind.Entry, buy: 40, sell: 0, coins.Input(0.3m, false, 0)) with { OfferFeeRate = new FeeRate((decimal)postedFeeRate) };

		var plan = CoinjoinPlanner.Plan([taker, entry], feeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, feeRate);

		// The maker gets one output that the taker matches: a pair, worth 1 point at 40 sats. For the 57.5 vB of its input
		// it pays the rate it posted.
		var maker = Assert.Single(plan.Makers);
		Assert.True(Assert.Single(maker.Outputs).IsPrivate);
		Assert.Equal(Money.Satoshis(-40), maker.PointsPayment);
		Assert.Equal(Money.Satoshis(ownFee), CoinjoinPlanner.MakerFee(maker));
		Assert.Equal(Money.Coins(0.3m) - Money.Satoshis(ownFee + 40), maker.Entitlement);
		Assert.Equal(maker.Entitlement, maker.Outputs[0].Amount);

		// The transaction of 2 inputs and 3 outputs pays 5 sat/vB whatever the maker posted: of the 100.5 vB of the maker,
		// the taker pays what the maker does not.
		Assert.Equal(Settlement.TransactionFee(2, 3, feeRate), plan.MiningFee);
		Assert.Equal(Settlement.Fee(100.5m, feeRate) - Money.Satoshis(ownFee), CoinjoinPlanner.TakerFee(maker, feeRate));
		Assert.Equal(-plan.MiningFee + Money.Satoshis(ownFee + 40), plan.TakerBalance);
	}

	[Theory]
	[InlineData(100, 6)] // 57.5 vB at 0.1 sat/vB, the lowest rate there is: 5.75 sats.
	[InlineData(1000, 58)]
	[InlineData(3000, 173)]
	[InlineData(5000, 288)]
	public void SplitMakerIsPaidThePenaltyAtTheFeeRateItPosted(int postedSatsPerKiloVByte, long penalty)
	{
		// The taker has less than the maker, so the maker gets one output of what the taker keeps and the rest as
		// a change output, which nobody can match. The coinjoin pays 5 sat/vB.
		var feeRate = new FeeRate(5m);
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(0.1m, matched: true, points: 1));
		var split = coins.Maker("split", OfferKind.Split, buy: 50, sell: 100, coins.Input(1m, true, 1)) with { OfferFeeRate = new FeeRate(Money.Satoshis(postedSatsPerKiloVByte)) };

		var plan = CoinjoinPlanner.Plan([taker, split], feeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, feeRate);

		var maker = Assert.Single(plan.Makers);
		Assert.Equal([true, false], maker.Outputs.Select(x => x.IsPrivate));
		Assert.Equal(Assert.Single(plan.Taker.Outputs).Amount, maker.Outputs[0].Amount);

		// The penalty is 57.5 vB at the rate the maker posted, whatever the coinjoin pays. The maker pays no mining fee.
		Assert.Equal(Money.Satoshis(penalty), CoinjoinPlanner.Penalty(maker));
		Assert.Equal(Money.Zero, CoinjoinPlanner.MakerFee(maker));
		Assert.Equal(Money.Coins(1m) + Money.Satoshis(penalty) + maker.PointsPayment, maker.Entitlement);
		Money received = maker.Outputs.Sum(x => x.Amount);
		Assert.Equal(maker.Entitlement, received);

		// The taker pays the 143.5 vB of the maker at the rate of the coinjoin, and the penalty.
		Assert.Equal(Settlement.Fee(143.5m, feeRate) + Money.Satoshis(penalty), CoinjoinPlanner.TakerFee(maker, feeRate));
		Assert.Equal(-plan.MiningFee - Money.Satoshis(penalty) - maker.PointsPayment, plan.TakerBalance);
	}

	[Fact]
	public void SplitMakerThatPostedLessThanTheCoinjoinPaysIsLeftWithAChangeOutput()
	{
		// The coinjoin pays 3 sat/vB. A Merge maker has one output of 0.6 BTC, which a Split maker with 1 BTC matches
		// with its first output. That leaves the Split maker a second output of 0.4 BTC, which only the taker can match.
		var feeRate = new FeeRate(3m);

		CoinjoinPlan PlanWith(decimal postedBySplitMaker, out ParticipantPlan splitMaker)
		{
			var coins = new TestCoins();
			var taker = coins.Taker(coins.Input(3m, matched: true, points: 1));
			// The Merge maker pays well for points, so the taker joins its amount with an output of its own: that makes three
			// of 0.6 BTC. The Split maker pays nothing for points, so that only mining fees decide about its second output.
			var split = coins.Maker("split", OfferKind.Split, buy: 0, sell: 100, coins.Input(1m, true, 1)) with { OfferFeeRate = new FeeRate(postedBySplitMaker) };
			var merge = coins.Maker("merge", OfferKind.Merge, buy: 500, sell: 600, coins.Input(0.35m, true, 1), coins.Input(0.25m, true, 1)) with { OfferFeeRate = new FeeRate(1m) };

			var plan = CoinjoinPlanner.Plan([taker, split, merge], feeRate);
			Assert.NotNull(plan);
			Print(plan);
			coins.AssertEveryMakerSigns(plan, feeRate);
			splitMaker = plan.Makers.Single(x => x.Participant.Id == "split");
			return plan;
		}

		// A maker that posted what the coinjoin pays: a change output would cost the taker 57.5 vB at 3 sat/vB (173 sats),
		// an output of its own that matches costs it 43 vB (129 sats). The taker matches, and both outputs are private.
		var matched = PlanWith(3m, out var whole);
		Assert.Equal([true, true], whole.Outputs.Select(x => x.IsPrivate));
		Assert.Equal(Money.Zero, CoinjoinPlanner.Penalty(whole));
		Assert.Contains(matched.Taker.Outputs, x => x.Amount == whole.Outputs[1].Amount);
		Assert.Equal(3, matched.Taker.Outputs.Count);

		// A maker that posted 1 sat/vB: the change output costs the taker 58 sats, less than the output that would match it.
		// The taker pays the penalty, and the second output of the maker has no match.
		var left = PlanWith(1m, out var withChange);
		Assert.Equal([true, false], withChange.Outputs.Select(x => x.IsPrivate));
		Assert.Equal(Money.Satoshis(58), CoinjoinPlanner.Penalty(withChange));
		Assert.Equal(2, left.Taker.Outputs.Count);
		Assert.True(left.TakerBalance > matched.TakerBalance);
	}

	[Fact]
	public void MakerThatPostedMoreThanTheCoinjoinPaysIsInNoPlan()
	{
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(2m, matched: true, points: 2));
		var low = coins.Maker("low", OfferKind.Split, 50, 100, coins.Input(0.5m, true, 1));
		var high = coins.Maker("high", OfferKind.Split, 50, 100, coins.Input(0.5m, true, 1)) with { OfferFeeRate = new FeeRate(2.001m) };

		// The coinjoin pays 2 sat/vB: the maker that posted 2.001 would refuse.
		Assert.NotNull(CoinjoinPlanner.Plan([taker, low], FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, high], FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, low, high], FeeRate));

		// A coinjoin that pays what it posted has it.
		var enough = new FeeRate(2.001m);
		var plan = CoinjoinPlanner.Plan([taker, low, high], enough);
		Assert.NotNull(plan);
		coins.AssertEveryMakerSigns(plan, enough);
		Assert.Equal(2, plan.Makers.Count());

		// A maker that posted no fee rate is no maker.
		Assert.Null(CoinjoinPlanner.Plan([taker, low with { OfferFeeRate = null }], FeeRate));
	}

	[Theory]
	[InlineData("a", "b")]
	[InlineData("b", "a")]
	public void TwoCoinsOfTheSameValueWithDifferentFeeRatesAreNotTheSameMaker(string lowId, string highId)
	{
		// Two Entry makers bring coins of the same value at the same price. One posted 1 sat/vB and the other 30.
		// In a coinjoin that pays 30 they are owed different amounts. Whichever of them comes first, the plan is the same.
		var feeRate = new FeeRate(30m);
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1), coins.Input(0.5m, matched: true, points: 1));
		var low = coins.Maker(lowId, OfferKind.Entry, 50, 0, coins.Input(0.4m, false, 0)) with { OfferFeeRate = new FeeRate(1m) };
		var high = coins.Maker(highId, OfferKind.Entry, 50, 0, coins.Input(0.4m, false, 0)) with { OfferFeeRate = feeRate };

		foreach (var participants in new CoinjoinParticipant[][] { [taker, low, high], [taker, high, low] })
		{
			var plan = CoinjoinPlanner.Plan(participants, feeRate);
			Assert.NotNull(plan);
			Print(plan);
			coins.AssertEveryMakerSigns(plan, feeRate);

			// The maker that posted 30 sat/vB pays for its input in full (1,725 sats) and 75 sats for 2 points, which count 1.5:
			// it gets one output. The other one gets an output of that amount and the rest as a change output, so it pays
			// no mining fee, and 74 sats for the 2 points on nearly all of its coin.
			var lowPlan = plan.Makers.Single(x => x.Participant.Id == lowId);
			var highPlan = plan.Makers.Single(x => x.Participant.Id == highId);
			Assert.Equal([Money.Satoshis(39_998_200)], highPlan.Outputs.Select(x => x.Amount));
			Assert.Equal([Money.Satoshis(39_998_200), Money.Satoshis(1_726)], lowPlan.Outputs.Select(x => x.Amount));
			Assert.Equal(Money.Satoshis(1725), CoinjoinPlanner.MakerFee(highPlan));
			Assert.Equal(Money.Zero, CoinjoinPlanner.MakerFee(lowPlan));
			Assert.Equal(Money.Satoshis(-75), highPlan.PointsPayment);
			Assert.Equal(Money.Satoshis(-74), lowPlan.PointsPayment);
			Assert.Equal(Money.Satoshis(-13_680 + 1725 + 75 + 74), plan.TakerBalance);
		}
	}

	[Fact]
	public void MakerThatIsOwedMoreThanTheTakerHasGetsTheAmountOfTheTaker()
	{
		// The maker comes with 600 points, which count 6.97, and asks 200,000 sats for the first point of a coin that loses
		// points. After paying for them the taker has less than the maker, so the maker gets one output of what the taker
		// keeps, and a change output.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1), coins.Input(0.01m, matched: false, points: 0));
		var dear = coins.Maker("dear", OfferKind.Split, 50, 200_000, coins.Input(1m, true, 600));

		var plan = CoinjoinPlanner.Plan([taker, dear], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		var own = Assert.Single(plan.Taker.Outputs);
		var maker = Assert.Single(plan.Makers);
		Assert.Equal(2, maker.Outputs.Count);
		Assert.Equal(own.Amount, maker.Outputs[0].Amount);
		Assert.True(maker.Outputs[0].IsPrivate);
		Assert.False(maker.Outputs[1].IsPrivate);

		// A pair is worth 1 point on 0.986 of what the maker gets: 5.989 are lost. And the penalty for the change output
		// is paid: 201 vB for the taker in all.
		Assert.Equal([Money.Satoshis(99_801_506), Money.Satoshis(1_396_364)], maker.Outputs.Select(x => x.Amount));
		Assert.Equal(Money.Satoshis(1_197_755), maker.PointsPayment);
		Assert.Equal(Settlement.Fee(201m, FeeRate) + maker.PointsPayment, CoinjoinPlanner.DirectCost(maker, FeeRate));
	}

	[Fact]
	public void MoreMakersThatGainPointsMakeTheTakerEarn()
	{
		// Six makers enter the pool and pay 500 sats for the first point of a coin. The taker and a Merge maker bring
		// the matched inputs, all of them from pairs, which weigh 1 each.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, true, 1), coins.Input(1m, true, 1), coins.Input(1m, true, 1));
		var entries = Enumerable.Range(1, 6).Select(i => coins.Maker($"entry{i}", OfferKind.Entry, 500, 0, coins.Input(0.4m, false, 0))).ToArray();
		var merge = coins.Maker("merge", OfferKind.Merge, 500, 600, coins.Input(0.25m, true, 1), coins.Input(0.15m, true, 1));
		CoinjoinParticipant[] participants = [taker, .. entries, merge];

		var plan = CoinjoinPlanner.PlanBest(participants, FeeRate, dropCostly: true, out var leftOut);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// Nobody is left out, and the points that the makers buy are worth more than the mining fees of the taker.
		Assert.Empty(leftOut);
		Assert.Equal(5m, plan.MaximumScore);
		Assert.True(plan.TakerBalance > Money.Zero);
		Assert.All(plan.Makers.Where(x => x.Participant.Kind == OfferKind.Entry), x => Assert.Equal(5m, x.ReceivedPoints));

		// 5 points count 2.283: at 500 sats for the first one that is 1,141 sats, and not 2,500.
		Assert.All(plan.Makers.Where(x => x.Participant.Kind == OfferKind.Entry), x => Assert.Equal(Money.Satoshis(-1141), x.PointsPayment));

		// Without the Merge maker there are only 3 matched inputs, so every output carries 3 points at most.
		var without = CoinjoinPlanner.Plan([taker, .. entries], FeeRate);
		Assert.NotNull(without);
		coins.AssertEveryMakerSigns(without, FeeRate);
		Assert.Equal(3m, without.MaximumScore);
		Assert.True(without.TakerBalance < plan.TakerBalance);
	}

	[Fact]
	public void NoPlanWithoutAMakerOrWithoutMoney()
	{
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(0.08m, false, 0));
		Assert.Null(CoinjoinPlanner.Plan([taker], FeeRate));

		// The taker cannot pay the mining fee.
		var poor = coins.Taker(coins.InputSats(400, false, 0));
		Assert.Null(CoinjoinPlanner.Plan([poor, coins.Maker("maker", OfferKind.Split, 40, 90, coins.Input(0.01m, true, 1))], FeeRate));

		// A participant that does not bring what its kind of offer says.
		Assert.Null(CoinjoinPlanner.Plan([taker, coins.Maker("merge", OfferKind.Merge, 40, 90, coins.Input(0.01m, true, 1))], FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, coins.Maker("exit", OfferKind.Exit, 40, 90, coins.Input(0.01m, true, 1))], FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, coins.Maker("clone", OfferKind.Clone, 40, 90, coins.Input(0.01m, true, 1), coins.Input(0.01m, true, 1))], FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, coins.Maker("clone", OfferKind.Clone, 40, 90, paymentBtc: 0.005m, coins.Input(0.01m, true, 1))], FeeRate));

		// An Exit offer has a payment and a change: a payment that is the whole coin, or that leaves less than
		// an output can hold, is none that can be planned.
		Assert.NotNull(CoinjoinPlanner.Plan([taker, coins.Maker("exit", OfferKind.Exit, 40, 90, paymentBtc: 0.004m, coins.Input(0.01m, true, 1))], FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, coins.Maker("exit", OfferKind.Exit, 40, 90, paymentBtc: 0.01m, coins.Input(0.01m, true, 1))], FeeRate));
		Assert.Null(CoinjoinPlanner.Plan([taker, coins.Maker("exit", OfferKind.Exit, 40, 90, paymentBtc: 0.00999999m, coins.Input(0.01m, true, 1))], FeeRate));
	}

	/// <summary>
	/// Coinjoins of random participants. Whatever the planner comes up with, every maker must find that the transaction
	/// gives it what its kind of offer needs and what it is owed, by the checks it makes before it signs.
	/// </summary>
	[Fact]
	public void EveryMakerSignsWhateverIsPlanned()
	{
		var random = new System.Random(20261214);
		var planned = 0;
		var tried = 0;
		var leftOutCount = 0;
		var watch = Stopwatch.StartNew();

		for (var i = 0; i < 400; i++)
		{
			var coins = new TestCoins();
			// Now and then a coinjoin pays less than 1 sat/vB.
			var feeRate = random.Next(5) == 0 ? new FeeRate(random.Next(100, 1000) / 1000m) : new FeeRate((decimal)random.Next(1, 60));

			// Amounts are often the same, as the coins of earlier coinjoins are.
			decimal[] denominations = [0.01m, 0.05m, 0.1m, 0.25m, 0.5m, 1m];
			decimal Amount() => random.Next(3) == 0
				? denominations[random.Next(denominations.Length)]
				: random.Next(100_000, 150_000_000) / 100_000_000m;

			// A matched coin carries all the matches it had, or fewer: the inputs of its transaction weighed less then.
			CoinjoinInput Matched(decimal btc)
			{
				var points = random.Next(4) == 0 ? random.Next(0, 300) : random.Next(0, 8);
				return coins.Input(btc, true, points, equalOutputs: random.Next(3) == 0 ? points + random.Next(3, 60) : null);
			}

			CoinjoinInput Unmatched(decimal btc) => coins.Input(btc, false, 0);

			// A maker posts the fee rate that the coinjoin pays, the lowest there is, or anything between.
			FeeRate Posted() => random.Next(3) switch
			{
				0 => feeRate,
				1 => new FeeRate(MakerSettings.LowestFeeRate),
				_ => new FeeRate(decimal.Round(MakerSettings.LowestFeeRate + ((decimal)random.NextDouble() * (feeRate.SatoshiPerByte - MakerSettings.LowestFeeRate)), 3))
			};

			var taker = coins.Taker([.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => random.Next(2) == 0 ? Matched(Amount() * random.Next(1, 4)) : Unmatched(Amount() * random.Next(1, 4)))]);
			var participants = new List<CoinjoinParticipant> { taker };
			var makerCount = random.Next(1, 7);
			for (var m = 0; m < makerCount; m++)
			{
				var buy = random.Next(0, 300);
				var sell = random.Next(0, 600);
				participants.Add(random.Next(5) switch
				{
					0 => coins.Maker($"entry{m}", OfferKind.Entry, buy, 0, Unmatched(Amount())),
					1 => coins.Maker($"split{m}", OfferKind.Split, buy, sell, Matched(Amount())),
					2 => coins.Maker($"merge{m}", OfferKind.Merge, buy, sell, Matched(Amount()), Matched(Amount())),
					3 => coins.Maker($"clone{m}", OfferKind.Clone, buy, sell, Matched(Amount())),
					_ => NewExit(m)
				} with { OfferFeeRate = Posted() });

				CoinjoinParticipant NewExit(int index)
				{
					var amount = Amount();
					var payment = decimal.Round(amount * random.Next(5, 95) / 100, 8);
					return coins.Maker($"exit{index}", OfferKind.Exit, buy, sell, paymentBtc: payment, Matched(amount));
				}
			}

			tried++;
			var plan = CoinjoinPlanner.PlanBest(participants, feeRate, dropCostly: random.Next(2) == 0, out var leftOut);
			if (plan is null)
			{
				continue;
			}

			planned++;
			leftOutCount += leftOut.Count;
			try
			{
				coins.AssertEveryMakerSigns(plan, feeRate);
				Assert.Equal(participants.Count - 1 - leftOut.Count, plan.Makers.Count());
			}
			catch
			{
				output.WriteLine($"Case {i} at {feeRate.SatoshiPerByte} sat/vB:");
				Print(plan);
				throw;
			}
		}

		output.WriteLine($"{planned} of {tried} random coinjoins were planned, {leftOutCount} makers were left out, in {watch.ElapsedMilliseconds} ms.");

		// The taker is often too small for what the makers bring, so not every case has a plan. Most have.
		Assert.True(planned > tried / 2);
	}

	/// <summary>A market with many offers: the plan is found in a time a person can wait for.</summary>
	[Fact]
	public void ManyMakers()
	{
		var random = new System.Random(7);
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(4m, true, 3), coins.Input(2.5m, true, 1), coins.Input(1m, false, 0));
		var participants = new List<CoinjoinParticipant> { taker };
		decimal[] denominations = [0.05m, 0.1m, 0.25m, 0.5m];
		for (var m = 0; m < 40; m++)
		{
			var amount = denominations[random.Next(denominations.Length)];
			participants.Add((m % 5) switch
			{
				0 => coins.Maker($"entry{m}", OfferKind.Entry, 60, 0, coins.Input(amount, false, 0)),
				1 => coins.Maker($"merge{m}", OfferKind.Merge, 60, 120, coins.Input(amount, true, random.Next(0, 10)), coins.Input(0.05m, true, random.Next(0, 10))),
				2 => coins.Maker($"exit{m}", OfferKind.Exit, 60, 120, paymentBtc: 0.02m, coins.Input(amount, true, random.Next(0, 10))),
				3 => coins.Maker($"clone{m}", OfferKind.Clone, 60, 120, coins.Input(amount, true, random.Next(0, 10))),
				_ => coins.Maker($"split{m}", OfferKind.Split, 60, 120, coins.Input(amount, true, random.Next(0, 10)))
			} with { OfferFeeRate = new FeeRate(m % 3 == 0 ? 1m : m % 3 == 1 ? 1.5m : 2m) });
		}

		var watch = Stopwatch.StartNew();
		var plan = CoinjoinPlanner.Plan(participants, FeeRate);
		var planTime = watch.Elapsed;
		Assert.NotNull(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);
		Assert.Equal(40, plan.Makers.Count());

		watch.Restart();
		var chosen = CoinjoinPlanner.PlanBest(participants, FeeRate, dropCostly: true, out var leftOut);
		Assert.NotNull(chosen);
		coins.AssertEveryMakerSigns(chosen, FeeRate);
		Assert.True(chosen.Objective >= plan.Objective);

		output.WriteLine($"40 makers: planned in {planTime.TotalMilliseconds:0} ms, worth {plan.Objective:0} sats to the taker with {plan.AllOutputs.Count()} outputs. " +
			$"Choosing took {watch.ElapsedMilliseconds} ms: {leftOut.Count} left out, worth {chosen.Objective:0} sats.");
		Assert.True(planTime < System.TimeSpan.FromSeconds(30));
		Assert.True(watch.Elapsed < System.TimeSpan.FromSeconds(120));
	}

	private void Print(CoinjoinPlan plan)
	{
		output.WriteLine($"matched inputs weigh {plan.MaximumScore}, mining fee {plan.MiningFee.Satoshi}, taker balance {plan.TakerBalance.Satoshi}, worth {plan.Objective:0.#} to the taker");
		foreach (var p in plan.Participants)
		{
			output.WriteLine(
				$"{p.Participant.Id}: in {string.Join(" + ", p.Participant.Inputs.Select(x => $"{x.Amount.Satoshi} ({x.Points:0.##} AP{(x.IsMatched ? "" : ", no match")})"))}, " +
				$"points {p.ContributedPoints:0.###} -> {p.ReceivedPoints:0.###}, payment {p.PointsPayment.Satoshi}, " +
				$"out {string.Join(" + ", p.Outputs.Select(x => $"{x.Amount.Satoshi} ({x.Points:0.##} AP{(x.IsPrivate ? "" : ", change")})"))}");
		}
	}
}

/// <summary>
/// Coins for the participants of a planned coinjoin, with the transactions that created them, so that a plan can be made
/// into a real transaction and every maker can check it the way it does before it signs.
/// </summary>
internal sealed class TestCoins
{
	private static long _counter = 500_000;

	/// <summary>Where the other outputs of the transactions go that created the coins.</summary>
	private static readonly Script SomebodyElse = NewScript();

	private readonly Dictionary<uint256, Transaction> _origins = [];
	private readonly Dictionary<string, Script> _paymentScripts = [];

	/// <summary>The mining fee rate that the makers post with their offers unless a test says otherwise.</summary>
	public static readonly FeeRate PostedFeeRate = new(2m);

	/// <inheritdoc cref="InputSats"/>
	public CoinjoinInput Input(decimal btc, bool matched, decimal points, int? equalOutputs = null) =>
		InputSats(Money.Coins(btc).Satoshi, matched, points, equalOutputs);

	/// <summary>A coin of a transaction of its own.</summary>
	/// <param name="points">The points the coin carries.</param>
	/// <param name="equalOutputs">
	/// How many outputs of that transaction have the amount of a matched coin, itself included: what it weighs as an input.
	/// By default as few as it needs to carry its points: a pair for 1 point or none, for more points their number, which
	/// is 3 at least.
	/// </param>
	public CoinjoinInput InputSats(long sats, bool matched, decimal points, int? equalOutputs = null)
	{
		var count = matched
			? equalOutputs ?? (points <= 1 ? 2 : System.Math.Max(AnonymityPoints.FullMatchCount, (int)System.Math.Ceiling(points)))
			: 1;
		var origin = Network.RegTest.CreateTransaction();
		origin.Inputs.Add(new OutPoint(new uint256((ulong)System.Threading.Interlocked.Increment(ref _counter)), 0));
		origin.Outputs.Add(Money.Satoshis(sats), NewScript());
		for (var i = 1; i < count; i++)
		{
			origin.Outputs.Add(Money.Satoshis(sats), SomebodyElse);
		}

		_origins[origin.GetHash()] = origin;
		return new CoinjoinInput(new OutPoint(origin, 0), Money.Satoshis(sats), AnonymityPoints.InputWeight(origin, 0), points);
	}

	/// <summary>A taker to whose wallet a point more is worth 50 sats and a point less costs 100.</summary>
	public CoinjoinParticipant Taker(params CoinjoinInput[] inputs) =>
		new("taker", Kind: null, inputs, BuyPrice: 50, SellPrice: 100);

	/// <param name="buy">Sats the maker pays for a point: its buying rate at the fee rate it posted.</param>
	/// <param name="sell">Sats the maker asks for a point.</param>
	public CoinjoinParticipant Maker(string id, OfferKind kind, long buy, long sell, params CoinjoinInput[] inputs) =>
		new(id, kind, inputs, buy, sell, OfferFeeRate: PostedFeeRate);

	public CoinjoinParticipant Maker(string id, OfferKind kind, long buy, long sell, decimal paymentBtc, params CoinjoinInput[] inputs) =>
		new(id, kind, inputs, buy, sell, Money.Coins(paymentBtc), PostedFeeRate);

	/// <summary>
	/// What must hold for every plan: nothing is lost, the outputs of the taker are all different, and every maker accepts
	/// the transaction of the plan and finds the entitlement the plan tells.
	/// </summary>
	public Transaction AssertEveryMakerSigns(CoinjoinPlan plan, FeeRate feeRate)
	{
		var participants = plan.Participants.Select(x => x.Participant).ToArray();
		var totalIn = participants.Sum(x => x.InputSum.Satoshi);
		var amounts = plan.AllOutputs.ToArray();
		Assert.Equal(totalIn, amounts.Sum(x => x.Satoshi) + plan.MiningFee.Satoshi);
		Assert.All(amounts, x => Assert.True(x >= Settlement.MinOutput));

		// The mining fee covers the size of the transaction. More than that is only dust of the taker that could not be
		// paid out: less than an output and its mining fee.
		var inputCount = participants.Sum(x => x.Inputs.Count);
		var feeForSize = Settlement.TransactionFee(inputCount, amounts.Length, feeRate);
		Assert.InRange((plan.MiningFee - feeForSize).Satoshi, 0, (Settlement.MinOutput + Settlement.Fee(Settlement.OutputVBytes, feeRate)).Satoshi);

		Assert.Equal(AnonymityPoints.MaximumScore(participants.SelectMany(x => x.Inputs).Select(x => x.Weight)), plan.MaximumScore);

		// Two outputs of the taker of the same value would pass for a match that is none.
		Assert.Equal(plan.Taker.Outputs.Count, plan.Taker.Outputs.Select(x => x.Amount).Distinct().Count());
		Assert.Equal(plan.Taker.Outputs.Any(x => x.IsPrivate), plan.IsTakerPrivate);
		Assert.Equal(plan.TakerBalance, plan.Taker.Outputs.Sum(x => x.Amount) - plan.Taker.Participant.InputSum);

		// What the taker ends with is what is left when every maker has what its outputs add up to.
		Money makersNet = plan.Makers.Sum(x => x.Outputs.Sum(o => o.Amount) - x.Participant.InputSum);
		Assert.Equal(plan.TakerBalance, -plan.MiningFee - makersNet);

		var scripts = new Dictionary<string, Script[]>();
		foreach (var participant in plan.Participants)
		{
			var own = participant.Outputs.Select(_ => NewScript()).ToArray();
			if (participant.Participant.Kind == OfferKind.Exit)
			{
				_paymentScripts[participant.Participant.Id] = own[0];
			}

			scripts[participant.Participant.Id] = own;
		}

		var transaction = CoinjoinTransaction.Build(plan, scripts, Network.RegTest, RandomnessProviders.Insecure);
		Assert.Equal(inputCount, transaction.Inputs.Count);
		Assert.Equal(amounts.Length, transaction.Outputs.Count);

		// The size that the mining fee is paid for is the size of the signed transaction as a node counts it, so the
		// coinjoin pays its fee rate by the measure of a node too: a maker never gets less than the rate it posted.
		var signed = transaction.Clone();
		foreach (var input in signed.Inputs)
		{
			input.WitScript = new WitScript(new[] { new byte[64] }, @unsafe: true);
		}

		Assert.Equal(Settlement.TransactionVBytes(inputCount, amounts.Length), (decimal)signed.GetVirtualSize());
		Assert.True(plan.MiningFee.Satoshi >= signed.GetVirtualSize() * feeRate.SatoshiPerByte);

		foreach (var maker in plan.Makers)
		{
			var participant = maker.Participant;
			var kind = participant.Kind!.Value;
			var spentScripts = participant.Inputs.Select(x => _origins[x.Outpoint.Hash].Outputs[(int)x.Outpoint.N].ScriptPubKey).ToHashSet();
			var payment = kind == OfferKind.Exit ? new TxOut(participant.Payment, _paymentScripts[participant.Id]) : null;
			var ownScripts = scripts[participant.Id].Skip(kind == OfferKind.Exit ? 1 : 0).ToHashSet();

			var posted = participant.OfferFeeRate!;
			Assert.True(posted <= feeRate);

			var entitlement = CoinjoinTransaction.VerifyAsMaker(
				transaction, _origins, kind, participant.Inputs, ownScripts, payment, spentScripts.Contains,
				participant.BuyPrice, participant.SellPrice, posted, feeRate);

			Assert.Equal(entitlement, maker.Entitlement);

			// What the taker pays for a maker is the mining fee that the rules say and the points. What it adds on top
			// to make amounts equal that were close is not more than a change output would have cost it.
			Money received = maker.Outputs.Sum(x => x.Amount);
			var allPrivate = maker.Outputs.All(x => x.IsPrivate);
			var penalty = Settlement.Penalty(kind, allPrivate, posted);
			Assert.Equal(penalty, CoinjoinPlanner.Penalty(maker));

			// The mining fee that the maker pays itself is its own virtual bytes at the rate it posted, whatever the
			// coinjoin pays: never more than that, and less only by the part of a sat.
			var ownFee = participant.InputSum + penalty + maker.PointsPayment - entitlement;
			var ownFeeAtPostedRate = Settlement.MakerVBytes(kind, maker.Outputs.Count, allPrivate) * posted.SatoshiPerByte;
			Assert.InRange((decimal)ownFee.Satoshi, System.Math.Ceiling(ownFeeAtPostedRate) - 1, ownFeeAtPostedRate);
			Assert.Equal(ownFee, CoinjoinPlanner.MakerFee(maker));
			var tolerance = Money.Max(Settlement.MinOutput, Settlement.Fee(Settlement.InputVBytes + Settlement.OutputVBytes, feeRate));
			Assert.InRange((received - entitlement).Satoshi, 0, tolerance.Satoshi * maker.Outputs.Count);
		}

		return transaction;
	}

	private static Script NewScript()
	{
		using var key = new Key();
		return key.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86);
	}
}
