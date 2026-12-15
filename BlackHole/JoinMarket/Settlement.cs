namespace BlackHole.JoinMarket;

/// <summary>The four kinds of offers a maker can list. The kind tells what the maker brings, what it accepts and who pays which mining fee.</summary>
public enum OfferKind
{
	/// <summary>
	/// One coin that has no match yet enters the pool. The maker pays the mining fee of its input and accepts up to 2 outputs
	/// that the taker makes. It pays for the points it gains.
	/// </summary>
	Entry,

	/// <summary>
	/// One matched coin leaves the pool as a payment and its change. The maker decides both amounts and pays the mining fee
	/// of one output. It pays for the points it gains.
	/// </summary>
	Exit,

	/// <summary>
	/// Two matched coins become one output. The taker pays all the mining fees. The maker pays for points it gains
	/// and is paid for points it loses.
	/// </summary>
	Merge,

	/// <summary>
	/// One matched coin becomes up to 2 outputs that the taker makes. The taker pays all the mining fees. The maker pays
	/// for points it gains and is paid for points it loses.
	/// </summary>
	Split
}

/// <summary>An input of a coinjoin as the taker and its owner see it.</summary>
/// <param name="Score">What the input counts in the coinjoin: 1 if it had a match in its origin transaction, also as one of a pair, else 0.</param>
/// <param name="Points">The anonymity points the coin carries from its origin transaction.</param>
public record CoinjoinInput(OutPoint Outpoint, Money Amount, decimal Score, decimal Points)
{
	public bool IsMatched => Score > 0;
}

/// <summary>An output of a coinjoin as its owner sees it.</summary>
/// <param name="Points">The anonymity points the output carries in the coinjoin.</param>
/// <param name="IsPrivate">An output of somebody else has exactly its value. An output that is not private is a change output.</param>
public record CoinjoinOutput(Money Amount, decimal Points, bool IsPrivate);

/// <summary>
/// Who owes what in a coinjoin of a taker with makers. The taker and every maker compute this by themselves
/// and must arrive at the same sats, so everything here is exact arithmetic with fixed rounding.
/// </summary>
/// <remarks>
/// The mining fee the taker pays for a maker, in virtual bytes (a Taproot input has 57.5, an output 43):
/// <list type="bullet">
/// <item>Entry: 43 for one private output, 86 for two, 143.5 for a private output and a change output. The maker pays the 57.5 of its input, and gets them back when it is left with a change output.</item>
/// <item>Exit: 100.5 for two private outputs, 143.5 for a private output and a change output. The maker pays the 43 of one output, and gets them back when one of its outputs is not private.</item>
/// <item>Merge: 158 for the two inputs and the one output, which must be private.</item>
/// <item>Split: 100.5 for one private output, 143.5 for two, 201 for a private output and a change output: 57.5 of that are a penalty that goes to the maker.</item>
/// </list>
/// A maker posts a mining fee rate with every offer. It joins no coinjoin that pays the miners less. A coinjoin may pay more:
/// the maker then still pays the rate it posted for the virtual bytes it pays itself, and what they cost beyond that
/// is the taker's. The penalty of a Split offer is counted at the rate that its maker posted as well. So what a maker
/// is owed follows from its own listing alone, whatever the coinjoin pays and whatever the taker says about it, and
/// the numbers above are what the taker pays when the coinjoin pays exactly the rate of the offer.
/// The prices of a maker for points are named in virtual bytes for a point as well and are counted at the same rate.
/// </remarks>
public static class Settlement
{
	/// <summary>The sizes of a Taproot input and output in virtual bytes.</summary>
	public const decimal InputVBytes = 57.5m;

	public const decimal OutputVBytes = 43m;

	/// <summary>Bitcoin nodes do not relay a larger transaction.</summary>
	public const int MaxStandardVBytes = 100_000;

	/// <summary>
	/// A smaller Taproot output is not relayed, so less than this cannot be paid out.
	/// </summary>
	public static readonly Money MinOutput = Money.Satoshis(330);

	/// <summary>A mining fee is rounded up to the whole sat.</summary>
	public static Money Fee(decimal virtualBytes, FeeRate feeRate) =>
		Money.Satoshis(Math.Ceiling(virtualBytes * feeRate.SatoshiPerByte));

	/// <summary>
	/// The size of a transaction of Taproot inputs and outputs as nodes count it: a part of a virtual byte counts as
	/// a whole one. So a transaction that pays this size at a fee rate pays that rate by anyone's measure.
	/// </summary>
	public static decimal TransactionVBytes(int inputCount, int outputCount) =>
		// Version and lock time, the marker of witness data, and how many inputs and outputs follow.
		Math.Ceiling(8.5m + CountSize(inputCount) + CountSize(outputCount) + (inputCount * InputVBytes) + (outputCount * OutputVBytes));

	/// <summary>The mining fee of a transaction of Taproot inputs and outputs.</summary>
	public static Money TransactionFee(int inputCount, int outputCount, FeeRate feeRate) =>
		Fee(TransactionVBytes(inputCount, outputCount), feeRate);

	private static int CountSize(int count) => count < 253 ? 1 : 3;

	/// <summary>
	/// Besides its prices for points, the fee rate that a maker of this kind posted decides what it is owed: an Entry
	/// or Exit maker pays a part of the mining fee at that rate, a Split maker is paid the penalty for a change output
	/// at that rate. For a Merge maker the rate tells which coinjoins it joins and what its prices are, nothing else.
	/// </summary>
	public static bool IsSettledAtOwnFeeRate(OfferKind kind) => kind != OfferKind.Merge;

	/// <summary>
	/// What a maker pays or asks for a point, in sats. A maker names its two rates in virtual bytes of mining fee for
	/// a point, and they are counted at the fee rate that it posted with its offer, like its part of the mining fee
	/// and the penalty. So the price of a point follows the fee rate by itself, and what a maker is owed still follows
	/// from its own listing alone.
	/// </summary>
	/// <param name="rate">Virtual bytes for a point.</param>
	/// <param name="offerFeeRate">The fee rate of the offer.</param>
	public static decimal PointPrice(decimal rate, FeeRate offerFeeRate) => rate * offerFeeRate.SatoshiPerByte;

	/// <summary>A maker of this kind asks a price for the points it loses. The others only pay for the points they gain.</summary>
	public static bool HasSellRate(OfferKind kind) => kind is OfferKind.Merge or OfferKind.Split;

	public static int InputCount(OfferKind kind) => kind == OfferKind.Merge ? 2 : 1;

	public static int MinOutputCount(OfferKind kind) => kind == OfferKind.Exit ? 2 : 1;

	public static int MaxOutputCount(OfferKind kind) => kind == OfferKind.Merge ? 1 : 2;

	/// <summary>The taker makes the outputs of this kind of maker as it likes. The others decide their amounts themselves.</summary>
	public static bool IsFlexible(OfferKind kind) => kind is OfferKind.Entry or OfferKind.Split;

	/// <summary>The virtual bytes of mining fee that the maker pays itself.</summary>
	/// <param name="allPrivate">Every output of the maker is private.</param>
	public static decimal MakerVBytes(OfferKind kind, bool allPrivate) =>
		(kind, allPrivate) switch
		{
			(OfferKind.Entry, true) => InputVBytes,
			(OfferKind.Exit, true) => OutputVBytes,
			_ => 0m
		};

	/// <summary>The virtual bytes worth of sats that the taker pays to the maker for leaving it with a change output.</summary>
	public static decimal PenaltyVBytes(OfferKind kind, bool allPrivate) =>
		kind == OfferKind.Split && !allPrivate ? InputVBytes : 0m;

	/// <summary>
	/// The sats that the taker pays to a Split maker for leaving it with a change output: 57.5 virtual bytes at the fee rate
	/// that the maker posted with its offer. That is what it costs the maker to bring the change output into the pool again
	/// as an Entry offer, and it does not depend on anything the taker says about the coinjoin.
	/// </summary>
	/// <param name="offerFeeRate">The fee rate of the offer.</param>
	public static Money Penalty(OfferKind kind, bool allPrivate, FeeRate offerFeeRate) =>
		Fee(PenaltyVBytes(kind, allPrivate), offerFeeRate);

	/// <summary>
	/// The virtual bytes of mining fee that the taker pays for a maker, the penalty included, when the coinjoin pays
	/// the fee rate that the maker posted.
	/// </summary>
	public static decimal TakerVBytes(OfferKind kind, int outputCount, bool allPrivate) =>
		(InputCount(kind) * InputVBytes) + (outputCount * OutputVBytes) - MakerVBytes(kind, allPrivate) + PenaltyVBytes(kind, allPrivate);

	/// <summary>
	/// The sats of mining fee that the maker pays itself: its virtual bytes at the fee rate it posted with its offer,
	/// whatever the coinjoin pays. Rounded down to the whole sat, so that the maker never pays a higher rate than it posted.
	/// </summary>
	/// <param name="offerFeeRate">The fee rate of the offer.</param>
	public static Money MakerFee(OfferKind kind, bool allPrivate, FeeRate offerFeeRate) =>
		Money.Satoshis(Math.Floor(MakerVBytes(kind, allPrivate) * offerFeeRate.SatoshiPerByte));

	/// <summary>
	/// The sats that the taker pays for a maker in mining fees and as a penalty: the inputs and outputs of the maker at the
	/// fee rate of the coinjoin, less what the maker pays of them itself, plus the penalty at the fee rate of the offer.
	/// When the coinjoin pays the fee rate of the offer, that is <see cref="TakerVBytes"/> at that rate, give or take
	/// the rounding of a sat.
	/// </summary>
	/// <param name="offerFeeRate">The fee rate of the offer.</param>
	/// <param name="feeRate">The fee rate of the coinjoin, which is not lower.</param>
	public static Money TakerFee(OfferKind kind, int outputCount, bool allPrivate, FeeRate offerFeeRate, FeeRate feeRate) =>
		Fee((InputCount(kind) * InputVBytes) + (outputCount * OutputVBytes), feeRate)
		- MakerFee(kind, allPrivate, offerFeeRate)
		+ Penalty(kind, allPrivate, offerFeeRate);

	/// <summary>
	/// The points of several coins as one number: every coin counts by its value. A coin of 0.6 BTC with 10 points
	/// and one of 0.4 BTC with 50 points make 26 points across the balance.
	/// </summary>
	public static decimal WeightedPoints(IEnumerable<(Money Amount, decimal Points)> coins)
	{
		decimal weighted = 0;
		long total = 0;
		foreach (var (amount, points) in coins)
		{
			weighted += amount.Satoshi * points;
			total += amount.Satoshi;
		}

		return total == 0 ? 0 : weighted / total;
	}

	/// <summary>The points a participant brings into the coinjoin, across the value of its inputs.</summary>
	public static decimal ContributedPoints(IEnumerable<CoinjoinInput> inputs) =>
		WeightedPoints(inputs.Select(x => (x.Amount, x.Points)));

	/// <summary>The points a participant leaves the coinjoin with, across the value of its outputs.</summary>
	public static decimal ReceivedPoints(IEnumerable<CoinjoinOutput> outputs) =>
		WeightedPoints(outputs.Select(x => (x.Amount, x.Points)));

	/// <summary>The sats for a number of points at a price. Rounded down to the whole sat.</summary>
	/// <param name="price">Sats for a point, see <see cref="PointPrice"/>.</param>
	public static Money PointsValue(decimal points, decimal price) => Money.Satoshis(Math.Floor(points * price));

	/// <summary>
	/// The payment for the points a maker swaps. Negative: the maker pays its buying price for the points it gains.
	/// Positive: the maker earns its selling price for the points it loses, if its kind of offer has one.
	/// Rounded down to the whole sat.
	/// </summary>
	/// <param name="buyPrice">Sats the maker pays for a point gained, see <see cref="PointPrice"/>.</param>
	/// <param name="sellPrice">Sats the maker asks for a point lost.</param>
	public static Money PointsPayment(OfferKind kind, decimal contributed, decimal received, decimal buyPrice, decimal sellPrice)
	{
		if (received > contributed)
		{
			return -PointsValue(received - contributed, buyPrice);
		}

		return HasSellRate(kind)
			? PointsValue(contributed - received, sellPrice)
			: Money.Zero;
	}

	/// <summary>
	/// What the outputs of a maker must add up to: its inputs, less its part of the mining fee, plus the penalty for a change
	/// output, both at the fee rate it posted, plus or minus the payment for points. The fee rate of the coinjoin
	/// is no part of it.
	/// </summary>
	/// <param name="buyPrice">Sats the maker pays for a point gained: its buying rate at the fee rate it posted, see <see cref="PointPrice"/>.</param>
	/// <param name="sellPrice">Sats the maker asks for a point lost: its selling rate at the fee rate it posted.</param>
	/// <param name="offerFeeRate">The fee rate the maker posted with its offer.</param>
	public static Money MakerEntitlement(
		OfferKind kind,
		IReadOnlyCollection<CoinjoinInput> inputs,
		IReadOnlyCollection<CoinjoinOutput> outputs,
		decimal buyPrice,
		decimal sellPrice,
		FeeRate offerFeeRate)
	{
		var allPrivate = outputs.All(x => x.IsPrivate);

		return inputs.Sum(x => x.Amount)
			- MakerFee(kind, allPrivate, offerFeeRate)
			+ Penalty(kind, allPrivate, offerFeeRate)
			+ PointsPayment(kind, ContributedPoints(inputs), ReceivedPoints(outputs), buyPrice, sellPrice);
	}

	/// <summary>
	/// The outputs of one participant as the rules see them: the points each carries and whether it is private.
	/// </summary>
	/// <param name="ownAmounts">The outputs of the participant.</param>
	/// <param name="allAmounts">All the outputs of the coinjoin, those of the participant included.</param>
	/// <param name="maximumScore">The most an output of the coinjoin can carry, see <see cref="AnonymityPoints.MaximumScore(IEnumerable{decimal})"/>.</param>
	public static CoinjoinOutput[] DescribeOutputs(IReadOnlyList<Money> ownAmounts, IReadOnlyList<Money> allAmounts, decimal maximumScore)
	{
		var all = Count(allAmounts);
		var own = Count(ownAmounts);

		return ownAmounts
			.Select(amount => new CoinjoinOutput(
				amount,
				Math.Min(maximumScore, AnonymityPoints.GroupScore(all.GetValueOrDefault(amount.Satoshi))),
				IsPrivate: all.GetValueOrDefault(amount.Satoshi) > own[amount.Satoshi]))
			.ToArray();

		static Dictionary<long, int> Count(IReadOnlyList<Money> amounts)
		{
			var counts = new Dictionary<long, int>();
			foreach (var amount in amounts)
			{
				counts[amount.Satoshi] = counts.GetValueOrDefault(amount.Satoshi) + 1;
			}

			return counts;
		}
	}
}
