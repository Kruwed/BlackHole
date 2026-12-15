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
/// <param name="FeeRate">
/// The mining fee rate the wallet posts with every offer, in sats for a virtual byte. The wallet joins no coinjoin that
/// pays the miners less: its coins wait with the transaction until it confirms. Where the wallet pays a part of the mining
/// fee itself (Entry and Exit), it pays this rate for it: when a coinjoin pays more, the taker pays the difference.
/// And the penalty that a taker pays for the change output of a Split offer is 57.5 virtual bytes at this rate.
/// </param>
/// <param name="OfferEntry">List an Entry offer: a coin without a match.</param>
/// <param name="OfferSplit">List a Split offer: a matched coin.</param>
/// <param name="OfferMerge">List a Merge offer: two matched coins that become one.</param>
/// <param name="Payment">List an Exit offer that makes this payment. It is removed when a coinjoin that makes it spent its coin.</param>
public record MakerSettings(
	bool Enabled,
	Money BuyRate,
	Money SellRate,
	decimal FeeRate = MakerSettings.DefaultFeeRate,
	bool OfferEntry = true,
	bool OfferSplit = true,
	bool OfferMerge = false,
	ExitPayment? Payment = null)
{
	/// <summary>
	/// No offer names a lower rate and no coinjoin with makers pays less: it is the lowest that nodes relay,
	/// see <see cref="Constants.MinRelayFeeRate"/>.
	/// </summary>
	public const decimal LowestFeeRate = 0.1m;

	/// <summary>What a wallet posts with its offers unless its owner says otherwise.</summary>
	public const decimal DefaultFeeRate = 1m;

	/// <summary>No coinjoin is made above this rate, so no maker can ask for more.</summary>
	public const decimal HighestFeeRate = 10_000m;

	public static readonly MakerSettings Default = new(Enabled: false, BuyRate: Money.Satoshis(50), SellRate: Money.Satoshis(100));

	/// <summary>
	/// A mining fee rate that an offer can name and a coinjoin can pay: within the limits, and in whole sats for
	/// 1,000 virtual bytes, which is how a fee rate is counted, so that everyone who reads the number computes with the same rate.
	/// </summary>
	public static bool IsValidFeeRate(decimal feeRate) =>
		feeRate is >= LowestFeeRate and <= HighestFeeRate && decimal.Truncate(feeRate * 1000) == feeRate * 1000;
}
