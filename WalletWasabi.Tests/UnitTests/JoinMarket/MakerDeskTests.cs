using System.Collections.Generic;
using System.Linq;
using WalletWasabi.JoinMarket.OrderBook;
using WalletWasabi.JoinMarket.Sample;
using Xunit;

namespace WalletWasabi.Tests.UnitTests.JoinMarket;

/// <summary>
/// What a maker does with its coins: it picks coins in a list, names its rates and posts an offer, or names a lock time
/// and locks a fidelity bond. Each of the two has a list of its own. The wallet of these tests is the sample wallet of
/// the design, 16 coins that hold 5.82541186 BTC.
/// </summary>
public class MakerDeskTests
{
	private static readonly IReadOnlyList<MarketCoin> Wallet = [.. SampleMarket.Coins.Select(coin => coin.ToMarketCoin())];

	// The coins of the sample wallet by their ids, the largest first: 62a5f470:2 (1.99759426 BTC, 4 points),
	// 62a5f470:0 (1.20382563, 4), 24e9e7b4:2 (0.74256326, 22), e9fa7162:2 (0.49768835, 6), e9fa7162:0 (0.30929659, 6).
	private const string Largest = "13";
	private const string SecondOfTheSameOrigin = "1";
	private const string Third = "10";
	private const string Fourth = "2";
	private const string FifthOfTheFourthsOrigin = "9";
	private const string Sixth = "3";

	private readonly MakerDesk _offers = new(MakerForm.Offers, Wallet, new HashSet<string>());
	private readonly MakerDesk _bond = new(MakerForm.Bond, Wallet, new HashSet<string>());

	/// <summary>The form of an offer with the three rates that an offer needs, which nothing fills in by itself.</summary>
	private static MakerDeskState WithRates(MakerDeskState state) =>
		state with { OfferFeeRate = "0.6", OfferSellRate = "2.6", OfferBuyRate = "1.3" };

	/// <summary>
	/// The list of a bond opens with the first private coin picked, which is the largest one, and the amount of the
	/// bond is what that coin holds.
	/// </summary>
	[Fact]
	public void ListOfABondOpensWithTheLargestPrivateCoin()
	{
		var state = _bond.Open();
		var view = _bond.GetView(state);

		Assert.Equal(MakerForm.Bond, _bond.Form);
		Assert.False(_bond.HasBond);

		Assert.Equal([Largest], state.Selected);
		Assert.Equal("1.99759426", view.BondAmount);
		Assert.Equal("2016", state.BondBlocks);
		Assert.Equal("1", state.BondFeeRate);
		Assert.Null(state.BondError);
		Assert.Equal(SelectAllState.Some, view.SelectAll);

		// Every coin of the sample wallet has a point or more, so none is greyed out.
		Assert.All(view.Coins, row => Assert.False(row.IsBarred));
		Assert.All(view.Coins, row => Assert.Equal(CoinMark.None, row.Mark));
	}

	/// <summary>
	/// The list of offers opens with the three largest coins that come from three different transactions, and the
	/// amount of the offer is what they hold. The rates are the maker's to type: nothing proposes them.
	/// </summary>
	[Fact]
	public void ListOfOffersOpensWithThreeCoinsOfDifferentOrigins()
	{
		var state = _offers.Open();
		var view = _offers.GetView(state);

		Assert.Equal(MakerForm.Offers, _offers.Form);

		// The second largest coin comes from the transaction of the largest, and is left out.
		Assert.Equal([Third, Largest, Fourth], state.Selected.Order(System.StringComparer.Ordinal));

		// 1.99759426 + 0.74256326 + 0.49768835
		Assert.Equal("3.23784587", view.OfferAmount);

		// (4 × 1.99759426 + 22 × 0.74256326 + 6 × 0.49768835) ÷ 3.23784587 = 8.44
		Assert.Equal("8.4", view.OfferPoints);

		Assert.Equal(("", "", ""), (state.OfferFeeRate, state.OfferSellRate, state.OfferBuyRate));
		Assert.False(view.IsSellRateFixed);
		Assert.Equal("", view.OfferSellRate);

		Assert.All(view.Coins, row => Assert.Equal(CoinMark.None, row.Mark));
		Assert.All(view.Coins, row => Assert.False(row.IsBarred));
	}

	/// <summary>The list has the largest coin on top, and between coins of one amount the one of more points.</summary>
	[Fact]
	public void ListIsSortedByAmountAndCanBeSortedByPoints()
	{
		var state = _offers.Open();
		var rows = _offers.GetView(state).Coins;

		Assert.Equal(16, rows.Count);
		Assert.Equal([Largest, SecondOfTheSameOrigin, Third, Fourth, FifthOfTheFourthsOrigin, Sixth], rows.Take(6).Select(row => row.Coin.Id));
		Assert.Equal(rows.Select(row => row.Coin.Amount).OrderDescending(), rows.Select(row => row.Coin.Amount));

		// The first click on the other column: the most points first. The second: the fewest.
		state = _offers.SortBy(state, CoinSortKey.Points);
		Assert.Equal((CoinSortKey.Points, false), (state.SortKey, state.SortAscending));

		rows = _offers.GetView(state).Coins;
		Assert.Equal(22m, rows[0].Coin.Points);
		Assert.Equal(rows.Select(row => row.Coin.Points).OrderDescending(), rows.Select(row => row.Coin.Points));

		// Two coins of 21 points: the larger one first.
		var twentyOne = rows.Where(row => row.Coin.Points == 21m).Select(row => row.Coin.Amount).ToArray();
		Assert.Equal([9_573_512L, 4_070_621L], twentyOne);

		state = _offers.SortBy(state, CoinSortKey.Points);
		Assert.True(state.SortAscending);
		Assert.Equal(1m, _offers.GetView(state).Coins[0].Coin.Points);
	}

	/// <summary>A click on a head of the list picks the coins anew, along the new order, and the amount follows them.</summary>
	[Fact]
	public void SortingPicksTheCoinsAnew()
	{
		// An offer: the three coins of the most points that come from different transactions.
		var offer = _offers.SortBy(_offers.Open() with { OfferAmount = "1", OfferError = "old" }, CoinSortKey.Points);

		Assert.Equal(["10", "14", "8"], offer.Selected.Order(System.StringComparer.Ordinal));
		Assert.Null(offer.OfferAmount);
		Assert.Null(offer.OfferError);

		// A bond: the coin of the most points, which has 22.
		var bond = _bond.SortBy(_bond.Open() with { BondAmount = "1", BondError = "old" }, CoinSortKey.Points);

		Assert.Equal([Third], bond.Selected);
		Assert.Equal("0.74256326", _bond.GetView(bond).BondAmount);
		Assert.Null(bond.BondError);

		// What was typed into the other boxes stays.
		Assert.Equal("7", _bond.SortBy(_bond.Open() with { BondFeeRate = "7" }, CoinSortKey.Amount).BondFeeRate);
	}

	[Fact]
	public void AmountFollowsTheCoinsThatArePicked()
	{
		var state = _offers.Toggle(_offers.Open(), Largest);

		Assert.Equal([Third, Fourth], state.Selected.Order(System.StringComparer.Ordinal));
		Assert.Equal("1.24025161", _offers.GetView(state).OfferAmount);

		// (22 × 0.74256326 + 6 × 0.49768835) ÷ 1.24025161 = 15.58
		Assert.Equal("15.6", _offers.GetView(state).OfferPoints);

		state = _offers.Toggle(_offers.Toggle(state, Third), Fourth);

		Assert.Empty(state.Selected);
		Assert.Equal("", _offers.GetView(state).OfferAmount);
		Assert.Equal(SelectAllState.None, _offers.GetView(state).SelectAll);

		// A typed amount gives way when a coin is ticked.
		state = _offers.Toggle(state with { OfferAmount = "0.1" }, Fourth);
		Assert.Equal("0.49768835", _offers.GetView(state).OfferAmount);

		// The bond: what the picked coins hold together.
		var bond = _bond.Toggle(_bond.Open(), Third);
		Assert.Equal("2.74015752", _bond.GetView(bond).BondAmount);

		bond = _bond.Toggle(_bond.Toggle(bond, Third), Largest);
		Assert.Empty(bond.Selected);
		Assert.Equal("", _bond.GetView(bond).BondAmount);
	}

	/// <summary>
	/// A picked coin of the same transaction as a larger picked coin is red. A private coin beyond the first three that
	/// are picked is orange: it only adds an input to pay for. The first three are counted along the list, the red one
	/// among them, as the design has it.
	/// </summary>
	[Fact]
	public void PickedCoinsThatDoNotCountAreMarked()
	{
		var state = _offers.Open();

		state = _offers.Toggle(state, SecondOfTheSameOrigin);
		state = _offers.Toggle(state, Sixth);

		var marks = _offers.GetView(state).Coins.Where(row => row.IsSelected).ToDictionary(row => row.Coin.Id, row => row.Mark);

		Assert.Equal(5, marks.Count);
		Assert.Equal(CoinMark.None, marks[Largest]);
		Assert.Equal(CoinMark.SharedOrigin, marks[SecondOfTheSameOrigin]);
		Assert.Equal(CoinMark.None, marks[Third]);
		Assert.Equal(CoinMark.Extra, marks[Fourth]);
		Assert.Equal(CoinMark.Extra, marks[Sixth]);

		// What the offer can hold is the three largest of different origins, whatever else is picked:
		// 1.99759426 + 0.74256326 + 0.49768835.
		Assert.Equal(323_784_587, _offers.GetOfferFigures(state).Amount);

		// In the list of a bond nothing of that is told: every picked coin goes into the bond.
		var bond = _bond.Toggle(_bond.Toggle(_bond.Toggle(_bond.Toggle(_bond.Open(), SecondOfTheSameOrigin), Third), Fourth), Sixth);
		Assert.Equal(5, bond.Selected.Count);
		Assert.All(_bond.GetView(bond).Coins, row => Assert.Equal(CoinMark.None, row.Mark));
	}

	/// <summary>
	/// A coin without anonymity points cannot be locked in a bond. In an offer it counts like any other: it is picked
	/// with the others, it makes the amount, and it is yellow because it has no points to sell.
	/// </summary>
	[Fact]
	public void CoinWithoutPointsCountsInAnOfferAndIsBarredFromABond()
	{
		MarketCoin[] wallet =
		[
			new("a", "t1", 50_000_000, 3m),
			new("b", "t2", 40_000_000, 0m),
			new("c", "t3", 30_000_000, 0.5m),
			new("d", "t4", 20_000_000, null)
		];

		// The list of a bond: only the coin with a point or more can be picked.
		var bondDesk = new MakerDesk(MakerForm.Bond, wallet, new HashSet<string>());
		var bond = bondDesk.Open();
		var rows = bondDesk.GetView(bond).Coins.ToDictionary(row => row.Coin.Id);

		Assert.Equal(["a"], bond.Selected);
		Assert.False(rows["a"].IsBarred);
		Assert.True(rows["a"].CanToggle);
		Assert.All(new[] { "b", "c", "d" }, id => Assert.True(rows[id].IsBarred));
		Assert.All(new[] { "b", "c", "d" }, id => Assert.False(rows[id].CanToggle));
		Assert.Same(bond, bondDesk.Toggle(bond, "b"));

		Assert.Equal(["a"], bondDesk.ToggleAll(bondDesk.Toggle(bond, "a")).Selected);
		Assert.Equal(SelectAllState.All, bondDesk.GetView(bond).SelectAll);

		// The list of offers: the three largest coins are picked, with points or without.
		var desk = new MakerDesk(MakerForm.Offers, wallet, new HashSet<string>());
		var state = WithRates(desk.Open());
		var view = desk.GetView(state);
		rows = view.Coins.ToDictionary(row => row.Coin.Id);

		Assert.Equal(["a", "b", "c"], state.Selected.Order());
		Assert.All(rows.Values, row => Assert.False(row.IsBarred));
		Assert.All(rows.Values, row => Assert.True(row.CanToggle));

		// The coin without points is yellow. Half a point is points.
		Assert.Equal(CoinMark.None, rows["a"].Mark);
		Assert.Equal(CoinMark.NoPoints, rows["b"].Mark);
		Assert.Equal(CoinMark.None, rows["c"].Mark);

		// All three make the amount: 0.5 + 0.4 + 0.3 BTC.
		Assert.Equal(120_000_000, desk.GetOfferFigures(state).Amount);
		Assert.Equal("1.20000000", view.OfferAmount);

		// (3 × 0.5 + 0 × 0.4 + 0.5 × 0.3) ÷ 1.2 = 1.375
		Assert.Equal("1.4", view.OfferPoints);
		Assert.False(view.IsSellRateFixed);
		Assert.Equal("2.6", view.OfferSellRate);

		var (draft, _) = desk.ValidateOffer(state);
		Assert.NotNull(draft);
		Assert.Equal(3, draft.MatchedInputs);
		Assert.Equal(2.6m, draft.SellRate);

		// A fourth coin only adds an input. One whose points are not known yet is taken as one without.
		state = desk.Toggle(state, "d");
		Assert.Equal(CoinMark.NoPoints, desk.GetView(state).Coins.Single(row => row.Coin.Id == "d").Mark);
		Assert.Equal(120_000_000, desk.GetOfferFigures(state).Amount);
		Assert.Equal(3, desk.ValidateOffer(state).Draft!.MatchedInputs);
	}

	/// <summary>
	/// An offer of coins without anonymity points has none to sell. It lists a sell rate of 0, whatever was set before,
	/// and what it pays for a point is not held against that.
	/// </summary>
	[Fact]
	public void OfferWithoutPointsListsASellRateOfZero()
	{
		MarketCoin[] wallet =
		[
			new("a", "t1", 50_000_000, 3m),
			new("b", "t2", 40_000_000, 0m),
			new("c", "t3", 30_000_000, 0.5m),
			new("d", "t4", 20_000_000, null)
		];
		var desk = new MakerDesk(MakerForm.Offers, wallet, new HashSet<string>());
		var state = WithRates(desk.Open());

		// Only the two coins without points are picked.
		state = desk.Toggle(desk.Toggle(desk.Toggle(state, "a"), "c"), "d");
		var view = desk.GetView(state);

		Assert.Equal(["b", "d"], state.Selected.Order());
		Assert.Equal("0.0", view.OfferPoints);
		Assert.Equal("0.60000000", view.OfferAmount);
		Assert.True(view.IsSellRateFixed);
		Assert.Equal("0", view.OfferSellRate);

		// The rate that was typed is kept for when there are points again, and the other rates are as they were.
		Assert.Equal(("0.6", "2.6", "1.3"), (state.OfferFeeRate, state.OfferSellRate, state.OfferBuyRate));

		var (draft, checkedState) = desk.ValidateOffer(state);

		Assert.NotNull(draft);
		Assert.Null(checkedState.OfferError);
		Assert.Equal(0m, draft.Points);
		Assert.Equal(0m, draft.SellRate);
		Assert.Equal(1.3m, draft.BuyRate);
		Assert.Equal(60_000_000, draft.Amount);
		Assert.Equal(2, draft.MatchedInputs);
		Assert.Equal(["b", "d"], draft.CoinIds.Order());

		// Nothing has to stand in the sell rate box for it.
		Assert.NotNull(desk.ValidateOffer(state with { OfferSellRate = "" }).Draft);
		Assert.Equal(0m, desk.ValidateOffer(state with { OfferSellRate = "7" }).Draft!.SellRate);

		// With a coin that has points, the sell rate is the maker's again.
		state = desk.Toggle(state, "c");
		view = desk.GetView(state);

		Assert.False(view.IsSellRateFixed);
		Assert.Equal("2.6", view.OfferSellRate);
		Assert.Equal(2.6m, desk.ValidateOffer(state).Draft!.SellRate);
		Assert.Equal("Enter a sell rate.", desk.ValidateOffer(state with { OfferSellRate = "" }).State.OfferError);

		// In the list of a bond nothing is offered, and no rate is fixed.
		var bondDesk = new MakerDesk(MakerForm.Bond, wallet, new HashSet<string>());
		Assert.False(bondDesk.GetView(bondDesk.Open()).IsSellRateFixed);

		// With nothing picked there is no offer to list.
		Assert.False(desk.GetView(state with { Selected = [] }).IsSellRateFixed);
	}

	[Fact]
	public void BoxInTheHeadOfTheListPicksEveryCoinThatCanBePicked()
	{
		var state = _offers.Open();

		Assert.Equal(SelectAllState.Some, _offers.GetView(state).SelectAll);

		state = _offers.ToggleAll(state);
		Assert.Equal(16, state.Selected.Count);
		Assert.Equal(SelectAllState.All, _offers.GetView(state).SelectAll);

		state = _offers.ToggleAll(state);
		Assert.Empty(state.Selected);
		Assert.Equal(SelectAllState.None, _offers.GetView(state).SelectAll);

		// The list of a bond: every private coin, which in the sample wallet is every coin.
		var bond = _bond.ToggleAll(_bond.Open());
		Assert.Equal(16, bond.Selected.Count);
		Assert.Equal("5.82541186", _bond.GetView(bond).BondAmount);
		Assert.Empty(_bond.ToggleAll(bond).Selected);
	}

	/// <summary>A coin that is in an offer already cannot be picked for another, nor for a bond, and is passed over.</summary>
	[Fact]
	public void CoinOfAnOfferIsNotPickedAgain()
	{
		var desk = new MakerDesk(MakerForm.Offers, Wallet, new HashSet<string> { Largest, Third });
		var state = desk.Open();
		var rows = desk.GetView(state).Coins.ToDictionary(row => row.Coin.Id);

		Assert.True(rows[Largest].IsTaken);
		Assert.False(rows[Largest].CanToggle);
		Assert.False(rows[Largest].IsSelected);
		Assert.Same(state, desk.Toggle(state, Largest));

		Assert.Equal([SecondOfTheSameOrigin, Fourth, Sixth], state.Selected.Order(System.StringComparer.Ordinal));

		state = desk.ToggleAll(state);
		Assert.Equal(14, state.Selected.Count);
		Assert.Equal(SelectAllState.All, desk.GetView(state).SelectAll);

		// The bond starts with the largest coin that no offer holds.
		var bondDesk = new MakerDesk(MakerForm.Bond, Wallet, new HashSet<string> { Largest, Third });
		var bond = bondDesk.Open();

		Assert.Equal([SecondOfTheSameOrigin], bond.Selected);
		Assert.Same(bond, bondDesk.Toggle(bond, Largest));
		Assert.False(bondDesk.GetView(bond).Coins.Single(row => row.Coin.Id == Third).CanToggle);
	}

	[Fact]
	public void ListCanNameTheCoinsByTheirAddresses()
	{
		var state = _offers.Open();

		Assert.False(state.ShowsAddresses);
		Assert.True(_offers.ToggleAddresses(state).ShowsAddresses);
		Assert.False(_offers.ToggleAddresses(_offers.ToggleAddresses(state)).ShowsAddresses);

		// Naming the coins otherwise picks nothing anew.
		Assert.Equal(state.Selected, _offers.ToggleAddresses(state).Selected);
	}

	/// <summary>What the form of an offer says when it cannot be posted, one message at a time, in the order of the design.</summary>
	[Fact]
	public void OfferIsCheckedBeforeItIsPosted()
	{
		var open = WithRates(_offers.Open());

		Assert.Equal("Select the coins to offer.", ErrorOfOffer(open with { Selected = [] }));
		Assert.Equal("Enter an amount to offer.", ErrorOfOffer(open with { OfferAmount = "" }));
		Assert.Equal("Enter an amount to offer.", ErrorOfOffer(open with { OfferAmount = "0" }));
		Assert.Equal(
			"Amount exceeds the counted coins: 5.00000000 BTC offered, 3.23784587 BTC across the three largest coins from distinct origins.",
			ErrorOfOffer(open with { OfferAmount = "5" }));
		Assert.Equal("Enter a minimum fee rate.", ErrorOfOffer(open with { OfferFeeRate = "" }));
		Assert.Equal("Enter a minimum fee rate.", ErrorOfOffer(open with { OfferFeeRate = "0" }));
		Assert.Equal("Enter a sell rate.", ErrorOfOffer(open with { OfferSellRate = "" }));
		Assert.Equal("Enter a buy rate.", ErrorOfOffer(open with { OfferBuyRate = "" }));

		// What the market does not take, whatever was typed.
		Assert.Equal("The sell rate cannot be lower than the buy rate.", ErrorOfOffer(open with { OfferSellRate = "1", OfferBuyRate = "2" }));
		Assert.StartsWith("The fee rate is between", ErrorOfOffer(open with { OfferFeeRate = "0.01" }));

		// The first thing that is wrong is the one that is told.
		Assert.Equal("Select the coins to offer.", ErrorOfOffer(open with { Selected = [], OfferAmount = "", OfferFeeRate = "" }));

		// The form as it opens has no rates yet: that is what it asks for first.
		Assert.Equal("Enter a minimum fee rate.", ErrorOfOffer(_offers.Open()));
	}

	[Fact]
	public void OfferThatCanBePostedTellsItsCoinsItsAmountItsRatesAndItsPoints()
	{
		var state = WithRates(_offers.Open()) with { OfferError = "old" };

		var (draft, checkedState) = _offers.ValidateOffer(state);

		Assert.NotNull(draft);
		Assert.Null(checkedState.OfferError);
		Assert.Equal([Third, Largest, Fourth], draft.CoinIds.Order(System.StringComparer.Ordinal));
		Assert.Equal(323_784_587, draft.Amount);
		Assert.Equal((0.6m, 2.6m, 1.3m), (draft.FeeRate, draft.SellRate, draft.BuyRate));
		Assert.Equal(3, draft.MatchedInputs);
		Assert.Equal(8.44m, decimal.Round(draft.Points, 2));

		// A part of what the coins hold can be offered.
		(draft, _) = _offers.ValidateOffer(state with { OfferAmount = "2.5" });
		Assert.Equal(250_000_000, draft!.Amount);

		// A zero rate is a rate.
		(draft, _) = _offers.ValidateOffer(state with { OfferSellRate = "0", OfferBuyRate = "0" });
		Assert.NotNull(draft);
	}

	[Fact]
	public void BondIsCheckedBeforeItIsLocked()
	{
		var open = _bond.Open();

		Assert.Equal("Enter an amount to lock.", ErrorOfBond(open with { Selected = [], BondAmount = null }));
		Assert.Equal("Enter an amount to lock.", ErrorOfBond(open with { BondAmount = "" }));
		Assert.Equal("Enter an amount to lock.", ErrorOfBond(open with { BondAmount = "0" }));
		Assert.Equal(
			"Amount exceeds the selected coins: 9.00000000 BTC requested, 1.99759426 BTC selected.",
			ErrorOfBond(open with { BondAmount = "9" }));
		Assert.Equal("Enter a lock time in blocks.", ErrorOfBond(open with { BondBlocks = "" }));
		Assert.Equal("Enter a lock time in blocks.", ErrorOfBond(open with { BondBlocks = "0" }));
		Assert.Equal("Enter a fee rate for the bonding transaction.", ErrorOfBond(open with { BondFeeRate = "" }));
		Assert.Equal("Enter a fee rate for the bonding transaction.", ErrorOfBond(open with { BondFeeRate = "0" }));
	}

	/// <summary>What the question before the lock says: the amount, the lock with its length in words, and the fee.</summary>
	[Fact]
	public void BondThatCanBeLockedTellsWhatTheConfirmationSays()
	{
		// The form as it opens: the largest coin, all of it. One input and no rest: 11 + 57 + 43 virtual bytes.
		var (draft, state) = _bond.ValidateBond(_bond.Open());

		Assert.NotNull(draft);
		Assert.Null(state.BondError);
		Assert.Equal([Largest], draft.CoinIds);
		Assert.Equal(199_759_426, draft.SelectedTotal);
		Assert.Equal(199_759_426, draft.Amount);
		Assert.Equal(2016, draft.Blocks);
		Assert.Equal(1m, draft.FeeRate);

		Assert.Equal("Confirm Bond for 1.99759426 BTC", draft.Title);
		Assert.Equal("Locked for 2,016 blocks (2 weeks)", draft.LockText);
		Assert.Equal("Fee rate 1 sat/vByte (111 sats)", draft.FeeText);

		// A part of two coins. Two inputs, the bond and the rest: 11 + 2 × 57 + 2 × 43 virtual bytes.
		(draft, _) = _bond.ValidateBond(_bond.Toggle(_bond.Open(), SecondOfTheSameOrigin) with { BondAmount = "2.91270593" });

		Assert.NotNull(draft);
		Assert.Equal([SecondOfTheSameOrigin, Largest], draft.CoinIds.Order());
		Assert.Equal(320_141_989, draft.SelectedTotal);
		Assert.Equal(291_270_593, draft.Amount);
		Assert.Equal("Confirm Bond for 2.91270593 BTC", draft.Title);
		Assert.Equal("Fee rate 1 sat/vByte (211 sats)", draft.FeeText);

		// At 2.5 sat/vB the one input without a rest costs 277.5 sats.
		(draft, _) = _bond.ValidateBond(_bond.Open() with { BondBlocks = "144", BondFeeRate = "2.5" });

		Assert.NotNull(draft);
		Assert.Equal(277.5m, draft.Estimate.Fee);
		Assert.Equal("Locked for 144 blocks (1 day)", draft.LockText);
		Assert.Equal("Fee rate 2.5 sat/vByte (278 sats)", draft.FeeText);

		// The wording of a lock of one block is the one of the design.
		(draft, _) = _bond.ValidateBond(_bond.Open() with { BondBlocks = "1" });
		Assert.Equal("Locked for 1 block (0.2 hours)", draft!.LockText);
	}

	/// <summary>After an offer the next three coins are picked, and the rates stay for the next offer.</summary>
	[Fact]
	public void NextCoinsArePickedAfterAnOffer()
	{
		var state = _offers.Open() with { OfferFeeRate = "0.7", OfferSellRate = "2.6", OfferBuyRate = "1.3", OfferAmount = "1", OfferError = "old" };

		var after = new MakerDesk(MakerForm.Offers, Wallet, new HashSet<string> { Largest, Third, Fourth });
		state = after.AfterOfferPosted(state);

		Assert.Equal([SecondOfTheSameOrigin, Sixth, FifthOfTheFourthsOrigin], state.Selected.Order(System.StringComparer.Ordinal));
		Assert.Equal(("0.7", "2.6", "1.3"), (state.OfferFeeRate, state.OfferSellRate, state.OfferBuyRate));
		Assert.Null(state.OfferError);

		// 1.20382563 + 0.30929659 + 0.24766418
		Assert.Equal("1.76078640", after.GetView(state).OfferAmount);

		// An offer that is taken back gives its coins back to the list: what is picked stays picked.
		Assert.Equal(state.Selected, _offers.AfterOfferCancelled(state with { OfferError = "old" }).Selected);
		Assert.Null(_offers.AfterOfferCancelled(state with { OfferError = "old" }).OfferError);
	}

	/// <summary>
	/// After a bond was locked nothing is picked, and the form would start from its defaults. While the bond stands
	/// the list of a bond picks nothing by itself: no second bond is locked next to it.
	/// </summary>
	[Fact]
	public void NothingIsPickedForABondWhileABondStands()
	{
		MarketCoin[] wallet = [new("bond", "b", 199_759_426, 0m, IsBond: true), .. Wallet.Where(coin => coin.Id != Largest)];
		var after = new MakerDesk(MakerForm.Bond, wallet, new HashSet<string>());
		var state = after.AfterBondLocked(_bond.Open() with { BondBlocks = "5000", BondFeeRate = "3", BondError = "old" });

		Assert.True(after.HasBond);
		Assert.Empty(state.Selected);
		Assert.Equal(("2016", "1"), (state.BondBlocks, state.BondFeeRate));
		Assert.Null(state.BondError);
		Assert.Null(state.BondAmount);

		var view = after.GetView(state);

		// The bond is on top of the list, and nothing picks it.
		Assert.Equal("bond", view.Coins[0].Coin.Id);
		Assert.False(view.Coins[0].CanToggle);
		Assert.False(view.Coins[0].IsBarred);
		Assert.Same(state, after.Toggle(state, "bond"));
		Assert.Equal("", view.BondAmount);

		Assert.Empty(after.Open().Selected);
		Assert.Empty(after.SortBy(state, CoinSortKey.Points).Selected);

		// The list of offers has the bond on top as well, and offers the other coins as before.
		var offers = new MakerDesk(MakerForm.Offers, wallet, new HashSet<string>());
		var offer = offers.Open();

		Assert.True(offers.HasBond);
		Assert.Equal("bond", offers.GetView(offer).Coins[0].Coin.Id);
		Assert.False(offers.GetView(offer).Coins[0].CanToggle);
		Assert.Equal([SecondOfTheSameOrigin, Third, Fourth], offer.Selected.Order(System.StringComparer.Ordinal));
	}

	/// <summary>
	/// The wallet changes under the list. A picked coin that is gone is not picked any more: what is left stays
	/// picked, and the amount follows it.
	/// </summary>
	[Fact]
	public void SelectionFollowsTheCoinsOfTheWallet()
	{
		var state = _offers.Open() with { OfferFeeRate = "0.7", OfferAmount = "2" };
		MarketCoin[] without = [.. Wallet.Where(coin => coin.Id != Largest)];
		var later = new MakerDesk(MakerForm.Offers, without, new HashSet<string>());

		// Nothing that was picked is gone: nothing changes.
		var same = new MakerDesk(MakerForm.Offers, [.. Wallet, new MarketCoin("new", "t", 1_000, 0m)], new HashSet<string>());
		Assert.Same(state, same.Rebase(state));

		var rebased = later.Rebase(state);

		Assert.Equal([Third, Fourth], rebased.Selected.Order(System.StringComparer.Ordinal));
		Assert.Equal("1.24025161", later.GetView(rebased).OfferAmount);
		Assert.Equal("0.7", rebased.OfferFeeRate);

		// A coin that went into an offer meanwhile is not picked any more either.
		var taken = new MakerDesk(MakerForm.Offers, Wallet, new HashSet<string> { Third });
		Assert.DoesNotContain(Third, taken.Rebase(state).Selected);

		// The list of a bond: the coin that was picked is locked by now, in a bond that another list made.
		MarketCoin[] bonded = [new("bond", "b", 199_759_426, 0m, IsBond: true), .. without];
		var afterBond = new MakerDesk(MakerForm.Bond, bonded, new HashSet<string>());

		Assert.Empty(afterBond.Rebase(_bond.Open()).Selected);
	}

	[Theory]
	[InlineData("1.25", null, "1.25")]
	[InlineData(" 1,250.5 BTC", null, "1250.5")]
	[InlineData("1.2.3", null, "1.23")]
	[InlineData("0.123456789", 8, "0.12345678")]
	[InlineData("2.67", 1, "2.6")]
	[InlineData("2016 blocks", 0, "2016")]
	[InlineData("20.16", 0, "2016")]
	[InlineData("-5", null, "5")]
	[InlineData("abc", null, "")]
	public void TypedNumberKeepsItsDigitsAndOnePoint(string typed, int? maxDecimals, string expected)
	{
		Assert.Equal(expected, MakerDesk.CleanNumber(typed, maxDecimals));
	}

	private string? ErrorOfOffer(MakerDeskState state)
	{
		var (draft, checkedState) = _offers.ValidateOffer(state);

		Assert.Null(draft);
		return checkedState.OfferError;
	}

	private string? ErrorOfBond(MakerDeskState state)
	{
		var (draft, checkedState) = _bond.ValidateBond(state);

		Assert.Null(draft);
		return checkedState.BondError;
	}
}
