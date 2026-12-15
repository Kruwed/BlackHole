namespace BlackHole.JoinMarket;

/// <summary>
/// Anonymity Points (AP): what a coin gained from the outputs of exactly its amount in the transaction that created it.
/// Unlike bitcoin, the points of an output are not inherited: they are destroyed when the output is spent,
/// and the points of the new transaction take their place.
/// </summary>
/// <remarks>
/// A coin carries as many points as its amount has matches in its transaction. Two things limit that:
/// what the inputs of the transaction weigh together, and <see cref="MaxScore"/>. The weight of an input is the number of
/// matches it had where it comes from, by the same calculation: an input that was one of 50 equal outputs weighs 50.
/// So two coins of one transaction can carry different points: one of 10 equal outputs carries 10, one of 50 carries 50.
/// </remarks>
public static class AnonymityPoints
{
	/// <summary>
	/// Counts up when the rules of scoring change. Point values that a wallet file keeps from older rules are thrown away
	/// and asked from the node again.
	/// </summary>
	public const int RulesVersion = 4;

	/// <summary>An output is fully matched when at least this many outputs of its transaction have exactly its value.</summary>
	public const int FullMatchCount = 3;

	/// <summary>
	/// No coin carries more points than this. A transaction that Bitcoin nodes relay has at most 100,000 virtual bytes,
	/// which is 696 Taproot inputs with two outputs for each of them. A larger transaction can only come from a miner,
	/// so it scores no more than the largest one that everybody can make.
	/// </summary>
	public const int MaxScore = 696;

	/// <summary>
	/// The score of every output of a transaction: 1 with 3 or more outputs of exactly the same value,
	/// half a point with exactly 2, and 0 for an output with no match (a change output).
	/// </summary>
	public static decimal[] OutputScores(IReadOnlyList<Money> outputValues)
	{
		var counts = CountValues(outputValues);
		var scores = new decimal[outputValues.Count];
		for (var i = 0; i < scores.Length; i++)
		{
			scores[i] = counts[outputValues[i].Satoshi] switch
			{
				>= FullMatchCount => 1m,
				2 => 0.5m,
				_ => 0m
			};
		}

		return scores;
	}

	public static decimal[] OutputScores(Transaction transaction) =>
		OutputScores(transaction.Outputs.Select(x => x.Value).ToArray());

	public static decimal OutputScore(Transaction transaction, uint index) =>
		OutputScores(transaction)[index];

	/// <summary>
	/// What the outputs of one value are worth together: their scores added up. That is their number when there are
	/// 3 or more of them, 1 for a pair (two halves), and 0 for an output without a match.
	/// </summary>
	public static decimal GroupScore(int outputsOfTheSameValue) =>
		outputsOfTheSameValue switch
		{
			>= FullMatchCount => outputsOfTheSameValue,
			2 => 1m,
			_ => 0m
		};

	/// <summary>For every output of a transaction, the <see cref="GroupScore"/> of the outputs that have its value.</summary>
	public static decimal[] GroupScores(IReadOnlyList<Money> outputValues)
	{
		var counts = CountValues(outputValues);
		return outputValues.Select(x => GroupScore(counts[x.Satoshi])).ToArray();
	}

	/// <summary>
	/// What an output weighs when it is spent as an input of a later transaction: the matches it had in its origin transaction,
	/// by the same calculation as for the points of an output, see <see cref="GroupScore"/>. One of 3 or more equal outputs
	/// weighs their number, one of a pair 1, and an output that had no match 0.
	/// </summary>
	/// <remarks>
	/// It is the number of matches and not the points that the coin carries: what the inputs of the origin transaction weighed
	/// limits the points, not the weight. Every coin starts without points, so if a coin weighed what it carries,
	/// no transaction could ever give the first point.
	/// </remarks>
	public static decimal InputWeight(Transaction originTransaction, uint index)
	{
		var value = originTransaction.Outputs[index].Value;
		return GroupScore(originTransaction.Outputs.Count(x => x.Value == value));
	}

	/// <summary>
	/// The most a coin of a transaction can carry: what the inputs of the transaction weigh together, see
	/// <see cref="InputWeight"/>, and never more than <see cref="MaxScore"/>.
	/// </summary>
	public static decimal MaximumScore(IEnumerable<decimal> inputWeights) =>
		Math.Min(inputWeights.Sum(), MaxScore);

	/// <param name="originTransactions">The transactions that created the outputs the transaction spends, by id.</param>
	/// <exception cref="KeyNotFoundException">An origin transaction is missing.</exception>
	public static decimal MaximumScore(Transaction transaction, IReadOnlyDictionary<uint256, Transaction> originTransactions) =>
		// Newly mined coins have no origin transaction, so they bring no points.
		transaction.IsCoinBase
			? 0
			: MaximumScore(transaction.Inputs.Select(input => InputWeight(originTransactions[input.PrevOut.Hash], input.PrevOut.N)));

	/// <summary>
	/// The points every output of a transaction carries: the matches of its own value, within the limit of the transaction.
	/// </summary>
	/// <param name="maximumScore">See <see cref="MaximumScore(IEnumerable{decimal})"/>.</param>
	public static decimal[] OutputPoints(IReadOnlyList<Money> outputValues, decimal maximumScore) =>
		GroupScores(outputValues).Select(x => Math.Min(x, maximumScore)).ToArray();

	/// <summary>What one output of a transaction carries.</summary>
	public static decimal CoinPoints(decimal maximumScore, Transaction transaction, uint index) =>
		OutputPoints(transaction.Outputs.Select(x => x.Value).ToArray(), maximumScore)[index];

	/// <summary>Points are shown without trailing zeros: 3, 1.5.</summary>
	public static string ToDisplayString(decimal points) =>
		points.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

	private static Dictionary<long, int> CountValues(IReadOnlyList<Money> outputValues)
	{
		var counts = new Dictionary<long, int>();
		foreach (var value in outputValues)
		{
			counts[value.Satoshi] = counts.GetValueOrDefault(value.Satoshi) + 1;
		}

		return counts;
	}
}
