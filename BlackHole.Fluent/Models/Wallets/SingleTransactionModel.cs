using NBitcoin;
using System.Collections.Generic;
using BlackHole.Blockchain.TransactionOutputs;

namespace BlackHole.Fluent.Models.Wallets;

public abstract class SingleTransactionModel : TransactionModel
{
	public required uint Confirmations { get; init; }

	/// <summary>Height of the block the transaction is in, 0 if the transaction is not confirmed.</summary>
	public uint BlockHeight { get; init; }

	/// <summary>The date of the transaction, followed by the block it is in and its confirmations, or by "Pending".</summary>
	public string GetDateWithConfirmationStatus()
	{
		if (!IsConfirmed)
		{
			return $"{DateToolTipString} · Pending";
		}

		var confirmations = $"{Confirmations:N0} confirmation{(Confirmations == 1 ? "" : "s")}";

		return BlockHeight > 0
			? $"{DateToolTipString} · Block {BlockHeight:N0} · {confirmations}"
			: $"{DateToolTipString} · {confirmations}";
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
