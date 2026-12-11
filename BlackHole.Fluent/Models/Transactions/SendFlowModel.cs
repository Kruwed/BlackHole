using NBitcoin;
using System.Collections.Generic;
using System.Linq;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Fluent.ViewModels.Wallets.Send;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Transactions;

/// <summary>
/// Parameters of sending a transaction. The coins to spend are always selected by the user and all of them are spent.
/// </summary>
public record SendFlowModel
{
	/// <param name="coins">The coins the user selected. The transaction spends all of them.</param>
	public SendFlowModel(Wallet wallet, IEnumerable<SmartCoin> coins)
	{
		Wallet = wallet;
		AvailableCoins = new CoinsView(coins.ToArray());
	}

	public Wallet Wallet { get; }

	/// <summary>The coins the user selected.</summary>
	public ICoinsView AvailableCoins { get; }

	public TransactionInfo? TransactionInfo { get; init; } = null;

	public decimal AvailableAmountBtc => AvailableAmount.ToDecimal(MoneyUnit.BTC);

	public Money AvailableAmount => AvailableCoins.TotalAmount();
}
