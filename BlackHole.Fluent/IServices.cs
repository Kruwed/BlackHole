using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.Transactions;
using BlackHole.Client.Configuration;
using BlackHole.Fluent.Configuration;
using BlackHole.Services;
using BlackHole.Wallets;

namespace BlackHole.Fluent;

public interface IServices
{
	string DataDir { get; }
	string PersistentConfigFilePath { get; }
	PersistentConfig PersistentConfig { get; }
	WalletManager WalletManager { get; }
	UiConfig UiConfig { get; }
	Config Config { get; }
	EventBus EventBus { get; }

	uint GetTipHeight();
	bool TryGetTransaction(uint256 hash, [NotNullWhen(true)] out SmartTransaction? tx);

	Network GetNetwork();
	IEnumerable<Wallet> GetWallets();
	Wallet? GetWallet();
	bool HasWallet();
	Wallet GetWalletByName(string walletName);
	string GetWalletsDir();
	string GetWalletFilePath(string walletName);
	Task StartWalletAsync(Wallet wallet);
	void AddWallet(KeyManager keyManager);

	/// <summary>Makes the running application follow the settings, without a restart.</summary>
	/// <exception cref="InvalidOperationException">A setting could not be applied.</exception>
	Task ApplyConfigAsync(PersistentConfig config);

	/// <summary>Starts the built-in Bitcoin Core node.</summary>
	/// <exception cref="InvalidOperationException">The node cannot be started.</exception>
	Task StartBitcoinNodeAsync(string bitcoinNodeDataDir);

	/// <exception cref="InvalidOperationException">The node cannot be used.</exception>
	void ConnectToBitcoinNode(string bitcoinRpcUri, string credentialString);

	string GetTorLogFilePath();
	TorMode GetUseTor();

	double? GetWindowWidth();
	double? GetWindowHeight();
	void SetWindowWidth(double? width);
	void SetWindowHeight(double? height);
	int GetFeeTarget();
	void SetFeeTarget(int value);

	T? GetHostedService<T>() where T : class, Microsoft.Extensions.Hosting.IHostedService;

	Task SendTransactionAsync(SmartTransaction transaction);

	HttpClient CreateHttpClient(string name);

	bool IsForcefulTerminationRequested();
}
