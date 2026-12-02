using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace WalletWasabi.JoinMarket.OrderBook;

/// <summary>
/// What a maker has set on a list of its coins: the picked coins, and what is typed into the form that they are picked
/// for. A list is for offers or for a fidelity bond, and uses the boxes of its form only.
/// </summary>
public sealed record MakerDeskState
{
	/// <summary>The coins that are picked.</summary>
	public ImmutableHashSet<string> Selected { get; init; } = [];

	public CoinSortKey SortKey { get; init; } = CoinSortKey.Amount;

	public bool SortAscending { get; init; }

	/// <summary>Whether the list names the coins by their addresses. Otherwise by the outputs that they are.</summary>
	public bool ShowsAddresses { get; init; }

	/// <summary>The amount of the offer as it was typed. Null while it follows the picked coins.</summary>
	public string? OfferAmount { get; init; }

	public string OfferFeeRate { get; init; } = "";

	public string OfferSellRate { get; init; } = "";

	public string OfferBuyRate { get; init; } = "";

	/// <summary>The amount of the bond as it was typed. Null while it follows the picked coins.</summary>
	public string? BondAmount { get; init; }

	public string BondBlocks { get; init; } = MakerDesk.DefaultBondBlocks;

	public string BondFeeRate { get; init; } = MakerDesk.DefaultBondFeeRate;

	public string? OfferError { get; init; }

	public string? BondError { get; init; }
}

/// <summary>What marks a row of the maker's coin list.</summary>
public enum CoinMark
{
	None,

	/// <summary>A picked coin without anonymity points. It counts in an offer like any other, and has no points to sell.</summary>
	NoPoints,

	/// <summary>A picked coin that comes from the same transaction as a larger picked coin. It is not counted.</summary>
	SharedOrigin,

	/// <summary>A picked coin beyond the first three. It only adds the cost of its input.</summary>
	Extra
}

/// <summary>A row of the maker's coin list.</summary>
/// <param name="IsBarred">Whether the coin is greyed out and cannot be picked: in the list of a bond, a coin that is not private.</param>
/// <param name="IsTaken">Whether a posted offer holds the coin. It cannot be picked again.</param>
public sealed record MakerCoinRow(MarketCoin Coin, bool IsSelected, CoinMark Mark, bool IsBarred, bool IsTaken)
{
	/// <summary>Whether a click on the row picks the coin or lets it go.</summary>
	public bool CanToggle => !Coin.IsBond && !IsTaken && !IsBarred;
}

/// <summary>What a list of the maker's coins shows for a state, with what stands in the boxes of its form.</summary>
/// <param name="Coins">The coins in the order of the list: the bonds on top, then by the column that the list is sorted by.</param>
/// <param name="OfferAmount">What stands in the amount box of the offer.</param>
/// <param name="BondAmount">What stands in the amount box of the bond.</param>
/// <param name="OfferPoints">The points of the offer as its button tells them: "Offer 4.3 AP".</param>
/// <param name="OfferSellRate">What stands in the sell rate box of the offer: what was set, or 0 for an offer without points.</param>
/// <param name="IsSellRateFixed">
/// Whether the sell rate is not the maker's to set: the picked coins have no anonymity points, so the offer has none
/// to sell and lists a sell rate of 0.
/// </param>
public sealed record MakerDeskView(
	IReadOnlyList<MakerCoinRow> Coins,
	string OfferAmount,
	string BondAmount,
	string OfferPoints,
	string OfferSellRate,
	bool IsSellRateFixed,
	SelectAllState SelectAll);

/// <summary>An offer that is ready to be posted.</summary>
/// <param name="CoinIds">Every picked coin: the ones that count and the ones that only add inputs.</param>
/// <param name="Amount">The amount that is offered, in sats.</param>
/// <param name="Points">The anonymity points that the offer tells.</param>
/// <param name="MatchedInputs">How many of the coins count as matched inputs: the private ones, three at most.</param>
public sealed record OfferDraft(ImmutableArray<string> CoinIds, long Amount, decimal FeeRate, decimal SellRate, decimal BuyRate, decimal Points, int MatchedInputs);

/// <summary>A fidelity bond that is ready to be locked.</summary>
/// <param name="CoinIds">The picked coins. The bond is paid out of them.</param>
/// <param name="Amount">The amount that is locked, in sats.</param>
/// <param name="Blocks">For how many blocks it is locked.</param>
/// <param name="FeeRate">The fee rate of the transaction that locks it, in sats per virtual byte.</param>
/// <param name="Estimate">The size and the fee of that transaction as they are estimated before it is built.</param>
public sealed record BondDraft(ImmutableArray<string> CoinIds, long SelectedTotal, long Amount, int Blocks, decimal FeeRate, BondTransactionEstimate Estimate)
{
	/// <summary>"2,016 blocks".</summary>
	public string BlocksText => $"{MarketFormat.Whole(Blocks)} {(Blocks == 1 ? "block" : "blocks")}";

	/// <summary>The title of the question that is asked before the bond is locked.</summary>
	public string Title => $"Confirm Bond for {MarketFormat.Btc(Amount)} BTC";

	/// <summary>"Locked for 2,016 blocks (2 weeks)".</summary>
	public string LockText => $"Locked for {BlocksText} ({BondFigures.DescribeDuration(Blocks)})";

	/// <summary>"Fee rate 1 sat/vByte (154 sats)".</summary>
	public string FeeText => DescribeFee(FeeRate, Estimate.Fee);

	public static string DescribeFee(decimal feeRate, decimal fee) =>
		$"Fee rate {MarketFormat.Plain(feeRate)} sat/vByte ({MarketFormat.Whole(fee)} sats)";
}

/// <summary>
/// A list of a maker's coins with the form that the coins are picked for, over one set of coins: what a tick of a
/// coin or a click on a head of the list makes of the state, what a state shows, and whether its form can be sent.
/// </summary>
/// <remarks>
/// There are two such lists. The one for offers is the Maker tab of the Coinjoin dialog, and the one for a fidelity
/// bond is the page that "Create a Bond" of the settings opens. Each has a state of its own.
/// </remarks>
public sealed class MakerDesk
{
	public const string DefaultBondBlocks = "2016";
	public const string DefaultBondFeeRate = "1";

	public const string SelectCoinsError = "Select the coins to offer.";
	public const string OfferAmountError = "Enter an amount to offer.";
	public const string OfferFeeRateError = "Enter a minimum fee rate.";
	public const string OfferSellRateError = "Enter a sell rate.";
	public const string OfferBuyRateError = "Enter a buy rate.";
	public const string BondAmountError = "Enter an amount to lock.";
	public const string BondBlocksError = "Enter a lock time in blocks.";
	public const string BondFeeRateError = "Enter a fee rate for the bonding transaction.";

	/// <summary>The sell rate that an offer without anonymity points lists: it has none to sell.</summary>
	public const string NoPointsSellRate = "0";

	/// <param name="form">What the coins of the list are picked for.</param>
	/// <param name="coins">The coins of the wallet, the ones that are locked in a bond included.</param>
	/// <param name="taken">The coins that posted offers hold.</param>
	public MakerDesk(MakerForm form, IReadOnlyList<MarketCoin> coins, IReadOnlySet<string> taken)
	{
		Form = form;
		Coins = coins;
		Taken = taken;
	}

	public MakerForm Form { get; }

	public IReadOnlyList<MarketCoin> Coins { get; }

	public IReadOnlySet<string> Taken { get; }

	/// <summary>Whether coins of the wallet are locked in a bond. No second bond is locked next to it.</summary>
	public bool HasBond => Coins.Any(coin => coin.IsBond);

	/// <summary>
	/// The state that the list opens with: the coins that its form starts with are picked, and the amount of the form
	/// follows them.
	/// </summary>
	public MakerDeskState Open() => new() { Selected = PickDefault(CoinSortKey.Amount, ascending: false) };

	/// <summary>
	/// Sorts the list by a column: the largest or the most points first, and the other way round the next time. The
	/// coins are picked anew in that order.
	/// </summary>
	public MakerDeskState SortBy(MakerDeskState state, CoinSortKey key)
	{
		var ascending = state.SortKey == key && !state.SortAscending;

		return state with
		{
			SortKey = key,
			SortAscending = ascending,
			Selected = PickDefault(key, ascending),
			OfferAmount = null,
			BondAmount = null,
			OfferError = null,
			BondError = null
		};
	}

	/// <summary>Picks a coin, or lets it go. The amount follows the picked coins again.</summary>
	public MakerDeskState Toggle(MakerDeskState state, string coinId)
	{
		if (Coins.FirstOrDefault(coin => coin.Id == coinId) is not { } coin || !CanPick(coin))
		{
			return state;
		}

		// A set without the coin that is as large as before did not have it.
		var without = state.Selected.Remove(coinId);

		return state with
		{
			Selected = without.Count == state.Selected.Count ? state.Selected.Add(coinId) : without,
			BondAmount = null,
			OfferAmount = null
		};
	}

	/// <summary>Picks every coin that can be picked, or none if all of them are picked already.</summary>
	public MakerDeskState ToggleAll(MakerDeskState state)
	{
		var free = Coins.Where(CanPick).Select(coin => coin.Id).ToArray();

		return state with
		{
			Selected = GetSelectAllState(state, free) == SelectAllState.All ? [] : [.. free],
			BondAmount = null,
			OfferAmount = null
		};
	}

	/// <summary>The list names the coins by their addresses, or by the outputs that they are.</summary>
	public MakerDeskState ToggleAddresses(MakerDeskState state) => state with { ShowsAddresses = !state.ShowsAddresses };

	/// <summary>
	/// Carries a state over to this desk from the desk of other coins. Coins that are gone, locked or in an offer by
	/// now are not picked any more: the rest stays picked, and the amount follows it.
	/// </summary>
	public MakerDeskState Rebase(MakerDeskState state)
	{
		ImmutableHashSet<string> kept = [.. Coins.Where(coin => state.Selected.Contains(coin.Id) && CanPick(coin)).Select(coin => coin.Id)];

		return kept.Count == state.Selected.Count
			? state
			: state with { Selected = kept, OfferAmount = null, BondAmount = null };
	}

	/// <summary>After an offer was posted: the next three coins are picked, and the rates stay for the next offer.</summary>
	public MakerDeskState AfterOfferPosted(MakerDeskState state) =>
		state with
		{
			Selected = PickDefault(state.SortKey, state.SortAscending),
			OfferAmount = null,
			OfferError = null
		};

	/// <summary>After an offer was taken back: its coins can be picked again.</summary>
	public MakerDeskState AfterOfferCancelled(MakerDeskState state) => Rebase(state with { OfferError = null });

	/// <summary>After a bond was locked: nothing is picked, and the form would start from its defaults.</summary>
	public MakerDeskState AfterBondLocked(MakerDeskState state) =>
		state with
		{
			Selected = [],
			BondAmount = null,
			BondBlocks = DefaultBondBlocks,
			BondFeeRate = DefaultBondFeeRate,
			BondError = null
		};

	/// <summary>What the picked coins are worth as an offer.</summary>
	public OfferFigures GetOfferFigures(MakerDeskState state) =>
		MakerCoins.GetOfferFigures(Coins, state.Selected, state.SortKey, state.SortAscending);

	/// <summary>What the state shows.</summary>
	public MakerDeskView GetView(MakerDeskState state)
	{
		var figures = GetOfferFigures(state);
		var selected = Coins.Where(coin => state.Selected.Contains(coin.Id)).ToArray();
		var direction = state.SortAscending ? 1 : -1;

		// The bonds on top, then by the column of the list. Between coins that the column does not tell apart, the one of more points, or the larger one.
		var rows = Coins
			.OrderBy(coin => coin.IsBond ? 0 : 1)
			.ThenBy(coin => direction * (state.SortKey == CoinSortKey.Points ? coin.Points ?? -1 : coin.Amount))
			.ThenByDescending(coin => state.SortKey == CoinSortKey.Amount ? coin.Points ?? -1 : coin.Amount)
			.Select(coin =>
			{
				var isSelected = state.Selected.Contains(coin.Id);

				return new MakerCoinRow(
					coin,
					isSelected,
					GetMark(figures, coin, isSelected),
					IsBarred: Form == MakerForm.Bond && !coin.IsBond && !coin.IsPrivate,
					IsTaken: Taken.Contains(coin.Id));
			})
			.ToArray();

		var free = Coins.Where(CanPick).Select(coin => coin.Id).ToArray();
		var isSellRateFixed = IsSellRateFixed(state, figures);

		return new MakerDeskView(
			rows,
			state.OfferAmount ?? (selected.Length > 0 && figures.Amount > 0 ? MarketFormat.Btc(figures.Amount) : ""),
			state.BondAmount ?? (selected.Length > 0 ? MarketFormat.Btc(selected.Sum(coin => coin.Amount)) : ""),
			figures.PointsText,
			isSellRateFixed ? NoPointsSellRate : state.OfferSellRate,
			isSellRateFixed,
			GetSelectAllState(state, free));
	}

	/// <summary>Checks the form of the offer. Either the offer is ready to be posted, or the state says what is missing.</summary>
	public (OfferDraft? Draft, MakerDeskState State) ValidateOffer(MakerDeskState state)
	{
		var view = GetView(state);
		var figures = GetOfferFigures(state);
		var selected = Coins.Where(coin => state.Selected.Contains(coin.Id)).ToArray();
		var amount = MarketFormat.ParseBtc(view.OfferAmount);

		// An offer without points has none to sell: its sell rate is 0, whatever was set before.
		var sellRateText = view.OfferSellRate;

		string? error = null;

		if (selected.Length == 0)
		{
			error = SelectCoinsError;
		}
		else if (amount is not > 0)
		{
			error = OfferAmountError;
		}
		else if (amount > figures.Amount)
		{
			error = $"Amount exceeds the counted coins: {MarketFormat.Btc(amount.Value)} BTC offered, {MarketFormat.Btc(figures.Amount)} BTC across the three largest coins from distinct origins.";
		}
		else if (MarketFormat.ParseNumber(state.OfferFeeRate) is not > 0)
		{
			error = OfferFeeRateError;
		}
		else if (MarketFormat.ParseNumber(sellRateText) is null)
		{
			error = OfferSellRateError;
		}
		else if (MarketFormat.ParseNumber(state.OfferBuyRate) is null)
		{
			error = OfferBuyRateError;
		}

		if (error is not null)
		{
			return (null, state with { OfferError = error });
		}

		var feeRate = MarketFormat.ParseNumber(state.OfferFeeRate)!.Value;
		var sellRate = MarketFormat.ParseNumber(sellRateText)!.Value;
		var buyRate = MarketFormat.ParseNumber(state.OfferBuyRate)!.Value;

		// What the market does not take as the terms of an offer, whatever was typed.
		if (MakerOffer.ValidateTerms(feeRate, buyRate, sellRate, figures.HasPoints) is { } reason)
		{
			return (null, state with { OfferError = reason });
		}

		var draft = new OfferDraft(
			[.. selected.Select(coin => coin.Id)],
			amount!.Value,
			feeRate,
			sellRate,
			buyRate,
			figures.Points,
			Math.Min(MakerCoins.CountedCoins, selected.Length));

		return (draft, state with { OfferError = null });
	}

	/// <summary>Checks the form of the bond. Either the bond is ready to be locked, or the state says what is missing.</summary>
	public (BondDraft? Draft, MakerDeskState State) ValidateBond(MakerDeskState state)
	{
		var view = GetView(state);
		var selected = Coins.Where(coin => state.Selected.Contains(coin.Id)).ToArray();
		var total = selected.Sum(coin => coin.Amount);
		var amount = MarketFormat.ParseBtc(view.BondAmount);
		var blocks = int.TryParse(state.BondBlocks, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedBlocks) ? parsedBlocks : 0;
		var feeRate = MarketFormat.ParseNumber(state.BondFeeRate);

		string? error = null;

		if (amount is not > 0)
		{
			error = BondAmountError;
		}
		else if (amount > total)
		{
			error = $"Amount exceeds the selected coins: {MarketFormat.Btc(amount.Value)} BTC requested, {MarketFormat.Btc(total)} BTC selected.";
		}
		else if (blocks <= 0)
		{
			error = BondBlocksError;
		}
		else if (feeRate is not > 0)
		{
			error = BondFeeRateError;
		}

		if (error is not null)
		{
			return (null, state with { BondError = error });
		}

		var draft = new BondDraft(
			[.. selected.Select(coin => coin.Id)],
			total,
			amount!.Value,
			blocks,
			feeRate!.Value,
			BondFigures.EstimateTransaction(total, amount.Value, selected.Length, feeRate.Value));

		return (draft, state with { BondError = null });
	}

	/// <summary>
	/// What is left of a text that is typed into a box for a number: digits and one decimal point, and after the point
	/// as many digits as the box takes.
	/// </summary>
	/// <param name="maxDecimals">How many decimals the box takes. None for a whole number, and null for any number of them.</param>
	public static string CleanNumber(string text, int? maxDecimals = null)
	{
		var cleaned = new StringBuilder();
		var hasPoint = false;
		var decimals = 0;

		foreach (var character in text)
		{
			if (character is >= '0' and <= '9')
			{
				if (hasPoint && maxDecimals is { } limit && decimals >= limit)
				{
					continue;
				}

				decimals += hasPoint ? 1 : 0;
				cleaned.Append(character);
			}
			else if (character == '.' && !hasPoint && maxDecimals != 0)
			{
				hasPoint = true;
				cleaned.Append(character);
			}
		}

		return cleaned.ToString();
	}

	/// <summary>
	/// The coins that the form starts with, in the given order of the list. An offer starts with three coins of
	/// different transactions. A bond starts with the first private coin, and with none while a bond stands: no
	/// second one is locked next to it.
	/// </summary>
	private ImmutableHashSet<string> PickDefault(CoinSortKey sortKey, bool ascending) =>
		Form == MakerForm.Offers
			? [.. MakerCoins.GetDefaultOfferCoins(Coins, Taken, sortKey, ascending)]
			: HasBond
				? []
				: [.. MakerCoins.GetDefaultBondCoins(Coins, Taken, sortKey, ascending)];

	/// <summary>Whether a coin can be picked for the form of the list: not a bond, not in an offer, and for a bond a private one.</summary>
	private bool CanPick(MarketCoin coin) =>
		!coin.IsBond && !Taken.Contains(coin.Id) && !(Form == MakerForm.Bond && !coin.IsPrivate);

	private static SelectAllState GetSelectAllState(MakerDeskState state, IReadOnlyCollection<string> free) =>
		state.Selected.Count == 0
			? SelectAllState.None
			: free.Count > 0 && free.All(state.Selected.Contains)
				? SelectAllState.All
				: SelectAllState.Some;

	/// <summary>The mark of a row. A row takes the first one that applies.</summary>
	private CoinMark GetMark(OfferFigures figures, MarketCoin coin, bool isSelected)
	{
		if (!isSelected)
		{
			return CoinMark.None;
		}

		if (!coin.HasPoints)
		{
			return CoinMark.NoPoints;
		}

		if (Form != MakerForm.Offers)
		{
			return CoinMark.None;
		}

		return figures.SharedOrigin.Contains(coin.Id)
			? CoinMark.SharedOrigin
			: figures.Extra.Contains(coin.Id) ? CoinMark.Extra : CoinMark.None;
	}

	/// <summary>
	/// Whether the offer that the state would make has no anonymity points: coins are picked for an offer, and none of
	/// the ones that count has a point. Such an offer lists a sell rate of 0.
	/// </summary>
	private bool IsSellRateFixed(MakerDeskState state, OfferFigures figures) =>
		Form == MakerForm.Offers && state.Selected.Count > 0 && !figures.HasPoints;
}
