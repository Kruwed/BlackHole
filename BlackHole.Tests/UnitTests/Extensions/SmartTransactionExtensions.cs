using BlackHole.Blockchain.Transactions;

namespace BlackHole.Tests.UnitTests.Extensions;

public static class SmartTransactionExtensions
{
	public static bool IsRBF(this SmartTransaction tx) => !tx.Confirmed;
}
