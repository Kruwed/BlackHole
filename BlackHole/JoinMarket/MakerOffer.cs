using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using NNostr.Client;

namespace BlackHole.JoinMarket;

/// <summary>
/// One offer of a maker as it is listed: its kind, the one value it is for, the prices of the maker for anonymity points
/// and its mining fee rate. A maker lists all its offers together, under one name and one address.
/// </summary>
/// <param name="MakerId">The public key the offers of the maker are signed with. It is the name of the maker in the order book.</param>
/// <param name="Endpoint">The onion service of the maker, host and port.</param>
/// <param name="OfferId">The name of the offer among the offers of its maker.</param>
/// <param name="Value">
/// Entry, Split and Clone: the value of the one coin the maker brings. Merge: the value of the larger of the two coins
/// that become one output. Exit: the value of the larger of its two outputs, the payment or the change (the change
/// before mining fees and the payment for points).
/// </param>
/// <param name="BuyRate">
/// What the maker pays for the first point that a coin gains, in virtual bytes of mining fee at the fee rate of the offer.
/// Each further point of the coin costs less: the k-th a k-th of it, see <see cref="Settlement.PricedPoints(decimal)"/>.
/// </param>
/// <param name="SellRate">
/// What the maker asks for the first point of a coin that loses points, in virtual bytes of mining fee at the fee rate
/// of the offer, on the same scale. Every kind of offer but Entry has it.
/// </param>
/// <param name="FeeRate">
/// The mining fee rate of the offer. The maker joins no coinjoin that pays the miners less. Where the maker pays a part
/// of the mining fee itself (Entry and Exit), it pays this rate for it, whatever higher rate the coinjoin pays.
/// A Split maker is paid the penalty for a change output at this rate. And the two prices for points are counted
/// at this rate: a rate of 7 in an offer of 2 sat/vB is 14 sats for the first point of a coin.
/// </param>
/// <param name="FidelityBond">Reserved for the proof of a fidelity bond, which makes names costly. Not used yet.</param>
public record MakerOffer(
	string MakerId,
	Network Network,
	string Endpoint,
	string OfferId,
	OfferKind Kind,
	Money Value,
	decimal BuyRate,
	decimal SellRate,
	FeeRate FeeRate,
	DateTimeOffset CreatedAt,
	string? FidelityBond = null)
{
	/// <summary>A replaceable event: a relay keeps only the newest listing of a maker.</summary>
	public const int NostrKind = 15751;

	/// <summary>
	/// Tells these listings from the ones of the first protocol, which had one kind of offer, and from those of earlier
	/// rules of this one (prices in sats; one price for every point; other shares of the mining fee; Exit offers that
	/// could pay out a whole coin as one output, where there are Clone offers now; Exit offers without a selling rate
	/// and matched inputs that all weighed the same): a wallet reads only the offers whose rules it applies.
	/// </summary>
	public const string OfferType = "joinmarket-ap-7";

	public const int MaxOffersPerMaker = 16;

	/// <summary>A maker announces its offers again well within this time. An older listing is taken for gone.</summary>
	public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

	/// <summary>The name of the offer among all the offers of all makers.</summary>
	public string Key => $"{MakerId}:{OfferId}";

	public bool IsExpired(DateTimeOffset now) => now - CreatedAt > Lifetime;

	/// <summary>Sats the maker pays for the first point that a coin gains: its buying rate at the fee rate of the offer.</summary>
	public decimal BuyPrice => Settlement.PointPrice(BuyRate, FeeRate);

	/// <summary>Sats the maker asks for the first point of a coin that loses points: its selling rate at the fee rate of the offer.</summary>
	public decimal SellPrice => Settlement.PointPrice(SellRate, FeeRate);

	/// <summary>The maker joins a coinjoin that pays the miners this rate: it is not below the rate of the offer.</summary>
	public bool AcceptsFeeRate(FeeRate feeRate) => feeRate >= FeeRate;

	/// <summary>The event that lists the offers of one maker, not signed yet.</summary>
	/// <param name="offers">All the offers of the maker. What they have in common is taken from the first.</param>
	public static NostrEvent ToNostrEvent(IReadOnlyList<MakerOffer> offers)
	{
		var first = offers[0];
		var tags = new List<NostrEventTag>
		{
			Tag("type", OfferType),
			Tag("network", NetworkName(first.Network)),
			Tag("endpoint", first.Endpoint),
			Tag("expiration", (first.CreatedAt + Lifetime).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))
		};

		if (first.FidelityBond is not null)
		{
			tags.Add(Tag("bond", first.FidelityBond));
		}

		foreach (var offer in offers)
		{
			tags.Add(Tag(
				"offer",
				offer.OfferId,
				KindName(offer.Kind),
				offer.Value.Satoshi.ToString(CultureInfo.InvariantCulture),
				CoinjoinMessages.RateToString(offer.BuyRate),
				CoinjoinMessages.RateToString(offer.SellRate),
				CoinjoinMessages.FeeRateToString(offer.FeeRate)));
		}

		return new NostrEvent
		{
			Kind = NostrKind,
			Content = "",
			CreatedAt = first.CreatedAt,
			Tags = tags
		};
	}

	/// <summary>Reads the offers of a maker from what a relay sent. Anyone can write to a relay, so everything is checked.</summary>
	public static bool TryFromNostrEvent(NostrEvent nostrEvent, Network network, [NotNullWhen(true)] out MakerOffer[]? offers)
	{
		offers = null;

		try
		{
			if (nostrEvent.Kind != NostrKind
				|| nostrEvent.CreatedAt is not { } createdAt
				|| !nostrEvent.Verify()
				|| GetTag(nostrEvent, "type") != OfferType
				|| GetTag(nostrEvent, "network") != NetworkName(network)
				|| GetTag(nostrEvent, "endpoint") is not { } endpoint
				|| !IsValidEndpoint(endpoint, network))
			{
				return false;
			}

			var offerTags = nostrEvent.Tags.Where(x => x.TagIdentifier == "offer").ToArray();
			if (offerTags.Length is 0 or > MaxOffersPerMaker)
			{
				return false;
			}

			var result = new List<MakerOffer>();
			foreach (var tag in offerTags)
			{
				if (tag.Data.Count != 6
					|| !IsValidOfferId(tag.Data[0])
					|| result.Any(x => x.OfferId == tag.Data[0])
					|| !TryGetKind(tag.Data[1], out var kind)
					|| !TryGetAmount(tag.Data[2], out var value)
					|| value < Settlement.MinOutput
					|| CoinjoinMessages.TryParseRate(tag.Data[3]) is not { } buyRate
					|| CoinjoinMessages.TryParseRate(tag.Data[4]) is not { } sellRate
					|| (!Settlement.HasSellRate(kind) && sellRate != 0)
					|| !TryGetFeeRate(tag.Data[5], out var feeRate))
				{
					return false;
				}

				result.Add(new MakerOffer(nostrEvent.PublicKey, network, endpoint, tag.Data[0], kind, value, buyRate, sellRate, feeRate, createdAt, GetTag(nostrEvent, "bond")));
			}

			offers = [.. result];
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>A maker is reached at an onion service. Only the test network on this computer may use a local address.</summary>
	public static bool IsValidEndpoint(string endpoint, Network network)
	{
		var separator = endpoint.LastIndexOf(':');
		if (separator <= 0
			|| !ushort.TryParse(endpoint[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
			|| port == 0)
		{
			return false;
		}

		var host = endpoint[..separator];
		if (host.EndsWith(".onion", StringComparison.Ordinal))
		{
			// A version 3 onion address: 56 characters of base32.
			var name = host[..^".onion".Length];
			return name.Length == 56 && name.All(c => c is (>= 'a' and <= 'z') or (>= '2' and <= '7'));
		}

		return network == Network.RegTest && host == "127.0.0.1";
	}

	public static bool IsValidOfferId(string id) =>
		id.Length is > 0 and <= 16 && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9'));

	public static string KindName(OfferKind kind) => kind.ToString().ToLowerInvariant();

	public static bool TryGetKind(string name, out OfferKind kind)
	{
		foreach (var candidate in Enum.GetValues<OfferKind>())
		{
			if (KindName(candidate) == name)
			{
				kind = candidate;
				return true;
			}
		}

		kind = default;
		return false;
	}

	private static string NetworkName(Network network) => network.ChainName.ToString().ToLowerInvariant();

	private static NostrEventTag Tag(string identifier, params string[] data) =>
		new() { TagIdentifier = identifier, Data = [.. data] };

	private static string? GetTag(NostrEvent nostrEvent, string identifier) =>
		nostrEvent.Tags.FirstOrDefault(x => x.TagIdentifier == identifier)?.Data.FirstOrDefault();

	private static bool TryGetFeeRate(string text, [NotNullWhen(true)] out FeeRate? feeRate)
	{
		feeRate = CoinjoinMessages.TryParseFeeRate(text);
		return feeRate is not null;
	}

	private static bool TryGetAmount(string text, [NotNullWhen(true)] out Money? amount)
	{
		amount = null;
		if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var satoshis)
			&& satoshis <= Constants.MaximumNumberOfSatoshis)
		{
			amount = Money.Satoshis(satoshis);
			return true;
		}

		return false;
	}
}
