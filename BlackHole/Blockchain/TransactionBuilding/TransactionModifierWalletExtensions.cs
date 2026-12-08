using BlackHole.Blockchain.Transactions;
using BlackHole.Models;
using BlackHole.WabiSabi.Client;

namespace BlackHole.Blockchain.TransactionBuilding;

public static class TransactionModifierWalletExtensions
{
	public static SignedTransactionResult CancelTransaction(
		this Wallet wallet,
		SmartTransaction transactionToCancel)
	{
		var keyManager = wallet.KeyManager;
		var network = wallet.Network;

		if (!transactionToCancel.IsCancellable(keyManager))
		{
			throw new InvalidOperationException("Transaction is not cancellable.");
		}

		// Take the first own output and if we have it that's where we send all our money to.
		var ownOutput = transactionToCancel.GetWalletOutputs(keyManager).FirstOrDefault();

		// Calculate the original fee rate and fee.
		var originalFeeRate = transactionToCancel.Transaction.GetFeeRate(transactionToCancel.WalletInputs.Select(x => x.Coin).ToArray());
		var originalFee = transactionToCancel.Transaction.GetFee(transactionToCancel.WalletInputs.Select(x => x.Coin).ToArray());
		var minRelayFeeRate = network.CreateTransactionBuilder().StandardTransactionPolicy.MinRelayTxFee ?? new FeeRate(1m);

		var destination = ownOutput?.Coin.ScriptPubKey.GetDestinationAddress(network) ?? keyManager.GetNextChangeKey().GetAssumedScriptPubKey().GetDestinationAddress(network);
		Guard.NotNull(nameof(destination), destination);

		UnsignedTransactionResult cancelTransaction;
		int i = 1;
		var keyChain = wallet.KeyChain ?? throw new InvalidOperationException("Cannot sign: wallet is read-only.");
		do
		{
			cancelTransaction = wallet.BuildChangelessTransaction(
				destination,
				new FeeRate(originalFeeRate.SatoshiPerByte + i),
				transactionToCancel.WalletInputs,
				allowDoubleSpend: true);

			// Double i, so we should be able to find a suitable cancel tx in a few iterations.
			i *= 2;

			// https://github.com/bitcoin/bips/blob/master/bip-0125.mediawiki
			// The replacement transaction must also pay for its own bandwidth at or above the rate set by the node's minimum relay fee setting. For example, if the minimum relay fee is 1 satoshi/byte and the replacement transaction is 500 bytes total, then the replacement must pay a fee at least 500 satoshis higher than the sum of the originals.
		}
		while (cancelTransaction.Psbt.TryGetVirtualSize(out var vsize) && originalFee + minRelayFeeRate.GetFee(vsize) >= cancelTransaction.Fee);

		// Sign after the loop to avoid unnecessary signing iterations
		var signedCancelTransaction = cancelTransaction.Sign(keyChain);

		signedCancelTransaction.Transaction.SetCancellation();

		if (transactionToCancel.IsSpeedup)
		{
			signedCancelTransaction.Transaction.SetSpeedup();
		}

		var transactionToCancelFee = transactionToCancel.Transaction.GetFee(transactionToCancel.WalletInputs.Select(x => x.Coin).ToArray());
		var transactionToCancelSentAmount = transactionToCancel.GetForeignOutputs(keyManager).Sum(x => x.TxOut.Value);
		var transactionToCancelCost = transactionToCancelSentAmount + transactionToCancelFee;
		if (transactionToCancelCost < signedCancelTransaction.Fee)
		{
			throw new InvalidOperationException($"It'd cost more to cancel this transaction ({signedCancelTransaction.Fee}), than it costs to let this transaction happen ({transactionToCancelCost}).");
		}

		return signedCancelTransaction;
	}

	public static async Task<SpeedUpTransactionResult> SpeedUpTransactionAsync(
		this Wallet wallet,
		SmartTransaction transactionToSpeedUp,
		FeeRate? preferredFeeRate,
		CancellationToken cancellationToken)
	{
		var keyManager = wallet.KeyManager;

		// If this tx had been CPFPd, then the way to speed it up is to speed up its child.
		if (transactionToSpeedUp.TryGetLargestCPFP(keyManager, out var largestCpfp))
		{
			transactionToSpeedUp = largestCpfp;
		}

		if (transactionToSpeedUp.IsRbfable(keyManager))
		{
			try
			{
				return await RbfTransactionAsync(wallet, transactionToSpeedUp, preferredFeeRate, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception rbfEx)
			{
				try
				{
					return await wallet.CpfpTransactionAsync(transactionToSpeedUp, preferredFeeRate, cancellationToken).ConfigureAwait(false);
				}
				catch
				{
					// If CPFP fails as well, then we throw the original exception, since it was supposed to be an RBF to begin with.
					throw rbfEx;
				}
			}
		}
		else if (transactionToSpeedUp.IsCpfpable(keyManager))
		{
			return await wallet.CpfpTransactionAsync(transactionToSpeedUp, preferredFeeRate, cancellationToken).ConfigureAwait(false);
		}
		else
		{
			throw new InvalidOperationException("Transaction is not speedupable.");
		}
	}

	private static async Task<SpeedUpTransactionResult> RbfTransactionAsync(Wallet wallet, SmartTransaction transactionToSpeedUp, FeeRate? preferredFeeRate, CancellationToken cancellationToken)
	{
		var keyManager = wallet.KeyManager;
		var network = wallet.Network;

		var bestFeeRate = preferredFeeRate
			?? wallet.FeeRateEstimations?.GetFeeRate(2)
			?? throw new InvalidOperationException("Cannot get fee estimations.");
		Guard.NotNull(nameof(bestFeeRate), bestFeeRate);

		var txSizeBytes = transactionToSpeedUp.Transaction.GetVirtualSize();
		var originalFee = transactionToSpeedUp.Transaction.GetFee(transactionToSpeedUp.WalletInputs.Select(x => x.Coin).ToArray());
		var minRelayFeeRate = network.CreateTransactionBuilder().StandardTransactionPolicy.MinRelayTxFee ?? new FeeRate(1m);
		var minRelayFee = originalFee + minRelayFeeRate.GetFee(txSizeBytes);
		var minimumRbfFeeRate = new FeeRate(minRelayFee, txSizeBytes);

		// If the best fee rate is smaller than the minimum bump or not available, then we go with the minimum bump.
		var rbfFeeRate = (bestFeeRate is null || bestFeeRate <= minimumRbfFeeRate)
			? minimumRbfFeeRate
			: bestFeeRate;

		// Take the largest own output and if we have it that's what we will want to deduct RBF fee from.
		var ownOutput = transactionToSpeedUp.GetWalletOutputs(keyManager).OrderByDescending(x => x.Amount).FirstOrDefault();

		// IF change present, then we modify the change's amount.
		var payments = new List<DestinationRequest>();
		foreach (var coin in transactionToSpeedUp.GetWalletOutputs(keyManager))
		{
			DestinationRequest destReq;
			if (coin == ownOutput)
			{
				destReq = new DestinationRequest(
					scriptPubKey: coin.ScriptPubKey,
					MoneyRequest.CreateAllRemaining(subtractFee: true));
			}
			else
			{
				destReq = new DestinationRequest(
					scriptPubKey: coin.ScriptPubKey,
					amount: coin.Amount,
					subtractFee: false);
			}

			payments.Add(destReq);
		}

		var foreignOutputs = transactionToSpeedUp.GetForeignOutputs(keyManager).OrderByDescending(x => x.TxOut.Value).ToArray();

		if (foreignOutputs.Length != 0)
		{
			// If we have no own output, then we subtract the fee from the largest foreign output.
			var largestForeignOutput = foreignOutputs.First();
			var largestForeignOutputDestReq = new DestinationRequest(
				scriptPubKey: largestForeignOutput.TxOut.ScriptPubKey,
				ownOutput is null
					? MoneyRequest.CreateAllRemaining(subtractFee: true)
					: MoneyRequest.Create(largestForeignOutput.TxOut.Value));
			payments.Add(largestForeignOutputDestReq);

			foreach (var output in foreignOutputs.Skip(1))
			{
				var destReq = new DestinationRequest(
					scriptPubKey: output.TxOut.ScriptPubKey,
					amount: output.TxOut.Value,
					subtractFee: false);

				payments.Add(destReq);
			}
		}

		var allowedInputs = transactionToSpeedUp.WalletInputs.Select(coin => coin.Outpoint);

		UnsignedTransactionResult unsignedRbf = wallet.BuildTransaction(
			payments: new PaymentIntent(payments),
			feeStrategy: FeeStrategy.CreateFromFeeRate(rbfFeeRate),
			allowUnconfirmed: true,
			allowedInputs: allowedInputs,
			allowDoubleSpend: true);
		var keyChain = wallet.KeyChain ?? throw new InvalidOperationException("Cannot sign: wallet is read-only.");
		var rbf = unsignedRbf.Sign(keyChain);

		if (transactionToSpeedUp.IsCancellation)
		{
			rbf.Transaction.SetCancellation();
		}

		FeeRate originalEffectiveFeeRate;
		FeeRate newEffectiveFeeRate;

		if (transactionToSpeedUp.IsCPFP)
		{
			// If we're RBF-ing a CPFP which has a parent with multiple own outputs and only spends one of them, then the maxFee could be higher.
			AssertMaxCpfpFee(transactionToSpeedUp, rbf, keyManager);

			// Compute correctly new effective fee rate.
			var cpfpInfo = await GetCpfpInfoAsync(wallet, transactionToSpeedUp, cancellationToken).ConfigureAwait(false);
			(_, var ancestorsVSize, var ancestorsFee, originalEffectiveFeeRate) = DeconstructCpfpInfo(cpfpInfo);

			newEffectiveFeeRate = new FeeRate((ancestorsFee + rbf.Fee.Satoshi) / (ancestorsVSize + rbf.Transaction.Transaction.GetVirtualSize()));
		}
		else
		{
			originalEffectiveFeeRate = new FeeRate(originalFee, txSizeBytes);
			newEffectiveFeeRate = new FeeRate(rbf.Fee, rbf.Transaction.Transaction.GetVirtualSize());

			// We want to ensure that the RBF's fee is not too high.
			var rbfFee = rbf.Fee.Satoshi;
			var maxFee = rbf.Transaction.Transaction.Outputs.Sum(x => x.Value);

			if (rbfFee > maxFee)
			{
				throw new InvalidOperationException($"RBF fee ({rbfFee}) is higher than the total output amount in this transaction ({maxFee}).");
			}
		}

		rbf.Transaction.SetSpeedup();

		return new SpeedUpTransactionResult(transactionToSpeedUp, rbf, originalEffectiveFeeRate, newEffectiveFeeRate);
	}

	/// <param name="Fee">Fee paid by the transaction in satoshis.</param>
	/// <param name="VSize">Virtual size of the transaction.</param>
	/// <param name="AncestorsFee">Fee paid by the unconfirmed ancestors of the transaction in satoshis.</param>
	/// <param name="AncestorsVSize">Virtual size of the unconfirmed ancestors of the transaction.</param>
	private record CpfpInfo(decimal Fee, decimal VSize, decimal AncestorsFee, decimal AncestorsVSize)
	{
		public decimal EffectiveFeePerVSize => (Fee + AncestorsFee) / (VSize + AncestorsVSize);
	}

	private static (decimal txSizeVBytes, decimal ancestorsVSize, decimal ancestorsFee, FeeRate originalEffectiveFeeRate) DeconstructCpfpInfo(CpfpInfo cpfpInfo) =>
		(cpfpInfo.VSize, cpfpInfo.AncestorsVSize, cpfpInfo.AncestorsFee, new FeeRate(cpfpInfo.EffectiveFeePerVSize));

	/// <summary>
	/// Asks the Bitcoin full node about the unconfirmed transaction chain, so we know the fee paid by the transaction and by all its ancestors that are still unconfirmed.
	/// </summary>
	private static async Task<CpfpInfo> GetCpfpInfoAsync(Wallet wallet, SmartTransaction transactionToSpeedUp, CancellationToken cancellationToken)
	{
		var rpcClient = wallet.RpcClient
			?? throw new InvalidOperationException("No Bitcoin full node is configured.");

		var entry = await rpcClient.GetMempoolEntryAsync(transactionToSpeedUp.GetHash(), throwIfNotFound: false, cancellationToken).ConfigureAwait(false)
			?? throw new InvalidOperationException($"Transaction {transactionToSpeedUp.GetHash()} is not in the mempool of the Bitcoin full node.");

		decimal fee = entry.BaseFee.Satoshi;
		decimal vSize = entry.VirtualSizeBytes;

		// The ancestor values reported by the node include the transaction itself.
		return new CpfpInfo(
			Fee: fee,
			VSize: vSize,
			AncestorsFee: Math.Max(0m, entry.AncestorFees.Satoshi - fee),
			AncestorsVSize: Math.Max(0m, entry.AncestorVirtualSizeBytes - vSize));
	}

	public static async Task<SpeedUpTransactionResult> CpfpTransactionAsync(this Wallet wallet, SmartTransaction transactionToCpfp, FeeRate? preferredFeeRate, CancellationToken cancellationToken)
	{
		var keyManager = wallet.KeyManager;
		var ownOutput = transactionToCpfp.GetWalletOutputs(keyManager).Where(x => !x.IsSpent()).OrderByDescending(x => x.Amount).FirstOrDefault() ??
			throw new InvalidOperationException($"Can't CPFP: transaction has no unspent wallet output.");
		List<SmartCoin> allowedInputs = new()
		{
			ownOutput
		};

		// Coins are only ever selected by the user, so no other coin is added if this output is too small to pay for the fee.
		return await CpfpTransactionAsync(wallet, transactionToCpfp, allowedInputs, preferredFeeRate, cancellationToken).ConfigureAwait(false);
	}

	private static async Task<SpeedUpTransactionResult> CpfpTransactionAsync(Wallet wallet, SmartTransaction transactionToCpfp, IEnumerable<SmartCoin> allowedInputs, FeeRate? preferredFeeRate, CancellationToken cancellationToken)
	{
		if (transactionToCpfp.Confirmed)
		{
			throw new InvalidOperationException("Transaction is already confirmed.");
		}

		var keyManager = wallet.KeyManager;
		var network = wallet.Network;

		var bestFeeRate = preferredFeeRate ?? wallet.FeeRateEstimations?.GetFeeRate(2);
		Guard.NotNull(nameof(bestFeeRate), bestFeeRate);

		var destination = keyManager.GetNextChangeKey().GetAssumedScriptPubKey().GetDestinationAddress(network);
		Guard.NotNull(nameof(destination), destination);

		var cpfpInfo = await GetCpfpInfoAsync(wallet, transactionToCpfp, cancellationToken).ConfigureAwait(false);

		(var txSizeVBytes, var ancestorsVSize, var ancestorsFee, var originalEffectiveFeeRate) = DeconstructCpfpInfo(cpfpInfo);
		var feePaidByAncestorsAndTx = ancestorsFee + cpfpInfo.Fee;

		// If a descendant that pays a higher fee rate than the one we are going to pay already exists, then there is no need to CPFP.
		if (originalEffectiveFeeRate > bestFeeRate)
		{
			throw new InvalidOperationException(
				$"{transactionToCpfp.GetHash()} has an effective fee rate of {cpfpInfo.EffectiveFeePerVSize} sat/vb, more than current priority fee of {bestFeeRate.SatoshiPerByte} s/vb. No need to CPFP.");
		}

		// Let's build a CPFP with best fee rate temporarily to estimate its size.
		var keyChain = wallet.KeyChain ?? throw new InvalidOperationException("Cannot sign: wallet is read-only.");
		var tempUnsignedTx = wallet.BuildChangelessTransaction(
			destination,
			bestFeeRate,
			allowedInputs);

		if (!tempUnsignedTx.Psbt.TryGetVirtualSize(out var tempTxSizeVBytes))
		{
			throw new InvalidOperationException("Cannot estimate CPFP transaction size.");
		}

		var totalSizeOfTheChain = ancestorsVSize + txSizeVBytes + tempTxSizeVBytes;
		var missingFeeForBestFeeRate = (totalSizeOfTheChain * bestFeeRate.SatoshiPerByte) - feePaidByAncestorsAndTx;
		var cpfpFeeRate = new FeeRate(missingFeeForBestFeeRate / tempTxSizeVBytes);

		var unsignedCpfp = wallet.BuildChangelessTransaction(
			destination,
			cpfpFeeRate,
			allowedInputs);
		var cpfp = unsignedCpfp.Sign(keyChain);

		cpfp.Transaction.SetSpeedup();

		AssertMaxCpfpFee(transactionToCpfp, cpfp, keyManager);

		var newEffectiveFeeRate = new FeeRate((feePaidByAncestorsAndTx + cpfp.Fee.Satoshi) / (ancestorsVSize + txSizeVBytes + cpfp.Transaction.Transaction.GetVirtualSize()));

		return new SpeedUpTransactionResult(transactionToCpfp, cpfp, originalEffectiveFeeRate, newEffectiveFeeRate);
	}

	private static void AssertMaxCpfpFee(SmartTransaction transactionToCpfp, SignedTransactionResult cpfp, KeyManager keyManager)
	{
		// We want to ensure that the CPFP's fee is not too high.
		var outputsToCpfpSum = transactionToCpfp.GetWalletOutputs(keyManager).Sum(x => x.Amount);

		var spentOutputSum = transactionToCpfp.GetWalletOutputs(keyManager).Where(x => cpfp.SpentCoins.Contains(x)).Sum(x => x.Amount);
		var totalReceivedOutputSum = transactionToCpfp.GetWalletOutputs(keyManager).Sum(x => x.Amount);
		var totalSentOutputSum = transactionToCpfp.GetForeignOutputs(keyManager).Sum(x => x.TxOut.Value);

		var cpfpFee = cpfp.Fee.Satoshi;
		var maxFee = (totalReceivedOutputSum - spentOutputSum) + (outputsToCpfpSum - cpfpFee);
		if (transactionToCpfp.GetWalletInputs(keyManager).Any())
		{
			// If we have inputs in the transaction, then we might be sending money to others.
			// If we don't have inputs in the transaction, then we are receiving money from others.
			maxFee += totalSentOutputSum;
		}

		if (cpfpFee > maxFee)
		{
			throw new InvalidOperationException($"CPFP fee ({cpfpFee}) is higher than what it's worth to speed up this transaction ({maxFee}).");
		}
	}
}
