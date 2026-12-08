using System.Linq;
using NBitcoin;
using NBitcoin.Policy;
using BlackHole.Blockchain.Keys;
using BlackHole.Exceptions;
using BlackHole.Tests.Helpers;
using Xunit;

namespace BlackHole.Tests.UnitTests;

public class InvalidTxExceptionTests
{
	[Fact]
	public void ExceptionMessageContainsUsefulInformation()
	{
		var crazyInvalidTx = BitcoinFactory.CreateSmartTransaction(
			9,
			Enumerable.Repeat(Money.Coins(1m), 9),
			new[] { Money.Coins(1.1m) },
			new[] { Money.Coins(1m) });

		TransactionPolicyError[] crazyInvalidTxErrors =
			{
					new NotEnoughFundsPolicyError("Fees different than expected"),
					new OutputPolicyError("Output value should not be less than zero", -10),
				};

		var ex = new InvalidTxException(crazyInvalidTx.Transaction, crazyInvalidTxErrors);
		Assert.Contains(crazyInvalidTxErrors[0].ToString(), ex.Message);
		Assert.Contains(crazyInvalidTxErrors[1].ToString(), ex.Message);
	}
}
