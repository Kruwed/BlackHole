using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;

namespace BlackHole.Fluent.Helpers;

public static class CoinHelpers
{
	public static uint GetConfirmations(this SmartCoin coin, uint bestHeight) => coin.Transaction.GetConfirmations(bestHeight);
}
