using System.Net;
using NNostr.Client;
using BlackHole.Discoverability;

namespace BlackHole.JoinMarket;

/// <summary>The shared place where makers list their offers.</summary>
public interface IOfferBoard
{
	Task PublishAsync(NostrEvent signedEvent, CancellationToken cancellationToken);

	/// <summary>Everything listed as an offer since the given time. Nothing of it is checked yet.</summary>
	Task<IReadOnlyList<NostrEvent>> FetchOffersAsync(DateTimeOffset since, CancellationToken cancellationToken);
}

/// <summary>Offers are held by Nostr relays, like the announcements of the WabiSabi coordinators.</summary>
public class NostrOfferBoard(Uri[] relays, EndPoint? torSocksEndpoint) : IOfferBoard
{
	/// <summary>A relay is reached through Tor, which takes its time.</summary>
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

	public async Task PublishAsync(NostrEvent signedEvent, CancellationToken cancellationToken)
	{
		using var client = NostrClientFactory.Create(relays, torSocksEndpoint);
		using var timeoutCts = new CancellationTokenSource(Timeout);
		using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);
		await client.PublishAsync([signedEvent], linkedCts.Token).ConfigureAwait(false);
	}

	public async Task<IReadOnlyList<NostrEvent>> FetchOffersAsync(DateTimeOffset since, CancellationToken cancellationToken)
	{
		using var client = NostrClientFactory.Create(relays, torSocksEndpoint);
		using var timeoutCts = new CancellationTokenSource(Timeout);
		using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);

		await client.ConnectAndWaitUntilConnected(linkedCts.Token).ConfigureAwait(false);
		try
		{
			var filter = new NostrSubscriptionFilter { Kinds = [MakerOffer.NostrKind], Since = since };
			return await client.FetchEvents([filter], linkedCts.Token).ConfigureAwait(false);
		}
		finally
		{
			await client.Disconnect().ConfigureAwait(false);
		}
	}
}
