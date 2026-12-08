using NBitcoin;
using BlackHole.Blockchain.TransactionBuilding;

namespace BlackHole.Rpc;

public class PaymentInfo
{
	public required Destination Sendto { get; init; }
	public required Money Amount { get; init; }
	public bool SubtractFee { get; init; }
}
