namespace BlackHole.JoinMarket;

/// <summary>An input of a coinjoin as the taker and its owner see it.</summary>
/// <param name="Score">What the input counts in the coinjoin: 1 if it had a match in its origin transaction, also as one of a pair, else 0.</param>
/// <param name="Points">The anonymity points the coin carries: the point value of its origin transaction if it is matched there, else 0.</param>
public record CoinjoinInput(OutPoint Outpoint, Money Amount, decimal Score, decimal Points)
{
	public bool IsMatched => Score > 0;
}

/// <summary>
/// Who owes what in a coinjoin of a taker with makers. The taker and every maker compute this by themselves
/// and must arrive at the same sats, so everything here is exact arithmetic with fixed rounding.
/// </summary>
public static class Settlement
{
	/// <summary>The sizes of a Taproot input and output and of what a transaction has besides them, in virtual bytes.</summary>
	public const decimal InputVBytes = 57.5m;

	public const decimal OutputVBytes = 43m;
	public const decimal OverheadVBytes = 10.5m;

	/// <summary>
	/// A smaller Taproot output is not relayed. What is left of a participant below this cannot be paid out
	/// and goes to the miners.
	/// </summary>
	public static readonly Money MinOutput = Money.Satoshis(330);

	/// <summary>A mining fee is rounded up to the whole sat.</summary>
	public static Money Fee(decimal virtualBytes, FeeRate feeRate) =>
		Money.Satoshis(Math.Ceiling(virtualBytes * feeRate.SatoshiPerByte));

	/// <summary>What a maker gets from the taker for an output without a match: enough to enter the pool again.</summary>
	public static Money UnmatchedOutputCompensation(FeeRate feeRate) => Fee(InputVBytes, feeRate);

	/// <summary>
	/// The points a maker comes with: the points of its coins, weighted by what every coin contributes to the value target
	/// of the taker. The coins with the least points are counted first, so what a maker brings beyond the target
	/// is taken from its best coins and does not count.
	/// </summary>
	public static decimal OriginPoints(IEnumerable<CoinjoinInput> inputs, Money valueTarget)
	{
		if (valueTarget <= Money.Zero)
		{
			return 0;
		}

		var remaining = valueTarget.Satoshi;
		decimal weighted = 0;
		foreach (var input in inputs.OrderBy(x => x.Points).ThenBy(x => x.Outpoint.ToString(), StringComparer.Ordinal))
		{
			var counted = Math.Min(remaining, input.Amount.Satoshi);
			weighted += counted * input.Points;
			remaining -= counted;
			if (remaining == 0)
			{
				break;
			}
		}

		return weighted / valueTarget.Satoshi;
	}

	/// <summary>
	/// The payment for the points a maker swaps. Positive: the maker earns, its coins lose points and it asked a price for that.
	/// Negative: the maker pays for the points its coins gain. Rounded down to the whole sat.
	/// </summary>
	public static Money PointsPayment(decimal originPoints, decimal newPoints, Money buyRate, Money sellRate) =>
		originPoints > newPoints
			? Money.Satoshis(Math.Floor((originPoints - newPoints) * sellRate.Satoshi))
			: -Money.Satoshis(Math.Floor((newPoints - originPoints) * buyRate.Satoshi));

	/// <summary>
	/// What the outputs of a maker must add up to: its inputs, less the mining fee of the unmatched inputs it added,
	/// plus the compensation for every unmatched output it is given, plus or minus the payment for points.
	/// </summary>
	/// <param name="newPoints">The point value of the coinjoin.</param>
	/// <param name="unmatchedOutputs">How many outputs of the maker have no match in the coinjoin.</param>
	public static Money MakerEntitlement(
		IReadOnlyCollection<CoinjoinInput> inputs,
		Money valueTarget,
		Money buyRate,
		Money sellRate,
		decimal newPoints,
		int unmatchedOutputs,
		FeeRate feeRate)
	{
		var unmatchedInputs = inputs.Count(x => !x.IsMatched);

		return inputs.Sum(x => x.Amount)
			- Fee(unmatchedInputs * InputVBytes, feeRate)
			+ (unmatchedOutputs * UnmatchedOutputCompensation(feeRate))
			+ PointsPayment(OriginPoints(inputs, valueTarget), newPoints, buyRate, sellRate);
	}

	/// <summary>The mining fee of a transaction of Taproot inputs and outputs.</summary>
	public static Money TransactionFee(int inputCount, int outputCount, FeeRate feeRate) =>
		Fee(OverheadVBytes + (inputCount * InputVBytes) + (outputCount * OutputVBytes), feeRate);
}
