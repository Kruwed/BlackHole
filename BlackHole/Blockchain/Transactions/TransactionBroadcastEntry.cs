using NBitcoin;

namespace BlackHole.Blockchain.Transactions;

public class TransactionBroadcastEntry
{
	public TransactionBroadcastEntry(SmartTransaction transaction)
	{
		Transaction = transaction;
		TransactionId = Transaction.GetHash();
	}

	public SmartTransaction Transaction { get; }
	public uint256 TransactionId { get; }

	public bool Is(uint256 id) =>
		id == Transaction.Transaction.GetHash() ||
		id == Transaction.Transaction.GetWitHash();
}
