using System.Collections.Immutable;
using NNostr.Client;
using BlackHole.Bases;
using BlackHole.Services;

namespace BlackHole.JoinMarket;

/// <summary>The offers of all makers, as a taker sees them. It is read again from the board every few minutes.</summary>
public class OfferBook(IOfferBoard board, Network network, EventBus eventBus, TimeSpan? period = null)
	: PeriodicRunner(period ?? TimeSpan.FromMinutes(2))
{
	/// <summary>The clock of a maker may be a little ahead. An offer from further in the future is not believed.</summary>
	private static readonly TimeSpan MaxClockDifference = TimeSpan.FromMinutes(5);

	public ImmutableArray<MakerOffer> Offers { get; private set; } = [];

	/// <summary>When the board was last read successfully, <c>null</c> before the first time.</summary>
	public DateTimeOffset? LastUpdate { get; private set; }

	protected override async Task ActionAsync(CancellationToken cancellationToken)
	{
		var now = DateTimeOffset.UtcNow;
		var events = await board.FetchOffersAsync(now - MakerOffer.Lifetime, cancellationToken).ConfigureAwait(false);

		Offers = Read(events, network, now);
		LastUpdate = now;
		eventBus.Publish(new OfferBookChanged(Offers));
	}

	/// <summary>
	/// Keeps the listings that are valid for this network and still fresh, the newest one of every maker, and gives
	/// their offers: one kind after the other, the largest value first.
	/// </summary>
	public static ImmutableArray<MakerOffer> Read(IEnumerable<NostrEvent> events, Network network, DateTimeOffset now)
	{
		var newestByMaker = new Dictionary<string, MakerOffer[]>();

		foreach (var nostrEvent in events)
		{
			if (!MakerOffer.TryFromNostrEvent(nostrEvent, network, out var offers)
				|| offers[0].IsExpired(now)
				|| offers[0].CreatedAt - now > MaxClockDifference)
			{
				continue;
			}

			if (!newestByMaker.TryGetValue(offers[0].MakerId, out var known) || known[0].CreatedAt < offers[0].CreatedAt)
			{
				newestByMaker[offers[0].MakerId] = offers;
			}
		}

		return [.. newestByMaker.Values
			.SelectMany(x => x)
			.OrderBy(x => x.Kind)
			.ThenByDescending(x => x.Value)
			.ThenBy(x => x.Key, StringComparer.Ordinal)];
	}
}
