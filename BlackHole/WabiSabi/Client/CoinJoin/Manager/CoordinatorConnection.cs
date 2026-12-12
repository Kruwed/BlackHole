using BlackHole.WabiSabi.Client.Banning;
using BlackHole.WabiSabi.Client.RoundStateAwaiters;
using BlackHole.WabiSabi.Coordinator.PostRequests;

namespace BlackHole.WabiSabi.Client.CoinJoin.Manager;

/// <summary>
/// Everything that belongs to one coinjoin coordinator. The coordinator can be replaced while the application runs:
/// a coinjoin that is in progress keeps the connection it was started with, the next one uses the new connection.
/// </summary>
public sealed record CoordinatorConnection(
	Uri Uri,
	Func<string, IWabiSabiApiRequestHandler> ArenaRequestHandlerFactory,
	RoundStateProvider RoundStateProvider,
	CoinPrison CoinPrison);
