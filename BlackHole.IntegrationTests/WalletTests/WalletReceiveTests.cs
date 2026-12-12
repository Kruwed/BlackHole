using System;
using System.Linq;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.IntegrationTests.Infrastructure;
using Xunit;

namespace BlackHole.IntegrationTests.WalletTests;

/// <summary>
/// Integration tests for wallet receiving functionality.
/// The wallet finds its coins in the blocks it downloads from the Bitcoin full node.
/// </summary>
[Collection("Integration tests")]
public class WalletReceiveTests
{
	private readonly IntegrationTestFixture _fixture;

	public WalletReceiveTests(IntegrationTestFixture fixture)
	{
		_fixture = fixture;
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_ReceivesConfirmedFunds_CoinsAreTracked()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var receiveKey = keyManager.GetNextReceiveKey();
		var receiveAddress = receiveKey.GetAddress(env.Network);

		// Only Taproot addresses are handed out.
		Assert.True(receiveAddress.ScriptPubKey.IsScriptType(ScriptType.Taproot));

		var fundingAmount = Money.Coins(1m);
		await env.FundAddressAsync(receiveAddress, fundingAmount, confirmations: 1);

		// The wallet is loaded once it processed all the blocks of the full node.
		await wallet.StartAsync(TestContext.Current.CancellationToken);

		var coin = Assert.Single(wallet.Coins);
		Assert.Equal(fundingAmount, coin.Amount);
		Assert.True(coin.Confirmed);
		Assert.Equal(receiveKey.P2Taproot, coin.ScriptPubKey);
		Assert.Equal(KeyState.Used, receiveKey.KeyState);
		Assert.Equal((uint)await env.RpcClient.GetBlockCountAsync(), wallet.ChainTip.Height);
		Assert.Equal(wallet.ChainTip.Height, (uint)keyManager.GetBestHeight());

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_ReceivesMultipleFunds_AllCoinsTracked()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var address1 = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		var address2 = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		var address3 = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		Assert.Equal(3, new[] { address1, address2, address3 }.Distinct().Count());

		await env.FundAddressAsync(address1, Money.Coins(0.5m), confirmations: 0);
		await env.FundAddressAsync(address2, Money.Coins(1.0m), confirmations: 0);
		await env.FundAddressAsync(address3, Money.Coins(1.5m), confirmations: 1); // Only last one confirms all

		await wallet.StartAsync(TestContext.Current.CancellationToken);

		Assert.Equal(3, wallet.Coins.Count());
		Assert.Equal(Money.Coins(3m).Satoshi, wallet.Coins.Sum(c => (long)c.Amount));
		Assert.All(wallet.Coins, c => Assert.True(c.Confirmed));

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_ReceivesSameAddressTwice_BothCoinsTracked()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var receiveKey = keyManager.GetNextReceiveKey();
		var receiveAddress = receiveKey.GetAddress(env.Network);

		// The sender reuses the address.
		await env.FundAddressAsync(receiveAddress, Money.Coins(0.5m), confirmations: 0);
		await env.FundAddressAsync(receiveAddress, Money.Coins(0.3m), confirmations: 1);

		await wallet.StartAsync(TestContext.Current.CancellationToken);

		Assert.Equal(2, wallet.Coins.Count());
		Assert.All(wallet.Coins, c => Assert.Equal(receiveKey.P2Taproot, c.ScriptPubKey));
		Assert.Equal(Money.Coins(0.8m).Satoshi, wallet.Coins.Sum(c => (long)c.Amount));

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_ReceivesFundsWhileRunning_NewBlocksAreProcessed()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		await wallet.StartAsync(TestContext.Current.CancellationToken);
		Assert.Empty(wallet.Coins);

		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(receiveAddress, Money.Coins(0.7m), confirmations: 2);

		// The wallet polls the full node for new blocks.
		await env.WaitForConditionAsync(() => wallet.Coins.Any(c => c.Confirmed), TimeSpan.FromSeconds(60));

		var coin = Assert.Single(wallet.Coins);
		Assert.Equal(Money.Coins(0.7m), coin.Amount);

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_ReceivesUnconfirmedFunds_SeenInTheMempoolOfTheFullNode()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		await wallet.StartAsync(TestContext.Current.CancellationToken);

		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		var txid = await env.FundAddressAsync(receiveAddress, Money.Coins(0.2m), confirmations: 0);

		await env.CheckMempoolAsync(TestContext.Current.CancellationToken);
		await env.WaitForConditionAsync(() => wallet.Coins.Any(), TimeSpan.FromSeconds(30));

		var coin = Assert.Single(wallet.Coins);
		Assert.Equal(txid, coin.TransactionId);
		Assert.False(coin.Confirmed);

		// A transaction that arrives right after a check of the mempool is seen at the next check.
		var secondReceiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		var secondTxid = await env.FundAddressAsync(secondReceiveAddress, Money.Coins(0.3m), confirmations: 0);

		await env.CheckMempoolAsync(TestContext.Current.CancellationToken);
		await env.WaitForConditionAsync(() => wallet.Coins.Count() == 2, TimeSpan.FromSeconds(30));
		Assert.Contains(wallet.Coins, c => c.TransactionId == secondTxid && !c.Confirmed);

		// Once the transactions are mined, the coins get confirmed.
		await env.RpcClient.GenerateAsync(1);
		await env.WaitForConditionAsync(() => wallet.Coins.All(c => c.Confirmed), TimeSpan.FromSeconds(60));
		Assert.Equal(2, wallet.Coins.Count());

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_IgnoresFundsSentToItsSegwitV0Scripts()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		// Only Taproot is supported: the wallet does not watch other scripts of its keys.
		var receiveKey = keyManager.GetNextReceiveKey();
		var segwitV0Address = receiveKey.PubKey.GetAddress(ScriptPubKeyType.Segwit, env.Network);
		await env.FundAddressAsync(segwitV0Address, Money.Coins(0.1m), confirmations: 1);

		await wallet.StartAsync(TestContext.Current.CancellationToken);

		Assert.Empty(wallet.Coins);

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}
}
