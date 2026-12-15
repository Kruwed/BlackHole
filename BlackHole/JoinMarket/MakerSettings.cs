namespace BlackHole.JoinMarket;

/// <summary>A payment the owner of a wallet wants to make inside a coinjoin of a taker: an Exit offer.</summary>
/// <param name="Address">Where the payment goes. A Taproot address, like every output of these coinjoins.</param>
/// <param name="Amount">
/// What is paid, to the sat. If a matched coin of the wallet has exactly this amount, the whole coin goes to the address
/// as its one output: there is no change then, so what the wallet pays of the mining fee and for points is taken
/// from the payment.
/// </param>
/// <param name="Coin">
/// The coin the payment is made from, once the wallet signed a coinjoin that makes it. From then on only this coin is
/// offered for the payment: whatever is signed spends the same coin, so the payment cannot be made twice. A coinjoin that
/// is signed may still never be broadcast, so the payment is asked for until the coin is spent.
/// </param>
/// <param name="IsWholeCoin">The coinjoin that the wallet signed pays the whole coin to the address, less what the wallet owes.</param>
public record ExitPayment(string Address, Money Amount, OutPoint? Coin = null, bool IsWholeCoin = false);

/// <summary>What the owner of a wallet decided about making offers.</summary>
/// <param name="Enabled">The wallet lists its offers while it is open.</param>
/// <param name="BuyRate">
/// What the wallet pays for the first anonymity point that a coin gains, in virtual bytes of mining fee at the fee rate
/// it posts: 7 at 2 sat/vB are 14 sats. Each further point of the coin costs less, see <see cref="Settlement.PricedPoints(decimal)"/>.
/// </param>
/// <param name="SellRate">
/// What the wallet asks for the first anonymity point of a coin when it loses points, in the offers that have a selling
/// rate (Merge and Split), in virtual bytes of mining fee at the fee rate it posts. The scale is the same.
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
	/// What a wallet pays for the first point of a coin unless its owner says otherwise, in virtual bytes: half of what
	/// it asks. All the points a coinjoin can give then cost a coin 50 virtual bytes, so a coin that enters the pool pays
	/// about what its own input and output cost, with the 43 of its output. It is far below the 43 virtual bytes
	/// that an output of its own costs a taker, so no number of makers makes it worth a taker's while to give itself
	/// a second output of an amount.
	/// </summary>
	public const decimal DefaultBuyRate = 7m;

	/// <summary>
	/// What a wallet asks for the first point of a coin that loses points unless its owner says otherwise, in virtual
	/// bytes. All the points a coin can carry then sell for 99.7 virtual bytes at the most. Giving a matched coin its points
	/// again alone costs an input and an output, 100.5, so points that were made alone are not worth selling;
	/// at 15 they would be.
	/// </summary>
	public const decimal DefaultSellRate = 14m;

	/// <summary>No rate is higher: a point never costs that many virtual bytes to make.</summary>
	public const decimal HighestRate = 10_000m;

	public static readonly MakerSettings Default = new(Enabled: false, BuyRate: DefaultBuyRate, SellRate: DefaultSellRate);

	/// <summary>Sats the wallet pays for the first point that a coin gains: its buying rate at the fee rate it posts.</summary>
	public decimal BuyPrice => Settlement.PointPrice(BuyRate, new FeeRate(FeeRate));

	/// <summary>Sats the wallet asks for the first point of a coin that loses points: its selling rate at the fee rate it posts.</summary>
	public decimal SellPrice => Settlement.PointPrice(SellRate, new FeeRate(FeeRate));

	/// <summary>
	/// A mining fee rate that an offer can name and a coinjoin can pay: within the limits, and in whole sats for
	/// 1,000 virtual bytes, which is how a fee rate is counted, so that everyone who reads the number computes with the same rate.
	/// </summary>
	public static bool IsValidFeeRate(decimal feeRate) =>
		feeRate is >= LowestFeeRate and <= HighestFeeRate && decimal.Truncate(feeRate * 1000) == feeRate * 1000;

	/// <summary>
	/// A price for points that an offer can name: virtual bytes for the first point of a coin, from 0 up, with up to 3 decimals,
	/// so that everyone who reads the number computes with the same price.
	/// </summary>
	public static bool IsValidRate(decimal rate) =>
		rate is >= 0 and <= HighestRate && decimal.Truncate(rate * 1000) == rate * 1000;
}
