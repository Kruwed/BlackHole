using NBitcoin;
using System.Linq;
using System.Threading.Tasks;
using NBitcoin.DataEncoders;
using NBitcoin.Secp256k1;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Exceptions;
using BlackHole.Extensions;
using BlackHole.Models;
using BlackHole.Tests.Helpers;
using BlackHole.Wallets;
using BlackHole.Wallets.SilentPayment;
using BlackHole.WabiSabi.Client;
using Xunit;
using System.Collections.Immutable;

namespace BlackHole.Tests.UnitTests.Transactions;

public class TransactionFactoryTests
{
	[Fact]
	public void InsufficientBalance()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.01m, true),
				(1, 0.02m, true)
			});

		// We try to spend 100btc but we only have 0.03
		var amount = Money.Coins(100m);
		using Key key = new();
		var payment = new PaymentIntent(key, amount);

		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).Build();
		var ex = Assert.Throws<InsufficientBalanceException>(() => transactionFactory.BuildTransaction(txParameters));

		Assert.Equal(ex.Minimum, amount);
		Assert.Equal(ex.Actual, transactionFactory.Coins.Select(x => x.Amount).Sum());
	}

	[Fact]
	public void TooMuchFeePaid()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.0001m, true)
			});

		using Key key = new();
		var payment = new PaymentIntent(key, MoneyRequest.CreateAllRemaining(subtractFee: true));

		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(48.544m).Build();
		var result = transactionFactory.BuildTransaction(txParameters);
		var output = Assert.Single(result.OuterWalletOutputs);
		Assert.Equal(result.Fee, output.Amount); // edge case! paid amount equal to paid fee

		// The transaction cost is higher than the intended payment.
		txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(50m).Build();
		Assert.Throws<TransactionFeeOverpaymentException>(() => transactionFactory.BuildTransaction(txParameters));

		// self spend case
		var ownKey = transactionFactory.KeyManager.GetNextReceiveKey();
		var selfSpendPayment = new PaymentIntent(ownKey.GetAddress(transactionFactory.Network), MoneyRequest.CreateAllRemaining(subtractFee: true));
		txParameters = CreateBuilder(transactionFactory).SetPayment(selfSpendPayment).SetFeeRate(50m).Build();
		Assert.Throws<TransactionFeeOverpaymentException>(() => transactionFactory.BuildTransaction(txParameters));
	}

	[Fact]
	public void CustomChangeScript()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 1m, true)
			});

		using Key key = new();
		using Key changeKey = new();

		var payment = new PaymentIntent(new[]
		{
			new DestinationRequest(key.PubKey, Money.Coins(0.1m)),
			new DestinationRequest(changeKey.PubKey, MoneyRequest.CreateChange(subtractFee: true))
		});
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		Assert.Single(result.SpentCoins);
		Assert.Equal(Money.Coins(1m), result.SpentCoins.Select(x => x.Amount).Sum());

		var tx = result.Transaction.Transaction;
		Assert.Equal(2, tx.Outputs.Count);

		var changeOutput = Assert.Single<TxOut>(tx.Outputs, x => x.ScriptPubKey == changeKey.PubKey.ScriptPubKey);
		Assert.False(transactionFactory.KeyManager.TryGetKeyForScriptPubKey(changeOutput.ScriptPubKey, out _));
		Assert.Equal(Money.Coins(0.9m), changeOutput.Value + result.Fee);
	}

	[Fact]
	public void SubtractFeeFromSpecificOutput()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 1m, true)
			});

		using Key key1 = new();
		using Key key2 = new();
		using Key key3 = new();

		var payment = new PaymentIntent(new[]
		{
			new DestinationRequest(key1, Money.Coins(0.3m)),
			new DestinationRequest(key2, Money.Coins(0.3m), subtractFee: true),
			new DestinationRequest(key3, Money.Coins(0.3m))
		});
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		var spentCoin = Assert.Single(result.SpentCoins);
		Assert.Equal(Money.Coins(1m), spentCoin.Amount);

		var tx = result.Transaction.Transaction;
		Assert.Equal(4, tx.Outputs.Count);

		var destination2Output = Assert.Single<TxOut>(tx.Outputs, x => x.ScriptPubKey == key2.GetScriptPubKey(ScriptPubKeyType.Legacy));
		Assert.Equal(Money.Coins(0.3m), destination2Output.Value + result.Fee);

		var changeOutput = Assert.Single(tx.Outputs, x => transactionFactory.KeyManager.TryGetKeyForScriptPubKey(x.ScriptPubKey, out _));
		Assert.Equal(Money.Coins(0.1m), changeOutput.Value);
	}

	[Fact]
	public void SubtractFeeFromTooSmallOutput()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 1m, true)
			});

		using Key key1 = new();
		using Key key2 = new();
		using Key key3 = new();

		var payment = new PaymentIntent(new[]
		{
			new DestinationRequest(key1, Money.Coins(0.3m)),
			new DestinationRequest(key2, Money.Coins(0.00001m), subtractFee: true),
			new DestinationRequest(key3, Money.Coins(0.3m))
		});
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(20m).Build();
		var ex = Assert.Throws<OutputTooSmallException>(() => transactionFactory.BuildTransaction(txParameters));

		Assert.Equal(Money.Satoshis(3280), ex.Value.Abs());
	}

	[Fact]
	public void MultiplePaymentsToSameAddress()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 1m, true)
			});

		using Key key = new();
		var destination = key.PubKey;
		var payment = new PaymentIntent(new[]
		{
			new DestinationRequest(destination, Money.Coins(0.3m)),
			new DestinationRequest(destination, Money.Coins(0.3m), subtractFee: true),
			new DestinationRequest(destination, Money.Coins(0.3m))
		});
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		var spentCoin = Assert.Single(result.SpentCoins);
		Assert.Equal(Money.Coins(1m), spentCoin.Amount);

		var tx = result.Transaction.Transaction;
		Assert.Equal(2, tx.Outputs.Count); // consolidates same address payment

		var destinationOutput = Assert.Single(result.OuterWalletOutputs);
		Assert.Equal(destination.ScriptPubKey, destinationOutput.ScriptPubKey);
		Assert.Equal(Money.Coins(0.9m), destinationOutput.Amount + result.Fee);

		var changeOutput = Assert.Single(result.InnerWalletOutputs);
		Assert.Equal(Money.Coins(0.1m), changeOutput.Amount);
	}

	[Fact]
	public void SendAbsolutelyAllCoins()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.5m, false),
				(1, 0.4m, true),
				(2, 0.3m, false),
				(3, 0.2m, true)
			});

		using Key key = new();
		var destination = key;
		var payment = new PaymentIntent(new[]
		{
			new DestinationRequest(destination, MoneyRequest.CreateAllRemaining(subtractFee: true))
		});
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		Assert.Equal(Money.Coins(1.4m), result.SpentCoins.Select(x => x.Amount).Sum());

		var tx = result.Transaction.Transaction;
		Assert.Single(tx.Outputs);
	}

	[Fact]
	public void SpendOnlyAllowedCoins()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.01m, false),
				(1, 0.02m, false),
				(2, 0.04m, true),
				(3, 0.08m, true)
			});

		using Key key = new();
		var payment = new PaymentIntent(key, Money.Coins(0.095m));
		var coins = transactionFactory.Coins;
		var allowedCoins = new[]
		{
			coins.Single(x => x.HdPubKey.Index == 3),
			coins.Single(x => x.HdPubKey.Index == 2)
		}.ToArray();

		var txParameters = CreateBuilder()
			.SetPayment(payment)
			.SetAllowedInputs(allowedCoins.Select(x => x.Outpoint))
			.Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		Assert.Equal(Money.Coins(0.12m), result.SpentCoins.Select(x => x.Amount).Sum());
		Assert.Equal(2, result.SpentCoins.Count());
		Assert.Contains(allowedCoins[0], result.SpentCoins);
		Assert.Contains(allowedCoins[1], result.SpentCoins);
	}

	[Fact]
	public void SpendWholeAllowedCoins()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.01m, false),
				(1, 0.02m, false),
				(2, 0.04m, true),
				(3, 0.08m, true)
			});

		using Key key = new();
		var destination = key.PubKey;
		var payment = new PaymentIntent(destination, MoneyRequest.CreateAllRemaining(subtractFee: true));
		var coins = transactionFactory.Coins;
		var allowedCoins = new[]
		{
			coins.Single(x => x.HdPubKey.Index == 0),
			coins.Single(x => x.HdPubKey.Index == 3),
			coins.Single(x => x.HdPubKey.Index == 2)
		}.ToArray();

		var txParameters = CreateBuilder()
			.SetPayment(payment)
			.SetAllowedInputs(allowedCoins.Select(x => x.Outpoint))
			.Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		Assert.Equal(Money.Coins(0.13m), result.SpentCoins.Select(x => x.Amount).Sum());
		Assert.Equal(3, result.SpentCoins.Count());
		Assert.Contains(allowedCoins[0], result.SpentCoins);
		Assert.Contains(allowedCoins[1], result.SpentCoins);

		var tx = result.Transaction.Transaction;
		Assert.Single(tx.Outputs);

		var destinationOutput = Assert.Single(tx.Outputs, x => x.ScriptPubKey == destination.ScriptPubKey);
		Assert.Equal(Money.Coins(0.13m), destinationOutput.Value + result.Fee);
	}

	/// <summary>
	/// Coins are never selected automatically: all the coins the user selected are spent, even if fewer coins would
	/// be enough, and no other coin is added to them.
	/// </summary>
	[Fact]
	public void SpendsExactlyTheSelectedCoins()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.5m, true),
				(1, 0.4m, true),
				(1, 0.3m, true), // Same address as the previous coin.
				(2, 0.2m, true),
				(3, 0.1m, true)
			});

		using Key key = new();
		var payment = new PaymentIntent(key, Money.Coins(0.05m));
		var coins = transactionFactory.Coins;
		var selectedCoins = new[]
		{
			coins.Single(x => x.Amount == Money.Coins(0.5m)),
			coins.Single(x => x.Amount == Money.Coins(0.4m)),
			coins.Single(x => x.Amount == Money.Coins(0.1m))
		};

		var txParameters = CreateBuilder()
			.SetPayment(payment)
			.SetAllowedInputs(selectedCoins.Select(x => x.Outpoint))
			.Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		// The smallest selected coin would be enough, but all the selected coins are spent.
		Assert.Equal(selectedCoins.OrderBy(x => x.Amount), result.SpentCoins.OrderBy(x => x.Amount));

		// The other coin of the address of a selected coin is not added.
		Assert.DoesNotContain(coins.Single(x => x.Amount == Money.Coins(0.3m)), result.SpentCoins);

		var tx = result.Transaction.Transaction;
		Assert.Equal(3, tx.Inputs.Count);
		Assert.Equal(Money.Coins(1m), result.SpentCoins.Select(x => x.Amount).Sum());
		var changeOutput = Assert.Single(result.InnerWalletOutputs);
		Assert.Equal(Money.Coins(0.95m), changeOutput.Amount + result.Fee);
	}

	[Fact]
	public void NothingIsSpentWithoutSelectedCoins()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.5m, true),
				(1, 0.4m, true)
			});

		using Key key = new();
		var payment = new PaymentIntent(key, Money.Coins(0.05m));

		// The builder refuses to work without the coins to spend.
		Assert.Throws<InvalidOperationException>(() => CreateBuilder().SetPayment(payment).Build());

		// An empty selection cannot pay for anything.
		var txParameters = CreateBuilder().SetPayment(payment).SetAllowedInputs([]).Build();
		Assert.Throws<ArgumentException>(() => transactionFactory.BuildTransaction(txParameters));
	}

	[Fact]
	public void InsufficientAllowedCoins()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 0.01m, true),
				(1, 0.08m, true)
			});

		var allowedCoins = new[]
		{
			transactionFactory.Coins.Single(x => x.HdPubKey.Index == 0)
		}.ToArray();

		var amount = Money.Coins(0.5m); // it is not enough
		using Key key = new();
		var payment = new PaymentIntent(key, amount);

		var txParameters = CreateBuilder()
			.SetPayment(payment)
			.SetAllowedInputs(allowedCoins.Select(x => x.Outpoint))
			.Build();

		var ex = Assert.Throws<InsufficientBalanceException>(() => transactionFactory.BuildTransaction(txParameters));

		Assert.Equal(ex.Minimum, amount);
		Assert.Equal(ex.Actual, allowedCoins[0].Amount);
	}

	[Fact]
	public void DoNotSignWatchOnly()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 1m, true)
			},
			watchOnly: true);

		using Key key = new();
		var payment = new PaymentIntent(key, MoneyRequest.CreateAllRemaining(subtractFee: true));
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(44.25m).Build();
		var result = transactionFactory.BuildTransaction(txParameters);
		Assert.Single(result.OuterWalletOutputs);
	}

	[Fact]
	public void DoNotSilentPaymentWithWatchOnly()
	{
		var transactionFactory = ServiceFactory.CreateTransactionFactory(
			new[]
			{
				(0, 1m, true)
			},
			watchOnly: true);

		var key = SilentPaymentAddress.Parse("sp1qq2exrz9xjumnvujw7zmav4r3vhfj9rvmd0aytjx0xesvzlmn48ctgqnqdgaan0ahmcfw3cpq5nxvnczzfhhvl3hmsps683cap4y696qecs7wejl3", Network.Main);
		var payment = new PaymentIntent(key, MoneyRequest.CreateAllRemaining(subtractFee: true));
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(44.25m).Build();
		Assert.Throws<InvalidOperationException>(() => transactionFactory.BuildTransaction(txParameters));
	}

	[Fact]
	public void SelectLockTimeForTransaction()
	{
		var lockTimeZero = uint.MaxValue;
		var samplingSize = 10_000;

		var dictionary = Enumerable.Range(-99, 101).ToDictionary(x => (uint)x, x => 0);
		dictionary[lockTimeZero] = 0;

		var curTip = 100_000u;
		var lockTimeSelector = new LockTimeSelector(new Random(123456));

		foreach (var i in Enumerable.Range(0, samplingSize))
		{
			var lt = (uint)lockTimeSelector.GetLockTimeBasedOnDistribution(curTip).Height;
			var diff = lt == 0 ? lockTimeZero : lt - curTip;
			dictionary[diff]++;
		}

		Assert.InRange(dictionary[lockTimeZero], samplingSize * 0.85, samplingSize * 0.95); // around 90%
		Assert.InRange(dictionary[0], samplingSize * 0.070, samplingSize * 0.080); // around 7.5%
		Assert.InRange(dictionary[1], samplingSize * 0.003, samplingSize * 0.009); // around 0.65%

		var rest = dictionary.Where(x => x.Key < 0).Select(x => x.Value);
		Assert.DoesNotContain(rest, x => x > samplingSize * 0.001);
	}

	[Fact]
	public void HowFeeRateAffectsFeeAndNumberOfOutputs()
	{
		// Fee rate: 5.0 sat/vb.
		{
			UnsignedTransactionResult txResult = ComputeTxResult(5.0m);
			Assert.Equal(2, txResult.Transaction.Transaction.Outputs.Count);
			AssertOutputValues(mainValue: Money.Satoshis(10000m), changeValue: Money.Satoshis(679m), txResult.Transaction.Transaction.Outputs);
			Assert.Equal(7.3m, txResult.FeePercentOfSent);
			Assert.Equal(Money.Satoshis(730), txResult.Fee);
		}

		// Fee rate: 6.0 sat/vb.
		{
			UnsignedTransactionResult txResult = ComputeTxResult(6.0m);
			Assert.Equal(2, txResult.Transaction.Transaction.Outputs.Count);
			AssertOutputValues(mainValue: Money.Satoshis(10000m), changeValue: Money.Satoshis(533m), txResult.Transaction.Transaction.Outputs);
			Assert.Equal(8.76m, txResult.FeePercentOfSent);
			Assert.Equal(Money.Satoshis(876), txResult.Fee);
		}

		// Fee rate: 7.0 sat/vb.
		{
			UnsignedTransactionResult txResult = ComputeTxResult(7.0m);
			Assert.Equal(2, txResult.Transaction.Transaction.Outputs.Count);
			AssertOutputValues(mainValue: Money.Satoshis(10000m), changeValue: Money.Satoshis(387m), txResult.Transaction.Transaction.Outputs);
			Assert.Equal(10.22m, txResult.FeePercentOfSent);
			Assert.Equal(Money.Satoshis(1022), txResult.Fee);
		}

		// Fee rate: 7.39 sat/vb. The Taproot change output is still above the dust limit (330 satoshis).
		{
			UnsignedTransactionResult txResult = ComputeTxResult(7.39m);
			Assert.Equal(2, txResult.Transaction.Transaction.Outputs.Count);
			AssertOutputValues(mainValue: Money.Satoshis(10000m), changeValue: Money.Satoshis(331m), txResult.Transaction.Transaction.Outputs);
			Assert.Equal(10.78m, txResult.FeePercentOfSent);
			Assert.Equal(Money.Satoshis(1078), txResult.Fee);
		}

		// Fee rate: 7.40 sat/vb. There is only ONE output now!
		{
			UnsignedTransactionResult txResult = ComputeTxResult(7.40m);
			Assert.Single(txResult.Transaction.Transaction.Outputs);
			Assert.Equal(Money.Satoshis(10000m), txResult.Transaction.Transaction.Outputs[0].Value);
			Assert.Equal(14.09m, txResult.FeePercentOfSent);
			Assert.Equal(Money.Satoshis(1409), txResult.Fee);
		}

		static UnsignedTransactionResult ComputeTxResult(decimal feeRate)
		{
			TransactionFactory transactionFactory = ServiceFactory.CreateTransactionFactory(
				new[]
				{
					(KeyIndex: 0, Amount: 0.00011409m, Confirmed: true)
				});

			using Key key = new();
			PaymentIntent payment = new(key, MoneyRequest.Create(Money.Coins(0.00010000m)));
			TransactionParameters txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(feeRate).Build();
			return transactionFactory.BuildTransaction(txParameters);
		}

		static void AssertOutputValues(Money mainValue, Money changeValue, TxOutList txOuts)
		{
			if (mainValue == txOuts[0].Value)
			{
				Assert.Equal(changeValue, txOuts[1].Value);
			}
			else if (mainValue == txOuts[1].Value)
			{
				Assert.Equal(changeValue, txOuts[0].Value);
			}
			else
			{
				Assert.Fail("Main value is not correct.");
			}
		}
	}

	[Fact]
	public void CanPayToSilentPaymentAddresses()
	{
		// Create a crediting transaction which received 1 BTC. Then it spends that UTXO to send 0.9 BTC to a
		// silent payment address (sp1qqdpppm9jc....qulwdyd) to finally send the new UTXO to bc1q03j8...6rrpr.
		// The latest step is to verify we can compute the private key required to unlock an UTXO received in
		// as a silent payment.

		var paymentAmount = Money.Coins(0.9m);

		var keyManager = ServiceFactory.CreateKeyManager("password");

		// Generates a pubkey to receive funds (1 BTC)
		var pubkey = keyManager.GetNextReceiveKey();
		var creditingTx = CreateCreditingTransaction(pubkey.GetAssumedScriptPubKey(), Money.Coins(1));

		// Configure a TransactionFactory to use the only UTXO available
		var coinsView = new CoinsView([
			new SmartCoin(creditingTx, 0, pubkey)
		]);
		using var mockTransactionStore = new AllTransactionStore(".", Network.Main);
		var transactionFactory = new TransactionFactory(Network.Main, keyManager, coinsView, mockTransactionStore);

		// Create a silent payment address to receive a 0.9 payment
		using var scanKey = ECPrivKey.Create(Encoders.Hex.DecodeData("7e3a1d4b5f8e2c9a0f6b4d3e9a1f0c8b7e5d2a3c4f6e8b7a9d0c1f2e3a4b5d61"));
		using var spendKey = ECPrivKey.Create(Encoders.Hex.DecodeData("3f9a7d2c6b8e1a4f5d0c2e7b9f3a6d4c1b0e8f7a9d5c2b4e7f6a3c9b0d1f8e22"));
		var silentPaymentAddress = new SilentPaymentAddress(0, scanKey.CreatePubKey(), spendKey.CreatePubKey());

		// Uses the TransactionFactory to create a TX that pays to a silent payment address
		// and verify both the amount and the scriptPubKey are correct.
		var payment = new PaymentIntent(silentPaymentAddress, MoneyRequest.Create(paymentAmount));
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(12m).Build();
		var result = transactionFactory.BuildTransaction(txParameters);
		var paymentOutput = Assert.Single(result.OuterWalletOutputs);
		Assert.Equal(paymentAmount, paymentOutput.Amount); // The amount is correct

		// Sign the PSBT to get the actual public keys for silent payment verification
		result.Sign(new KeyChain(keyManager, "password"));

		// Computes the private key required to unlock the paymentOutput
		var spendingTx = result.Psbt.ExtractTransaction();
		var prevOuts = spendingTx.Inputs.Select(x => x.PrevOut).ToArray();
		var pubKeys = spendingTx.Inputs
			.Select(x => SilentPayment.ExtractPubKey(x.ScriptSig, x.WitScript, GetScriptPubKey(transactionFactory.Coins, x.PrevOut)))
			.DropNulls()
			.ToArray();
		var sharedSecret = SilentPayment.ComputeSharedSecretReceiver(prevOuts, pubKeys, scanKey);
		using var pk = new Key(SilentPayment.ComputePrivKey(spendKey, sharedSecret, 0).sec.ToBytes());
		// Compare against the signed transaction's output (not the placeholder in paymentOutput)
		var actualOutput = spendingTx.Outputs.First(o => o.Value == paymentAmount);
		Assert.Equal($"1 {pk.PubKey.TaprootInternalKey}", actualOutput.ScriptPubKey.ToString());
	}

	[Fact]
	public void CanPayToLabeledSilentPaymentAddresses()
	{
		// Create a crediting transaction which received 1 BTC. Then it spends that UTXO to send 0.9 BTC to a
		// silent payment address (sp1qqdpppm9jc....qulwdyd) to finally send the new UTXO to bc1q03j8...6rrpr.
		// The latest step is to verify we can compute the private key required to unlock an UTXO received in
		// as a silent payment.

		var paymentAmount = Money.Coins(0.9m);

		var keyManager = ServiceFactory.CreateKeyManager("password");

		// Generates a pubkey to receive funds (1 BTC)
		var pubkey = keyManager.GetNextReceiveKey();
		var creditingTx = CreateCreditingTransaction(pubkey.GetAssumedScriptPubKey(), Money.Coins(1));

		// Configure a TransactionFactory to use the only UTXO available
		var coinsView = new CoinsView([
			new SmartCoin(creditingTx, 0, pubkey)
		]);
		using var mockTransactionStore = new AllTransactionStore(".", Network.Main);
		var transactionFactory = new TransactionFactory(Network.Main, keyManager, coinsView, mockTransactionStore);

		// Create a silent payment address to receive a 0.9 payment
		using var scanKey = ECPrivKey.Create(Encoders.Hex.DecodeData("7e3a1d4b5f8e2c9a0f6b4d3e9a1f0c8b7e5d2a3c4f6e8b7a9d0c1f2e3a4b5d61"));
		using var spendKey = ECPrivKey.Create(Encoders.Hex.DecodeData("3f9a7d2c6b8e1a4f5d0c2e7b9f3a6d4c1b0e8f7a9d5c2b4e7f6a3c9b0d1f8e22"));
		using var label = SilentPayment.CreateLabel(scanKey, 1);
		var silentPaymentAddress = new SilentPaymentAddress(0, scanKey.CreatePubKey(), spendKey.CreatePubKey());
		var labeledSilentPaymentAddress = silentPaymentAddress.DeriveAddressForLabel(label.CreatePubKey());

		// Uses the TransactionFactory to create a TX that pays to a silent payment address
		// and verify both the amount and the scriptPubKey are correct.
		var payment = new PaymentIntent(labeledSilentPaymentAddress, MoneyRequest.Create(paymentAmount));
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(12m).Build();
		var result = transactionFactory.BuildTransaction(txParameters);
		var paymentOutput = Assert.Single(result.OuterWalletOutputs);
		Assert.Equal(paymentAmount, paymentOutput.Amount); // The amount is correct

		// Sign the PSBT to get the actual public keys for silent payment verification
		result.Sign(new KeyChain(keyManager, "password"));

		// Computes the private key required to unlock the paymentOutput
		var spendingTx = result.Psbt.ExtractTransaction();
		var prevOuts = spendingTx.Inputs.Select(x => x.PrevOut).ToArray();
		var pubKeys = spendingTx.Inputs
			.Select(x => SilentPayment.ExtractPubKey(x.ScriptSig, x.WitScript, GetScriptPubKey(transactionFactory.Coins, x.PrevOut)))
			.DropNulls()
			.ToArray();
		var sharedSecret = SilentPayment.ComputeSharedSecretReceiver(prevOuts, pubKeys, scanKey);
		var tweakData = SilentPayment.TweakData(prevOuts, pubKeys);
		var outputs = SilentPayment.ExtractSilentPaymentScriptPubKeys([silentPaymentAddress, labeledSilentPaymentAddress], tweakData, spendingTx, scanKey);

		var detectedAddress = Assert.Single(outputs.Keys);
		Assert.Equal(labeledSilentPaymentAddress, detectedAddress);

		var basePrivateKey = SilentPayment.ComputePrivKey(spendKey, sharedSecret, 0);
		using var pk = new Key((basePrivateKey.sec + label.sec).ToBytes());
		// Compare against the signed transaction's output (not the placeholder in paymentOutput)
		var actualOutput = spendingTx.Outputs.First(o => o.Value == paymentAmount);
		Assert.Equal($"1 {pk.PubKey.TaprootInternalKey}", actualOutput.ScriptPubKey.ToString());
	}

	[Fact]
	public void MultipleSilentPaymentOutputsAreNotMerged()
	{
		// Verify that:
		// 1. Paying to two DIFFERENT silent payment addresses creates two separate outputs
		// 2. Paying twice to the SAME silent payment address also creates two separate outputs
		//    (with different script pub keys due to k=0 vs k=1 derivation)
		// 3. Fee percentage is calculated against ALL silent payment outputs, not just the first
		// This was a bug when using a shared placeholder script - NBitcoin's MergeOutputs would collapse them.

		var keyManager = ServiceFactory.CreateKeyManager("password");

		// Generates a pubkey to receive funds (3 BTC)
		var pubkey = keyManager.GetNextReceiveKey();
		var creditingTx = CreateCreditingTransaction(pubkey.GetAssumedScriptPubKey(), Money.Coins(3));

		// Configure a TransactionFactory to use the only UTXO available
		var coinsView = new CoinsView([
			new SmartCoin(creditingTx, 0, pubkey)
		]);
		using var mockTransactionStore = new AllTransactionStore(".", Network.Main);
		var transactionFactory = new TransactionFactory(Network.Main, keyManager, coinsView, mockTransactionStore);

		// Create two different silent payment addresses
		using var scanKey1 = ECPrivKey.Create(Encoders.Hex.DecodeData("7e3a1d4b5f8e2c9a0f6b4d3e9a1f0c8b7e5d2a3c4f6e8b7a9d0c1f2e3a4b5d61"));
		using var spendKey1 = ECPrivKey.Create(Encoders.Hex.DecodeData("3f9a7d2c6b8e1a4f5d0c2e7b9f3a6d4c1b0e8f7a9d5c2b4e7f6a3c9b0d1f8e22"));
		var silentPaymentAddress1 = new SilentPaymentAddress(0, scanKey1.CreatePubKey(), spendKey1.CreatePubKey());

		using var scanKey2 = ECPrivKey.Create(Encoders.Hex.DecodeData("1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b7c8d9e0f1a2b"));
		using var spendKey2 = ECPrivKey.Create(Encoders.Hex.DecodeData("2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b7c8d9e0f1a2b3c"));
		var silentPaymentAddress2 = new SilentPaymentAddress(0, scanKey2.CreatePubKey(), spendKey2.CreatePubKey());

		// Verify the addresses are different
		Assert.NotEqual(silentPaymentAddress1, silentPaymentAddress2);

		// Build a transaction with:
		// - Two outputs to address1 (0.5 BTC and 0.6 BTC) - tests same-address non-merging
		// - One output to address2 (0.7 BTC) - tests different-address non-merging
		// Total sent: 1.8 BTC
		var payment = new PaymentIntent([
			new DestinationRequest(silentPaymentAddress1, MoneyRequest.Create(Money.Coins(0.5m))),
			new DestinationRequest(silentPaymentAddress1, MoneyRequest.Create(Money.Coins(0.6m))),
			new DestinationRequest(silentPaymentAddress2, MoneyRequest.Create(Money.Coins(0.7m)))
		]);
		var txParameters = CreateBuilder(transactionFactory).SetPayment(payment).SetFeeRate(12m).Build();
		var result = transactionFactory.BuildTransaction(txParameters);

		// Verify we have THREE separate outer wallet outputs (not merged)
		Assert.Equal(3, result.OuterWalletOutputs.Count());

		var outputs = result.OuterWalletOutputs.ToArray();
		var output1a = outputs.First(o => o.Amount == Money.Coins(0.5m));
		var output1b = outputs.First(o => o.Amount == Money.Coins(0.6m));
		var output2 = outputs.First(o => o.Amount == Money.Coins(0.7m));

		// Verify ALL outputs have different script pub keys
		// (even the two outputs to the same address should differ due to k=0 vs k=1)
		Assert.NotEqual(output1a.ScriptPubKey, output1b.ScriptPubKey);
		Assert.NotEqual(output1a.ScriptPubKey, output2.ScriptPubKey);
		Assert.NotEqual(output1b.ScriptPubKey, output2.ScriptPubKey);

		// Verify all are taproot outputs (silent payments produce taproot)
		Assert.True(output1a.ScriptPubKey.IsScriptType(ScriptType.Taproot));
		Assert.True(output1b.ScriptPubKey.IsScriptType(ScriptType.Taproot));
		Assert.True(output2.ScriptPubKey.IsScriptType(ScriptType.Taproot));

		// Verify fee percentage is calculated against ALL outputs (1.8 BTC total), not just the first (0.5 BTC).
		// Before the fix, fee would be divided by 0.5 BTC only, giving ~3.6x higher percentage.
		// With a ~2000 sat fee and 1.8 BTC sent, fee percentage should be tiny (< 0.01%).
		var totalSent = Money.Coins(0.5m + 0.6m + 0.7m);
		var expectedFeePercent = 100m * result.Fee.ToDecimal(MoneyUnit.BTC) / totalSent.ToDecimal(MoneyUnit.BTC);
		Assert.Equal(expectedFeePercent, result.FeePercentOfSent, precision: 4);
		Assert.True(result.FeePercentOfSent < 0.01m, $"Fee percentage {result.FeePercentOfSent}% is too high - suggests not all outputs were counted");
	}

	[Fact]
	public void RealMainNetTransaction()
	{
		var mnemonic = new Mnemonic("bargain pumpkin blouse crush invest control radar install alien same shield grain");
		var extKey = mnemonic.DeriveExtKey();
		using var scanKey = ECPrivKey.Create(extKey.Derive(KeyPath.Parse("m/352'/1'/0'/1'/0")).PrivateKey.ToBytes());
		using var spendKey = ECPrivKey.Create(extKey.Derive(KeyPath.Parse("m/352'/1'/0'/0'/0")).PrivateKey.ToBytes());
		var tx = Transaction.Parse(
			"020000000001016ea784410522d6c6c7dd43f9f2f05356200a7ab1f531f7bc5e34b4f84a89d7b4010000000000000080024006000000000000225120b8b5f908697c0c5982609bf577d319f7670c570e55532417cf7690e46fe67f6b6daa0100000000001600142897cab30c29ff293d1b8ef57153c3c3df0a72440247304402207d864ccbf293728f115a9a60e107cffa228e2e9b3a6325246804d2b99c52be2f02205ad685c728fa3c47f19a4863f122aee7f76eaa60101e49001157808af482d0580121024c006af7003e9588c5ca755686ffe0df6c2c107f42d06c213355783a5ed6ac9300000000",
			Network.Main);
		var silentPaymentAddress = SilentPaymentAddress.Parse(
			"sp1qqwegltczx7hry7xtptykt6z70m0akdkne463ghhn33qyyudz2p0jkqa6e5672fm4pj4a24cthu6g4829s6nr3lkjcjxah4gaxr6wd4vhh5970lk7",
			Network.Main);
		var gsp = new SilentPaymentAddress(0, scanKey.CreatePubKey(), spendKey.CreatePubKey());
		Assert.Equal(silentPaymentAddress, gsp);

		var prevOuts = tx.Inputs.Select(x => x.PrevOut).ToArray();
		var prevOutScript = Script.FromHex("00148e66f5ffc5cd985076aa0fe325da4b9a239e7ab7");
		var pubKeys = tx.Inputs
			.Select(x => SilentPayment.ExtractPubKey(x.ScriptSig, x.WitScript, prevOutScript))
			.DropNulls()
			.ToArray();

		var tweakData = SilentPayment.TweakData(prevOuts, pubKeys);
		var outputs = SilentPayment.ExtractSilentPaymentScriptPubKeys([silentPaymentAddress], tweakData, tx, scanKey);

		var detectedAddress = Assert.Single(outputs.Keys);
		Assert.Equal(silentPaymentAddress, detectedAddress);

		var sharedSecret = SilentPayment.ComputeSharedSecretReceiver(prevOuts, pubKeys, scanKey);
		using var pk = new Key(SilentPayment.ComputePrivKey(spendKey, sharedSecret, 0).sec.ToBytes());

		var singleScript = Assert.Single(outputs[detectedAddress]);
		Assert.Equal("bc1phz6ljzrf0sx9nqnqn06h05ce7ansc4cw24fjg970w6gwgmlx0a4sdnn5ll", singleScript.GetDestinationAddress(Network.Main)!.ToString());
	}

	private static Script GetScriptPubKey(ICoinsView coins, OutPoint outPoint)
	{
		if (!coins.TryGetByOutPoint(outPoint, out var smartCoin))
		{
			throw new InvalidOperationException("This should never happen");
		}
		return smartCoin.ScriptPubKey;
	}

	private static SmartTransaction CreateCreditingTransaction(Script scriptPubKey, Money amount)
	{
		Transaction tx = Network.Main.CreateTransaction();
		tx.Version = 1;
		tx.LockTime = LockTime.Zero;
		tx.Inputs.Add(OutPoint.Parse("7fcade4a7e9bedf88790a83225c7b1bf1c1dca3190aead94131b873029ab1a20-0"), new Script(OpcodeType.OP_0, OpcodeType.OP_0), sequence: Sequence.Final);
		tx.Inputs.Add(OutPoint.Parse("7fcade4a7e9bedf88790a83225c7b1bf1c1dca3190aead94131b873029ab1a20-1"), new Script(OpcodeType.OP_0, OpcodeType.OP_0), sequence: Sequence.Final);
		tx.Outputs.Add(amount, scriptPubKey);
		return new SmartTransaction(tx, Height.Mempool);
	}

	/// <summary>Creates a builder where all the coins of the wallet are selected to be spent.</summary>
	private static TransactionParametersBuilder CreateBuilder(TransactionFactory transactionFactory)
		=> CreateBuilder().SetAllowedInputs(transactionFactory.Coins.Select(x => x.Outpoint).ToArray());

	private static TransactionParametersBuilder CreateBuilder()
		=> TransactionParametersBuilder.CreateDefault().SetFeeRate(2m).SetAllowUnconfirmed(true);
}
