using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.Mempool;
using BlackHole.Blockchain.Transactions;
using BlackHole.FeeRateEstimation;
using BlackHole.Helpers;
using BlackHole.IntegrationTests.BitcoinCore;
using BlackHole.Models;
using BlackHole.Services;
using BlackHole.Wallets;
using BlackHole.Wallets.Slip39;
using ChainHeight = BlackHole.Models.Height.ChainHeight;

namespace BlackHole.IntegrationTests.Infrastructure;

/// <summary>
/// Test environment for integration tests.
/// The wallet learns everything about the blockchain from the RPC interface of a Bitcoin full node.
/// </summary>
public sealed class RegTestEnvironment : IAsyncDisposable
{
	private readonly List<AllTransactionStore> _transactionStores = [];

	private RegTestEnvironment(IntegrationTestFixture fixture, string workDir)
	{
		Fixture = fixture;
		WorkDir = workDir;
		EventBus = new EventBus();
		MempoolService = new MempoolService(EventBus);
		ServiceConfiguration = new ServiceConfiguration();
	}

	public IntegrationTestFixture Fixture { get; }
	public string WorkDir { get; }
	public EventBus EventBus { get; }
	public MempoolService MempoolService { get; }
	public ServiceConfiguration ServiceConfiguration { get; }

	/// <summary>
	/// Wallet-specific RPC client for operations requiring wallet context (send, generate, etc.).
	/// </summary>
	public IRPCClient RpcClient => Fixture.WalletRpcClient;
	public Network Network => RpcClient.Network;
	public CoreNode BitcoinCoreNode => Fixture.BitcoinCoreNode;

	public const string DefaultPassword = "password";

	/// <summary>
	/// Creates and initializes a new test environment.
	/// </summary>
	public static async Task<RegTestEnvironment> CreateAsync(
		IntegrationTestFixture fixture,
		[CallerFilePath] string callerFilePath = "",
		[CallerMemberName] string callerMemberName = "")
	{
		string workDir = GetWorkDir(callerFilePath, callerMemberName);

		// Clean up previous test run
		if (Directory.Exists(workDir))
		{
			await IoHelpers.TryDeleteDirectoryAsync(workDir).ConfigureAwait(false);
		}
		Directory.CreateDirectory(workDir);

		return new RegTestEnvironment(fixture, workDir);
	}

	/// <summary>Creates the SLIP39 backup of a new random seed: 3 shares, any 2 of them recover the wallet.</summary>
	public static Share[] CreateBackup() =>
		Shamir.Generate(threshold: 2, shares: 3, RandomUtils.GetBytes(32));

	/// <summary>
	/// Creates the key manager of a wallet that is created now: the wallet is not interested in the blocks mined before.
	/// </summary>
	/// <param name="backup">All the shares of the backup, the first two are used.</param>
	public async Task<KeyManager> CreateKeyManagerAsync(Share[]? backup = null, string? filePath = null)
	{
		backup ??= CreateBackup();
		var tipHeight = (uint)await RpcClient.GetBlockCountAsync().ConfigureAwait(false);
		return KeyManager.CreateNew(backup[..2], DefaultPassword, Network, filePath, new ChainHeight(tipHeight));
	}

	/// <summary>Creates a transaction store. Every wallet needs its own.</summary>
	public async Task<AllTransactionStore> CreateTransactionStoreAsync(string name = "transactions")
	{
		var transactionStore = new AllTransactionStore(Path.Combine(WorkDir, name), Network);
		await transactionStore.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
		_transactionStores.Add(transactionStore);
		return transactionStore;
	}

	/// <summary>
	/// Creates a Wallet instance (not started).
	/// </summary>
	public async Task<Wallet> CreateWalletAsync(KeyManager keyManager, AllTransactionStore? transactionStore = null)
	{
		transactionStore ??= await CreateTransactionStoreAsync($"transactions-{Guid.NewGuid():N}").ConfigureAwait(false);

		var factory = Wallet.CreateFactory(
			Network,
			transactionStore,
			new ChainTip(),
			MempoolService,
			ServiceConfiguration,
			RpcClient,
			EventBus);

		var wallet = factory(keyManager);
		wallet.Password = DefaultPassword;
		return wallet;
	}

	/// <summary>
	/// Makes the wallets learn about the transactions that are in the mempool of the full node, the same way the application does it periodically.
	/// </summary>
	public async Task CheckMempoolAsync(CancellationToken cancellationToken)
	{
		var checker = RpcMempoolMonitor.CreateChecker(RpcClient, MempoolService);
		await checker(new RpcMempoolMonitor.CheckMessage(), ImmutableHashSet<uint256>.Empty, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Publishes fee rate estimations, wallets need them to build transactions.</summary>
	public async Task PublishFeeRatesAsync()
	{
		EventBus.Publish(new MiningFeeRatesChanged(
			new FeeRateEstimations(
				new Dictionary<int, FeeRate>
				{
					{ 2, new FeeRate(10m) },
					{ 6, new FeeRate(5m) },
					{ 18, new FeeRate(2m) },
					{ 36, new FeeRate(1m) },
					{ 144, new FeeRate(1m) },
					{ 432, new FeeRate(1m) },
					{ 1008, new FeeRate(1m) }
				})));

		await Task.Delay(100).ConfigureAwait(false);
	}

	/// <summary>
	/// Funds a wallet address and confirms the transaction.
	/// </summary>
	/// <param name="address">The address to fund.</param>
	/// <param name="amount">The amount to send.</param>
	/// <param name="confirmations">Number of confirmations (blocks to generate after sending).</param>
	/// <returns>The transaction ID.</returns>
	public async Task<uint256> FundAddressAsync(BitcoinAddress address, Money amount, int confirmations = 1)
	{
		var txid = await RpcClient.SendToAddressAsync(address, amount).ConfigureAwait(false);

		if (confirmations > 0)
		{
			await RpcClient.GenerateAsync(confirmations).ConfigureAwait(false);
		}

		return txid;
	}

	/// <summary>
	/// Waits for a condition to become true.
	/// </summary>
	/// <param name="condition">The condition to check.</param>
	/// <param name="timeout">Maximum time to wait.</param>
	/// <param name="pollInterval">How often to check the condition.</param>
	/// <param name="describeState">Describes the state the condition is waiting for, it is added to the error message.</param>
	public async Task WaitForConditionAsync(Func<bool> condition, TimeSpan timeout, TimeSpan? pollInterval = null, Func<string>? describeState = null)
	{
		var interval = pollInterval ?? TimeSpan.FromMilliseconds(100);
		var deadline = DateTime.UtcNow + timeout;

		while (!condition())
		{
			if (DateTime.UtcNow > deadline)
			{
				throw new TimeoutException($"Condition was not met within the timeout period. {describeState?.Invoke()}");
			}
			await Task.Delay(interval).ConfigureAwait(false);
		}
	}

	private static string GetWorkDir(string callerFilePath, string callerMemberName)
	{
		var dataDir = EnvironmentHelpers.GetDataDir(Path.Combine("BlackHole", "IntegrationTests"));
		return Path.Combine(dataDir, EnvironmentHelpers.ExtractFileName(callerFilePath), callerMemberName);
	}

	public ValueTask DisposeAsync()
	{
		foreach (var transactionStore in _transactionStores)
		{
			transactionStore.Dispose();
		}

		return ValueTask.CompletedTask;
	}
}
