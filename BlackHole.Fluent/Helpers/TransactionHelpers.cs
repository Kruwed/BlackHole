using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.Transactions;
using BlackHole.Extensions;
using BlackHole.Fluent.ViewModels.Wallets.Send;
using BlackHole.Logging;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Helpers;

public static class TransactionHelpers
{
	public static UnsignedTransactionResult BuildTransaction(Wallet wallet, TransactionInfo transactionInfo)
	{
		if (transactionInfo.IsPayToMany)
		{
			return BuildPayToManyTransaction(wallet, transactionInfo);
		}

		return wallet.BuildTransaction(
			transactionInfo.Destination,
			transactionInfo.Amount,
			transactionInfo.FeeRate,
			transactionInfo.Coins,
			transactionInfo.SubtractFee);
	}

	private static UnsignedTransactionResult BuildPayToManyTransaction(Wallet wallet, TransactionInfo transactionInfo)
	{
		var intent = BuildPayToManyIntent(transactionInfo);

		return wallet.BuildTransaction(
			payments: intent,
			feeStrategy: FeeStrategy.CreateFromFeeRate(transactionInfo.FeeRate),
			allowUnconfirmed: true,
			allowedInputs: transactionInfo.Coins.Select(c => c.Outpoint));
	}

	public static async Task<SmartTransaction> ParseTransactionAsync(string path, Network network)
	{
		var psbtBytes = await File.ReadAllBytesAsync(path);
		PSBT psbt;

		try
		{
			psbt = PSBT.Load(psbtBytes, network);
		}
		catch (Exception ex)
		{
			// Couldn't parse to PSBT with bytes, try parsing with string.
			Logger.LogWarning($"Failed to load PSBT by bytes. Trying with string. {ex}");
			var text = await File.ReadAllTextAsync(path);
			text = text.Trim();
			try
			{
				psbt = PSBT.Parse(text, network);
			}
			catch (Exception exc)
			{
				// Couldn't parse to PSBT with string. All else failed, try to build SmartTransaction and broadcast that.
				Logger.LogWarning($"Failed to parse PSBT by string. Fall back to building SmartTransaction from the string. {exc}");
				return new SmartTransaction(Transaction.Parse(text, network), Height.Unknown);
			}
		}

		if (!psbt.IsAllFinalized())
		{
			psbt.Finalize();
		}

		return psbt.ExtractSmartTransaction();
	}

	internal static PaymentIntent BuildPayToManyIntent(TransactionInfo transactionInfo)
	{
		var requests = transactionInfo.AllRecipients
			.Select((r, index) =>
			{
				bool subtractFee = index == 0 ? transactionInfo.SubtractFee : r.IsSubtractFee;
				return new DestinationRequest(r.Destination, MoneyRequest.Create(r.Amount, subtractFee));
			})
			.ToArray();

		return new PaymentIntent(requests);
	}
}
