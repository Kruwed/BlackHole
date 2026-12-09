using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionBroadcasting;
using BlackHole.Blockchain.Transactions;
using BlackHole.Client;
using BlackHole.Client.Configuration;
using BlackHole.Fluent.Configuration;
using BlackHole.Helpers;
using BlackHole.Services;
using BlackHole.Services.Terminate;
using BlackHole.Tor;
using BlackHole.Wallets;

namespace BlackHole.Fluent;

public class Services : IServices
{
	// Temporary solution. It should be removed
	public static Services Instance { get; private set; } = null!;

	private readonly Global _global;
	private readonly TorSettings _torSettings;
	private readonly AllTransactionStore _transactionStore;
	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TransactionBroadcaster _transactionBroadcaster;
	private readonly HostedServices _hostedServices;
	private readonly TerminateService _terminateService;

	private Services(Global global, UiConfig uiConfig, TerminateService terminateService)
	{
		Guard.NotNull(nameof(global.DataDir), global.DataDir);
		Guard.NotNull(nameof(global.TorSettings), global.TorSettings);
		Guard.NotNull(nameof(global.TransactionStore), global.TransactionStore);
		Guard.NotNull(nameof(global.ExternalSourcesHttpClientFactory), global.ExternalSourcesHttpClientFactory);
		Guard.NotNull(nameof(global.Config), global.Config);
		Guard.NotNull(nameof(global.WalletManager), global.WalletManager);
		Guard.NotNull(nameof(global.TransactionBroadcaster), global.TransactionBroadcaster);
		Guard.NotNull(nameof(global.HostedServices), global.HostedServices);
		Guard.NotNull(nameof(uiConfig), uiConfig);
		Guard.NotNull(nameof(terminateService), terminateService);

		_global = global;
		_torSettings = global.TorSettings;
		_transactionStore = global.TransactionStore;
		_httpClientFactory = global.ExternalSourcesHttpClientFactory;
		_transactionBroadcaster = global.TransactionBroadcaster;
		_hostedServices = global.HostedServices;
		_terminateService = terminateService;
		DataDir = global.DataDir;
		PersistentConfig = global.Config.PersistentConfig;
		WalletManager = global.WalletManager;
		UiConfig = uiConfig;
		EventBus = global.EventBus;
	}

	public string DataDir { get; }
	public string PersistentConfigFilePath => Path.Combine(DataDir, PersistentConfig.GetConfigFileName());
	public PersistentConfig PersistentConfig { get; }
	public WalletManager WalletManager { get; }
	public UiConfig UiConfig { get; }
	public Config Config => _global.Config;
	public EventBus EventBus { get; }

	// Chain info
	/// <summary>Height of the best block of the Bitcoin full node, zero if the node was not reached yet.</summary>
	public uint GetTipHeight() => _global.ChainTip.Height;

	// Transactions info
	public bool TryGetTransaction(uint256 hash, [NotNullWhen(true)] out SmartTransaction? tx) => _transactionStore.TryGetTransaction(hash, out tx);

	// WalletManager info
	public Network GetNetwork() => WalletManager.Network;
	public IEnumerable<Wallet> GetWallets() => WalletManager.GetWallets();
	public Wallet? GetWallet() => WalletManager.GetWallet();
	public bool HasWallet() => WalletManager.HasWallet();
	public Wallet GetWalletByName(string walletName) => WalletManager.GetWalletByName(walletName);
	public string GetWalletsDir() => WalletManager.WalletDirectories.WalletsDir;
	public string GetWalletFilePath(string walletName) => WalletManager.WalletDirectories.GetWalletFilePaths(walletName);
	public Task StartWalletAsync(Wallet wallet) => WalletManager.StartWalletAsync(wallet);
	public void AddWallet(KeyManager keyManager) => WalletManager.AddWallet(keyManager);

	// Settings
	public Task ApplyConfigAsync(PersistentConfig config) => _global.ApplyConfigAsync(config, CancellationToken.None);

	// Bitcoin node
	public Task StartBitcoinNodeAsync(string bitcoinNodeDataDir) => _global.StartBuiltInBitcoinNodeAsync(bitcoinNodeDataDir, CancellationToken.None);
	public void ConnectToBitcoinNode(string bitcoinRpcUri, string credentialString) => _global.ConnectToBitcoinNode(bitcoinRpcUri, credentialString);

	// Tor info
	public string GetTorLogFilePath() => _torSettings.LogFilePath;
	public TorMode GetUseTor() => Config.UseTor;

	// UI Config
	public double? GetWindowWidth() => UiConfig.WindowWidth;
	public double? GetWindowHeight() => UiConfig.WindowHeight;
	public void SetWindowWidth(double? width) => UiConfig.WindowWidth = width;
	public void SetWindowHeight(double? height) => UiConfig.WindowHeight = height;
	public int GetFeeTarget() => UiConfig.FeeTarget;
	public void SetFeeTarget(int value) => UiConfig.FeeTarget = value;

	// Temporary solution
	public T? GetHostedService<T>() where T : class, Microsoft.Extensions.Hosting.IHostedService => _hostedServices.GetOrDefault<T>();

	// Transaction
	public Task SendTransactionAsync(SmartTransaction transaction) => _transactionBroadcaster.SendTransactionAsync(transaction);

	// HttpClientFactory wrapper functions
	public HttpClient CreateHttpClient(string name) => _httpClientFactory.CreateClient(name);

	// TerminateService wrapper functions
	public bool IsForcefulTerminationRequested() => _terminateService.ForcefulTerminationRequestedTask.IsCompletedSuccessfully;

	public static Services Create(Global global, UiConfig uiConfig, TerminateService terminateService)
	{
		Instance = new Services(global, uiConfig, terminateService);
		return Instance;
	}
}
