using System;
using System.Threading.Tasks;
using BlackHole.BitcoinRpc;
using BlackHole.IntegrationTests.BitcoinCore;
using Xunit;

namespace BlackHole.IntegrationTests.Infrastructure;

/// <summary>
/// xUnit fixture that manages a shared Bitcoin Core instance for integration tests.
/// This fixture is created once per test collection and reused across all tests.
/// </summary>
public class IntegrationTestFixture : IAsyncLifetime, IAsyncDisposable
{
	private volatile bool _disposedValue = false;

	/// <summary>The shared Bitcoin Core node for all integration tests.</summary>
	public CoreNode BitcoinCoreNode { get; private set; } = null!;

	/// <summary>Wallet-specific RPC client for operations requiring wallet context.</summary>
	public IRPCClient WalletRpcClient { get; private set; } = null!;

	public async ValueTask InitializeAsync()
	{
		BitcoinCoreNode = await TestNodeBuilder.CreateAsync(callerFilePath: "IntegrationTests", callerMemberName: "BitcoinCoreData");

		// Create a wallet for the Bitcoin Core node and get the wallet-specific RPC client
		var walletRpc = await BitcoinCoreNode.RpcClient.CreateWalletAsync(walletNameOrPath: "integration_test_wallet");

		// Like the application, the tests talk to the full node without a cache. A cached answer can be older than what
		// a test has just done to the node: the list of the mempool is kept for 2 seconds, even from one test to the next.
		WalletRpcClient = new RpcClientBase(walletRpc);

		// Pre-mine some blocks to have mature coins available (using wallet-specific client)
		await WalletRpcClient.GenerateAsync(110);
	}

	public async ValueTask DisposeAsync()
	{
		if (!_disposedValue)
		{
			await BitcoinCoreNode.TryStopAsync();
			_disposedValue = true;
		}
	}
}
