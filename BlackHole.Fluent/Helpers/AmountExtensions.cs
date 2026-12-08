using BlackHole.Fluent.Models.Wallets;

namespace BlackHole.Fluent.Helpers;

public static class AmountExtensions
{
	public static decimal Diff(this Amount self, Amount toCompare)
	{
		return ((decimal)self.Btc.Satoshi / toCompare.Btc.Satoshi) - 1;
	}
}
