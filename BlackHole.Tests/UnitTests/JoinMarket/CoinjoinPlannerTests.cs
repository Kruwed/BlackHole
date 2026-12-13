using System.Collections.Generic;
using System.Linq;
using NBitcoin;
using BlackHole.JoinMarket;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

public class CoinjoinPlannerTests(ITestOutputHelper output)
{
	private static readonly FeeRate FeeRate = new(2m);

	[Fact]
	public void OriginPointsCountTheCoinsWithTheLeastPointsFirst()
	{
		// Target 0.05: the coin of 0.02 with 4 points counts whole (40 %), 0.03 of the coin with 10 points (60 %).
		CoinjoinInput[] inputs = [Input(0.04m, 1, 10), Input(0.02m, 1, 4)];
		Assert.Equal(7.6m, Settlement.OriginPoints(inputs, Money.Coins(0.05m)));

		// The whole of both coins: 0.02 * 4 + 0.04 * 10 over 0.06.
		Assert.Equal(8m, Settlement.OriginPoints(inputs, Money.Coins(0.06m)));
	}

	[Fact]
	public void PointsArePaidAtTheRatesOfTheMaker()
	{
		var buy = Money.Satoshis(40);
		var sell = Money.Satoshis(90);

		// The coinjoin is worth 5 and the maker comes with 7.6: it loses 2.6 points and earns 2.6 * 90.
		Assert.Equal(Money.Satoshis(234), Settlement.PointsPayment(7.6m, 5m, buy, sell));

		// The maker comes with 1.5 and leaves with 5: it pays 3.5 * 40.
		Assert.Equal(Money.Satoshis(-140), Settlement.PointsPayment(1.5m, 5m, buy, sell));
		Assert.Equal(Money.Zero, Settlement.PointsPayment(5m, 5m, buy, sell));
	}

	[Fact]
	public void PlanOfATakerAndTwoMakers()
	{
		var taker = new CoinjoinParticipant("taker", true, [Input(0.08m, 0, 0)], Money.Zero, Money.Zero, Money.Zero);
		var maker1 = Maker("maker1", buy: 40, sell: 90, Input(0.071m, 1, 5));
		var maker2 = Maker("maker2", buy: 50, sell: 100, Input(0.04m, 1, 2), Input(0.031m, 0, 0));
		CoinjoinParticipant[] participants = [taker, maker1, maker2];

		var plan = CoinjoinPlanner.Plan(participants, FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		AssertConsistent(plan, participants);

		// The inputs bring 2 points, and the outputs more than that.
		Assert.Equal(2m, plan.Points);

		// Maker 1 comes with 5 points and leaves with 2: it earns 3 * 90 sats.
		var plan1 = plan.Participants.Single(x => x.Participant.Id == "maker1");
		Assert.Equal(5m, plan1.OriginPoints);
		Assert.Equal(Money.Satoshis(270), plan1.PointsPayment);

		// Maker 2 comes with (0.031 * 0 + 0.04 * 2) / 0.071 points and pays 50 sats for every point up to 2.
		var plan2 = plan.Participants.Single(x => x.Participant.Id == "maker2");
		var origin2 = 0.04m * 2 / 0.071m;
		Assert.Equal(origin2, plan2.OriginPoints, 20);
		Assert.Equal(-Money.Satoshis(decimal.Floor((2m - origin2) * 50)), plan2.PointsPayment);

		// Only the largest participant is left with an output that has no match.
		var scores = AnonymityPoints.OutputScores(plan.AllOutputs.ToArray());
		Assert.Equal(1, scores.Count(x => x == 0));
	}

	[Fact]
	public void MoreMakersThatPayMakeTheTakerEarn()
	{
		// Five makers with fresh matched coins of a transaction worth 1 point: each brings 3 points of input score.
		var taker = new CoinjoinParticipant("taker", true, [Input(0.5m, 1, 3)], Money.Zero, Money.Zero, Money.Zero);
		var makers = Enumerable.Range(1, 5)
			.Select(i => Maker($"maker{i}", buy: 2_000, sell: 3_000, Input(0.1m * i, 1, 1), Input(0.11m * i, 1, 1), Input(0.12m * i, 1, 1)))
			.ToArray();
		CoinjoinParticipant[] participants = [taker, .. makers];

		var plan = CoinjoinPlanner.Plan(participants, FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		AssertConsistent(plan, participants);

		Assert.True(plan.Points > 10);
		Assert.True(plan.TakerBalance > Money.Zero);

		// With one maker alone there is a pair at most, and the taker pays.
		var small = CoinjoinPlanner.Plan([taker, makers[0]], FeeRate);
		Assert.NotNull(small);
		AssertConsistent(small, [taker, makers[0]]);
		Assert.True(small.TakerBalance < plan.TakerBalance);
	}

	[Fact]
	public void MakersWithAlmostEqualAmountsGetTheSameAmount()
	{
		// Two makers bring the same amount at different prices, so what they are owed differs by a few sats.
		var taker = new CoinjoinParticipant("taker", true, [Input(0.2m, 1, 2)], Money.Zero, Money.Zero, Money.Zero);
		var maker1 = Maker("maker1", buy: 40, sell: 90, Input(0.05m, 1, 6));
		var maker2 = Maker("maker2", buy: 70, sell: 100, Input(0.05m, 1, 1));
		var maker3 = Maker("maker3", buy: 10, sell: 20, Input(0.05m, 1, 1));
		CoinjoinParticipant[] participants = [taker, maker1, maker2, maker3];

		var plan = CoinjoinPlanner.Plan(participants, FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		AssertConsistent(plan, participants);

		// Every maker ends with one output of the same amount, and none of them is short.
		var makerOutputs = plan.Participants.Where(x => !x.Participant.IsTaker).Select(x => Assert.Single(x.Outputs)).ToArray();
		Assert.Single(makerOutputs.Distinct());
	}

	[Fact]
	public void NoPlanWithoutAMakerOrWithoutMoney()
	{
		var taker = new CoinjoinParticipant("taker", true, [Input(0.08m, 0, 0)], Money.Zero, Money.Zero, Money.Zero);
		Assert.Null(CoinjoinPlanner.Plan([taker], FeeRate));

		// The taker cannot pay the mining fee.
		var poor = taker with { Inputs = [new CoinjoinInput(NewOutPoint(), Money.Satoshis(400), 0, 0)] };
		Assert.Null(CoinjoinPlanner.Plan([poor, Maker("maker", 40, 90, Input(0.01m, 1, 1))], FeeRate));
	}

	/// <summary>What must hold for every plan: nothing is lost, and every maker finds what it is owed when it does the sums itself.</summary>
	private static void AssertConsistent(CoinjoinPlan plan, IReadOnlyList<CoinjoinParticipant> participants)
	{
		var totalIn = participants.Sum(x => x.InputSum.Satoshi);
		var amounts = plan.AllOutputs.ToArray();
		Assert.Equal(totalIn, amounts.Sum(x => x.Satoshi) + plan.MiningFee.Satoshi);
		Assert.All(amounts, x => Assert.True(x >= Settlement.MinOutput));

		// The mining fee covers the size of the transaction. More than that is only dust of the taker that could not be paid out.
		var feeForSize = Settlement.TransactionFee(participants.Sum(x => x.Inputs.Count), amounts.Length, FeeRate);
		Assert.InRange((plan.MiningFee - feeForSize).Satoshi, 0, Settlement.MinOutput.Satoshi - 1);

		// The point value as the transaction will have it.
		var scores = AnonymityPoints.OutputScores(amounts);
		var points = AnonymityPoints.TransactionPoints(participants.SelectMany(x => x.Inputs).Select(x => x.Score), scores);
		Assert.Equal(points, plan.Points);

		var scoreByAmount = amounts.Zip(scores).GroupBy(x => x.First).ToDictionary(x => x.Key, x => x.First().Second);
		foreach (var participantPlan in plan.Participants.Where(x => !x.Participant.IsTaker))
		{
			var maker = participantPlan.Participant;
			var unmatchedOutputs = participantPlan.Outputs.Count(x => scoreByAmount[x] == 0);
			var entitlement = Settlement.MakerEntitlement(maker.Inputs, maker.ValueTarget, maker.BuyRate, maker.SellRate, points, unmatchedOutputs, FeeRate);

			Assert.Equal(entitlement, participantPlan.Entitlement);
			// A maker is never short. It gets a little more where the taker evened out amounts that were too close.
			Assert.InRange(participantPlan.Outputs.Sum(x => x.Satoshi) - entitlement.Satoshi, 0, Settlement.MinOutput.Satoshi * participants.Count);
			Assert.Contains(participantPlan.Outputs, x => scoreByAmount[x] > 0);
		}
	}

	private void Print(CoinjoinPlan plan)
	{
		output.WriteLine($"points {plan.Points}, mining fee {plan.MiningFee.Satoshi}, taker balance {plan.TakerBalance.Satoshi}");
		foreach (var p in plan.Participants)
		{
			output.WriteLine($"{p.Participant.Id}: in {p.Participant.InputSum.Satoshi}, origin {p.OriginPoints:0.###}, payment {p.PointsPayment.Satoshi}, out {string.Join(" + ", p.Outputs.Select(x => x.Satoshi))}");
		}
	}

	private static CoinjoinParticipant Maker(string id, long buy, long sell, params CoinjoinInput[] inputs) =>
		new(id, false, inputs, Money.Satoshis(inputs.Sum(x => x.Amount.Satoshi)), Money.Satoshis(buy), Money.Satoshis(sell));

	private static CoinjoinInput Input(decimal btc, decimal score, decimal points) =>
		new(NewOutPoint(), Money.Coins(btc), score, points);

	private static uint _counter;

	private static OutPoint NewOutPoint() => new(new uint256(9_000 + System.Threading.Interlocked.Increment(ref _counter)), 0);
}
