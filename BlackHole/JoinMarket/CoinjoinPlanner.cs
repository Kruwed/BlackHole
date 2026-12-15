namespace BlackHole.JoinMarket;

/// <param name="Kind">The kind of the offer of a maker, <c>null</c> for the taker.</param>
/// <param name="BuyPrice">
/// Sats for the first point of a coin; each further point costs less, see <see cref="Settlement.PricedPoints(decimal)"/>.
/// A maker: what it pays for points gained, which is the buying rate of its offer at the fee rate of its offer,
/// see <see cref="Settlement.PointPrice"/>. The taker: what points of its own are worth to it.
/// </param>
/// <param name="SellPrice">
/// Sats for the first point of a coin. A maker: what it asks for points lost. The taker: what losing points of its own costs it.
/// </param>
/// <param name="Payment">
/// Exit: the exact amount of the payment. When it is exactly the amount of the coin, the payment takes the whole coin:
/// it is the one output of the maker, and what the maker owes is taken from it.
/// </param>
/// <param name="OfferFeeRate">
/// A maker: the mining fee rate it posted with its offer. It is in no coinjoin that pays less, and it pays this rate
/// for its own part of the mining fee. Its two prices are counted at this rate already. The taker has none.
/// </param>
public record CoinjoinParticipant(
	string Id,
	OfferKind? Kind,
	IReadOnlyList<CoinjoinInput> Inputs,
	decimal BuyPrice,
	decimal SellPrice,
	Money? Payment = null,
	FeeRate? OfferFeeRate = null)
{
	public bool IsTaker => Kind is null;

	public Money InputSum => Inputs.Sum(x => x.Amount);

	/// <summary>An Exit offer whose payment is the whole coin: the maker has the payment as its one output and no change.</summary>
	public bool IsWholeCoinExit =>
		Kind == OfferKind.Exit && Payment is { } payment && Settlement.ExitOutputCount(InputSum, payment) == 1;
}

/// <param name="Outputs">The outputs of the participant. Those of an Exit offer are the payment and then the change.</param>
/// <param name="Entitlement">A maker: what the rules give it, which its outputs at least add up to. The taker: what is left for it.</param>
/// <param name="PointsPayment">For a maker: positive if it earns sats for points it loses, negative if it pays for points it gains.</param>
public record ParticipantPlan(
	CoinjoinParticipant Participant,
	IReadOnlyList<CoinjoinOutput> Outputs,
	Money Entitlement,
	decimal ContributedPoints,
	decimal ReceivedPoints,
	Money PointsPayment);

/// <param name="MaximumScore">The most an output of the coinjoin can carry: what its inputs count, see <see cref="AnonymityPoints"/>.</param>
/// <param name="TakerBalance">What the taker ends with compared to what it brought: its income from points less everything it pays.</param>
/// <param name="IsTakerPrivate">An output of the taker has a match.</param>
/// <param name="Objective">What the plan is worth to the taker in sats, see <see cref="CoinjoinPlanner"/>.</param>
public record CoinjoinPlan(
	decimal MaximumScore,
	IReadOnlyList<ParticipantPlan> Participants,
	Money MiningFee,
	Money TakerBalance,
	bool IsTakerPrivate,
	decimal Objective)
{
	/// <summary>The participants whose amounts the planner let others take, as a start for planning a similar coinjoin.</summary>
	internal IReadOnlyList<(string Id, int Role)> Anchors { get; init; } = [];

	public IEnumerable<Money> AllOutputs => Participants.SelectMany(x => x.Outputs).Select(x => x.Amount);

	public ParticipantPlan Taker => Participants.Single(x => x.Participant.IsTaker);

	public IEnumerable<ParticipantPlan> Makers => Participants.Where(x => !x.Participant.IsTaker);
}

/// <summary>
/// The taker decides the output amounts of the coinjoin, within what every kind of offer accepts. It looks for the amounts
/// that are worth the most to it.
/// </summary>
/// <remarks>
/// <para>
/// What a plan is worth to the taker: the sats it ends with (points that makers pay for on one side; mining fees, penalties
/// for change outputs and points that makers are paid for on the other), plus the points its own coins gain or lose at the
/// two prices of its own wallet, on the same scale on which every further point of a coin counts less, less the 57.5 virtual
/// bytes it costs to bring a change output of its own into the pool again.
/// A plan in which an output of the taker has a match always goes before one in which none has.
/// </para>
/// <para>
/// The taker decides the mining fee rate of the coinjoin. Every maker in it posted that rate or a lower one, and pays
/// the rate it posted for its own part of the mining fee: the taker pays what is missing. The penalty for the change
/// output of a Split maker is counted at the rate that maker posted too, and so are the prices of every maker for points,
/// which makers name in virtual bytes.
/// </para>
/// <para>
/// How the amounts are found. Entry and Split makers take what the taker gives them: either their whole amount as one output,
/// or the amount of somebody else (an "anchor") and the rest as a second output. Merge and Exit makers bring their amounts
/// with them: a Merge maker and an Exit maker whose payment is its whole coin have one output, which is what they are owed.
/// Amounts that are close enough are made equal: the taker adds the difference. The taker then gives itself
/// outputs of the amounts that still need a match, and of other amounts where that pays, and keeps the rest.
/// An Entry or Split maker needs a match for one of its outputs, a Merge or Exit maker for every output it has.
/// Which participants are anchors is tried out. What everyone is owed depends on the matches, and the matches depend on the
/// amounts, so every try is made with a guess and made again with what came out, until nothing changes.
/// </para>
/// </remarks>
public static class CoinjoinPlanner
{
	private const int MaxRounds = 30;

	/// <summary>With up to this many possible anchors every choice of anchors is tried. With more, anchors are added one by one.</summary>
	private const int MaxAnchorsTriedInFull = 8;

	/// <returns>The best plan with exactly these participants, <c>null</c> if they cannot make a coinjoin.</returns>
	public static CoinjoinPlan? Plan(IReadOnlyList<CoinjoinParticipant> participants, FeeRate feeRate) =>
		Plan(participants, feeRate, similar: null);

	/// <param name="similar">The plan of a coinjoin of almost the same participants. The search starts from what worked there.</param>
	private static CoinjoinPlan? Plan(IReadOnlyList<CoinjoinParticipant> participants, FeeRate feeRate, CoinjoinPlan? similar) =>
		IsValid(participants, feeRate) ? new Problem(participants, feeRate).Solve(similar?.Anchors) : null;

	/// <summary>
	/// The best plan with these makers or fewer of them. A maker that cannot be given what its kind of offer needs is always
	/// left out.
	/// </summary>
	/// <param name="dropCostly">Also leave out a maker when the plan without it is worth more to the taker.</param>
	/// <param name="leftOut">
	/// The ids of the makers that are not in the plan, and why: because the plan is worth more without them,
	/// or because they could not be served.
	/// </param>
	public static CoinjoinPlan? PlanBest(
		IReadOnlyList<CoinjoinParticipant> participants,
		FeeRate feeRate,
		bool dropCostly,
		out IReadOnlyList<(string Id, bool IsCostly)> leftOut)
	{
		var current = participants.ToList();
		var dropped = new List<(string Id, bool IsCostly)>();
		leftOut = dropped;

		var plan = Plan(current, feeRate);

		// No plan with all of them: one maker less, the one whose absence leaves the best plan.
		while (plan is null && current.Count(x => !x.IsTaker) > 1)
		{
			CoinjoinParticipant? toDrop = null;
			foreach (var maker in current.Where(x => !x.IsTaker).ToArray())
			{
				var without = Plan(current.Where(x => x != maker).ToArray(), feeRate);
				if (without is not null && IsBetter(without, plan))
				{
					plan = without;
					toDrop = maker;
				}
			}

			// No single maker is the obstacle: the largest goes, it is the hardest to match.
			toDrop ??= current.Where(x => !x.IsTaker).MaxBy(x => x.InputSum)!;
			current.Remove(toDrop);
			dropped.Add((toDrop.Id, false));
		}

		if (plan is null || !dropCostly)
		{
			return plan;
		}

		while (current.Count(x => !x.IsTaker) > 1)
		{
			// The makers that cost the taker the most are the ones worth trying without. The first that the plan
			// is better without goes.
			var candidates = plan.Makers
				.OrderByDescending(x => DirectCost(x, feeRate))
				.Select(x => x.Participant)
				.Take(current.Count > 7 ? 3 : int.MaxValue)
				.ToArray();

			CoinjoinParticipant? toDrop = null;
			foreach (var maker in candidates)
			{
				var without = Plan(current.Where(x => x != maker).ToArray(), feeRate, similar: plan);
				if (without is not null && IsBetter(without, plan))
				{
					plan = without;
					toDrop = maker;
					break;
				}
			}

			if (toDrop is null)
			{
				break;
			}

			current.Remove(toDrop);
			dropped.Add((toDrop.Id, true));
		}

		return plan;
	}

	/// <summary>What the taker pays for a maker in a plan: the mining fee for it, and the points it sells or buys.</summary>
	public static Money DirectCost(ParticipantPlan maker, FeeRate feeRate) =>
		TakerFee(maker, feeRate) + maker.PointsPayment;

	/// <summary>The mining fee that the taker pays for a maker in a plan, the penalty for a change output included.</summary>
	public static Money TakerFee(ParticipantPlan maker, FeeRate feeRate) =>
		maker.Participant is { Kind: { } kind, OfferFeeRate: { } offerFeeRate }
			? Settlement.TakerFee(kind, maker.Outputs.Count, maker.Outputs.All(x => x.IsPrivate), offerFeeRate, feeRate)
			: Money.Zero;

	/// <summary>The penalty that the taker pays to a maker in a plan for leaving it with a change output, at the fee rate the maker posted.</summary>
	public static Money Penalty(ParticipantPlan maker) =>
		maker.Participant is { Kind: { } kind, OfferFeeRate: { } offerFeeRate }
			? Settlement.Penalty(kind, maker.Outputs.All(x => x.IsPrivate), offerFeeRate)
			: Money.Zero;

	/// <summary>The mining fee that a maker pays itself in a plan: its own part at the fee rate it posted.</summary>
	public static Money MakerFee(ParticipantPlan maker) =>
		maker.Participant is { Kind: { } kind, OfferFeeRate: { } offerFeeRate }
			? Settlement.MakerFee(kind, maker.Outputs.Count, maker.Outputs.All(x => x.IsPrivate), offerFeeRate)
			: Money.Zero;

	/// <summary>A maker is only in a coinjoin that pays the miners at least the fee rate it posted.</summary>
	private static bool IsValid(IReadOnlyList<CoinjoinParticipant> participants, FeeRate feeRate) =>
		participants.Count(x => x.IsTaker) == 1
		&& participants.Count >= 2
		&& participants.Select(x => x.Id).Distinct().Count() == participants.Count
		&& participants.All(x => x.Kind is { } kind
			? x.Inputs.Count == Settlement.InputCount(kind)
				&& (kind == OfferKind.Exit) == (x.Payment is not null)
				&& x.OfferFeeRate is { } offerFeeRate
				&& offerFeeRate <= feeRate
			: x.Inputs.Count > 0);

	private static bool IsBetter(CoinjoinPlan plan, CoinjoinPlan? than) =>
		than is null
		|| (plan.IsTakerPrivate && !than.IsTakerPrivate)
		|| (plan.IsTakerPrivate == than.IsTakerPrivate && plan.Objective > than.Objective);

	/// <summary>How the taker gives itself outputs of the amounts of the makers.</summary>
	private enum Joins
	{
		/// <summary>Only where a maker needs a match, and one for the taker itself.</summary>
		Needed,

		/// <summary>Also where the points and saved penalties look worth more than the mining fee of the output.</summary>
		Profitable,

		/// <summary>Everywhere it can afford, the largest amounts first.</summary>
		All
	}

	/// <summary>An output of a maker while the amounts are made.</summary>
	private struct Unit
	{
		public int Owner;
		public long Amount;

		/// <summary>The amount cannot be raised: it is a payment, or it stands for an amount the taker cannot add to.</summary>
		public bool Exact;

		/// <summary>The amount is what the taker itself keeps. The match is the output of the taker.</summary>
		public bool OfTakerLevel;
	}

	private readonly record struct Anchor(int Owner, AnchorRole Role);

	private enum AnchorRole
	{
		/// <summary>What the taker keeps after everything else.</summary>
		TakerLevel,

		/// <summary>
		/// The whole amount of an Entry or Split maker, or the one output of a Merge maker or of an Exit maker
		/// whose payment is its whole coin.
		/// </summary>
		Whole,
		Payment,
		Change
	}

	private sealed class Problem
	{
		private readonly CoinjoinParticipant _taker;
		private readonly CoinjoinParticipant[] _makers;
		private readonly FeeRate _feeRate;
		private readonly long _totalIn;
		private readonly long _takerIn;
		private readonly int _inputCount;
		private readonly decimal _maximumScore;
		private readonly long _minOutput = Settlement.MinOutput.Satoshi;
		private readonly long[] _makerIn;
		private readonly Anchor[] _anchors;

		/// <summary>Amounts that are no further apart are made equal: the taker adds the difference.</summary>
		private readonly long _tolerance;

		public Problem(IReadOnlyList<CoinjoinParticipant> participants, FeeRate feeRate)
		{
			_taker = participants.Single(x => x.IsTaker);

			// The plan must not depend on the order in which the makers happened to answer.
			_makers = [.. participants.Where(x => !x.IsTaker).OrderBy(x => x.Id, StringComparer.Ordinal)];
			_feeRate = feeRate;
			_totalIn = participants.Sum(x => x.InputSum.Satoshi);
			_takerIn = _taker.InputSum.Satoshi;
			_inputCount = participants.Sum(x => x.Inputs.Count);
			_maximumScore = AnonymityPoints.MaximumScore(participants.SelectMany(x => x.Inputs).Select(x => x.Score));
			_makerIn = [.. _makers.Select(x => x.InputSum.Satoshi)];

			// Adding sats to an output is worth it up to what the alternative can cost the taker: a change output and its
			// penalty. The penalty is counted here at the fee rate of the coinjoin, which no maker's own rate is above.
			_tolerance = Math.Max(_minOutput, Settlement.Fee(Settlement.InputVBytes + Settlement.OutputVBytes, feeRate).Satoshi);

			// Makers that are alike in everything that decides what they are owed stand for the same amount:
			// one of them is enough as an anchor.
			var anchors = new List<Anchor> { new(-1, AnchorRole.TakerLevel) };
			var alike = new HashSet<(AnchorRole, long, OfferKind, decimal, decimal, decimal, long)>();
			for (var k = 0; k < _makers.Length; k++)
			{
				var maker = _makers[k];
				var kind = maker.Kind!.Value;
				var contributed = Settlement.PricedContributedPoints(maker.Inputs);

				// Besides the prices, the fee rate a maker posted decides what it is owed where it pays a part of
				// the mining fee itself or is paid a penalty.
				var ownFeeRate = Settlement.IsSettledAtOwnFeeRate(kind) ? maker.OfferFeeRate!.FeePerK.Satoshi : 0;

				if (kind == OfferKind.Exit && !maker.IsWholeCoinExit)
				{
					// A payment has its exact amount whoever makes it.
					var payment = maker.Payment!.Satoshi;
					if (alike.Add((AnchorRole.Payment, payment, kind, 0, 0, 0, 0)))
					{
						anchors.Add(new Anchor(k, AnchorRole.Payment));
					}

					if (alike.Add((AnchorRole.Change, _makerIn[k] - payment, kind, maker.BuyPrice, 0, contributed, ownFeeRate)))
					{
						anchors.Add(new Anchor(k, AnchorRole.Change));
					}
				}
				else if (alike.Add((AnchorRole.Whole, _makerIn[k], kind, maker.BuyPrice, maker.SellPrice, contributed, ownFeeRate)))
				{
					anchors.Add(new Anchor(k, AnchorRole.Whole));
				}
			}

			_anchors = [.. anchors];
		}

		/// <param name="hint">The anchors of the plan of a similar coinjoin, to start from.</param>
		public CoinjoinPlan? Solve(IReadOnlyList<(string Id, int Role)>? hint)
		{
			CoinjoinPlan? best = null;
			var anchorCount = Math.Min(_anchors.Length, 64);

			if (anchorCount <= MaxAnchorsTriedInFull)
			{
				for (ulong mask = 0; mask < 1UL << anchorCount; mask++)
				{
					if (BestWith(mask) is { } plan && IsBetter(plan, best))
					{
						best = plan;
					}
				}

				return best;
			}

			// Too many choices to try them all: one anchor at a time is added or taken away while the plan gets better.
			ulong chosen = 0;
			if (hint is not null)
			{
				for (var i = 0; i < anchorCount; i++)
				{
					if (hint.Contains(AnchorKey(_anchors[i])))
					{
						chosen |= 1UL << i;
					}
				}
			}

			best = BestWith(chosen);
			if (best is null && chosen != 0)
			{
				chosen = 0;
				best = BestWith(chosen);
			}

			while (true)
			{
				ulong? next = null;
				for (var i = 0; i < anchorCount; i++)
				{
					var mask = chosen ^ (1UL << i);
					if (BestWith(mask) is { } plan && IsBetter(plan, best))
					{
						best = plan;
						next = mask;
					}
				}

				if (next is null)
				{
					return best;
				}

				chosen = next.Value;
			}
		}

		private (string Id, int Role) AnchorKey(Anchor anchor) =>
			(anchor.Owner < 0 ? "" : _makers[anchor.Owner].Id, (int)anchor.Role);

		private CoinjoinPlan? BestWith(ulong anchorMask)
		{
			CoinjoinPlan? best = null;
			foreach (var joins in Enum.GetValues<Joins>())
			{
				if (TryPlan(anchorMask, joins) is { } plan && IsBetter(plan, best))
				{
					best = plan;
				}
			}

			return best is null
				? null
				: best with { Anchors = [.. Enumerable.Range(0, Math.Min(_anchors.Length, 64)).Where(i => (anchorMask & (1UL << i)) != 0).Select(i => AnchorKey(_anchors[i]))] };
		}

		/// <summary>
		/// What everyone is owed depends on the matches, and the matches depend on the amounts. So the plan is made
		/// with a guess and made again with what came out, until nothing changes.
		/// </summary>
		private CoinjoinPlan? TryPlan(ulong anchorMask, Joins joins)
		{
			var entitlements = (long[])_makerIn.Clone();
			var takerLevel = Math.Max(0, _takerIn - Settlement.TransactionFee(_inputCount, (2 * _makers.Length) + 1, _feeRate).Satoshi);
			var usesTakerLevel = (anchorMask & 1) != 0;
			var seen = new HashSet<string>();

			for (var round = 0; round < MaxRounds; round++)
			{
				// Where makers get the amount that the taker keeps, that amount is found first, for what the makers are
				// owed by the current guess: it is what is left when they have theirs.
				List<long>[] makerOutputs;
				List<long> takerOutputs;
				long takerRest;
				for (var attempt = 0; ; attempt++)
				{
					if (!TryMakeOutputs(entitlements, takerLevel, anchorMask, joins, out makerOutputs, out takerOutputs, out takerRest))
					{
						return null;
					}

					if (!usesTakerLevel || takerRest == takerLevel || attempt == 3)
					{
						break;
					}

					takerLevel = takerRest;
				}

				var all = makerOutputs.SelectMany(x => x).Concat(takerOutputs).Select(Money.Satoshis).ToArray();
				var described = new CoinjoinOutput[_makers.Length][];
				var owed = new long[_makers.Length];
				for (var k = 0; k < _makers.Length; k++)
				{
					var maker = _makers[k];
					described[k] = Settlement.DescribeOutputs([.. makerOutputs[k].Select(Money.Satoshis)], all, _maximumScore);
					owed[k] = Settlement.MakerEntitlement(maker.Kind!.Value, maker.Inputs, described[k], maker.BuyPrice, maker.SellPrice, maker.OfferFeeRate!).Satoshi;
				}

				var isLevelSettled = !usesTakerLevel || takerRest == takerLevel;
				if (isLevelSettled && owed.SequenceEqual(entitlements))
				{
					return Finish(makerOutputs, takerOutputs, described, owed, all);
				}

				// A guess that comes back means the plan goes around in circles.
				if (!seen.Add($"{string.Join(',', owed)}|{takerRest}|{isLevelSettled}"))
				{
					return null;
				}

				entitlements = owed;
				takerLevel = takerRest;
			}

			return null;
		}

		private bool TryMakeOutputs(
			long[] entitlements,
			long takerLevel,
			ulong anchorMask,
			Joins joins,
			out List<long>[] makerOutputs,
			out List<long> takerOutputs,
			out long takerRest)
		{
			makerOutputs = [];
			takerOutputs = [];
			takerRest = 0;

			var units = new List<Unit>(2 * _makers.Length);

			// The amounts that anchors stand for, the largest first.
			var anchorAmounts = new List<(long Amount, int Owner, bool Exact, bool OfTakerLevel)>();
			for (var i = 0; i < _anchors.Length && i < 64; i++)
			{
				if ((anchorMask & (1UL << i)) == 0)
				{
					continue;
				}

				var anchor = _anchors[i];
				switch (anchor.Role)
				{
					case AnchorRole.TakerLevel when takerLevel >= _minOutput:
						anchorAmounts.Add((takerLevel, -1, true, true));
						break;
					case AnchorRole.Whole:
						anchorAmounts.Add((entitlements[anchor.Owner], anchor.Owner, false, false));
						break;
					case AnchorRole.Payment:
						anchorAmounts.Add((_makers[anchor.Owner].Payment!.Satoshi, anchor.Owner, true, false));
						break;
					case AnchorRole.Change:
						anchorAmounts.Add((entitlements[anchor.Owner] - _makers[anchor.Owner].Payment!.Satoshi, anchor.Owner, false, false));
						break;
				}
			}

			anchorAmounts.Sort((a, b) => b.Amount.CompareTo(a.Amount));
			var isAnchor = new bool[_makers.Length];
			foreach (var anchor in anchorAmounts.Where(x => x.Owner >= 0))
			{
				isAnchor[anchor.Owner] = true;
			}

			for (var k = 0; k < _makers.Length; k++)
			{
				var owed = entitlements[k];
				switch (_makers[k].Kind!.Value)
				{
					case OfferKind.Merge:
					case OfferKind.Exit when _makers[k].IsWholeCoinExit:
						if (owed < _minOutput)
						{
							return false;
						}

						units.Add(new Unit { Owner = k, Amount = owed });
						break;

					case OfferKind.Exit:
						var payment = _makers[k].Payment!.Satoshi;
						var change = owed - payment;
						if (change < _minOutput)
						{
							return false;
						}

						// A payment and a change of the same value would be two outputs of the maker that pass for a match.
						units.Add(new Unit { Owner = k, Amount = payment, Exact = true });
						units.Add(new Unit { Owner = k, Amount = change == payment ? change + 1 : change });
						break;

					default:
						if (owed < _minOutput)
						{
							return false;
						}

						// The amount of the largest anchor that leaves a second output, clearly different from the first.
						var found = isAnchor[k]
							? default
							: anchorAmounts.FirstOrDefault(x => x.Owner != k && x.Amount >= _minOutput && x.Amount <= owed - _minOutput && Math.Abs(owed - (2 * x.Amount)) > _tolerance);
						if (found.Amount > 0)
						{
							units.Add(new Unit { Owner = k, Amount = found.Amount, Exact = found.Exact, OfTakerLevel = found.OfTakerLevel });
							units.Add(new Unit { Owner = k, Amount = owed - found.Amount });
						}
						else
						{
							units.Add(new Unit { Owner = k, Amount = owed });
						}

						break;
				}
			}

			MakeCloseAmountsEqual(units);

			makerOutputs = new List<long>[_makers.Length];
			for (var k = 0; k < _makers.Length; k++)
			{
				makerOutputs[k] = [];
			}

			foreach (var unit in units)
			{
				if (makerOutputs[unit.Owner].Contains(unit.Amount))
				{
					return false;
				}

				makerOutputs[unit.Owner].Add(unit.Amount);
			}

			return TryPlaceTaker(units, joins, out takerOutputs, out takerRest);
		}

		/// <summary>
		/// Starting from the largest amount, every amount that is close below another one is raised to it, so that the two
		/// are a match. A maker gets at most one output of an amount, and an exact amount stays what it is.
		/// </summary>
		private void MakeCloseAmountsEqual(List<Unit> units)
		{
			var order = Enumerable.Range(0, units.Count)
				.OrderByDescending(i => units[i].Amount)
				.ThenBy(i => units[i].Owner)
				.ToArray();
			var done = new bool[units.Count];
			var owners = new HashSet<int>();

			for (var a = 0; a < order.Length; a++)
			{
				if (done[order[a]])
				{
					continue;
				}

				var amount = units[order[a]].Amount;
				done[order[a]] = true;
				owners.Clear();
				owners.Add(units[order[a]].Owner);

				for (var b = a + 1; b < order.Length; b++)
				{
					var unit = units[order[b]];
					if (amount - unit.Amount > _tolerance)
					{
						break;
					}

					if (done[order[b]] || (unit.Amount != amount && unit.Exact) || !owners.Add(unit.Owner))
					{
						continue;
					}

					unit.Amount = amount;
					units[order[b]] = unit;
					done[order[b]] = true;
				}
			}
		}

		/// <summary>
		/// The outputs of the taker: one of every amount that it joins, and what is left. It joins where a maker has no
		/// private output without it, and further as <paramref name="joins"/> says.
		/// </summary>
		private bool TryPlaceTaker(List<Unit> units, Joins joins, out List<long> takerOutputs, out long takerRest)
		{
			takerOutputs = [];
			takerRest = 0;

			var makerOutSum = units.Sum(x => x.Amount);
			var ownersByAmount = new Dictionary<long, List<int>>();
			foreach (var unit in units)
			{
				if (!ownersByAmount.TryGetValue(unit.Amount, out var owners))
				{
					ownersByAmount[unit.Amount] = owners = [];
				}

				owners.Add(unit.Owner);
			}

			// A maker whose first output is the amount the taker keeps: the taker must keep an output.
			var keepsLevel = units.Any(x => x.OfTakerLevel);
			var levelAmount = keepsLevel ? units.First(x => x.OfTakerLevel).Amount : -1;

			var joined = new List<long>();
			long joinedSum = 0;

			long Rest(int joinCount, long joinSum, bool withRestOutput) =>
				_totalIn - makerOutSum - joinSum
				- Settlement.TransactionFee(_inputCount, units.Count + joinCount + (withRestOutput ? 1 : 0), _feeRate).Satoshi;

			bool CanJoin(long amount) =>
				keepsLevel
					? Rest(joined.Count + 1, joinedSum + amount, withRestOutput: true) >= _minOutput
					: Rest(joined.Count + 1, joinedSum + amount, withRestOutput: false) >= 0;

			void Join(long amount)
			{
				joined.Add(amount);
				joinedSum += amount;
			}

			// The makers that have no private output without the taker. A Merge or Exit maker needs a match for every
			// output it has: an Exit maker for its payment and for its change.
			for (var k = 0; k < _makers.Length; k++)
			{
				var own = units.Where(x => x.Owner == k).ToArray();
				bool HasMatch(Unit unit) =>
					unit.OfTakerLevel || joined.Contains(unit.Amount) || ownersByAmount[unit.Amount].Any(owner => owner != k);

				if (Settlement.NeedsEveryOutputPrivate(_makers[k].Kind!.Value))
				{
					foreach (var unit in own.OrderByDescending(x => x.Amount))
					{
						if (HasMatch(unit))
						{
							continue;
						}

						if (!CanJoin(unit.Amount))
						{
							return false;
						}

						Join(unit.Amount);
					}

					continue;
				}

				if (own.Any(HasMatch))
				{
					continue;
				}

				var amount = own.Select(x => x.Amount).OrderByDescending(x => x).FirstOrDefault(CanJoin);
				if (amount == 0)
				{
					return false;
				}

				Join(amount);
			}

			var open = ownersByAmount.Keys.Where(x => x != levelAmount && !joined.Contains(x)).ToArray();
			if (joins == Joins.All)
			{
				foreach (var amount in open.OrderByDescending(x => x))
				{
					if (CanJoin(amount))
					{
						Join(amount);
					}
				}
			}
			else
			{
				var worth = open
					.Select(amount => (Amount: amount, Net: EstimateJoin(amount, ownersByAmount, units)))
					.OrderByDescending(x => x.Net)
					.ToArray();

				foreach (var (amount, net) in worth)
				{
					// Without a match of its own the taker would have made the coinjoin for nothing.
					var isNeededForTaker = joined.Count == 0 && !keepsLevel;
					if ((isNeededForTaker || (joins == Joins.Profitable && net > 0)) && CanJoin(amount))
					{
						Join(amount);
					}
				}
			}

			var rest = Rest(joined.Count, joinedSum, withRestOutput: true);
			if (rest >= _minOutput)
			{
				// Two outputs of the taker of the same value would pass for a match that is none.
				takerRest = joined.Contains(rest) ? rest - 1 : rest;
			}
			else if (keepsLevel || Rest(joined.Count, joinedSum, withRestOutput: false) < 0)
			{
				return false;
			}

			takerOutputs = [.. joined];
			if (takerRest >= _minOutput)
			{
				takerOutputs.Add(takerRest);
			}
			else
			{
				takerRest = 0;
			}

			return takerOutputs.Count > 0;
		}

		/// <summary>
		/// A rough guess of what one more output of an amount is worth to the taker: the points it adds for everyone who has
		/// that amount, at the price that applies to each, a penalty that it saves, less the mining fee of the output.
		/// </summary>
		private decimal EstimateJoin(long amount, Dictionary<long, List<int>> ownersByAmount, List<Unit> units)
		{
			var owners = ownersByAmount[amount];

			// What the outputs of an amount count when they are paid for: each further match counts less.
			decimal Priced(int outputsOfTheAmount) =>
				Settlement.PricedPoints(Math.Min(_maximumScore, AnonymityPoints.GroupScore(outputsOfTheAmount)));

			var before = Priced(owners.Count);
			var after = Priced(owners.Count + 1);
			decimal gain = 0;

			foreach (var k in owners)
			{
				var maker = _makers[k];
				var own = units.Where(x => x.Owner == k).ToArray();
				var total = own.Sum(x => x.Amount);
				var received = own.Sum(x => x.Amount * Priced(ownersByAmount[x.Amount].Count)) / total;
				var contributed = Settlement.PricedContributedPoints(maker.Inputs);

				// A maker that is still below where it came from is paid less for every point more, if it is paid at all.
				// One that is above pays more.
				var price = received >= contributed
					? maker.BuyPrice
					: Settlement.HasSellRate(maker.Kind!.Value) ? maker.SellPrice : 0;
				gain += price * (after - before) * amount / total;

				if (owners.Count == 1 && own.All(x => x.Amount == amount || ownersByAmount[x.Amount].Count > 1))
				{
					// The only change output of the maker becomes private: an Entry maker then pays its part of the mining
					// fee, and for a Split maker the taker pays no penalty.
					var kind = maker.Kind!.Value;
					gain += (Settlement.MakerFee(kind, own.Length, allPrivate: true, maker.OfferFeeRate!)
							- Settlement.MakerFee(kind, own.Length, allPrivate: false, maker.OfferFeeRate!)).Satoshi
						+ Settlement.Penalty(kind, allPrivate: false, maker.OfferFeeRate!).Satoshi;
				}
			}

			gain += _taker.BuyPrice * after * amount / _takerIn;
			return gain - Settlement.Fee(Settlement.OutputVBytes, _feeRate).Satoshi;
		}

		private CoinjoinPlan? Finish(List<long>[] makerOutputs, List<long> takerOutputs, CoinjoinOutput[][] described, long[] owed, Money[] all)
		{
			var outputCount = all.Length;
			var miningFee = _totalIn - all.Sum(x => x.Satoshi);
			if (Settlement.TransactionVBytes(_inputCount, outputCount) > Settlement.MaxStandardVBytes
				|| miningFee < Settlement.TransactionFee(_inputCount, outputCount, _feeRate).Satoshi
				|| all.Any(x => x < Settlement.MinOutput)
				|| takerOutputs.Distinct().Count() != takerOutputs.Count)
			{
				return null;
			}

			var plans = new List<ParticipantPlan>();
			for (var k = 0; k < _makers.Length; k++)
			{
				var maker = _makers[k];
				var kind = maker.Kind!.Value;
				var outputs = described[k];

				// What every maker checks before it signs.
				if (outputs.Length < 1
					|| outputs.Length > Settlement.MaxOutputCount(kind)
					|| (kind == OfferKind.Exit && outputs.Length != Settlement.ExitOutputCount(maker.InputSum, maker.Payment!))
					|| !outputs.Any(x => x.IsPrivate)
					|| (Settlement.NeedsEveryOutputPrivate(kind) && !outputs.All(x => x.IsPrivate))
					|| makerOutputs[k].Sum() < owed[k])
				{
					return null;
				}

				var contributed = Settlement.ContributedPoints(maker.Inputs);
				var received = Settlement.ReceivedPoints(outputs);
				plans.Add(new ParticipantPlan(
					maker,
					outputs,
					Money.Satoshis(owed[k]),
					contributed,
					received,
					Settlement.PointsPayment(
						kind,
						Settlement.PricedContributedPoints(maker.Inputs),
						Settlement.PricedReceivedPoints(outputs),
						maker.BuyPrice,
						maker.SellPrice)));
			}

			var own = Settlement.DescribeOutputs([.. takerOutputs.Select(Money.Satoshis)], all, _maximumScore);
			var ownContributed = Settlement.ContributedPoints(_taker.Inputs);
			var ownReceived = Settlement.ReceivedPoints(own);
			var balance = takerOutputs.Sum() - _takerIn;

			// The points of the taker itself are worth to it what its wallet pays and asks for points in sats, on the same
			// scale as for a maker. A change output of its own has to enter the pool again, which costs the mining fee
			// of an input.
			var ownPricedContributed = Settlement.PricedContributedPoints(_taker.Inputs);
			var ownPricedReceived = Settlement.PricedReceivedPoints(own);
			var objective = balance
				+ (ownPricedReceived >= ownPricedContributed
					? (ownPricedReceived - ownPricedContributed) * _taker.BuyPrice
					: -(ownPricedContributed - ownPricedReceived) * _taker.SellPrice)
				- (own.All(x => x.IsPrivate) ? 0 : Settlement.Fee(Settlement.InputVBytes, _feeRate).Satoshi);

			plans.Insert(0, new ParticipantPlan(_taker, own, Money.Satoshis(takerOutputs.Sum()), ownContributed, ownReceived, Money.Zero));

			return new CoinjoinPlan(
				_maximumScore,
				plans,
				Money.Satoshis(miningFee),
				Money.Satoshis(balance),
				own.Any(x => x.IsPrivate),
				objective);
		}
	}
}
