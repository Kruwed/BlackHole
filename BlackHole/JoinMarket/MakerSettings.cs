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
/// <param name="BuyRate">
/// What the wallet pays for every anonymity point gained, in virtual bytes of mining fee at the fee rate it posts:
/// 0.061 at 2 sat/vB are 0.122 sats for a point.
/// </param>
/// <param name="SellRate">
/// What the wallet asks for every anonymity point lost, in the offers that have a selling rate (Merge and Split),
/// in virtual bytes of mining fee at the fee rate it posts.
/// </param>
/// <param name="FeeRate">
/// The mining fee rate the wallet posts with every offer, in sats for a virtual byte. The wallet joins no coinjoin that
/// pays the miners less: its coins wait with the transaction until it confirms. Where the wallet pays a part of the mining
/// fee itself (Entry and Exit), it pays this rate for it: when a coinjoin pays more, the taker pays the difference.
/// The penalty that a taker pays for the change output of a Split offer is 57.5 virtual bytes at this rate.
/// And the two prices for points are counted at this rate.
/// </param>
/// <param name="OfferEntry">List an Entry offer: a coin without a match.</param>
/// <param name="OfferSplit">List a Split offer: a matched coin.</param>
/// <param name="OfferMerge">List a Merge offer: two matched coins that become one.</param>
/// <param name="Payment">List an Exit offer that makes this payment. It is removed when a coinjoin that makes it spent its coin.</param>
public record MakerSettings(
	bool Enabled,
	decimal BuyRate,
	decimal SellRate,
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

	/// <summary>
	/// What a wallet pays for a point unless its owner says otherwise, in virtual bytes. The cheapest thing a taker can
	/// add to a coinjoin to make a point out of nothing is an output of its own, 43 virtual bytes, and every maker with
	/// that amount pays for the point. At this rate even 695 makers together pay less than that, so no number of makers
	/// makes a point worth faking. A maker then pays less than the mining fee of one output for all the points
	/// a coinjoin can give.
	/// </summary>
	public const decimal DefaultBuyRate = 0.061m;

	/// <summary>
	/// What a wallet asks for a point it loses unless its owner says otherwise, in virtual bytes: twice what it pays for one.
	/// That is still less than a point costs whoever makes it alone: about 144 virtual bytes for a coin, so at best
	/// 0.206 for a point when the coin gets all the 696 points. A point that was made alone is not worth selling.
	/// </summary>
	public const decimal DefaultSellRate = 0.122m;

	/// <summary>No rate is higher: a point never costs that many virtual bytes to make.</summary>
	public const decimal HighestRate = 10_000m;

	public static readonly MakerSettings Default = new(Enabled: false, BuyRate: DefaultBuyRate, SellRate: DefaultSellRate);

	/// <summary>Sats the wallet pays for a point gained: its buying rate at the fee rate it posts.</summary>
	public decimal BuyPrice => Settlement.PointPrice(BuyRate, new FeeRate(FeeRate));

	/// <summary>Sats the wallet asks for a point lost: its selling rate at the fee rate it posts.</summary>
	public decimal SellPrice => Settlement.PointPrice(SellRate, new FeeRate(FeeRate));

	/// <summary>
	/// A mining fee rate that an offer can name and a coinjoin can pay: within the limits, and in whole sats for
	/// 1,000 virtual bytes, which is how a fee rate is counted, so that everyone who reads the number computes with the same rate.
	/// </summary>
	public static bool IsValidFeeRate(decimal feeRate) =>
		feeRate is >= LowestFeeRate and <= HighestFeeRate && decimal.Truncate(feeRate * 1000) == feeRate * 1000;

	/// <summary>
	/// A price for points that an offer can name: virtual bytes for a point, from 0 up, with up to 3 decimals,
	/// so that everyone who reads the number computes with the same price.
	/// </summary>
	public static bool IsValidRate(decimal rate) =>
		rate is >= 0 and <= HighestRate && decimal.Truncate(rate * 1000) == rate * 1000;
}
