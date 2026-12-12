using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using NBitcoin.RPC;
using Nito.AsyncEx;
using BlackHole.BitcoinNode;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.Mempool;
using BlackHole.Blockchain.TransactionBroadcasting;
using BlackHole.Blockchain.Transactions;
using BlackHole.Client.Configuration;
using BlackHole.Client.Rpc;
using BlackHole.Discoverability;
using BlackHole.Extensions;
using BlackHole.FeeRateEstimation;
using BlackHole.Helpers;
using BlackHole.Logging;
using BlackHole.Models;
using BlackHole.Rpc;
using BlackHole.Services;
using BlackHole.Services.Terminate;
using BlackHole.Tor;
using BlackHole.Tor.Control;
using BlackHole.WabiSabi.Client;
using BlackHole.WabiSabi.Client.Banning;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Client.CoinJoin.Manager;
using BlackHole.WabiSabi.Client.RoundStateAwaiters;
using BlackHole.WabiSabi.Models;
using BlackHole.Wallets;
using BlackHole.WebClients.HttpClients;
using static BlackHole.Services.Workers;

namespace BlackHole.Client;

public class Global
{
	/// <remarks>Use this variable as a guard to prevent touching <see cref="_stoppingCts"/> that might have already been disposed.</remarks>
	private volatile bool _disposeRequested;

	public Global(string dataDir, Config config)
	{
		DataDir = dataDir;
		Config = config;
		TorSettings = new TorSettings(
			DataDir,
			blackHoleInstallationFolderPath: EnvironmentHelpers.GetFullBaseDirectory(),
			terminateOnExit: Config.TerminateTorOnExit,
			torMode: Config.UseTor,
			socksPort: config.TorSocksPort,
			controlPort: config.TorControlPort,
			torFolder: config.TorFolder,
			bridges: config.TorBridges,
			owningProcessId: Environment.ProcessId,
			log: Config.LogModes.Contains(LogMode.File));

		EventBus = new EventBus();
		Status = new StatusContainer(EventBus);
		Status.DisposeUsing(_disposables);

		HostedServices = new HostedServices();
		HostedServices.DisposeUsing(_disposables);

		_mempoolService = new MempoolService(EventBus);
		ChainTip = new ChainTip();
		var networkWorkFolderPath = Path.Combine(DataDir, "BitcoinStore", Network.ToString());

		TransactionStore = new AllTransactionStore(networkWorkFolderPath, Network);
		TransactionStore.DisposeUsing(_disposables);

		ExternalSourcesHttpClientFactory = BuildHttpClientFactory();

		// The wallet only talks to the configured Bitcoin full node: blocks, mempool and broadcasting all go through its RPC interface.
		if (Config.RunBitcoinNode)
		{
			// The wallet synchronizes with the Bitcoin Core node that is shipped with the application.
			var bitcoinNodeSettings = CreateBitcoinNodeSettings(Config.BitcoinNodeDataDir);
			_bitcoinRpcClient = new RpcClientBase(new RPCClient(bitcoinNodeSettings.RpcCredentials, bitcoinNodeSettings.RpcUri, Network));
			_bitcoinNodeManager = new BitcoinNodeManager(bitcoinNodeSettings, _bitcoinRpcClient);
		}
		else if (CreateBitcoinRpcClient(Config.BitcoinRpcUri, Config.BitcoinRpcCredentialString) is { } rpcClient)
		{
			_bitcoinRpcClient = new RpcClientBase(rpcClient);
		}
		else
		{
			Logger.LogWarning("No Bitcoin full node is configured. Set the Bitcoin RPC endpoint and credentials in the settings, the wallet cannot synchronize without it.");

			// The client exists nevertheless, so that a node can be chosen later without a restart.
			_bitcoinRpcClient = new RpcClientBase(CreateStandbyBitcoinRpcClient());
		}

		_externalBitcoinNode = (Config.BitcoinRpcUri, Config.BitcoinRpcCredentialString);

		var walletFactory = Wallet.CreateFactory(
			Config.Network,
			TransactionStore,
			ChainTip,
			_mempoolService,
			Config.ServiceConfiguration,
			_bitcoinRpcClient,
			EventBus);

		var walletDirectories = new WalletDirectories(Config.Network, DataDir);
		WalletManager = new WalletManager(Config.Network, walletDirectories, walletFactory);

		var broadcasters = CreateBroadcasters();
		TransactionBroadcaster = new TransactionBroadcaster(broadcasters.ToArray(), _mempoolService);

		_ticker = new Timer(_ => EventBus.Publish(new Tick(DateTime.UtcNow)));
		_ticker.DisposeUsing(_disposables);

		_stoppingCts.DisposeUsing(_disposables);
	}

	private readonly AsyncLock _initializationAsyncLock = new();
	private readonly CancellationTokenSource _stoppingCts = new();

	private TorManager? _torManager;
	private readonly RpcClientBase _bitcoinRpcClient;
	private BitcoinNodeManager? _bitcoinNodeManager;

	/// <summary>The RPC endpoint and the credentials that were applied the last time the wallet was pointed to a node other than the built-in one.</summary>
	private (string Uri, string CredentialString) _externalBitcoinNode;

	private CoinJoinManager? _coinJoinManager;
	private readonly Timer _ticker;
	private readonly ComposedDisposable _disposables = new();
	private readonly MempoolService _mempoolService;
	private readonly ComposedAsyncDisposable _asyncDisposables = new();

	public StatusContainer Status { get; }
	public string DataDir { get; }
	public TorSettings TorSettings { get; }

	public ChainTip ChainTip { get; }
	public AllTransactionStore TransactionStore { get; }
	public IHttpClientFactory ExternalSourcesHttpClientFactory { get; }
	/// <summary>The configuration in effect. It is replaced when the settings are changed while the application runs, see <see cref="ApplyConfigAsync"/>.</summary>
	public Config Config { get; private set; }
	public WalletManager WalletManager { get; }
	public TransactionBroadcaster TransactionBroadcaster { get; }
	public HostedServices HostedServices { get; }
	public Network Network => Config.Network;
	public JsonRpcServer? RpcServer { get; private set; }
	public Uri? OnionServiceUri { get; private set; }
	public EventBus EventBus { get; }

	private BitcoinNodeSettings CreateBitcoinNodeSettings(string bitcoinNodeDataDir) =>
		new(
			Network,
			string.IsNullOrWhiteSpace(bitcoinNodeDataDir) ? Path.Combine(DataDir, "BitcoinNode") : bitcoinNodeDataDir,
			TorSettings.SocksEndpoint,
			TorSettings.ControlEndpoint);

	/// <summary>
	/// Starts the Bitcoin Core node that is shipped with the application and makes the wallet synchronize with it, without a restart.
	/// </summary>
	/// <exception cref="InvalidOperationException">The node cannot be started.</exception>
	public async Task StartBuiltInBitcoinNodeAsync(string bitcoinNodeDataDir, CancellationToken cancellationToken)
	{
		// Tor is started during the initialization.
		using (await _initializationAsyncLock.LockAsync(cancellationToken).ConfigureAwait(false))
		{
			await StartBuiltInBitcoinNodeNoLockAsync(bitcoinNodeDataDir, cancellationToken).ConfigureAwait(false);
		}
	}

	private async Task StartBuiltInBitcoinNodeNoLockAsync(string bitcoinNodeDataDir, CancellationToken cancellationToken)
	{
		if (Config.UseTor == TorMode.Disabled)
		{
			throw new InvalidOperationException("The node connects through Tor only, and Tor is disabled.");
		}

		if (_disposeRequested)
		{
			throw new InvalidOperationException("The application is shutting down.");
		}

		var settings = CreateBitcoinNodeSettings(bitcoinNodeDataDir);
		if (_bitcoinNodeManager is { } runningNode)
		{
			if (Path.GetFullPath(runningNode.Settings.DataDir) == Path.GetFullPath(settings.DataDir))
			{
				return;
			}

			// The blockchain folder was changed: the node is restarted with the new one.
			await StopBuiltInBitcoinNodeNoLockAsync().ConfigureAwait(false);
		}

		var manager = new BitcoinNodeManager(settings, _bitcoinRpcClient);
		var previousRpcClient = _bitcoinRpcClient.CurrentTarget;
		_bitcoinRpcClient.Retarget(new RPCClient(settings.RpcCredentials, settings.RpcUri, Network));
		try
		{
			await manager.StartAsync(cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			_bitcoinRpcClient.Retarget(previousRpcClient);
			throw;
		}

		_bitcoinNodeManager = manager;
	}

	private async Task StopBuiltInBitcoinNodeNoLockAsync()
	{
		if (_bitcoinNodeManager is { } manager)
		{
			// The stop request goes through the RPC client, which still points to the node.
			await manager.StopAsync().ConfigureAwait(false);
			_bitcoinNodeManager = null;
		}
	}

	/// <summary>The client of a node that is not there: nothing is configured that could be used.</summary>
	/// <remarks>It points to where the built-in node would listen.</remarks>
	private RPCClient CreateStandbyBitcoinRpcClient()
	{
		var bitcoinNodeSettings = CreateBitcoinNodeSettings(Config.BitcoinNodeDataDir);
		return new RPCClient(bitcoinNodeSettings.RpcCredentials, bitcoinNodeSettings.RpcUri, Network);
	}

	/// <summary>
	/// Makes the running application follow the given settings: the Bitcoin node, the coinjoin coordinator and the coinjoin settings
	/// are switched without a restart. The network and the Tor settings are the only ones that need a restart, they are left as they are.
	/// </summary>
	/// <exception cref="InvalidOperationException">A setting could not be applied. The others are applied nevertheless.</exception>
	public async Task ApplyConfigAsync(PersistentConfig persistentConfig, CancellationToken cancellationToken)
	{
		using (await _initializationAsyncLock.LockAsync(cancellationToken).ConfigureAwait(false))
		{
			if (_disposeRequested)
			{
				return;
			}

			// What cannot be switched keeps the value the application was started with.
			var newConfig = new Config(
				Config.PersistentConfig with
				{
					CoordinatorUri = persistentConfig.CoordinatorUri,
					CoordinatorIdentifier = persistentConfig.CoordinatorIdentifier,
					MaxCoinJoinMiningFeeRate = persistentConfig.MaxCoinJoinMiningFeeRate,
					DustForfeitLimit = persistentConfig.DustForfeitLimit,
					AbsoluteMinInputCount = persistentConfig.AbsoluteMinInputCount,
					BitcoinRpcUri = persistentConfig.BitcoinRpcUri,
					BitcoinRpcCredentialString = persistentConfig.BitcoinRpcCredentialString,
					RunBitcoinNode = persistentConfig.RunBitcoinNode,
					BitcoinNodeDataDir = persistentConfig.BitcoinNodeDataDir,
				},
				Config.CliArgs);

			var previousConfig = Config;
			Config = newConfig;

			ApplyCoinJoinConfig(newConfig);

			try
			{
				await ApplyBitcoinNodeConfigNoLockAsync(newConfig, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				// The next change of the settings tries again.
				Config = new Config(
					newConfig.PersistentConfig with
					{
						RunBitcoinNode = previousConfig.PersistentConfig.RunBitcoinNode,
						BitcoinNodeDataDir = previousConfig.PersistentConfig.BitcoinNodeDataDir,
					},
					Config.CliArgs);
				throw new InvalidOperationException($"The Bitcoin node could not be started: {ex.Message}", ex);
			}
		}
	}

	private void ApplyCoinJoinConfig(Config config)
	{
		if (_coinJoinManager is not { } coinJoinManager)
		{
			return;
		}

		coinJoinManager.Configuration = CreateCoinJoinConfiguration(config);

		config.TryGetCoordinatorUri(out var coordinatorUri);
		if (coordinatorUri == coinJoinManager.Coordinator?.Uri)
		{
			return;
		}

		// A coinjoin that is in progress finishes with the coordinator it was started with.
		var coordinator = coordinatorUri is null ? null : CreateCoordinatorConnection(coordinatorUri);
		coinJoinManager.Coordinator = coordinator;
		Logger.LogInfo(coordinatorUri is null ? "No coinjoin coordinator is used anymore." : $"The coinjoin coordinator is {coordinatorUri} from now on.");

		if (coordinator is not null)
		{
			foreach (var wallet in WalletManager.GetWallets())
			{
				coordinator.CoinPrison.UpdateWallet(wallet);
			}
		}
	}

	private async Task ApplyBitcoinNodeConfigNoLockAsync(Config config, CancellationToken cancellationToken)
	{
		if (config.RunBitcoinNode)
		{
			await StartBuiltInBitcoinNodeNoLockAsync(config.BitcoinNodeDataDir, cancellationToken).ConfigureAwait(false);
			return;
		}

		var externalBitcoinNode = (config.BitcoinRpcUri, config.BitcoinRpcCredentialString);
		if (_bitcoinNodeManager is null && externalBitcoinNode == _externalBitcoinNode)
		{
			return;
		}

		RPCClient? rpcClient;
		try
		{
			rpcClient = CreateBitcoinRpcClient(config.BitcoinRpcUri, config.BitcoinRpcCredentialString);
		}
		catch (UriFormatException)
		{
			rpcClient = null;
		}

		// The built-in node is stopped through the client that still points to it.
		await StopBuiltInBitcoinNodeNoLockAsync().ConfigureAwait(false);
		_bitcoinRpcClient.Retarget(rpcClient ?? CreateStandbyBitcoinRpcClient());
		_externalBitcoinNode = externalBitcoinNode;
		Logger.LogInfo(rpcClient is null ? "No Bitcoin full node is configured." : $"The wallet synchronizes with the Bitcoin node at {config.BitcoinRpcUri} from now on.");
	}

	/// <summary>
	/// Makes the wallet synchronize with the given Bitcoin full node, without a restart.
	/// </summary>
	/// <exception cref="InvalidOperationException">The node cannot be used.</exception>
	public void ConnectToBitcoinNode(string bitcoinRpcUri, string credentialString)
	{
		if (_bitcoinNodeManager is not null)
		{
			throw new InvalidOperationException("The built-in node is running. Turn it off in the settings to use another node.");
		}

		if (CreateBitcoinRpcClient(bitcoinRpcUri, credentialString) is not { } rpcClient)
		{
			throw new InvalidOperationException("The endpoint or the credentials cannot be used. If the credentials are left empty, the cookie file of the node must be in its default place.");
		}

		_bitcoinRpcClient.Retarget(rpcClient);
		_externalBitcoinNode = (bitcoinRpcUri, credentialString);
	}

	private RPCClient? CreateBitcoinRpcClient(string bitcoinRpcUriString, string credentialString)
	{
		RPCCredentialString? credentials;

		if (string.IsNullOrWhiteSpace(credentialString))
		{
			credentials = new RPCCredentialString();
		}
		else if (!RPCCredentialString.TryParse(credentialString, out credentials))
		{
			Logger.LogWarning("Failed to parse RPC credentials.");
			return null;
		}

		if (string.IsNullOrWhiteSpace(bitcoinRpcUriString))
		{
			return null;
		}

		if (!Uri.TryCreate(bitcoinRpcUriString, UriKind.Absolute, out var bitcoinRpcUri))
		{
			throw new UriFormatException($"Config property '{nameof(Config.BitcoinRpcUri)}' was set to an invalid URI value: {bitcoinRpcUriString}");
		}

		RPCClient internalRpcClient;

		try
		{
			internalRpcClient = new RPCClient(credentials, bitcoinRpcUri, Network);
		}
		catch (ArgumentException ex)
		{
			Logger.LogWarning($"Failed to connect to Bitcoin RPC using '{bitcoinRpcUri}'.", ex);
			return null;
		}

		// Use Tor only if the address ends with .onion. Especially, do not use Tor for loopback (i.e. `localhost`).
		if (bitcoinRpcUri.DnsSafeHost.EndsWith(".onion", StringComparison.OrdinalIgnoreCase))
		{
			internalRpcClient.HttpClient = ExternalSourcesHttpClientFactory.CreateClient("long-live-rpc-connection");
		}

		Logger.LogDebug($"Configured Bitcoin RPC to use {bitcoinRpcUri}.");
		return internalRpcClient;
	}

	private HttpClientFactory BuildHttpClientFactory(HttpClientHandlerConfiguration? config = null) =>
		Config.UseTor != TorMode.Disabled
			? new OnionHttpClientFactory(TorSettings.SocksEndpoint.ToUri("socks5"), config)
			: new HttpClientFactory(config);

	private void ConfigureFeeRateUpdater(CancellationToken cancellationToken)
	{
		// Fee rates come from the Bitcoin full node only.
		FeeRateProvider feeRateProvider = _bitcoinRpcClient is not null
			? FeeRateProviders.RpcAsync(_bitcoinRpcClient)
			: FeeRateProviders.NoneAsync();
		var feeRateUpdater = Spawn("FeeRateUpdater",
			Service("Mining Fee Rate Updater",
				Periodically(
					TimeSpan.FromMinutes(15),
					FeeRateEstimations.Empty,
					FeeRateEstimationUpdater.CreateUpdater(feeRateProvider, EventBus))), cancellationToken);
		feeRateUpdater.DisposeUsing(_disposables);
		EventBus.Subscribe<Tick>(_ => feeRateUpdater.Post(new FeeRateEstimationUpdater.UpdateMessage()))
			.DisposeUsing(_disposables);
	}

	private void ConfigureRpcMonitor(CancellationToken cancellationToken)
	{
		if (_bitcoinRpcClient is null)
		{
			EventBus.Publish(new RpcStatusChanged(Result<ConnectedRpcStatus, string>.Fail("is not configured")));
			return;
		}
		var rpcMonitor = Spawn(RpcMonitor.ServiceName,
			Service("Bitcoin Rpc Interface Monitoring",
				Periodically(
					TimeSpan.FromSeconds(7),
					Unit.Instance,
					RpcMonitor.CreateChecker(_bitcoinRpcClient, EventBus))), cancellationToken);
		rpcMonitor.DisposeUsing(_disposables);
		EventBus.Subscribe<Tick>(_ => rpcMonitor.Post(new RpcMonitor.CheckMessage()))
			.DisposeUsing(_disposables);
	}

	/// <summary>
	/// Unconfirmed transactions are learned from the mempool of the Bitcoin full node.
	/// </summary>
	private void ConfigureMempoolMonitor(CancellationToken cancellationToken)
	{
		if (_bitcoinRpcClient is null)
		{
			return;
		}

		var mempoolMonitor = Spawn(RpcMempoolMonitor.ServiceName,
			Service("Bitcoin Rpc Mempool Monitoring",
				Periodically(
					TimeSpan.FromSeconds(10),
					ImmutableHashSet<uint256>.Empty,
					RpcMempoolMonitor.CreateChecker(_bitcoinRpcClient, _mempoolService))), cancellationToken);
		mempoolMonitor.DisposeUsing(_disposables);
		EventBus.Subscribe<Tick>(_ => mempoolMonitor.Post(new RpcMempoolMonitor.CheckMessage()))
			.DisposeUsing(_disposables);
	}

	private async Task InitializeBitcoinStoreAsync(CancellationToken cancellationToken)
	{
		try
		{
			await TransactionStore.InitializeAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			Logger.LogError($"Bitcoin storage got corrupted. Resetting the wallet to its first block to rescan. Exception: {ex}");
			WalletManager.SetMaxBestHeight(KeyManager.GetEarliestHeight(Network));
			throw;
		}
	}

	public async Task InitializeAsync(bool initializeSleepInhibitor, TerminateService terminateService, CancellationToken cancellationToken)
	{
		using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stoppingCts.Token);
		CancellationToken linkedCtsToken = linkedCts.Token;

		ConfigureRpcMonitor(linkedCtsToken);
		ConfigureFeeRateUpdater(linkedCtsToken);
		ConfigureMempoolMonitor(linkedCtsToken);

		// _stoppingCts may be disposed at this point, so do not forward the cancellation token here.
		using (await _initializationAsyncLock.LockAsync(linkedCtsToken))
		{
			Logger.LogTrace("Initialization started.");

			await Task.WhenAll(
				StartTorProcessManagerAsync(linkedCtsToken),
				InitializeBitcoinStoreAsync(linkedCtsToken))
				.ConfigureAwait(false);

			await StartBitcoinNodeAsync(linkedCtsToken).ConfigureAwait(false);

			if (_disposeRequested)
			{
				return;
			}

			try
			{
				// The coinjoin manager always runs. The coordinator is given to it when one is configured, which can happen later as well.
				RegisterCoinJoinManager();

				if (initializeSleepInhibitor)
				{
					await CreateSleepInhibitorAsync().ConfigureAwait(false);
				}

				await HostedServices.StartAllAsync(linkedCtsToken).ConfigureAwait(false);

				await StartRpcServerAsync(terminateService, linkedCtsToken).ConfigureAwait(false);
			}
			finally
			{
				Logger.LogTrace("Initialization finished.");
			}
			_ticker.Change(TimeSpan.Zero, TimeSpan.FromSeconds(1));
		}
	}

	private async Task CreateSleepInhibitorAsync()
	{
		SleepInhibitor? sleepInhibitor = await SleepInhibitor.CreateAsync(HostedServices.Get<CoinJoinManager>()).ConfigureAwait(false);

		if (sleepInhibitor is not null)
		{
			HostedServices.Register<SleepInhibitor>(() => sleepInhibitor, "Sleep Inhibitor");
		}
		else
		{
			Logger.LogInfo("Sleep Inhibitor is not available on this platform.");
		}
	}

	private async Task StartRpcServerAsync(TerminateService terminateService, CancellationToken cancel)
	{
		// HttpListener cannot listen on an onion address, so the onion service forwards to this loopback port.
		var prefixes = OnionServiceUri is { }
			? Config.JsonRpcServerPrefixes.Append("http://127.0.0.1:37129/").ToArray()
			: Config.JsonRpcServerPrefixes;

		if (Config.JsonRpcServerEnabled && (string.IsNullOrEmpty(Config.JsonRpcUser) || string.IsNullOrEmpty(Config.JsonRpcPassword)))
		{
			Logger.LogWarning($"{nameof(JsonRpcServer)} is not started because {nameof(Config.JsonRpcUser)} or {nameof(Config.JsonRpcPassword)} is empty.");
			return;
		}

		var jsonRpcServerConfig = new JsonRpcServerConfiguration(Config.JsonRpcServerEnabled, Config.JsonRpcUser, Config.JsonRpcPassword, prefixes, Config.Network);
		if (jsonRpcServerConfig.IsEnabled)
		{
			var blackHoleJsonRpcService = new BlackHoleJsonRpcService(global: this);
			RpcServer = new JsonRpcServer(blackHoleJsonRpcService, jsonRpcServerConfig, terminateService);
			RpcServer.DisposeUsing(_disposables);
			try
			{
				await RpcServer.StartAsync(cancel).ConfigureAwait(false);
			}
			catch (HttpListenerException e)
			{
				Logger.LogWarning($"Failed to start {nameof(JsonRpcServer)} with error: {e.Message}.");
				RpcServer = null;
			}
		}
	}

	/// <remarks>Tor must be running before the node is started: the node reaches the Bitcoin network through Tor only.</remarks>
	private async Task StartBitcoinNodeAsync(CancellationToken cancellationToken)
	{
		if (_bitcoinNodeManager is null)
		{
			return;
		}

		if (Config.UseTor == TorMode.Disabled)
		{
			Logger.LogError("The Bitcoin node is not started: it connects through Tor only, and Tor is disabled.");
			return;
		}

		try
		{
			await _bitcoinNodeManager.StartAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			Logger.LogError($"The Bitcoin node could not be started: {ex.Message}");
		}
	}

	private async Task StartTorProcessManagerAsync(CancellationToken cancellationToken)
	{
		if (Config.UseTor != TorMode.Disabled)
		{
			TorProcessManager processManager = new(EventBus);
			_torManager = new TorManager(TorSettings, processManager);
			_torManager.DisposeUsing(_asyncDisposables);
			await _torManager.StartAsync(attempts: 3, cancellationToken).ConfigureAwait(false);
			Logger.LogInfo($"{nameof(TorManager)} is initialized.");

			var (_, torControlClient) = await _torManager.WaitForNextAttemptAsync(cancellationToken).ConfigureAwait(false);
			if (Config is { JsonRpcServerEnabled: true, RpcOnionEnabled: true } && torControlClient is { } nonNullTorControlClient)
			{
				var anonymousAccessAllowed = string.IsNullOrEmpty(Config.JsonRpcUser) || string.IsNullOrEmpty(Config.JsonRpcPassword);
				if (!anonymousAccessAllowed)
				{
					var onionServiceId = await nonNullTorControlClient.CreateEphemeralOnionServiceAsync(80, 37129, cancellationToken).ConfigureAwait(false);
					OnionServiceUri = new Uri($"http://{onionServiceId}.onion");
					Logger.LogInfo($"RPC server listening on {OnionServiceUri}");
				}
				else
				{
					Logger.LogInfo("Anonymous access RPC server cannot be exposed as onion service.");
				}
			}
		}
	}

	private void RegisterCoinJoinManager()
	{
		var coordinator = Config.TryGetCoordinatorUri(out var coordinatorUri)
			? CreateCoordinatorConnection(coordinatorUri)
			: null;

		var coinJoinManager = new CoinJoinManager(WalletManager.GetWalletsAsync, coordinator, CreateCoinJoinConfiguration(Config), CreateInputVerifier(), EventBus);
		HostedServices.Register<CoinJoinManager>(() => coinJoinManager, "CoinJoin Manager");
		_coinJoinManager = coinJoinManager;

		EventBus
			.Subscribe<WalletLoaded>(e => coinJoinManager.Coordinator?.CoinPrison.UpdateWallet(e.Wallet))
			.DisposeUsing(_disposables);
	}

	private static CoinJoinConfiguration CreateCoinJoinConfiguration(Config config) =>
		new(config.CoordinatorIdentifier, config.MaxCoinjoinMiningFeeRate, config.AbsoluteMinInputCount, AllowSoloCoinjoining: false, DustForfeitLimit: Money.Coins(config.DustForfeitLimit));

	/// <summary>
	/// Creates what is needed to make coinjoins with a coordinator.
	/// </summary>
	/// <remarks>The connection lives until the application stops, because a coinjoin that is in progress keeps using it after another coordinator is chosen.</remarks>
	private CoordinatorConnection CreateCoordinatorConnection(Uri coordinatorUri)
	{
		var prisonForCoordinator = Path.Combine(DataDir, coordinatorUri.Host);
#pragma warning disable CA2000 // Dispose objects before losing scope: it is disposed with the application.
		var coinPrison = CoinPrison.CreateOrLoadFromFile(prisonForCoordinator);
#pragma warning restore CA2000
		coinPrison.DisposeUsing(_disposables);

		// Aggressively retry
		var coordinatorHttpClientConfig = new HttpClientHandlerConfiguration
		{
			MaxAttempts = 10,
			TimeBeforeRetryingAfterNetworkError = TimeSpan.FromSeconds(0.5),
			TimeBeforeRetryingAfterServerError = TimeSpan.FromSeconds(0.5),
			TimeBeforeRetryingAfterTooManyRequests = TimeSpan.FromSeconds(0.1)
		};
		var coordinatorHttpClientFactory = new CoordinatorHttpClientFactory(coordinatorUri, BuildHttpClientFactory(coordinatorHttpClientConfig));

		var wabiSabiStatusProvider =  new WabiSabiHttpApiClient("satoshi-coordination", coordinatorHttpClientFactory);
		var roundUpdater = Spawn("RoundUpdater",
			Service("WabiSabi Rounds Updater",
				EventDriven(
					new RoundsState(DateTime.UtcNow, RoundStateProvider.QueryFrequency, new Dictionary<uint256, RoundState>(), []),
					RoundStateUpdater.Create(wabiSabiStatusProvider))),
			_stoppingCts.Token);
		roundUpdater.DisposeUsing(_disposables);
		EventBus.Subscribe<Tick>(_ => roundUpdater.Post(new RoundUpdateMessage.UpdateMessage(DateTime.UtcNow)))
			.DisposeUsing(_disposables);

		Func<string, WabiSabiHttpApiClient> wabiSabiHttpClientFactory = (identity) => new WabiSabiHttpApiClient(identity, coordinatorHttpClientFactory);
		return new CoordinatorConnection(coordinatorUri, wabiSabiHttpClientFactory, new RoundStateProvider(roundUpdater), coinPrison);
	}

	private List<IBroadcaster> CreateBroadcasters()
	{
		List<IBroadcaster> result = [];

		if (_bitcoinRpcClient is not null)
		{
			result.Add(new RpcBroadcaster(_bitcoinRpcClient));
		}

		return result;
	}

	private InputVerifier CreateInputVerifier()
	{
		if (_bitcoinRpcClient is not null)
		{
			Logger.LogInfo("Using Bitcoin RPC for coinjoin input verification (10% sample).");
			return InputVerifiers.CreateRpcVerifier(_bitcoinRpcClient);
		}

		return InputVerifiers.NoVerification();
	}

	public async Task DisposeAsync()
	{
		// Dispose method may be called just once.
		if (!_disposeRequested)
		{
			_disposeRequested = true;
			await _stoppingCts.CancelAsync().ConfigureAwait(false);
		}
		else
		{
			return;
		}

		using (await _initializationAsyncLock.LockAsync())
		{
			Logger.LogWarning("Process is exiting.");

			try
			{
				try
				{
					using var dequeueCts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
					await WalletManager.RemoveAndStopAllAsync(dequeueCts.Token).ConfigureAwait(false);
					Logger.LogInfo($"{nameof(WalletManager)} is stopped.");
				}
				catch (Exception ex)
				{
					Logger.LogError($"Error during {nameof(WalletManager.RemoveAndStopAllAsync)}: {ex}");
				}

				if (RpcServer is { } rpcServer)
				{
					using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(21));
					await rpcServer.StopAsync(cts.Token).ConfigureAwait(false);
					Logger.LogInfo($"{nameof(RpcServer)} is stopped.");
				}

				if (HostedServices is { } backgroundServices)
				{
					using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(21));
					await backgroundServices.StopAllAsync(cts.Token).ConfigureAwait(false);
					Logger.LogInfo("Stopped background services.");
				}

				// The node is stopped while Tor is still running.
				if (_bitcoinNodeManager is not null)
				{
					await _bitcoinNodeManager.StopAsync().ConfigureAwait(false);
				}

				if (_torManager is not null)
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));

					var torControlClient =
						Result<(CancellationToken, TorControlClient), Exception>
						.Catch(async () => await _torManager.WaitForNextAttemptAsync(cts.Token).ConfigureAwait(false))
						.Map(x => x.Result.Item2)
						.AsNullable();

					if (OnionServiceUri is { } nonNullOnionServiceUri && torControlClient is { } nonNullTorControlClient)
					{
						try
						{
							var isDestroyedSuccessfully = await nonNullTorControlClient
								.DestroyOnionServiceAsync(nonNullOnionServiceUri.Host, cts.Token).ConfigureAwait(false);
							if (!isDestroyedSuccessfully)
							{
								Logger.LogInfo($"Onion service '{nonNullOnionServiceUri.Host}' failed to be destroyed.");
							}
						}
						catch (OperationCanceledException)
						{
							Logger.LogInfo($"'{nonNullOnionServiceUri.Host}' failed to be stopped in allotted time.");
						}
					}

					Logger.LogInfo("TorManager is stopped.");
				}

				_disposables.Dispose();
				await _asyncDisposables.DisposeAsync().ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex);
			}
			finally
			{
				Logger.LogTrace("Dispose finished.");
			}
		}
	}
}
