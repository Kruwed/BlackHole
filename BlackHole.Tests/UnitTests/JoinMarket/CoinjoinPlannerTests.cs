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

		// 4 inputs and 7 outputs: 541.5 vB.
		Assert.Equal(3m, plan.MaximumScore);
		Assert.Equal(Money.Satoshis(1083), plan.MiningFee);

		// The whole coin of the taker comes back as one output with 4 of its amount. The 3 matched inputs are the limit.
		var own = Assert.Single(plan.Taker.Outputs);
		Assert.True(own.IsPrivate);
		Assert.Equal(3m, own.Points);
		Assert.Equal(Money.Satoshis(9_998_317), own.Amount);

		// Every maker gets that amount and the rest of its coin, which the other makers match. It came with 5 points
		// and leaves with 3, so it earns 2 * 100 sats, and the taker pays the mining fee of its input and both outputs.
		foreach (var maker in plan.Makers)
		{
			Assert.Equal([Money.Satoshis(9_998_317), Money.Satoshis(90_001_883)], maker.Outputs.Select(x => x.Amount));
			Assert.All(maker.Outputs, x => Assert.True(x.IsPrivate));
			Assert.Equal(3m, maker.ReceivedPoints);
			Assert.Equal(Money.Satoshis(200), maker.PointsPayment);
			Assert.Equal(Settlement.Fee(143.5m, FeeRate) + Money.Satoshis(200), CoinjoinPlanner.DirectCost(maker, FeeRate));
		}

		Assert.Equal(Money.Satoshis(-1683), plan.TakerBalance);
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

		// The maker brings 26 points across its two coins. Its one output and the output of the taker are a pair,
		// which is worth 1 point: it loses 25 points and earns 25 * 90 sats.
		var maker = Assert.Single(plan.Makers);
		Assert.Equal(26m, maker.ContributedPoints);
		Assert.Equal(1m, maker.ReceivedPoints);
		Assert.Equal(Money.Satoshis(2250), maker.PointsPayment);
		var merged = Assert.Single(maker.Outputs);
		Assert.Equal(Money.Coins(1m) + Money.Satoshis(2250), merged.Amount);
		Assert.True(merged.IsPrivate);

		// The taker pays the 158 vB of the maker and its own 154 vB, and the points.
		Assert.Contains(plan.Taker.Outputs, x => x.Amount == merged.Amount && x.IsPrivate);
		Assert.Equal(Money.Satoshis(624), plan.MiningFee);
		Assert.Equal(Settlement.Fee(158m, FeeRate) + Money.Satoshis(2250), CoinjoinPlanner.DirectCost(maker, FeeRate));
		Assert.Equal(Money.Satoshis(-(624 + 2250)), plan.TakerBalance);
	}

	[Fact]
	public void TakerMatchesThePaymentAndTheChangeOfAnExitOffer()
	{
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: false, points: 0));
		var exit = coins.Maker("exit", OfferKind.Exit, buy: 40, sell: 0, paymentBtc: 0.2m, coins.Input(0.5m, true, 4));

		var plan = CoinjoinPlanner.Plan([taker, exit], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// The payment has its exact amount. Both outputs of the maker are private, so it pays the 43 vB of one of them
		// itself (86 sats). It came with 4 points and leaves with 1: an Exit offer is not paid for that.
		var maker = Assert.Single(plan.Makers);
		Assert.Equal([Money.Coins(0.2m), Money.Coins(0.3m) - Money.Satoshis(86)], maker.Outputs.Select(x => x.Amount));
		Assert.All(maker.Outputs, x => Assert.True(x.IsPrivate));
		Assert.Equal(Money.Zero, maker.PointsPayment);

		// The taker pays 100.5 vB for the maker and 197 vB for its own input and 3 outputs.
		Assert.Equal(Settlement.Fee(100.5m, FeeRate), CoinjoinPlanner.DirectCost(maker, FeeRate));
		Assert.Equal(Money.Satoshis(681), plan.MiningFee);
		Assert.Equal(Money.Satoshis(-595), plan.TakerBalance);
	}

	[Fact]
	public void EntryMakersPayForTheirInputAndForTheirPoints()
	{
		// The taker brings the only matched input: no output can carry more than 1 point.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(2m, matched: true, points: 2));
		var entry1 = coins.Maker("entry1", OfferKind.Entry, buy: 40, sell: 0, coins.Input(0.3m, false, 0));
		var entry2 = coins.Maker("entry2", OfferKind.Entry, buy: 60, sell: 0, coins.Input(0.3m, false, 0));

		var plan = CoinjoinPlanner.Plan([taker, entry1, entry2], FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		Assert.Equal(1m, plan.MaximumScore);

		// The coins are of the same value, so both makers get the same amount, the taker too: one output each,
		// all private. Each maker pays the 115 sats of its input and its own price for the 1 point.
		Assert.All(plan.Makers, x => Assert.True(Assert.Single(x.Outputs).IsPrivate));
		Assert.Single(plan.Makers.Select(x => x.Outputs[0].Amount).Distinct());
		Assert.Equal(Money.Satoshis(-40), plan.Makers.Single(x => x.Participant.Id == "entry1").PointsPayment);
		Assert.Equal(Money.Satoshis(-60), plan.Makers.Single(x => x.Participant.Id == "entry2").PointsPayment);
		Assert.Equal(Money.Coins(0.3m) - Money.Satoshis(115 + 40), plan.Makers.Single(x => x.Participant.Id == "entry1").Entitlement);

		// The taker pays 43 vB for each of them.
		Assert.All(plan.Makers, x => Assert.Equal(Settlement.Fee(43m, FeeRate) + x.PointsPayment, CoinjoinPlanner.DirectCost(x, FeeRate)));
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
			coins.Maker("exit", OfferKind.Exit, 50, 0, paymentBtc: 0.11m, coins.Input(0.4m, true, 2)),
			coins.Maker("merge", OfferKind.Merge, 50, 100, coins.Input(0.2m, true, 1), coins.Input(0.3m, true, 6)),
			coins.Maker("split", OfferKind.Split, 50, 100, coins.Input(0.9m, true, 8))
		];

		var plan = CoinjoinPlanner.Plan(participants, FeeRate);
		Assert.NotNull(plan);
		Print(plan);
		coins.AssertEveryMakerSigns(plan, FeeRate);

		// The taker brings 1 matched input, the Exit and Split makers 1 each, the Merge maker 2.
		Assert.Equal(5m, plan.MaximumScore);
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
		// One maker comes from a transaction with 600 matches and asks 1,000 sats for every point it loses.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1), coins.Input(0.01m, matched: false, points: 0));
		var cheap = coins.Maker("cheap", OfferKind.Split, 50, 100, coins.Input(1m, true, 1));
		var dear = coins.Maker("dear", OfferKind.Split, 50, 1000, coins.Input(1m, true, 600));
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
		var dear = coins.Maker(dearId, OfferKind.Split, 50, 1000, coins.Input(1m, true, 600));

		foreach (var participants in new CoinjoinParticipant[][] { [taker, cheap, dear], [taker, dear, cheap] })
		{
			var plan = CoinjoinPlanner.Plan(participants, FeeRate);
			Assert.NotNull(plan);
			coins.AssertEveryMakerSigns(plan, FeeRate);
			Assert.Equal(Money.Satoshis(-597_943), plan.TakerBalance);
			Assert.Equal([Money.Satoshis(99_999_900)], plan.Makers.Single(x => x.Participant.Id == cheapId).Outputs.Select(x => x.Amount));
			Assert.Equal([Money.Satoshis(99_999_900), Money.Satoshis(597_232)], plan.Makers.Single(x => x.Participant.Id == dearId).Outputs.Select(x => x.Amount));
		}
	}

	[Fact]
	public void MakerThatIsOwedMoreThanTheTakerHasGetsTheAmountOfTheTaker()
	{
		// The maker loses almost 600 points at 1,000 sats. After paying for them the taker has less than the maker,
		// so the maker gets one output of what the taker keeps, and a change output.
		var coins = new TestCoins();
		var taker = coins.Taker(coins.Input(1m, matched: true, points: 1), coins.Input(0.01m, matched: false, points: 0));
		var dear = coins.Maker("dear", OfferKind.Split, 50, 1000, coins.Input(1m, true, 600));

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

		// 599 points and a bit are lost, and the penalty for the change output is paid: 201 vB for the taker in all.
		Assert.Equal(Money.Satoshis(599_001), maker.PointsPayment);
		Assert.Equal(Settlement.Fee(201m, FeeRate) + maker.PointsPayment, CoinjoinPlanner.DirectCost(maker, FeeRate));
	}

	[Fact]
	public void MoreMakersThatGainPointsMakeTheTakerEarn()
	{
		// Six makers enter the pool and pay 500 sats for a point. The taker and a Merge maker bring the matched inputs.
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
		Assert.Null(CoinjoinPlanner.Plan([taker, coins.Maker("exit", OfferKind.Exit, 40, 0, coins.Input(0.01m, true, 1))], FeeRate));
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
			var feeRate = new FeeRate((decimal)random.Next(1, 60));

			// Amounts are often the same, as the coins of earlier coinjoins are.
			decimal[] denominations = [0.01m, 0.05m, 0.1m, 0.25m, 0.5m, 1m];
			decimal Amount() => random.Next(3) == 0
				? denominations[random.Next(denominations.Length)]
				: random.Next(100_000, 150_000_000) / 100_000_000m;
			decimal Points() => random.Next(4) == 0 ? random.Next(0, 300) : random.Next(0, 8);

			var taker = coins.Taker([.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => coins.Input(Amount() * random.Next(1, 4), random.Next(2) == 0, Points()))]);
			var participants = new List<CoinjoinParticipant> { taker };
			var makerCount = random.Next(1, 7);
			for (var m = 0; m < makerCount; m++)
			{
				var buy = random.Next(0, 300);
				var sell = random.Next(0, 600);
				participants.Add(random.Next(4) switch
				{
					0 => coins.Maker($"entry{m}", OfferKind.Entry, buy, 0, coins.Input(Amount(), false, 0)),
					1 => coins.Maker($"split{m}", OfferKind.Split, buy, sell, coins.Input(Amount(), true, Points())),
					2 => coins.Maker($"merge{m}", OfferKind.Merge, buy, sell, coins.Input(Amount(), true, Points()), coins.Input(Amount(), true, Points())),
					_ => NewExit(m)
				});

				CoinjoinParticipant NewExit(int index)
				{
					var amount = Amount();
					var payment = decimal.Round(amount * random.Next(5, 95) / 100, 8);
					return coins.Maker($"exit{index}", OfferKind.Exit, buy, 0, paymentBtc: payment, coins.Input(amount, true, Points()));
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
				2 => coins.Maker($"exit{m}", OfferKind.Exit, 60, 0, paymentBtc: 0.02m, coins.Input(amount, true, random.Next(0, 10))),
				_ => coins.Maker($"split{m}", OfferKind.Split, 60, 120, coins.Input(amount, true, random.Next(0, 10)))
			});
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
		output.WriteLine($"matched inputs {plan.MaximumScore}, mining fee {plan.MiningFee.Satoshi}, taker balance {plan.TakerBalance.Satoshi}, worth {plan.Objective:0.#} to the taker");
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

	private readonly Dictionary<uint256, Transaction> _origins = [];
	private readonly Dictionary<string, Script> _paymentScripts = [];

	public CoinjoinInput Input(decimal btc, bool matched, decimal points) =>
		InputSats(Money.Coins(btc).Satoshi, matched, points);

	/// <summary>A coin of a transaction of its own. A matched coin has one more output of its amount there.</summary>
	public CoinjoinInput InputSats(long sats, bool matched, decimal points)
	{
		var origin = Network.RegTest.CreateTransaction();
		origin.Inputs.Add(new OutPoint(new uint256((ulong)System.Threading.Interlocked.Increment(ref _counter)), 0));
		origin.Outputs.Add(Money.Satoshis(sats), NewScript());
		if (matched)
		{
			origin.Outputs.Add(Money.Satoshis(sats), NewScript());
		}

		_origins[origin.GetHash()] = origin;
		return new CoinjoinInput(new OutPoint(origin, 0), Money.Satoshis(sats), matched ? 1 : 0, points);
	}

	/// <summary>The taker values a point of its own at the default rates of a wallet.</summary>
	public CoinjoinParticipant Taker(params CoinjoinInput[] inputs) =>
		new("taker", Kind: null, inputs, MakerSettings.Default.BuyRate, MakerSettings.Default.SellRate);

	public CoinjoinParticipant Maker(string id, OfferKind kind, long buy, long sell, params CoinjoinInput[] inputs) =>
		new(id, kind, inputs, Money.Satoshis(buy), Money.Satoshis(sell));

	public CoinjoinParticipant Maker(string id, OfferKind kind, long buy, long sell, decimal paymentBtc, params CoinjoinInput[] inputs) =>
		new(id, kind, inputs, Money.Satoshis(buy), Money.Satoshis(sell), Money.Coins(paymentBtc));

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

		Assert.Equal(AnonymityPoints.MaximumScore(participants.SelectMany(x => x.Inputs).Select(x => x.Score)), plan.MaximumScore);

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

		foreach (var maker in plan.Makers)
		{
			var participant = maker.Participant;
			var kind = participant.Kind!.Value;
			var spentScripts = participant.Inputs.Select(x => _origins[x.Outpoint.Hash].Outputs[(int)x.Outpoint.N].ScriptPubKey).ToHashSet();
			var payment = kind == OfferKind.Exit ? new TxOut(participant.Payment, _paymentScripts[participant.Id]) : null;
			var ownScripts = scripts[participant.Id].Skip(kind == OfferKind.Exit ? 1 : 0).ToHashSet();

			var entitlement = CoinjoinTransaction.VerifyAsMaker(
				transaction, _origins, kind, participant.Inputs, ownScripts, payment, spentScripts.Contains,
				participant.BuyRate, participant.SellRate, feeRate);

			Assert.Equal(entitlement, maker.Entitlement);

			// What the taker pays for a maker is the mining fee that the rules say and the points. What it adds on top
			// to make amounts equal that were close is not more than a change output would have cost it.
			Money received = maker.Outputs.Sum(x => x.Amount);
			var allPrivate = maker.Outputs.All(x => x.IsPrivate);
			Assert.Equal(
				participant.InputSum - Settlement.Fee(Settlement.MakerVBytes(kind, allPrivate), feeRate) + Settlement.Fee(Settlement.PenaltyVBytes(kind, allPrivate), feeRate) + maker.PointsPayment,
				entitlement);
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
