using NBitcoin;
using System.Linq;
using WabiSabi.Crypto;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Crypto.Randomness;
using BlackHole.Helpers;
using BlackHole.Tests.Helpers;
using BlackHole.Tests.UnitTests.Mocks;
using BlackHole.WabiSabi.Client;
using BlackHole.WabiSabi.Client.Batching;
using BlackHole.WabiSabi.Client.CredentialDependencies;
using BlackHole.WabiSabi.Coordinator;
using Xunit;

namespace BlackHole.Tests.UnitTests.WabiSabi.Client;

public class PaymentAwareOutputProviderTests
{
	[Fact]
	public void CreateOutputsForImpossiblePaymentTest()
	{
		var rpc = new MockRpcClient();
		var wallet = new TestWallet("random-wallet", rpc);
		var paymentBatch = new PaymentBatch(new CoinsRegistry());

		using Key key = new();
		paymentBatch.AddPayment(
			key.PubKey.GetAddress(ScriptPubKeyType.TaprootBIP86, rpc.Network),
			Money.Coins(101.0001m)); // Too big, non-standard payment which cannot be done.

		var roundParameters = WabiSabiFactory.CreateRoundParameters(new WabiSabiConfig());
		var registeredCoinsEffectiveValues = new[] { Money.Coins(100m) };
		var theirCoinEffectiveValues = new[] { Money.Coins(0.2m), Money.Coins(0.1m), Money.Coins(0.05m), Money.Coins(0.0025m), Money.Coins(0.0001m) };
		var availableVsize = roundParameters.MaxVsizeAllocationPerAlice - Constants.P2trInputVirtualSize;

		var outputProvider = new PaymentAwareOutputProvider(wallet, paymentBatch, RandomnessProviders.Insecure);
		var outputs = outputProvider.GetOutputs(
			roundId: uint256.Zero,
			roundParameters,
			registeredInputs: [],
			registeredCoinsEffectiveValues,
			theirCoinEffectiveValues,
			availableVsize).ToArray();

		var nonAwaredOutputProvider = new OutputProvider(wallet, RandomnessProviders.Insecure);
		var decomposedOutputs = nonAwaredOutputProvider.GetOutputs(
			uint256.Zero,
			roundParameters,
			registeredInputs: [],
			registeredCoinsEffectiveValues,
			theirCoinEffectiveValues,
			availableVsize).ToArray();

		static decimal ToDecimal(TxOut o) => o.Value.ToDecimal(MoneyUnit.BTC);
		Assert.Equal(outputs.Sum(ToDecimal), decomposedOutputs.Sum(ToDecimal));

		// Make sure this doesn't throw
		var vsizes = Enumerable.Repeat(0L, int.MaxValue).Prepend(availableVsize);
		DependencyGraph.ResolveCredentialDependencies(registeredCoinsEffectiveValues, outputs, roundParameters.MiningFeeRate, vsizes, ProtocolConstants.MaxAmountPerAlice, ProtocolConstants.MaxVsizeCredentialValue);
	}

	[Theory]
	[InlineData("0.00484323")]
	[InlineData("0.007")]
	[InlineData("0.007123")]
	[InlineData("0.00555")]
	[InlineData("0.001, 0.001, 0.001, 0.001, 0.001, 0.001")]
	public void CreateOutputsForPaymentsTest(string testData)
	{
		var payments = testData.Split(",").Select(decimal.Parse).ToArray();
		var rpc = new MockRpcClient();
		var wallet = new TestWallet("random-wallet", rpc);
		var paymentBatch = new PaymentBatch(new CoinsRegistry());
		var outputProvider = new PaymentAwareOutputProvider(wallet, paymentBatch, RandomnessProviders.Insecure);

		var roundParameters = WabiSabiFactory.CreateRoundParameters(new WabiSabiConfig());

		var scriptPubKeys = payments.Select(payment =>
		{
			using Key key = new();
			var scriptPubKey = key.PubKey.GetAddress(ScriptPubKeyType.TaprootBIP86, rpc.Network);
			paymentBatch.AddPayment(scriptPubKey, Money.Coins(payment));
			return scriptPubKey;
		}).ToArray();

		var registeredCoinsEffectiveValues = new[] { Money.Coins(0.00484323m), Money.Coins(0.003m), Money.Coins(0.00004323m) };
		var totalRegisteredEffectiveValue = registeredCoinsEffectiveValues.Sum().ToDecimal(MoneyUnit.BTC);

		var outputs = outputProvider.GetOutputs(
			roundId: uint256.Zero,
			roundParameters,
			registeredInputs: [],
			registeredCoinsEffectiveValues,
			new[] { Money.Coins(0.2m), Money.Coins(0.1m), Money.Coins(0.05m), Money.Coins(0.0025m), Money.Coins(0.0001m) },
			int.MaxValue).ToArray();

		Assert.All(payments.Take(4).Zip(scriptPubKeys, outputs, (x, y, z) => (Payment: x, Destination: y, Output: z)), x =>
		{
			Assert.Equal(x.Output.ScriptPubKey, x.Destination.ScriptPubKey);
			Assert.Equal(x.Output.Value, Money.Coins(x.Payment));
		});

		Assert.True(outputs.Length >= 2, $"There were {outputs.Length} outputs."); // The rest was decomposed
		Assert.InRange(outputs.Sum(x => x.Value.ToDecimal(MoneyUnit.BTC)),
			totalRegisteredEffectiveValue - 0.00035m,
			totalRegisteredEffectiveValue); // no money was lost
	}

	[Theory]
	[InlineData(new[] { "0.2", "0.30" }, "0.176", 1_000, 0)] // Not enough money to make any of the payments.
	[InlineData(new[] { "0.1", "0.30" }, "0.176", 1_000, 1)] // It is only possible to make one payment.
	[InlineData(new[] { "0.1", "0.05" }, "0.176", 1_000, 2)] // It is possible to make the two payments.
	[InlineData(new[] { "0.1", "0.05" }, "0.150", 1_000, 1)] // It is only possible to make one payment. Not enough for fees.
	[InlineData(new[] { "0.1", "0.05", "0.025", "0.001", "0.001" }, "0.176", 1_000, 4)] // Four is the maximum number of payments.
	[InlineData(new[] { "0.1", "0.30" }, "0.176", 43 + 43, 1)] // It is only possible to make one payment.
	[InlineData(new[] { "0.1", "0.05" }, "0.176", 43 + 43, 1)] // There is vsize only for one payment and the change.
	[InlineData(new[] { "0.1", "0.05" }, "0.176", 20, 0)] // It is possible to make the two payments.
	[InlineData(new[] { "0.1", "0.05" }, "0.14", 40 + 43, 0)] // Not enough vsize to register the payment and the change.
	public void BestPaymentSetTest(string[] amountsToPay, string availableAmountStr, int availableVsize, int expectedOutputs)
	{
		var roundParameters = WabiSabiFactory.CreateRoundParameters(new WabiSabiConfig());
		var paymentBatch = new PaymentBatch(new CoinsRegistry());

		var payments = amountsToPay.Select(a => (Destination: BitcoinFactory.CreateTaprootAddress(), Amount: Money.Coins(decimal.Parse(a))));
		payments.ToList().ForEach(p => paymentBatch.AddPayment(p.Destination, p.Amount));

		var availableMoney = Money.Coins(decimal.Parse(availableAmountStr));
		var paymentSet = paymentBatch.GetBestPaymentSet(availableMoney, availableVsize, roundParameters, registeredInputs: []);

		Assert.True(paymentSet.TotalAmount < availableMoney);
		Assert.True(paymentSet.TotalVSize < availableVsize);
		Assert.Equal(expectedOutputs, paymentSet.Payments.Count());
	}
}
