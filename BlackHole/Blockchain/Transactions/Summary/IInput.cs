using NBitcoin;

namespace BlackHole.Blockchain.Transactions.Summary;

public interface IInput
{
	Money? Amount { get; }
}
