namespace BlackHole.JoinMarket;

/// <summary>
/// Anonymity Points (AP): what a coin gained from the equal amounts of the transaction that created it.
/// Unlike bitcoin, the points of an output are not inherited: they are destroyed when the output is spent,
/// and the points of the new transaction take their place.
/// </summary>
public static class AnonymityPoints
{
	/// <summary>
	/// Counts up when the rules of scoring change. Point values that a wallet file keeps from older rules are thrown away
	/// and asked from the node again.
	/// </summary>
	public const int RulesVersion = 2;

	/// <summary>An output is matched when at least this many outputs of its transaction have exactly its value.</summary>
	public const int FullMatchCount = 3;

	/// <summary>
	/// The score of every output of a transaction: 1 with 3 or more outputs of exactly the same value,
	/// half a point with exactly 2, and 0 for an output with no match (a change output).
	/// </summary>
	public static decimal[] OutputScores(IReadOnlyList<Money> outputValues)
	{
		var counts = new Dictionary<long, int>();
		foreach (var value in outputValues)
		{
			counts[value.Satoshi] = counts.GetValueOrDefault(value.Satoshi) + 1;
		}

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
	/// What an output counts when it is spent as an input of a later transaction: a full point if it had any match
	/// in its origin transaction, also as one of a pair, and 0 if it had none. The half point of a pair applies
	/// only on the output side of the transaction that creates the pair.
	/// </summary>
	public static decimal InputScore(Transaction originTransaction, uint index) =>
		OutputScore(originTransaction, index) > 0 ? 1m : 0m;

	/// <summary>
	/// The point value of a transaction: the sum of what its inputs count, by their origin transactions,
	/// or the sum of the scores of its own outputs, whichever is lower.
	/// </summary>
	public static decimal TransactionPoints(IEnumerable<decimal> inputScores, IEnumerable<decimal> outputScores) =>
		Math.Min(inputScores.Sum(), outputScores.Sum());

	/// <param name="originTransactions">The transactions that created the outputs the transaction spends, by id.</param>
	/// <exception cref="KeyNotFoundException">An origin transaction is missing.</exception>
	public static decimal TransactionPoints(Transaction transaction, IReadOnlyDictionary<uint256, Transaction> originTransactions)
	{
		// Newly mined coins have no origin transaction, so they bring no points.
		var inputScores = transaction.IsCoinBase
			? []
			: transaction.Inputs.Select(input => InputScore(originTransactions[input.PrevOut.Hash], input.PrevOut.N));

		return TransactionPoints(inputScores, OutputScores(transaction));
	}

	/// <summary>
	/// What one output carries: the whole point value of its transaction when it is matched, also when it is matched
	/// only as a pair, and nothing when it is not matched. A pair counts half in the sums of the transaction,
	/// so it lowers the value of the transaction once. It is not halved a second time here.
	/// </summary>
	public static decimal CoinPoints(decimal transactionPoints, decimal outputScore) =>
		outputScore > 0 ? transactionPoints : 0;

	/// <summary>Points are shown without trailing zeros: 3, 1.5.</summary>
	public static string ToDisplayString(decimal points) =>
		points.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}
