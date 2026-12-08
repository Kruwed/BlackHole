using NBitcoin;
using BlackHole.Blockchain.TransactionBuilding;

namespace BlackHole.Fluent.Models.Transactions;

public record RecipientInfo(
	Destination Destination,
	Money Amount,
	bool IsSubtractFee = false);
