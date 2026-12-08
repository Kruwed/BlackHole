using NBitcoin;
using System.Collections.Generic;
using BlackHole.Blockchain.TransactionBuilding;

namespace BlackHole.Blockchain.Transactions;

/// <param name="PaymentIntent">Payment(s) to make.</param>
/// <param name="FeeRate"></param>
/// <param name="AllowUnconfirmed"><c>true</c> to allow unconfirmed coins, <c>false</c> otherwise.</param>
/// <param name="AllowDoubleSpend"><c>true</c> to allow double spending of coins, <c>false</c> otherwise.</param>
/// <param name="AllowedInputs">The coins selected by the user. All of them are spent by the created transaction.</param>
/// <param name="OverrideFeeOverpaymentProtection"><c>true</c> to allow to build a transaction with more fees than outgoing amount, <c>false</c> otherwise.</param>
public record TransactionParameters(
	PaymentIntent PaymentIntent,
	FeeRate FeeRate,
	bool AllowUnconfirmed,
	bool AllowDoubleSpend,
	IEnumerable<OutPoint> AllowedInputs,
	bool OverrideFeeOverpaymentProtection);
