using System.Globalization;

namespace WalletWasabi.JoinMarket.OrderBook;

/// <summary>A coin of a wallet as the maker's side of the market sees it.</summary>
/// <param name="Id">What tells the coins of a wallet apart.</param>
/// <param name="Origin">The transaction that created the coin. Of the coins of one transaction, one counts in an offer.</param>
/// <param name="Amount">What the coin holds, in sats.</param>
/// <param name="Points">The anonymity points of the coin. Null while the wallet does not know them.</param>
/// <param name="IsBond">Whether the coin is locked in a fidelity bond.</param>
public sealed record MarketCoin(string Id, string Origin, long Amount, decimal? Points, bool IsBond = false)
{
	/// <summary>Whether the coin is private: it has at least one anonymity point. Only private coins make a bond.</summary>
	public bool IsPrivate => Points >= 1;

	/// <summary>
	/// Whether the coin has anonymity points at all. A coin without points counts in an offer like any other, and has
	/// none to sell. A coin whose points the wallet does not know yet is taken as one without.
	/// </summary>
	public bool HasPoints => Points > 0;
}

/// <summary>The column that the list of the coins is sorted by.</summary>
public enum CoinSortKey
{
	Amount,
	Points
}

/// <summary>What the coins of a maker's list are picked for. Each of the two has a list of its own.</summary>
public enum MakerForm
{
	/// <summary>A fidelity bond. Its list and its form are on the page that "Create a Bond" of the settings opens.</summary>
	Bond,

	/// <summary>An offer. Its list and its form are the Maker tab of the Coinjoin dialog.</summary>
	Offers
}

/// <summary>What a selection of coins is worth as an offer.</summary>
/// <param name="Points">
/// The anonymity points of the offer: the mean of the points of the first three selected coins, weighted by their
/// amounts. A coin without points counts in it with none, so an offer of such coins has no points.
/// </param>
/// <param name="Amount">The most that the offer may be for, in sats: the three largest selected coins of different transactions.</param>
/// <param name="WithoutPoints">The selected coins that have no anonymity points. They count like the others, and have nothing to sell.</param>
/// <param name="SharedOrigin">The selected coins that come from the same transaction as a larger selected coin. They are not counted.</param>
/// <param name="Extra">The selected coins beyond the first three. They only add the cost of their inputs.</param>
public sealed record OfferFigures(decimal Points, long Amount, IReadOnlyList<string> WithoutPoints, IReadOnlyList<string> SharedOrigin, IReadOnlyList<string> Extra)
{
	/// <summary>The points as the button of the offer shows them: with one decimal.</summary>
	public string PointsText => MakerCoins.FormatPoints(Points);

	/// <summary>
	/// Whether the offer has anonymity points to sell. An offer without any lists a sell rate of 0: whatever a
	/// transaction is worth, such a maker loses no points in it.
	/// </summary>
	public bool HasPoints => Points > 0;
}

/// <summary>The rules by which a maker's coins are ordered, picked and counted.</summary>
public static class MakerCoins
{
	/// <summary>How many coins of an offer count: the taker pays for the inputs of that many, and they make the amount of the offer.</summary>
	public const int CountedCoins = 3;

	/// <summary>
	/// The order in which coins are picked by themselves: by the column that the list is sorted by, in its direction.
	/// Between coins that the column does not tell apart, the larger one goes first, or the one of more points.
	/// </summary>
	public static Comparison<MarketCoin> GetOrder(CoinSortKey sortKey, bool ascending) =>
		(a, b) =>
		{
			var byAmount = b.Amount.CompareTo(a.Amount);
			var byPoints = (b.Points ?? -1).CompareTo(a.Points ?? -1);
			var direction = ascending ? -1 : 1;

			return sortKey == CoinSortKey.Points
				? (byPoints != 0 ? direction * byPoints : byAmount)
				: (byAmount != 0 ? direction * byAmount : byPoints);
		};

	/// <summary>The coins in the order in which they are picked by themselves. Coins that the order does not tell apart stay as they were given.</summary>
	public static IEnumerable<MarketCoin> Sort(IEnumerable<MarketCoin> coins, CoinSortKey sortKey, bool ascending) =>
		coins.Order(Comparer<MarketCoin>.Create(GetOrder(sortKey, ascending)));

	/// <summary>
	/// The coins that an offer starts with: the first three coins in the order of the list, each of a different
	/// transaction, and none that is locked or in an offer already. Whether a coin has anonymity points does not
	/// matter for that: a list that is sorted by points has the coins with the most points first.
	/// </summary>
	/// <param name="taken">The coins that posted offers hold.</param>
	public static IReadOnlyList<string> GetDefaultOfferCoins(IEnumerable<MarketCoin> coins, IReadOnlySet<string> taken, CoinSortKey sortKey, bool ascending)
	{
		var origins = new HashSet<string>();
		var ids = new List<string>();

		foreach (var coin in Sort(coins.Where(coin => !coin.IsBond && !taken.Contains(coin.Id)), sortKey, ascending))
		{
			if (ids.Count < CountedCoins && origins.Add(coin.Origin))
			{
				ids.Add(coin.Id);
			}
		}

		return ids;
	}

	/// <summary>
	/// The coin that a fidelity bond starts with: the first private coin in the order of the list that is neither
	/// locked nor in an offer. A bond takes private coins only.
	/// </summary>
	/// <param name="taken">The coins that posted offers hold.</param>
	public static IReadOnlyList<string> GetDefaultBondCoins(IEnumerable<MarketCoin> coins, IReadOnlySet<string> taken, CoinSortKey sortKey, bool ascending) =>
		[.. Sort(coins.Where(coin => !coin.IsBond && !taken.Contains(coin.Id) && coin.IsPrivate), sortKey, ascending).Take(1).Select(coin => coin.Id)];

	/// <summary>What the selected coins are worth as an offer.</summary>
	public static OfferFigures GetOfferFigures(IReadOnlyList<MarketCoin> coins, IReadOnlySet<string> selected, CoinSortKey sortKey, bool ascending)
	{
		var selection = coins.Where(coin => selected.Contains(coin.Id)).ToArray();
		var ordered = Sort(selection, sortKey, ascending).ToArray();

		// The points of the offer are those of the first three coins, whatever transactions they come from. A coin
		// without points, or with points that are not known yet, counts with none.
		var counted = ordered.Take(CountedCoins).ToArray();
		var countedAmount = counted.Sum(coin => coin.Amount);
		var points = countedAmount > 0 ? counted.Sum(coin => coin.Amount * (coin.Points ?? 0m)) / countedAmount : 0m;

		// The amount of the offer is that of the three largest coins of different transactions.
		long amount = 0;
		var origins = new HashSet<string>();
		var taken = 0;

		foreach (var coin in ordered.OrderByDescending(coin => coin.Amount))
		{
			if (taken >= CountedCoins)
			{
				break;
			}

			if (!origins.Add(coin.Origin))
			{
				continue;
			}

			amount += coin.Amount;
			taken++;
		}

		var sharedOrigin = new List<string>();
		var largestOfOrigin = new HashSet<string>();

		foreach (var coin in selection.OrderByDescending(coin => coin.Amount))
		{
			if (!largestOfOrigin.Add(coin.Origin))
			{
				sharedOrigin.Add(coin.Id);
			}
		}

		return new OfferFigures(
			points,
			amount,
			[.. selection.Where(coin => !coin.HasPoints).Select(coin => coin.Id)],
			sharedOrigin,
			[.. ordered.Skip(CountedCoins).Select(coin => coin.Id)]);
	}

	/// <summary>Points as the button of an offer and the card of a posted offer show them: with one decimal, a half of a tenth rounded up.</summary>
	public static string FormatPoints(decimal points) =>
		(Math.Floor(points * 10 + 0.5m) / 10).ToString("0.0", CultureInfo.InvariantCulture);
}
