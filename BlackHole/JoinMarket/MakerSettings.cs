namespace BlackHole.JoinMarket;

/// <summary>What the owner of a wallet decided about making offers.</summary>
/// <param name="Enabled">The wallet lists an offer while it is open.</param>
/// <param name="BuyRate">Sats paid for every anonymity point gained.</param>
/// <param name="SellRate">Sats asked for every anonymity point lost.</param>
/// <param name="MinFeeRate">
/// The lowest mining fee rate of a coinjoin the wallet joins, in sats for a virtual byte. The taker pays the mining fee,
/// but the coins of the maker wait with the transaction until it confirms.
/// </param>
public record MakerSettings(bool Enabled, Money BuyRate, Money SellRate, decimal MinFeeRate = MakerSettings.DefaultMinFeeRate)
{
	/// <summary>What nodes relay.</summary>
	public const decimal DefaultMinFeeRate = 1m;

	/// <summary>No coinjoin is made above this rate, so no maker can ask for more.</summary>
	public const decimal MaxFeeRate = 10_000m;

	public static readonly MakerSettings Default = new(Enabled: false, BuyRate: Money.Satoshis(50), SellRate: Money.Satoshis(100));

	public static bool IsValidMinFeeRate(decimal rate) => rate is >= DefaultMinFeeRate and <= MaxFeeRate;
}
