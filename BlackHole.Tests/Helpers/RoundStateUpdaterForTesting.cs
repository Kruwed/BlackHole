using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Helpers;
using BlackHole.Services;
using BlackHole.WabiSabi.Client.RoundStateAwaiters;
using BlackHole.WabiSabi.Coordinator.PostRequests;
using BlackHole.WabiSabi.Models;
using static BlackHole.Services.Workers;

namespace BlackHole.Tests.UnitTests.Services;

public class RoundStateUpdaterForTesting
{
	/// <param name="onMessage">Is shown every message before the updater handles it. A test can follow what the clients wait for with it.</param>
	public static MailboxProcessor<RoundUpdateMessage> Create(IWabiSabiApiRequestHandler api, CancellationToken? cancellationToken = null, Action<RoundUpdateMessage>? onMessage = null) =>
		Create(api, cancellationToken, autoUpdate: true, onMessage);

	public static MailboxProcessor<RoundUpdateMessage> CreateManual(IWabiSabiApiRequestHandler api, CancellationToken? cancellationToken = null) =>
		Create(api, cancellationToken, autoUpdate: false, onMessage: null);

	private static MailboxProcessor<RoundUpdateMessage> Create(IWabiSabiApiRequestHandler api, CancellationToken? cancellationToken, bool autoUpdate, Action<RoundUpdateMessage>? onMessage) =>
		Spawn<RoundUpdateMessage>($"RoundStateUpdater-{Random.Shared.Next()}", async (mailbox, token) =>
		{
			// Stop the ticker when cancellation or disposal ends the worker.
			await using var ticker = autoUpdate
				? new Timer(_ => mailbox.Post(new RoundUpdateMessage.UpdateMessage(DateTime.UtcNow)), null, TimeSpan.Zero, TimeSpan.FromSeconds(1))
				: null;
			var handler = RoundStateUpdater.Create(api);
			var process = EventDriven(
				new RoundsState(DateTime.UtcNow, TimeSpan.Zero, new Dictionary<uint256, RoundState>(), ImmutableList<RoundStateAwaiter>.Empty),
				onMessage is null
					? handler
					: (message, state, handlerToken) =>
					{
						onMessage(message);
						return handler(message, state, handlerToken);
					});
			await process(mailbox, token).ConfigureAwait(false);
		}, cancellationToken);
}
