namespace BlackHole.JoinMarket;

/// <param name="ValueTarget">What the taker asked the maker to bring. Not used for the taker.</param>
public record CoinjoinParticipant(
	string Id,
	bool IsTaker,
	IReadOnlyList<CoinjoinInput> Inputs,
	Money ValueTarget,
	Money BuyRate,
	Money SellRate)
{
	public Money InputSum => Inputs.Sum(x => x.Amount);
}

/// <param name="Entitlement">What the outputs of the participant were to add up to.</param>
/// <param name="PointsPayment">For a maker: positive if it earns sats for points it loses, negative if it pays for points it gains.</param>
public record ParticipantPlan(
	CoinjoinParticipant Participant,
	IReadOnlyList<Money> Outputs,
	Money Entitlement,
	decimal OriginPoints,
	Money PointsPayment);

/// <param name="Points">The point value of the coinjoin.</param>
/// <param name="TakerBalance">What the taker ends with compared to what it brought: its income from points less everything it pays.</param>
public record CoinjoinPlan(
	decimal Points,
	IReadOnlyList<ParticipantPlan> Participants,
	Money MiningFee,
	Money TakerBalance)
{
	public IEnumerable<Money> AllOutputs => Participants.SelectMany(x => x.Outputs);
}

/// <summary>
/// The taker decides the output amounts of the coinjoin. It looks for the amounts that leave it with the most sats:
/// points that makers pay for on one side, mining fees and the extra cost of outputs without a match on the other.
/// </summary>
/// <remarks>
/// The amounts are made in layers. The smallest participant sets the amount of the first layer and everyone gets one
/// output of it, which uses that participant up. The smallest of the rest sets the next layer, and so on while at least
/// two participants are left. Only the largest participant ends with an output that has no match. The taker may also stop
/// after fewer layers and hand out the rest as unmatched outputs, when the points of more layers are not worth their fees.
/// </remarks>
public static class CoinjoinPlanner
{
	private const int MaxRounds = 40;

	/// <returns>The best plan for the taker, <c>null</c> if the participants cannot make a coinjoin.</returns>
	public static CoinjoinPlan? Plan(IReadOnlyList<CoinjoinParticipant> participants, FeeRate feeRate)
	{
		if (participants.Count(x => x.IsTaker) != 1 || participants.Count < 2 || participants.Any(x => x.Inputs.Count == 0))
		{
			return null;
		}

		CoinjoinPlan? best = null;
		for (var maxLayers = 1; maxLayers <= participants.Count; maxLayers++)
		{
			if (Plan(participants, feeRate, maxLayers) is { } plan
				&& (best is null || plan.TakerBalance >= best.TakerBalance))
			{
				best = plan;
			}
		}

		return best;
	}

	/// <summary>
	/// What everyone is owed depends on the point value and on who gets an unmatched output, and both depend on the amounts.
	/// So the plan is made with a guess and made again with what came out, until nothing changes.
	/// </summary>
	public static CoinjoinPlan? Plan(IReadOnlyList<CoinjoinParticipant> participants, FeeRate feeRate, int maxLayers)
	{
		var inputScores = participants.SelectMany(x => x.Inputs).Sum(x => x.Score);
		Money totalIn = participants.Sum(x => x.InputSum);
		var inputCount = participants.Sum(x => x.Inputs.Count);
		var taker = participants.Single(x => x.IsTaker);

		decimal points = 0;
		var unmatched = participants.ToDictionary(x => x.Id, _ => 0);
		var outputCount = participants.Count;
		var topUp = Money.Zero;
		var seen = new HashSet<string>();

		for (var round = 0; round < MaxRounds; round++)
		{
			var entitlements = new Dictionary<string, Money>();
			foreach (var maker in participants.Where(x => !x.IsTaker))
			{
				entitlements[maker.Id] = Settlement.MakerEntitlement(maker.Inputs, maker.ValueTarget, maker.BuyRate, maker.SellRate, points, unmatched[maker.Id], feeRate);
			}

			// The taker is left with everything else. It pays the whole mining fee (the makers gave their part with
			// their entitlement) and what it adds to the amounts of makers so that nothing of theirs is lost as dust.
			Money owedToMakers = entitlements.Values.Sum();
			var miningFee = Settlement.TransactionFee(inputCount, outputCount, feeRate);
			entitlements[taker.Id] = totalIn - owedToMakers - miningFee - topUp;

			if (entitlements.Values.Any(x => x < Settlement.MinOutput))
			{
				return null;
			}

			var outputs = MakeLayers(participants, entitlements, maxLayers);

			var allAmounts = outputs.Values.SelectMany(x => x).ToArray();
			var scoreByAmount = allAmounts.Zip(AnonymityPoints.OutputScores(allAmounts)).GroupBy(x => x.First).ToDictionary(x => x.Key, x => x.First().Second);
			var newPoints = AnonymityPoints.TransactionPoints([inputScores], allAmounts.Select(x => scoreByAmount[x]));
			var newUnmatched = outputs.ToDictionary(x => x.Key, x => x.Value.Count(amount => scoreByAmount[amount] == 0));
			Money paidToMakers = outputs.Where(x => x.Key != taker.Id).SelectMany(x => x.Value).Sum();
			var newTopUp = paidToMakers - owedToMakers;

			if (newPoints == points && allAmounts.Length == outputCount && newTopUp == topUp && participants.All(x => newUnmatched[x.Id] == unmatched[x.Id]))
			{
				Money paidOut = allAmounts.Sum();
				Money takerOut = outputs[taker.Id].Sum();
				return new CoinjoinPlan(
					points,
					[.. participants.Select(x => new ParticipantPlan(
						x,
						outputs[x.Id],
						entitlements[x.Id],
						x.IsTaker ? 0 : Settlement.OriginPoints(x.Inputs, x.ValueTarget),
						x.IsTaker ? Money.Zero : Settlement.PointsPayment(Settlement.OriginPoints(x.Inputs, x.ValueTarget), points, x.BuyRate, x.SellRate)))],
					totalIn - paidOut,
					takerOut - taker.InputSum);
			}

			// A guess that comes back means the plan goes around in circles.
			var state = $"{newPoints}|{allAmounts.Length}|{newTopUp.Satoshi}|{string.Join(",", participants.Select(x => newUnmatched[x.Id]))}";
			if (!seen.Add(state))
			{
				return null;
			}

			points = newPoints;
			unmatched = newUnmatched;
			outputCount = allAmounts.Length;
			topUp = newTopUp;
		}

		return null;
	}

	/// <summary>
	/// A maker always gets all it is owed. Where the rest of two participants is so close that the difference could not
	/// be paid out as an output, the layer takes the larger amount and the taker adds the difference for the smaller maker.
	/// Only the taker itself may be left with dust, which goes to the miners.
	/// </summary>
	private static Dictionary<string, List<Money>> MakeLayers(IReadOnlyList<CoinjoinParticipant> participants, Dictionary<string, Money> entitlements, int maxLayers)
	{
		var takerId = participants.Single(x => x.IsTaker).Id;
		var outputs = participants.ToDictionary(x => x.Id, _ => new List<Money>());
		var rest = new Dictionary<string, Money>(entitlements);

		for (var layer = 0; layer < maxLayers; layer++)
		{
			var active = rest.Where(x => x.Value >= Settlement.MinOutput).OrderBy(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
			if (active.Length < 2)
			{
				break;
			}

			// The amount of the layer: the smallest rest, raised to the rest of every maker that is closer than
			// the smallest output to it.
			var amount = active[0].Value;
			foreach (var (id, value) in active)
			{
				if (id != takerId && value > amount && value < amount + Settlement.MinOutput)
				{
					amount = value;
				}
			}

			// The taker has nobody to add sats for it: it joins the layer only if it has the amount.
			var members = active.Where(x => x.Key != takerId || x.Value >= amount).Select(x => x.Key).ToArray();
			if (members.Length < 2)
			{
				break;
			}

			foreach (var id in members)
			{
				outputs[id].Add(amount);
				rest[id] = rest[id] > amount ? rest[id] - amount : Money.Zero;
			}
		}

		// What is left of a participant is an output of its own.
		foreach (var (id, amount) in rest)
		{
			if (amount >= Settlement.MinOutput)
			{
				outputs[id].Add(amount);
			}
		}

		return outputs;
	}
}
