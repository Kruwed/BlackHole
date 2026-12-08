using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionBroadcasting;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.Transactions;
using BlackHole.IntegrationTests.Infrastructure;
using BlackHole.Models;
using BlackHole.WabiSabi.Client;
using BlackHole.Wallets;
using Xunit;

namespace BlackHole.IntegrationTests.WalletTests;

/// <summary>
/// Integration tests for wallet sending functionality.
/// Tests transaction building, signing, and broadcasting. The coins to spend are always selected by the user.
/// </summary>
[Collection("Integration tests")]
public class WalletSendTests
{
	private readonly IntegrationTestFixture _fixture;

	public WalletSendTests(IntegrationTestFixture fixture)
	{
		_fixture = fixture;
	}

	[Fact(Timeout = 180_000)]
	public async Task Wallet_BuildsAndBroadcastsTransaction_Success()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(receiveAddress, Money.Coins(2m), confirmations: 1);

		await wallet.StartAsync(TestContext.Current.CancellationToken);
		var fundedCoin = Assert.Single(wallet.Coins);
		await env.PublishFeeRatesAsync();

		using var destKey = new Key();
		var destinationAddress = destKey.PubKey.GetAddress(ScriptPubKeyType.Segwit, env.Network);
		var sendAmount = Money.Coins(0.5m);

		var txResult = wallet.BuildTransaction(
			new PaymentIntent(destinationAddress.ScriptPubKey, sendAmount),
			FeeStrategy.CreateFromConfirmationTarget(6),
			allowedInputs: [fundedCoin.Outpoint]);

		txResult.Sign(new KeyChain(keyManager, RegTestEnvironment.DefaultPassword));

		Assert.NotNull(txResult.Transaction);
		Assert.Equal(fundedCoin, Assert.Single(txResult.SpentCoins));
		Assert.True(txResult.Fee > Money.Zero);

		// The change goes to a Taproot address of the wallet.
		var changeOutput = Assert.Single(txResult.InnerWalletOutputs);
		Assert.True(changeOutput.ScriptPubKey.IsScriptType(ScriptType.Taproot));

		// The privacy-preserving lock-time distribution can select tip + 1.
		// Advance regtest so every supported selection is final before broadcasting.
		await env.RpcClient.GenerateAsync(1);

		// The full node accepts the transaction, so the Taproot signature is valid.
		var signedTx = txResult.Psbt.ExtractTransaction();
		var broadcaster = new TransactionBroadcaster([new RpcBroadcaster(env.RpcClient)], env.MempoolService);
		await broadcaster.SendTransactionAsync(new SmartTransaction(signedTx, Height.Mempool));

		var mempoolTxs = await env.RpcClient.GetRawMempoolAsync();
		Assert.Contains(signedTx.GetHash(), mempoolTxs);

		// Once the transaction is mined the wallet sees that the coin was spent and that it got the change.
		await env.RpcClient.GenerateAsync(1);
		await env.WaitForConditionAsync(
			() => wallet.Coins.Count() == 1 && wallet.Coins.All(c => c.Confirmed && c.TransactionId == signedTx.GetHash()),
			TimeSpan.FromSeconds(60));

		var changeCoin = Assert.Single(wallet.Coins);
		Assert.Equal(Money.Coins(1.5m), changeCoin.Amount + txResult.Fee);
		Assert.True(changeCoin.HdPubKey.IsInternal);

		await wallet.StopAsync(CancellationToken.None);
	}

	[Theory(Timeout = 120_000)]
	[InlineData(0.95)]
	[InlineData(0.978)] // Select tip + 1, as allowed by the production privacy distribution.
	[InlineData(0.99)]
	public async Task Wallet_BroadcastsTransactionWithSelectedLockTime(double randomValue)
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);
		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(receiveAddress, Money.Coins(1m), confirmations: 1);

		await wallet.StartAsync(TestContext.Current.CancellationToken);
		try
		{
			var coin = Assert.Single(wallet.Coins);

			using var destinationKey = new Key();
			var destination = destinationKey.PubKey.GetAddress(ScriptPubKeyType.TaprootBIP86, env.Network);
			var parameters = new TransactionParameters(
				new PaymentIntent(destination.ScriptPubKey, Money.Coins(0.5m)),
				new FeeRate(5m),
				AllowUnconfirmed: false,
				AllowDoubleSpend: false,
				AllowedInputs: [coin.Outpoint],
				OverrideFeeOverpaymentProtection: false);
			var factory = new TransactionFactory(env.Network, keyManager, wallet.Coins, wallet.TransactionStore);
			var selector = new LockTimeSelector(new FixedRandom(randomValue));
			var result = factory.BuildTransaction(parameters, () => selector.GetLockTimeBasedOnDistribution(wallet.ChainTip.Height));

			var keyChain = new KeyChain(keyManager, RegTestEnvironment.DefaultPassword);
			var signedPsbt = keyChain.Sign(result.Psbt);
			signedPsbt.Finalize();
			var signedTx = signedPsbt.ExtractTransaction();

			await env.RpcClient.GenerateAsync(1);

			// Use RPC directly so failures include Bitcoin Core's exact rejection reason.
			await env.RpcClient.SendRawTransactionAsync(signedTx, TestContext.Current.CancellationToken);
			Assert.Contains(signedTx.GetHash(), await env.RpcClient.GetRawMempoolAsync());
		}
		finally
		{
			await wallet.StopAsync(CancellationToken.None);
		}
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_BuildsTransactionWithSubtractFee_CorrectAmounts()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.FundAddressAsync(receiveAddress, Money.Coins(1m), confirmations: 1);

		await wallet.StartAsync(TestContext.Current.CancellationToken);
		await env.PublishFeeRatesAsync();

		using var destKey = new Key();
		var destinationAddress = destKey.PubKey.GetAddress(ScriptPubKeyType.Segwit, env.Network);
		var sendAmount = Money.Coins(0.5m);

		var txResult = wallet.BuildTransaction(
			new PaymentIntent(destinationAddress.ScriptPubKey, sendAmount, subtractFee: true),
			FeeStrategy.CreateFromConfirmationTarget(6),
			allowedInputs: wallet.Coins.Select(x => x.Outpoint).ToArray());

		txResult.Sign(new KeyChain(keyManager, RegTestEnvironment.DefaultPassword));

		// With subtractFee, the destination receives (sendAmount - fee)
		var signedTx = txResult.Psbt.ExtractTransaction();
		var destinationOutput = signedTx.Outputs.First(o => o.ScriptPubKey == destinationAddress.ScriptPubKey);

		Assert.Equal(sendAmount - txResult.Fee, destinationOutput.Value);

		await wallet.StopAsync(CancellationToken.None);
	}

	[Fact(Timeout = 120_000)]
	public async Task Wallet_SpendsUnconfirmedCoin_OnlyWhenAllowed()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		await wallet.StartAsync(TestContext.Current.CancellationToken);

		// Send unconfirmed funds (no block generation)
		var receiveAddress = keyManager.GetNextReceiveKey().GetAddress(env.Network);
		await env.RpcClient.SendToAddressAsync(receiveAddress, Money.Coins(1m));
		await env.CheckMempoolAsync(TestContext.Current.CancellationToken);
		await env.WaitForConditionAsync(() => wallet.Coins.Any(), TimeSpan.FromSeconds(30));
		await env.PublishFeeRatesAsync();

		var coin = Assert.Single(wallet.Coins);
		Assert.False(coin.Confirmed);

		using var destKey = new Key();
		var paymentIntent = new PaymentIntent(destKey.PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86), Money.Coins(0.5m));

		Assert.ThrowsAny<Exception>(() => wallet.BuildTransaction(
			paymentIntent,
			FeeStrategy.CreateFromConfirmationTarget(6),
			allowedInputs: [coin.Outpoint],
			allowUnconfirmed: false));

		var txResult = wallet.BuildTransaction(
			paymentIntent,
			FeeStrategy.CreateFromConfirmationTarget(6),
			allowedInputs: [coin.Outpoint],
			allowUnconfirmed: true);

		Assert.Equal(coin, Assert.Single(txResult.SpentCoins));

		await wallet.StopAsync(CancellationToken.None);
	}

	/// <summary>
	/// There is no automatic coin selection: the transaction spends all the coins the user selected and nothing else.
	/// </summary>
	[Fact(Timeout = 120_000)]
	public async Task Wallet_SpendsExactlyTheSelectedCoins()
	{
		await using var env = await RegTestEnvironment.CreateAsync(_fixture);

		var keyManager = await env.CreateKeyManagerAsync();
		var wallet = await env.CreateWalletAsync(keyManager);

		var key1 = keyManager.GetNextReceiveKey();
		var key2 = keyManager.GetNextReceiveKey();
		var key3 = keyManager.GetNextReceiveKey();

		await env.FundAddressAsync(key1.GetAddress(env.Network), Money.Coins(0.3m), confirmations: 0);
		await env.FundAddressAsync(key2.GetAddress(env.Network), Money.Coins(0.5m), confirmations: 0);
		await env.FundAddressAsync(key3.GetAddress(env.Network), Money.Coins(1.0m), confirmations: 1);

		await wallet.StartAsync(TestContext.Current.CancellationToken);
		Assert.Equal(3, wallet.Coins.Count());
		await env.PublishFeeRatesAsync();

		using var destKey = new Key();
		var paymentIntent = new PaymentIntent(destKey.PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86), Money.Coins(0.4m));

		// The 1 BTC coin alone would be enough, but the user selected the two smaller coins.
		var selectedCoins = wallet.Coins.Where(c => c.Amount < Money.Coins(1m)).ToArray();
		var txResult = wallet.BuildTransaction(
			paymentIntent,
			FeeStrategy.CreateFromConfirmationTarget(6),
			allowedInputs: selectedCoins.Select(c => c.Outpoint).ToArray());

		Assert.Equal(selectedCoins.OrderBy(c => c.Amount), txResult.SpentCoins.OrderBy(c => c.Amount));

		// The selected coins are not enough for a bigger payment and no other coin is added.
		var tooBigPayment = new PaymentIntent(destKey.PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86), Money.Coins(0.9m));
		Assert.ThrowsAny<Exception>(() => wallet.BuildTransaction(
			tooBigPayment,
			FeeStrategy.CreateFromConfirmationTarget(6),
			allowedInputs: selectedCoins.Select(c => c.Outpoint).ToArray()));

		await wallet.StopAsync(CancellationToken.None);
	}

	private sealed class FixedRandom(double value) : Random
	{
		public override double NextDouble() => value;
		public override int Next(int minValue, int maxValue) => maxValue - 1;
	}
}
