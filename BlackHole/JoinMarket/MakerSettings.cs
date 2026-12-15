namespace BlackHole.JoinMarket;

/// <summary>A payment the owner of a wallet wants to make inside a coinjoin of a taker: an Exit offer.</summary>
/// <param name="Address">Where the payment goes. A Taproot address, like every output of these coinjoins.</param>
/// <param name="Coin">
/// The coin the payment is made from, once the wallet signed a coinjoin that makes it. From then on only this coin is
/// offered for the payment: whatever is signed spends the same coin, so the payment cannot be made twice. A coinjoin that
/// is signed may still never be broadcast, so the payment is asked for until the coin is spent.
/// </param>
public record ExitPayment(string Address, Money Amount, OutPoint? Coin = null);

/// <summary>What the owner of a wallet decided about making offers.</summary>
/// <param name="Enabled">The wallet lists its offers while it is open.</param>
/// <param name="BuyRate">Sats paid for every anonymity point gained.</param>
/// <param name="SellRate">Sats asked for every anonymity point lost, in the offers that have a selling rate (Merge and Split).</param>
/// <param name="MinFeeRate">
/// The lowest mining fee rate of a coinjoin the wallet joins, in sats for a virtual byte: its coins wait with the
/// transaction until it confirms.
/// </param>
/// <param name="MaxFeeRate">
/// The highest mining fee rate of a coinjoin the wallet joins with an offer where it pays a part of the mining fee
/// (Entry and Exit). The taker chooses the fee rate, so without a limit it could make the maker pay any amount to the miners.
/// </param>
/// <param name="OfferEntry">List an Entry offer: a coin without a match.</param>
/// <param name="OfferSplit">List a Split offer: a matched coin.</param>
/// <param name="OfferMerge">List a Merge offer: two matched coins that become one.</param>
/// <param name="Payment">List an Exit offer that makes this payment. It is removed when a coinjoin that makes it spent its coin.</param>
public record MakerSettings(
	bool Enabled,
	Money BuyRate,
	Money SellRate,
	decimal MinFeeRate = MakerSettings.DefaultMinFeeRate,
	decimal MaxFeeRate = MakerSettings.DefaultMaxFeeRate,
	bool OfferEntry = true,
	bool OfferSplit = true,
	bool OfferMerge = false,
	ExitPayment? Payment = null)
{
	/// <summary>What nodes relay.</summary>
	public const decimal DefaultMinFeeRate = 1m;

	public const decimal DefaultMaxFeeRate = 100m;

	/// <summary>No coinjoin is made above this rate, so no maker can ask for more.</summary>
	public const decimal HighestFeeRate = 10_000m;

	public static readonly MakerSettings Default = new(Enabled: false, BuyRate: Money.Satoshis(50), SellRate: Money.Satoshis(100));

	public static bool IsValidFeeRateRange(decimal minFeeRate, decimal maxFeeRate) =>
		minFeeRate >= DefaultMinFeeRate && minFeeRate <= maxFeeRate && maxFeeRate <= HighestFeeRate;

	/// <summary>The fee rate of a coinjoin is one this wallet joins with an offer of the kind.</summary>
	public bool AcceptsFeeRate(OfferKind kind, FeeRate feeRate) =>
		feeRate.SatoshiPerByte >= MinFeeRate && (!Settlement.PaysMiningFee(kind) || feeRate.SatoshiPerByte <= MaxFeeRate);
}
