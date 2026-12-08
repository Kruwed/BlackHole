using NBitcoin;
using System.Linq;
using BlackHole.Helpers;
using BlackHole.Tests.Helpers;
using BlackHole.WabiSabi.Coordinator;
using BlackHole.WabiSabi.Coordinator.Models;
using BlackHole.WabiSabi.Coordinator.Rounds;
using BlackHole.WabiSabi.Models.MultipartyTransaction;
using Xunit;

namespace BlackHole.Tests.UnitTests.WabiSabi.Models;

public class ConstructionStateTests
{
	[Fact]
	public void ConstructionStateFeeRateCalculation()
	{
		var miningFeeRate = new FeeRate(8m);
		var cfg = new WabiSabiConfig();
		var roundParameters = RoundParameters.Create(cfg, miningFeeRate);

		var round = WabiSabiFactory.CreateRound(roundParameters);
		var state = round.Assert<ConstructionState>();

		var (coin, ownershipProof) = WabiSabiFactory.CreateCoinWithOwnershipProof(
			amount: roundParameters.AllowedInputAmounts.Min + miningFeeRate.GetFee(Constants.P2trInputVirtualSize + Constants.P2trOutputVirtualSize),
			roundId: round.Id);
		state = state.AddInput(coin, ownershipProof, WabiSabiFactory.CreateCommitmentData(round.Id));
		state = state.AddOutput(new TxOut(roundParameters.AllowedInputAmounts.Min, BitcoinFactory.CreateScript()));

		var signingState = state.Finalize();
		Assert.Equal(miningFeeRate, signingState.EffectiveFeeRate);
	}

	/// <summary>
	/// A single client spent all its credentials, so the coinjoin pays exactly the rounded down fee of every input
	/// and output (9 Taproot inputs at 62 sats and 8 Taproot outputs at 46 sats: 926 sats), which is a bit less than
	/// the fee of the whole transaction would be without rounding.
	/// </summary>
	[Theory]
	[InlineData(26_536, true)]
	[InlineData(26_537, false)]
	public void FinalizeAcceptsFeesChargedByCredentials(long changeAmount, bool isAccepted)
	{
		var miningFeeRate = new FeeRate(1.07m);
		var roundParameters = RoundParameters.Create(new WabiSabiConfig(), miningFeeRate);
		var round = WabiSabiFactory.CreateRound(roundParameters);
		var state = round.Assert<ConstructionState>();
		using Key key = new();

		long[] inputAmounts = [462_007, 257_327, 169_506, 147_348, 131_004, 59_892, 19_932, 19_886, 19_609];
		foreach (var amount in inputAmounts)
		{
			var coin = WabiSabiFactory.CreateCoin(key, Money.Satoshis(amount), ScriptPubKeyType.TaprootBIP86);
			var ownershipProof = WabiSabiFactory.CreateOwnershipProof(key, round.Id, ScriptPubKeyType.TaprootBIP86);
			state = state.AddInput(coin, ownershipProof, WabiSabiFactory.CreateCommitmentData(round.Id));
		}

		(long Amount, ScriptPubKeyType Type)[] outputs =
		[
			.. Enumerable.Repeat((200_000L, ScriptPubKeyType.TaprootBIP86), 6),
			(59_049, ScriptPubKeyType.TaprootBIP86),
			(changeAmount, ScriptPubKeyType.TaprootBIP86)
		];
		foreach (var (amount, type) in outputs)
		{
			state = state.AddOutput(new TxOut(Money.Satoshis(amount), key.PubKey.GetScriptPubKey(type)));
		}

		if (isAccepted)
		{
			Assert.Equal(Money.Satoshis(926), state.Balance);
			state.Finalize();
		}
		else
		{
			var ex = Assert.Throws<WabiSabiProtocolException>(() => state.Finalize());
			Assert.Equal(WabiSabiProtocolErrorCode.InsufficientFees, ex.ErrorCode);
		}
	}
}
