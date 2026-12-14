using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using NNostr.Client;

namespace BlackHole.JoinMarket;

/// <summary>
/// What a maker announces: where it can be reached, how much it can bring into a coinjoin,
/// and its two prices for anonymity points.
/// </summary>
/// <param name="MakerId">The public key the offer is signed with. It is the name of the maker in the order book.</param>
/// <param name="Endpoint">The onion service of the maker, host and port.</param>
/// <param name="BuyRate">Sats the maker pays for every point it gains: the new transaction is worth more than where its coins come from.</param>
/// <param name="SellRate">Sats the maker asks for every point it loses: its coins come from transactions worth more than the new one.</param>
/// <param name="MaxAmount">The most the maker can bring: its 3 largest matched coins from different transactions.</param>
/// <param name="FidelityBond">Reserved for the proof of a fidelity bond, which makes names costly. Not used yet.</param>
public record MakerOffer(
	string MakerId,
	Network Network,
	string Endpoint,
	Money BuyRate,
	Money SellRate,
	Money MaxAmount,
	DateTimeOffset CreatedAt,
	string? FidelityBond = null)
{
	/// <summary>The lowest mining fee rate of a coinjoin the maker joins, in sats for a virtual byte.</summary>
	public decimal MinFeeRate { get; init; } = MakerSettings.DefaultMinFeeRate;

	/// <summary>A replaceable event: a relay keeps only the newest offer of a maker.</summary>
	public const int NostrKind = 15751;

	public const string OfferType = "joinmarket-ap";

	/// <summary>A maker announces its offer again well within this time. An older offer is taken for gone.</summary>
	public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

	public bool IsExpired(DateTimeOffset now) => now - CreatedAt > Lifetime;

	/// <summary>The event to publish, not signed yet.</summary>
	public NostrEvent ToNostrEvent()
	{
		var tags = new List<NostrEventTag>
		{
			Tag("type", OfferType),
			Tag("network", NetworkName(Network)),
			Tag("endpoint", Endpoint),
			Tag("buyrate", BuyRate.Satoshi.ToString(CultureInfo.InvariantCulture)),
			Tag("sellrate", SellRate.Satoshi.ToString(CultureInfo.InvariantCulture)),
			Tag("maxamount", MaxAmount.Satoshi.ToString(CultureInfo.InvariantCulture)),
			Tag("minfeerate", MinFeeRate.ToString(CultureInfo.InvariantCulture)),
			Tag("expiration", (CreatedAt + Lifetime).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))
		};

		if (FidelityBond is not null)
		{
			tags.Add(Tag("bond", FidelityBond));
		}

		return new NostrEvent
		{
			Kind = NostrKind,
			Content = "",
			CreatedAt = CreatedAt,
			Tags = tags
		};
	}

	/// <summary>Reads an offer from what a relay sent. Anyone can write to a relay, so everything is checked.</summary>
	public static bool TryFromNostrEvent(NostrEvent nostrEvent, Network network, [NotNullWhen(true)] out MakerOffer? offer)
	{
		offer = null;

		try
		{
			if (nostrEvent.Kind != NostrKind
				|| nostrEvent.CreatedAt is not { } createdAt
				|| !nostrEvent.Verify()
				|| GetTag(nostrEvent, "type") != OfferType
				|| GetTag(nostrEvent, "network") != NetworkName(network)
				|| GetTag(nostrEvent, "endpoint") is not { } endpoint
				|| !IsValidEndpoint(endpoint, network)
				|| !TryGetAmount(nostrEvent, "buyrate", out var buyRate)
				|| !TryGetAmount(nostrEvent, "sellrate", out var sellRate)
				|| !TryGetAmount(nostrEvent, "maxamount", out var maxAmount)
				|| maxAmount == Money.Zero
				|| !decimal.TryParse(GetTag(nostrEvent, "minfeerate"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var minFeeRate)
				|| !MakerSettings.IsValidMinFeeRate(minFeeRate))
			{
				return false;
			}

			offer = new MakerOffer(nostrEvent.PublicKey, network, endpoint, buyRate, sellRate, maxAmount, createdAt, GetTag(nostrEvent, "bond"))
			{
				MinFeeRate = minFeeRate
			};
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

	private static string NetworkName(Network network) => network.ChainName.ToString().ToLowerInvariant();

	private static NostrEventTag Tag(string identifier, string data) =>
		new() { TagIdentifier = identifier, Data = [data] };

	private static string? GetTag(NostrEvent nostrEvent, string identifier) =>
		nostrEvent.Tags.FirstOrDefault(x => x.TagIdentifier == identifier)?.Data.FirstOrDefault();

	private static bool TryGetAmount(NostrEvent nostrEvent, string identifier, [NotNullWhen(true)] out Money? amount)
	{
		amount = null;
		if (GetTag(nostrEvent, identifier) is { } text
			&& long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var satoshis)
			&& satoshis <= Constants.MaximumNumberOfSatoshis)
		{
			amount = Money.Satoshis(satoshis);
			return true;
		}

		return false;
	}
}
