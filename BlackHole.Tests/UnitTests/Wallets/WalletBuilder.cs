using NBitcoin;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.Mempool;
using BlackHole.Models;
using BlackHole.Services;
using BlackHole.Tests.Helpers;
using BlackHole.Wallets;

namespace BlackHole.Tests.UnitTests.Wallets;

/// <summary>
/// Builder class for <see cref="BlackHole.Wallets.Wallet"/>.
/// </summary>
public class WalletBuilder
{
	private Network _network = Network.Main;
	private KeyManager? _keyManager;
	private EventBus? _eventBus;
	private ServiceConfiguration _serviceConfiguration = new();
	private MempoolService? _mempoolService;
	private IRPCClient? _rpcClient;

	public WalletBuilder WithNetwork(Network network)
	{
		_network = network;
		return this;
	}

	public WalletBuilder WithKeyManager(KeyManager keyManager)
	{
		_keyManager = keyManager;
		return this;
	}

	public WalletBuilder WithEventBus(EventBus eventBus)
	{
		_eventBus = eventBus;
		return this;
	}

	public WalletBuilder WithServiceConfiguration(ServiceConfiguration serviceConfiguration)
	{
		_serviceConfiguration = serviceConfiguration;
		return this;
	}

	public WalletBuilder WithRpcClient(IRPCClient rpcClient)
	{
		_rpcClient = rpcClient;
		return this;
	}

	public BlackHole.Wallets.Wallet Build()
	{
		_eventBus ??= new EventBus();
		_mempoolService ??= new MempoolService(_eventBus);
		_keyManager ??= ServiceFactory.CreateKeyManager("");

		var factory = BlackHole.Wallets.Wallet.CreateFactory(
			_network,
			transactionStore: null!,
			chainTip: new ChainTip(),
			mempoolService: _mempoolService,
			_serviceConfiguration,
			rpcClient: _rpcClient,
			_eventBus);

		return factory(_keyManager);
	}
}
