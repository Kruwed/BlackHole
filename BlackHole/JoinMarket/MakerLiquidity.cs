using BlackHole.Blockchain.TransactionOutputs;

namespace BlackHole.JoinMarket;

/// <summary>Which coins a maker offers.</summary>
public static class MakerLiquidity
{
	/// <summary>A taker pays the mining fee for up to this many matched inputs of a maker.</summary>
	public const int MaxMatchedInputs = 3;

	/// <summary>
	/// The 3 largest matched coins that come from different transactions. A coin is matched when its amount had a match
	/// in the transaction that created it, whatever that transaction is worth. Its points must be known:
	/// they are what the maker is paid for.
	/// </summary>
	public static SmartCoin[] SelectCoins(IEnumerable<SmartCoin> coins) =>
		coins
			.Where(coin => coin.Confirmed && coin.IsAvailable() && !coin.IsBanned && IsMatched(coin) && coin.AnonymityPoints is not null)
			.GroupBy(coin => coin.TransactionId)
			.Select(sameTransaction => sameTransaction.MaxBy(coin => coin.Amount)!)
			.OrderByDescending(coin => coin.Amount)
			.ThenBy(coin => coin.Outpoint.ToString(), StringComparer.Ordinal)
			.Take(MaxMatchedInputs)
			.ToArray();

	public static Money MaxAmount(IEnumerable<SmartCoin> coins) =>
		SelectCoins(coins).Sum(coin => coin.Amount);

	public static bool IsMatched(SmartCoin coin) =>
		AnonymityPoints.OutputScore(coin.Transaction.Transaction, coin.Index) > 0;
}
