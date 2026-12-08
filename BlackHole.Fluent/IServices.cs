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

	/// <summary>Starts the built-in Bitcoin Core node.</summary>
	/// <returns><c>false</c> if the application must be restarted for the node to be used.</returns>
	Task<bool> StartBitcoinNodeAsync(string bitcoinNodeDataDir);

	/// <returns><c>false</c> if the application must be restarted for the node to be used.</returns>
	bool ConnectToBitcoinNode(string bitcoinRpcUri, string credentialString);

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
