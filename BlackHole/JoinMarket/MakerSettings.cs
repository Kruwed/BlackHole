namespace BlackHole.JoinMarket;

/// <summary>What the owner of a wallet decided about making offers.</summary>
/// <param name="Enabled">The wallet lists an offer while it is open.</param>
/// <param name="BuyRate">Sats paid for every anonymity point gained.</param>
/// <param name="SellRate">Sats asked for every anonymity point lost.</param>
public record MakerSettings(bool Enabled, Money BuyRate, Money SellRate)
{
	public static readonly MakerSettings Default = new(Enabled: false, BuyRate: Money.Satoshis(50), SellRate: Money.Satoshis(100));
}
