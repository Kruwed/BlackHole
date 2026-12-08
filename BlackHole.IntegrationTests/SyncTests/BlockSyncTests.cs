using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.IntegrationTests.Infrastructure;
using BlackHole.Models;
using Xunit;

namespace BlackHole.IntegrationTests.SyncTests;

/// <summary>
/// Integration tests for the synchronization of the wallet with the Bitcoin full node.
/// There are no block filters: the wallet downloads every block since its birth from the full node.
/// </summary>
[Collection("Integration tests")]
public class BlockSyncTests
{
	private readonly IntegrationTestFixture _fixture;

	public BlockSyncTests(IntegrationTestFixture fixture)
	{
		_fixture = fixture;
	}

	[Fact(Timeout = 180_000)]
	public async Task Wallet_Restarted_ContinuesWhereItStopped()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var walletFilePath = Path.Combine(env.WorkDir, "Wallet.json");
		var keyManager = await env.CreateKeyManagerAsync(filePath: walletFilePath);
		var transactionStore = await env.CreateTransactionStoreAsync();
		var wallet = await env.CreateWalletAsync(keyManager, transactionStore);

		var address1 = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(address1, Money.Coins(1m), confirmations: 1);

		await wallet.StartAsync(TestContext.Current.CancellationToken);
		Assert.Single(wallet.Coins);
		await wallet.StopAsync(TestContext.Current.CancellationToken);

		// Funds arrive while the wallet is closed.
		var address2 = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(address2, Money.Coins(2m), confirmations: 3);

		// The wallet is loaded again from its files.
		var sameKeyManager = KeyManager.FromFile(walletFilePath);
		var sameWallet = await env.CreateWalletAsync(sameKeyManager, transactionStore);
		await sameWallet.StartAsync(TestContext.Current.CancellationToken);

		Assert.Equal(2, sameWallet.Coins.Count());
		Assert.Equal(Money.Coins(3m).Satoshi, sameWallet.Coins.Sum(c => c.Amount.Satoshi));
		Assert.All(sameWallet.Coins, c => Assert.True(c.Confirmed));

		// The addresses that were handed out before are not handed out again.
		var address3 = sameKeyManager.GetNextReceiveKey().GetAddress(env.Network);
		Assert.NotEqual(address1, address3);
		Assert.NotEqual(address2, address3);

		await sameWallet.StopAsync(TestContext.Current.CancellationToken);
	}

	[Fact(Timeout = 180_000)]
	public async Task Wallet_CreatedNow_DoesNotScanOlderBlocks()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var birthHeight = keyManager.GetBirthHeight();
		Assert.NotNull(birthHeight);
		Assert.Equal((uint)await env.RpcClient.GetBlockCountAsync(), (uint)birthHeight);
		Assert.Equal(birthHeight, keyManager.GetBestHeight());

		var wallet = await env.CreateWalletAsync(keyManager);
		await wallet.StartAsync(TestContext.Current.CancellationToken);

		Assert.Equal(birthHeight, keyManager.GetBestHeight());
		Assert.False(keyManager.IsRecoverySkipPending);
		Assert.Equal(0, keyManager.GetNextReceiveKey().Index);

		await wallet.StopAsync(TestContext.Current.CancellationToken);
	}

	/// <summary>
	/// A recovered wallet finds its coins in the blocks, skips 105 keys after the last used one and continues from there.
	/// </summary>
	[Fact(Timeout = 180_000)]
	public async Task Wallet_Recovered_FindsCoinsAndSkipsKeysAfterTheLastUsedOne()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var backup = RegTestEnvironment.CreateBackup();
		var heightBeforeFunding = (uint)await env.RpcClient.GetBlockCountAsync();

		// The original wallet hands out 8 receive addresses, the 4th and the 8th one receive coins.
		var originalKeyManager = await env.CreateKeyManagerAsync(backup);
		var receiveKeys = Enumerable.Range(0, 8).Select(_ => originalKeyManager.GetNextReceiveKey()).ToArray();
		Assert.Equal(Enumerable.Range(0, 8), receiveKeys.Select(x => x.Index));

		await env.FundAddressAsync(receiveKeys[3].GetAddress(env.Network), Money.Coins(1m), confirmations: 1);
		await env.FundAddressAsync(receiveKeys[7].GetAddress(env.Network), Money.Coins(2m), confirmations: 2);

		// The wallet is recovered from 2 of the 3 shares, with another password.
		var recoveredKeyManager = KeyManager.Recover(
			[backup[2], backup[0]],
			"another password",
			env.Network,
			filePath: Path.Combine(env.WorkDir, "Recovered.json"),
			birthHeight: new Height.ChainHeight(heightBeforeFunding));
		Assert.True(recoveredKeyManager.IsRecoverySkipPending);
		Assert.Equal(210, recoveredKeyManager.MinGapLimit);

		var recoveredWallet = await env.CreateWalletAsync(recoveredKeyManager);
		await recoveredWallet.StartAsync(TestContext.Current.CancellationToken);

		// The coins are found.
		Assert.Equal(2, recoveredWallet.Coins.Count());
		Assert.Equal(Money.Coins(3m).Satoshi, recoveredWallet.Coins.Sum(c => c.Amount.Satoshi));
		Assert.Equal(new[] { 3, 7 }, recoveredWallet.Coins.Select(c => c.HdPubKey.Index).Order());

		// 105 keys are skipped after the last used receive key (index 7): the next address is the key 113.
		Assert.False(recoveredKeyManager.IsRecoverySkipPending);
		var nextReceiveKey = recoveredKeyManager.GetNextReceiveKey();
		Assert.Equal(113, nextReceiveKey.Index);
		Assert.Equal(
			ExtKeyOf(backup).Derive(recoveredKeyManager.AccountKeyPath).Derive(0).Derive(113).PrivateKey.PubKey,
			nextReceiveKey.PubKey);

		// No coinjoin key was used: 105 keys are skipped from the beginning.
		Assert.Equal(105, recoveredKeyManager.GetNextCoinJoinKeys(1)[0].Index);

		// The skipped keys are still watched: coins sent to them are found.
		var skippedKey = recoveredKeyManager.GetKeys(KeyState.Skipped, isInternal: false).First(x => x.Index == 50);
		await env.FundAddressAsync(skippedKey.GetAddress(env.Network), Money.Coins(0.4m), confirmations: 1);
		await env.WaitForConditionAsync(() => recoveredWallet.Coins.Count() == 3, TimeSpan.FromSeconds(60));

		await recoveredWallet.StopAsync(TestContext.Current.CancellationToken);

		// The skip happens only once: after a restart the wallet continues with the next key.
		var reloadedKeyManager = KeyManager.FromFile(Path.Combine(env.WorkDir, "Recovered.json"));
		Assert.False(reloadedKeyManager.IsRecoverySkipPending);
		Assert.Equal(114, reloadedKeyManager.GetNextReceiveKey().Index);
	}

	private static ExtKey ExtKeyOf(BlackHole.Wallets.Slip39.Share[] backup) =>
		ExtKey.CreateFromSeed(BlackHole.Wallets.Slip39.Shamir.Combine(backup[..2]));
}
