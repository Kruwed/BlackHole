using NBitcoin;
using BlackHole.Fluent.Helpers;

namespace BlackHole.Fluent.Models.Wallets;

/// <summary>
/// Encapsulates a BTC amount.
/// </summary>
public class Amount
{
	public static readonly Amount Zero = new(Money.Zero);

	public Amount(Money money)
	{
		Btc = money;
	}

	public static Amount Create(Money? money) => new(money ?? Money.Zero);

	public Money Btc { get; }

	public bool HasBalance => Btc != Money.Zero;

	public string FormattedBtc => Btc.ToFormattedString();
}
