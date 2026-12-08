using BlackHole.Blockchain.TransactionBuilding;

namespace BlackHole.Fluent.Models.Wallets;

public record CancellingTransaction(
	RegularTransactionModel TargetTransaction,
	SignedTransactionResult CancelTransaction,
	Amount Fee);
