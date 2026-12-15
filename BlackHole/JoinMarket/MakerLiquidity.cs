using BlackHole.Blockchain.TransactionOutputs;

namespace BlackHole.JoinMarket;

/// <summary>An offer of this wallet: the coins it is made of.</summary>
/// <param name="Id">The name of the offer among the offers of the wallet.</param>
/// <param name="Value">What the offer is listed for, see <see cref="MakerOffer"/>.</param>
/// <param name="Payment">The payment of an Exit offer.</param>
public record OwnOffer(string Id, OfferKind Kind, SmartCoin[] Coins, Money Value, ExitPayment? Payment = null);

/// <summary>Which coins a maker offers, and in which kind of offer.</summary>
public static class MakerLiquidity
{
	/// <summary>
	/// The offers of a wallet, at most one of every kind, so that a listing links only a few coins of the wallet to each other:
	/// <list type="bullet">
	/// <item>
	/// Exit, if the owner asked for a payment: the smallest matched coin that pays for it and keeps a change, or the coin
	/// the payment is tied to. Listed for the larger of its two outputs.
	/// </item>
	/// <item>Split: the largest matched coin that is left.</item>
	/// <item>Merge: the two smallest matched coins that are left. Listed for the larger of the two.</item>
	/// <item>
	/// Clone: of the matched coins that are left, the one that carries the fewest points, which has the most to gain from
	/// being mixed again; of several, the largest.
	/// </item>
	/// <item>Entry: the largest coin without a match.</item>
	/// </list>
	/// </summary>
	public static IReadOnlyList<OwnOffer> SelectOffers(IEnumerable<SmartCoin> coins, MakerSettings settings, Network network)
	{
		var minimum = MinCoinValue(settings);
		var offerable = coins
			.Where(coin => IsOfferable(coin) && coin.Amount >= minimum)
			.OrderByDescending(coin => coin.Amount)
			.ThenBy(coin => coin.Outpoint.ToString(), StringComparer.Ordinal)
			.ToArray();
		var matched = offerable.Where(IsMatched).ToList();
		var offers = new List<OwnOffer>();

		if (settings.Payment is { } payment && TryGetPaymentScript(payment, network) is not null && payment.Amount >= Settlement.MinOutput)
		{
			// The change must stay an output after the mining fee and the payment for points are taken from it.
			// A payment that was signed into a coinjoin once is made from the coin of that coinjoin and no other.
			var needed = payment.Amount + minimum;
			var chosen = payment.Coin is { } bound
				? matched.FirstOrDefault(coin => coin.Outpoint == bound && coin.Amount >= needed)
				: matched.LastOrDefault(coin => coin.Amount >= needed);
			if (chosen is { } coin)
			{
				matched.Remove(coin);
				offers.Add(new OwnOffer("exit", OfferKind.Exit, [coin], Money.Max(payment.Amount, coin.Amount - payment.Amount), payment));
			}
		}

		if (settings.OfferSplit && matched.Count > 0)
		{
			var coin = matched[0];
			matched.RemoveAt(0);
			offers.Add(new OwnOffer("split", OfferKind.Split, [coin], coin.Amount));
		}

		if (settings.OfferMerge && matched.Count >= 2)
		{
			// The offer is listed for the larger of the two coins.
			SmartCoin[] pair = [matched[^1], matched[^2]];
			matched.RemoveRange(matched.Count - 2, 2);
			offers.Add(new OwnOffer("merge", OfferKind.Merge, pair, pair.Max(x => x.Amount)!));
		}

		if (settings.OfferClone && matched.Count > 0)
		{
			// The coins are in the order of their amounts, the largest first, and stay so among those with as many points.
			var coin = matched.OrderBy(x => x.AnonymityPoints).First();
			matched.Remove(coin);
			offers.Add(new OwnOffer("clone", OfferKind.Clone, [coin], coin.Amount));
		}

		if (settings.OfferEntry && offerable.FirstOrDefault(coin => !IsMatched(coin)) is { } unmatched)
		{
			offers.Add(new OwnOffer("entry", OfferKind.Entry, [unmatched], unmatched.Amount));
		}

		return offers;
	}

	/// <summary>
	/// A coin can go into an offer: it is confirmed, free, a Taproot coin, and the wallet knows the points it carries,
	/// because they are what the maker is paid for.
	/// </summary>
	public static bool IsOfferable(SmartCoin coin) =>
		coin.Confirmed
		&& coin.IsAvailable()
		&& !coin.IsBanned
		&& coin.AnonymityPoints is not null
		&& coin.ScriptPubKey.IsScriptType(ScriptType.Taproot);

	/// <summary>A coin is matched when its amount had a match in the transaction that created it, whatever points it carries.</summary>
	public static bool IsMatched(SmartCoin coin) =>
		AnonymityPoints.OutputScore(coin.Transaction.Transaction, coin.Index) > 0;

	/// <summary>
	/// A smaller coin is not offered: what the maker may have to pay from it, the most it pays of the mining fee (two
	/// outputs, as an Exit maker) at the fee rate it posts and the most points it can gain at its buying price, could
	/// leave no output.
	/// </summary>
	public static Money MinCoinValue(MakerSettings settings) =>
		Settlement.MinOutput
		+ Settlement.Fee(2 * Settlement.OutputVBytes, new FeeRate(settings.FeeRate))
		+ Settlement.PointsValue(Settlement.PricedPoints(AnonymityPoints.MaxScore), settings.BuyPrice);

	/// <summary>The script a payment goes to, <c>null</c> if the address is not a Taproot address of the network.</summary>
	public static Script? TryGetPaymentScript(ExitPayment payment, Network network)
	{
		try
		{
			var script = BitcoinAddress.Create(payment.Address.Trim(), network).ScriptPubKey;
			return script.IsScriptType(ScriptType.Taproot) ? script : null;
		}
		catch (FormatException)
		{
			return null;
		}
	}
}
