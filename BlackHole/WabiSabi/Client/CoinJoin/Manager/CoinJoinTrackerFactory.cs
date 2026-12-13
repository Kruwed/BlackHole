using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Client.RoundStateAwaiters;
using BlackHole.WabiSabi.Coordinator.PostRequests;

namespace BlackHole.WabiSabi.Client.CoinJoin.Manager;

public class CoinJoinTrackerFactory
{
	public CoinJoinTrackerFactory(
		CoordinatorConnection coordinator,
		CoinJoinConfiguration coinJoinConfiguration,
		InputVerifier inputVerifier,
		CancellationToken cancellationToken)
	{
		_coordinator = coordinator;
		_coinJoinConfiguration = coinJoinConfiguration;
		_inputVerifier = inputVerifier;
		_cancellationToken = cancellationToken;
	}

	private readonly CoordinatorConnection _coordinator;
	private readonly CoinJoinConfiguration _coinJoinConfiguration;
	private readonly InputVerifier _inputVerifier;
	private readonly CancellationToken _cancellationToken;

	/// <param name="selectedCoins">The coins the user selected for the coinjoin.</param>
	/// <param name="coinCandidatesFunc">Gets the selected coins that can be registered at the moment.</param>
	public CoinJoinTracker CreateAndStart(Wallet wallet, ImmutableArray<OutPoint> selectedCoins, Func<IEnumerable<SmartCoin>> coinCandidatesFunc)
	{
		if (wallet.KeyChain is null)
		{
			throw new NotSupportedException("Wallet has no key chain.");
		}

		var coinJoinClient = new CoinJoinClient(
			_coordinator.ArenaRequestHandlerFactory,
			wallet.KeyChain,
			wallet.OutputProvider,
			_coordinator.RoundStateProvider,
			_coinJoinConfiguration,
			_inputVerifier,
			doNotRegisterInLastMinuteTimeLimit: TimeSpan.FromMinutes(1));

		return new CoinJoinTracker(wallet, coinJoinClient, _coordinator, selectedCoins, coinCandidatesFunc, _cancellationToken);
	}
}
