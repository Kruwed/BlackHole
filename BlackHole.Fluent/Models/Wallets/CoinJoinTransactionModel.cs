using BlackHole.WabiSabi.Client.CoinJoin.Client;

namespace BlackHole.Fluent.Models.Wallets;

public class CoinJoinTransactionModel : SingleTransactionModel
{
	public override TransactionType Type => TransactionType.Coinjoin;

	public CoinjoinCosts? CoinjoinCosts { get; init; }
}
