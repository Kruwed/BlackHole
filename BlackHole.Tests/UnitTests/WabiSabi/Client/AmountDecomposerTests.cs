using NBitcoin;
using System.Collections.Generic;
using System.Linq;
using BlackHole.Crypto.Randomness;
using BlackHole.Extensions;
using BlackHole.Helpers;
using BlackHole.Tests.Helpers;
using BlackHole.WabiSabi.Client.CoinJoin.Client.Decomposer;
using BlackHole.WabiSabi.Models;
using Xunit;

namespace BlackHole.Tests.UnitTests.WabiSabi.Client;

public class AmountDecomposerTests
{
	private static readonly RandomnessProvider Random = RandomExtensions.CreateSeeded(seed: 0);

	[Theory]
	[InlineData(0, 0, 8)]
	[InlineData(0, 0, 1)]
	[InlineData(0, 0, 2)]
	[InlineData(0, 0, 3)]
	[InlineData(0, 1_000, 1)]
	[InlineData(0, 100_000, 2)]
	[InlineData(0, 1_000_000, 3)]
	[InlineData(0, 10_000_000, 8)]
	[InlineData(20, 0, 1)]
	[InlineData(100, 0, 2)]
	[InlineData(500, 0, 3)]
	[InlineData(5000, 0, 8)]
	public void DecompositionsInvariantTest(decimal feeRateDecimal, long minOutputAmount, int maxAvailableOutputs)
	{
		var outputVirtualSize = Constants.P2trOutputVirtualSize;
		var availableVsize = maxAvailableOutputs * outputVirtualSize;
		var feeRate = new FeeRate(feeRateDecimal);
		var feePerOutput = feeRate.GetFee(outputVirtualSize);
		var registeredCoinEffectiveValues = GenerateRandomCoins().Take(3).Select(c => c.EffectiveValue(feeRate)).ToList();
		var theirCoinEffectiveValues = GenerateRandomCoins().Take(30).Select(c => c.EffectiveValue(feeRate)).ToList();
		var allowedOutputAmountRange = new MoneyRange(Money.Satoshis(minOutputAmount), Money.Satoshis(ProtocolConstants.MaxAmountPerAlice));
		var allowedOutputTypes = new List<ScriptType>() { ScriptType.Taproot };

		var amountDecomposer = new AmountDecomposer(feeRate, allowedOutputAmountRange.Min, allowedOutputAmountRange.Max, availableVsize, allowedOutputTypes, RandomnessProviders.Insecure);
		var allCoinEffectiveValues = theirCoinEffectiveValues.Concat(registeredCoinEffectiveValues);
		var outputValues = amountDecomposer.Decompose(registeredCoinEffectiveValues.Sum(), allCoinEffectiveValues);

		var totalEffectiveValue = registeredCoinEffectiveValues.Sum(x => x);
		var totalEffectiveCost = outputValues.Sum(x => x.EffectiveCost);

		Assert.InRange(outputValues.Count(), 1, maxAvailableOutputs);
		Assert.InRange(outputValues.Sum(x => x.ScriptType.EstimateOutputVsize()), 1, availableVsize);

		Assert.True(totalEffectiveValue - totalEffectiveCost - minOutputAmount <= outputValues.Sum(x => x.EffectiveCost));
		Assert.All(outputValues, v => Assert.InRange(v.EffectiveCost.Satoshi, minOutputAmount, totalEffectiveValue));

		// Only Taproot outputs are registered.
		Assert.All(outputValues, o => Assert.Equal(ScriptType.Taproot, o.ScriptType));
	}

	/// <summary>
	/// The decomposer never gives up more than the dust forfeit limit, unless the remainder is too small to be registered as an output.
	/// </summary>
	[Theory]
	[InlineData(100)]
	[InlineData(5_000)]
	[InlineData(100_000)]
	public void ForfeitRespectsTheLimit(long dustForfeitLimit)
	{
		var feeRate = new FeeRate(2m);
		var minOutputAmount = Money.Satoshis(5000);
		var availableVsize = 8 * Constants.P2trOutputVirtualSize;
		var limit = Money.Satoshis(dustForfeitLimit);

		for (var i = 0; i < 30; i++)
		{
			var registeredCoinEffectiveValues = GenerateRandomCoins().Take(3).Select(c => c.EffectiveValue(feeRate)).ToList();
			var theirCoinEffectiveValues = GenerateRandomCoins().Take(30).Select(c => c.EffectiveValue(feeRate)).ToList();
			var myInputSum = registeredCoinEffectiveValues.Sum();

			var amountDecomposer = new AmountDecomposer(feeRate, minOutputAmount, Money.Satoshis(ProtocolConstants.MaxAmountPerAlice), availableVsize, [ScriptType.Taproot], RandomnessProviders.Insecure, limit);
			var outputs = amountDecomposer.Decompose(myInputSum, theirCoinEffectiveValues.Concat(registeredCoinEffectiveValues)).ToArray();

			var forfeit = myInputSum - outputs.Sum(x => x.EffectiveCost);
			Assert.True(forfeit >= Money.Zero);

			Assert.True(forfeit <= limit, $"Forfeit {forfeit.Satoshi} sats, limit {limit.Satoshi} sats.");
		}
	}

	/// <summary>
	/// An amount that is a standard denomination plus a small remainder: the remainder is given up when the limit allows it,
	/// otherwise another decomposition is used.
	/// </summary>
	[Fact]
	public void RemainderIsGivenUpOnlyWithinTheLimit()
	{
		var feeRate = new FeeRate(2m);
		var minOutputAmount = Money.Satoshis(5000);
		var availableVsize = 8 * Constants.P2trOutputVirtualSize;
		var denomination = Money.Satoshis(1_048_576); // 2^20 sats, a standard denomination.
		var remainder = Money.Satoshis(3000);
		var myInputSum = denomination + feeRate.GetFee(Constants.P2trOutputVirtualSize) + remainder;
		var allInputs = Enumerable.Repeat(Money.Satoshis(2_500_000), 20).Append(myInputSum).ToArray();

		Money Forfeit(long limit)
		{
			var amountDecomposer = new AmountDecomposer(feeRate, minOutputAmount, Money.Satoshis(ProtocolConstants.MaxAmountPerAlice), availableVsize, [ScriptType.Taproot], RandomnessProviders.Insecure, Money.Satoshis(limit));
			var outputs = amountDecomposer.Decompose(myInputSum, allInputs).ToArray();
			return myInputSum - outputs.Sum(x => x.EffectiveCost);
		}

		for (var i = 0; i < 20; i++)
		{
			// The limit allows giving up the 3000 sats, so nothing forces a decomposition that gives up more.
			Assert.True(Forfeit(5000) <= Money.Satoshis(5000));

			// The limit does not allow giving up 3000 sats.
			Assert.True(Forfeit(1000) <= Money.Satoshis(1000));
		}
	}

	/// <summary>
	/// The only standard denomination available leaves a remainder that is too small to be an output on its own.
	/// Above the limit the remainder is added to the output, which becomes unmatched change. Nothing is given up.
	/// </summary>
	[Fact]
	public void RemainderAboveTheLimitIsAddedToTheSmallestOutput()
	{
		var feeRate = new FeeRate(2m);
		var minOutputAmount = Money.Satoshis(5000);
		var availableVsize = 8 * Constants.P2trOutputVirtualSize;
		var denomination = Money.Satoshis(1_048_576); // 2^20 sats, a standard denomination.
		var denominationCost = denomination + feeRate.GetFee(Constants.P2trOutputVirtualSize);
		var remainder = Money.Satoshis(3000);
		var myInputSum = denominationCost + remainder;
		var allInputs = Enumerable.Repeat(denominationCost, 20).Append(myInputSum).ToArray();

		Output[] Decompose(long limit)
		{
			var amountDecomposer = new AmountDecomposer(feeRate, minOutputAmount, Money.Satoshis(ProtocolConstants.MaxAmountPerAlice), availableVsize, [ScriptType.Taproot], RandomnessProviders.Insecure, Money.Satoshis(limit));
			return amountDecomposer.Decompose(myInputSum, allInputs).ToArray();
		}

		// Within the limit: the remainder is given up and the output is a standard denomination.
		var matched = Assert.Single(Decompose(3000));
		Assert.Equal(denomination, matched.Amount);

		// Above the limit: the remainder is kept in the output.
		var unmatched = Assert.Single(Decompose(2999));
		Assert.Equal(denomination + remainder, unmatched.Amount);
		Assert.Equal(myInputSum, unmatched.EffectiveCost);
	}

	private static IEnumerable<Coin> GenerateRandomCoins()
	{
		using var key = new Key();
		var script = key.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86);
		while (true)
		{
			var amount = Random.GetInt64(100_000, ProtocolConstants.MaxAmountPerAlice);
			yield return CreateCoin(script, amount);
		}
	}

	private static Coin CreateCoin(Script scriptPubKey, long amount)
	{
		var prevOut = BitcoinFactory.CreateOutPoint();
		var txOut = new TxOut(Money.Satoshis(amount), scriptPubKey);
		return new Coin(prevOut, txOut);
	}

	[Theory]
	[InlineData(2, 7, 2, 3, new long[] { 8, 4, 2 })]
	[InlineData(39, 728551029, 4999, 8, new long[] { 6973569112, 4294967606, 2324523244, 1162261777, 774841288, 536871222, 268435766, 134218038, 86093752, 50000310, 33554742, 20000310, 14349217, 10000310, 5000310, 3188956, 2097462, 1594633, 1063192, 531751, 354604, 262454, 200310, 131382, 100310, 65846, 50310, 39676, 33078, 20310, 16694, 13432, 10310 })]
	public void DecomposeTests(int expectedResultCount, long target, long tolerance, int maxCount, long[] stdDenoms)
	{
		var res = Decomposer.Decompose(target, tolerance, maxCount, stdDenoms);

		Assert.Equal(expectedResultCount, res.Count());
		Assert.All(res, x => Assert.True(x.Sum <= target && x.Sum >= target - tolerance));
	}
}
