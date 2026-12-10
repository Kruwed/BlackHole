using System.Globalization;
using NBitcoin;
using System.Collections.Generic;
using BlackHole.Blockchain.TransactionOutputs;

namespace BlackHole.Fluent.Models.Wallets;

public abstract class SingleTransactionModel : TransactionModel
{
	public required uint Confirmations { get; init; }

	/// <summary>Height of the block the transaction is in, 0 if the transaction is not confirmed.</summary>
	public uint BlockHeight { get; init; }

	/// <summary>When the transaction was confirmed and in which block, or when it was broadcast if it is not confirmed yet.</summary>
	public string GetDateWithConfirmationStatus()
	{
		var localDate = Date.ToLocalTime();
		var when = $"at {localDate.ToString("HH:mm", CultureInfo.InvariantCulture)} on {localDate.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}";

		if (!IsConfirmed)
		{
			return $"Broadcast {when}";
		}

		return BlockHeight > 0
			? $"Confirmed in block {BlockHeight.ToString("N0", CultureInfo.InvariantCulture)} {when}"
			: $"Confirmed {when}";
	}

	public required Func<string> HexFunction { get; init; }
	public Lazy<string> Hex => new(HexFunction());

	public required Func<IReadOnlyCollection<OutPoint>> ForeignInputsFunction { get; init; }
	public Lazy<IReadOnlyCollection<OutPoint>> ForeignInputs => new(ForeignInputsFunction());
	public required IReadOnlyCollection<SmartCoin> WalletInputs { get; init; }

	public required Func<IReadOnlyCollection<IndexedTxOut>> ForeignOutputsFunction { get; init; }
	public Lazy<IReadOnlyCollection<IndexedTxOut>> ForeignOutputs => new(ForeignOutputsFunction());
	public required IReadOnlyCollection<SmartCoin> WalletOutputs { get; init; }

	public FeeRate? FeeRate { get; init; }
}
