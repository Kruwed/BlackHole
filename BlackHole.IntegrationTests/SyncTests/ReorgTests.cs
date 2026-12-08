using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.IntegrationTests.Infrastructure;
using Xunit;

namespace BlackHole.IntegrationTests.SyncTests;

/// <summary>
/// Integration tests for blockchain reorganization handling.
/// </summary>
[Collection("Integration tests")]
public class ReorgTests
{
	private readonly IntegrationTestFixture _fixture;

	public ReorgTests(IntegrationTestFixture fixture)
	{
		_fixture = fixture;
	}

	[Fact(Timeout = 180_000)]
	public async Task Reorg_WhileWalletIsRunning_CoinIsConfirmedInTheNewChain()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(receiveAddress, Money.Coins(1m), confirmations: 1);

		var tipHeight = await env.RpcClient.GetBlockCountAsync();
		var blockToInvalidate = await env.RpcClient.GetBlockHashAsync(tipHeight);

		await wallet.StartAsync(TestContext.Current.CancellationToken);

		var coin = Assert.Single(wallet.Coins);
		Assert.True(coin.Confirmed);
		Assert.Equal(blockToInvalidate, coin.Transaction.BlockHash);

		// The block of the transaction is reorged out. Bitcoin Core puts the transaction back to its mempool and mines it again.
		await env.RpcClient.InvalidateBlockAsync(blockToInvalidate);
		await env.RpcClient.GenerateAsync(2);

		await env.WaitForConditionAsync(
			() => wallet.Coins.Count() == 1 && wallet.Coins.All(c => c.Confirmed && c.Transaction.BlockHash != blockToInvalidate),
			TimeSpan.FromSeconds(90));

		var newBlockHash = await env.RpcClient.GetBlockHashAsync(tipHeight);
		Assert.NotEqual(blockToInvalidate, newBlockHash);
		Assert.Equal(newBlockHash, Assert.Single(wallet.Coins).Transaction.BlockHash);
		Assert.Equal(Money.Coins(1m), Assert.Single(wallet.Coins).Amount);

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 180_000)]
	public async Task Reorg_WhileWalletIsClosed_IsHandledAtTheNextStart()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var walletFilePath = Path.Combine(env.WorkDir, "Wallet.json");
		var keyManager = await env.CreateKeyManagerAsync(filePath: walletFilePath);
		var transactionStore = await env.CreateTransactionStoreAsync();
		var wallet = await env.CreateWalletAsync(keyManager, transactionStore);

		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(receiveAddress, Money.Coins(1m), confirmations: 1);

		var tipHeight = await env.RpcClient.GetBlockCountAsync();
		var blockToInvalidate = await env.RpcClient.GetBlockHashAsync(tipHeight);

		await wallet.StartAsync(TestContext.Current.CancellationToken);
		Assert.Equal(blockToInvalidate, Assert.Single(wallet.Coins).Transaction.BlockHash);
		await wallet.StopAsync(TestContext.Current.CancellationToken);

		// The reorg happens while the wallet is closed.
		await env.RpcClient.InvalidateBlockAsync(blockToInvalidate);
		await env.RpcClient.GenerateAsync(3);

		var sameKeyManager = KeyManager.FromFile(walletFilePath);
		var sameWallet = await env.CreateWalletAsync(sameKeyManager, transactionStore);
		await sameWallet.StartAsync(TestContext.Current.CancellationToken);

		var coin = Assert.Single(sameWallet.Coins);
		Assert.True(coin.Confirmed);
		Assert.NotEqual(blockToInvalidate, coin.Transaction.BlockHash);
		Assert.Equal(await env.RpcClient.GetBlockHashAsync(tipHeight), coin.Transaction.BlockHash);

		await sameWallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 240_000)]
	public async Task Reorg_DeepReorg_WalletUtxoSetCorrectlyUpdatedAsync()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		// Mine some initial blocks to have a stable base
		await env.RpcClient.GenerateAsync(10);
		var baseHeight = await env.RpcClient.GetBlockCountAsync();

		// Fund the wallet with coins in separate blocks (5 coins, one per block)
		const int NumberOfCoins = 5;
		var originalBlockHashes = new List<uint256>();

		for (int i = 0; i < NumberOfCoins; i++)
		{
			var address = keyManager.GetNextReceiveKey().GetAddress(env.Network);

			await env.RpcClient.SendToAddressAsync(address, Money.Coins(1m));
			var blockHashes = await env.RpcClient.GenerateAsync(1);
			originalBlockHashes.Add(blockHashes[0]);
		}

		await wallet.StartAsync(TestContext.Current.CancellationToken);

		Assert.Equal(NumberOfCoins, wallet.Coins.Count());
		Assert.All(wallet.Coins, c => Assert.True(c.Confirmed, "All coins should be confirmed before reorg"));
		Assert.Equal(Money.Coins(NumberOfCoins).Satoshi, wallet.Coins.Sum(c => c.Amount.Satoshi));

		var preReorgCoinBlockHashes = wallet.Coins.ToDictionary(c => c.Outpoint, c => c.Transaction.BlockHash);

		// Create a deep reorg that invalidates ALL funding blocks.
		await env.RpcClient.InvalidateBlockAsync(originalBlockHashes[0]);

		// Mine new blocks - these will include the funding transactions from the mempool
		// (Bitcoin Core puts reorged transactions back in the mempool)
		await env.RpcClient.GenerateAsync(NumberOfCoins + 3);
		var newTipHeight = await env.RpcClient.GetBlockCountAsync();
		Assert.True(newTipHeight > baseHeight + NumberOfCoins);

		// Wait for the wallet to process the reorg and the new chain. No coin can remain in an orphaned block.
		await env.WaitForConditionAsync(
			() => (uint)keyManager.GetBestHeight() == (uint)newTipHeight
				&& wallet.Coins.Count() == NumberOfCoins
				&& wallet.Coins.All(c => !c.Confirmed || (c.Transaction.BlockHash is not null && !originalBlockHashes.Contains(c.Transaction.BlockHash))),
			TimeSpan.FromSeconds(120),
			describeState: () => $"Tip: {newTipHeight}, wallet height: {keyManager.GetBestHeight()}, coins: {string.Join(", ", wallet.Coins.Select(c => $"{c.Amount} at {c.Height} in {c.Transaction.BlockHash}"))}");

		// The chain at the first funding block height is different now.
		var newBlockAtFundingHeight = await env.RpcClient.GetBlockHashAsync(baseHeight + 1);
		Assert.NotEqual(originalBlockHashes[0], newBlockAtFundingHeight);

		// The wallet agrees with the full node about every coin. Bitcoin Core puts the transactions of the orphaned blocks
		// back to its mempool and mines them again, except the ones that are not valid at the lower height anymore
		// (e.g. they spend a coinbase that is not mature there): those are not confirmed until somebody broadcasts them again.
		foreach (var coin in wallet.Coins)
		{
			var txOut = await env.RpcClient.GetTxOutAsync(coin.TransactionId, (int)coin.Index, includeMempool: true);
			var isConfirmedByNode = txOut is { Confirmations: > 0 };
			Assert.Equal(isConfirmedByNode, coin.Confirmed);

			if (coin.Confirmed)
			{
				Assert.NotEqual(preReorgCoinBlockHashes[coin.Outpoint], coin.Transaction.BlockHash);
			}
		}

		// At least the transactions that do not depend on the orphaned blocks are confirmed again.
		Assert.Contains(wallet.Coins, c => c.Confirmed);

		// The wallet still has all the coins and the balance is preserved.
		Assert.Equal(NumberOfCoins, wallet.Coins.Count());
		Assert.Equal(Money.Coins(NumberOfCoins).Satoshi, wallet.Coins.Sum(c => c.Amount.Satoshi));

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}
}
