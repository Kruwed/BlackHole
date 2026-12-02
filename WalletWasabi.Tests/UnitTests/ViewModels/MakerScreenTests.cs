using System.Linq;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using WalletWasabi.Fluent.Models.Wallets.Market;
using WalletWasabi.Fluent.ViewModels.Wallets.Market;
using WalletWasabi.JoinMarket.OrderBook;
using WalletWasabi.Tests.UnitTests.ViewModels.TestDoubles;
using Xunit;

namespace WalletWasabi.Tests.UnitTests.ViewModels;

/// <summary>
/// The maker's side of the market for anonymity points, which is the Maker tab of the Coinjoin dialog: the coins of
/// the wallet, and the form that offers the picked ones, with a card for every offer that is posted. The market of
/// these tests is the sample market of the design: 16 coins that hold 5.82541186 BTC.
/// </summary>
/// <remarks>
/// A fidelity bond is not locked on this screen: see <see cref="BondScreenTests"/>. Nor does a strategy triangle set
/// anything here any more: the maker picks the coins and types the rates.
/// </remarks>
public class MakerScreenTests
{
	private readonly SampleMarketModel _market = new();

	[Fact]
	public void ScreenOpensWithThreeCoinsPickedAndTheRatesStillToBeTyped()
	{
		var screen = new MakerScreenViewModel(_market);

		// The list: the largest coin first.
		Assert.Equal(16, screen.Coins.Count);
		Assert.Equal("UTXO", screen.ReferenceHeader);
		Assert.True(screen.IsSortedByAmount);
		Assert.False(screen.IsSortedByPoints);

		var first = screen.Coins[0];
		Assert.Equal(("62a5f470…4a64e5:2", "4", "1.99759426"), (first.Reference, first.Points, first.Amount));

		// The second largest coin comes from the transaction of the largest, and is passed over.
		Assert.Equal([true, false, true, true, false], screen.Coins.Take(5).Select(row => row.IsSelected));
		Assert.All(screen.Coins, row => Assert.True(row.CanToggle));
		Assert.All(screen.Coins, row => Assert.True(row.IsFree));
		Assert.True(screen.IsSomeSelected);

		// The form: what the three coins hold, and no rate yet.
		Assert.Equal("3.23784587", screen.OfferAmount);
		Assert.Equal(("", "", ""), (screen.OfferFeeRate, screen.OfferSellRate, screen.OfferBuyRate));
		Assert.Equal("Offer 8.4 AP", screen.OfferButtonText);
		Assert.True(screen.IsSellRateEnabled);
		Assert.Null(screen.SellRateNote);
		Assert.False(screen.HasOfferError);
		Assert.Empty(screen.Offers);
		Assert.True(screen.IsSample);
	}

	/// <summary>
	/// Above the form, where the tabs Lock Coins and List Offers were, there are two buttons. What they do is still to
	/// be designed: until then they cannot be pressed, and say so.
	/// </summary>
	[Fact]
	public void TwoButtonsHoldTheirPlaceAboveTheForm()
	{
		Assert.Equal("Generate AP", MakerScreenViewModel.GenerateApLabel);
		Assert.Equal("Generate sats", MakerScreenViewModel.GenerateSatsLabel);
		Assert.Equal("Not available yet.", MakerScreenViewModel.GenerateHint);

		Assert.False(new MakerScreenViewModel(_market).CanGenerate);
	}

	/// <summary>A row that is ticked stays the row that it was: the list is not made again.</summary>
	[Fact]
	public void TickingACoinKeepsTheListAndMovesTheAmount()
	{
		var screen = new MakerScreenViewModel(_market);
		var rows = screen.Coins;
		var second = rows[1];

		screen.ToggleCommand.Execute(second.Id);

		Assert.Same(rows, screen.Coins);
		Assert.True(second.IsSelected);

		// It comes from the transaction of a larger picked coin: red, and it does not count.
		Assert.True(second.IsSharedOrigin);
		Assert.False(second.IsExtra);
		Assert.False(second.HasNoPoints);
		Assert.Equal("3.23784587", screen.OfferAmount);

		screen.ToggleCommand.Execute(rows[0].Id);

		Assert.False(rows[0].IsSelected);
		Assert.False(second.IsSharedOrigin);
		Assert.Equal("2.44407724", screen.OfferAmount);
	}

	[Fact]
	public void BoxInTheHeadOfTheListHasThreeStates()
	{
		var screen = new MakerScreenViewModel(_market);

		Assert.True(screen.IsSomeSelected);
		Assert.True(screen.IsAnySelected);
		Assert.False(screen.IsAllSelected);

		screen.ToggleAllCommand.Execute(null);
		Assert.True(screen.IsAllSelected);
		Assert.False(screen.IsSomeSelected);
		Assert.All(screen.Coins, row => Assert.True(row.IsSelected));

		// Beyond the first three, a private coin is orange: it only adds an input to pay for.
		Assert.Contains(screen.Coins, row => row.IsExtra);

		screen.ToggleAllCommand.Execute(null);
		Assert.False(screen.IsAnySelected);
		Assert.All(screen.Coins, row => Assert.False(row.IsSelected));
		Assert.Equal("", screen.OfferAmount);
	}

	[Fact]
	public void HeadsOfTheListSortItAndSwitchBetweenOutputsAndAddresses()
	{
		var screen = new MakerScreenViewModel(_market);

		screen.SortByPointsCommand.Execute(null);

		Assert.True(screen.IsSortedByPoints);
		Assert.False(screen.IsSortAscending);
		Assert.Equal("22", screen.Coins[0].Points);

		// The coins are picked anew along the list: the three of the most points.
		Assert.Equal([true, true, true, false], screen.Coins.Take(4).Select(row => row.IsSelected));

		screen.SortByPointsCommand.Execute(null);
		Assert.True(screen.IsSortAscending);
		Assert.Equal("1", screen.Coins[0].Points);

		screen.SortByAmountCommand.Execute(null);
		Assert.True(screen.IsSortedByAmount);
		Assert.Equal("1.99759426", screen.Coins[0].Amount);

		var rows = screen.Coins;
		screen.ToggleAddressesCommand.Execute(null);

		Assert.Equal("Address", screen.ReferenceHeader);
		Assert.Same(rows, screen.Coins);
		Assert.StartsWith("bc1", screen.Coins[0].Reference);
		Assert.Contains("…", screen.Coins[0].Reference);

		screen.ToggleAddressesCommand.Execute(null);
		Assert.Equal("62a5f470…4a64e5:2", screen.Coins[0].Reference);
	}

	/// <summary>What is typed into a box of the form is taken as a number: digits, and one point where the number can have one.</summary>
	[Fact]
	public void FormTakesNumbers()
	{
		var screen = new MakerScreenViewModel(_market);

		screen.OfferFeeRate = "0.7 sat";
		Assert.Equal("0.7", screen.OfferFeeRate);

		screen.OfferSellRate = "3.19";
		Assert.Equal("3.1", screen.OfferSellRate);

		screen.OfferBuyRate = "x";
		Assert.Equal("", screen.OfferBuyRate);

		screen.OfferBuyRate = "1.25";
		Assert.Equal("1.2", screen.OfferBuyRate);

		screen.OfferAmount = "1.123456789";
		Assert.Equal("1.12345678", screen.OfferAmount);
	}

	/// <summary>Every message of the form of an offer, as the design words them.</summary>
	[Fact]
	public async Task OfferThatCannotBePostedSaysWhyAsync()
	{
		var screen = new MakerScreenViewModel(_market);

		screen.OfferAmount = "";
		await screen.PostOfferAsync();
		Assert.Equal("Enter an amount to offer.", screen.OfferError);
		Assert.True(screen.HasOfferError);

		// Typing takes the message away.
		screen.OfferAmount = "5";
		Assert.False(screen.HasOfferError);

		await screen.PostOfferAsync();
		Assert.Equal(
			"Amount exceeds the counted coins: 5.00000000 BTC offered, 3.23784587 BTC across the three largest coins from distinct origins.",
			screen.OfferError);

		// The rates are not filled in by anything: the form asks for them one after the other.
		screen.OfferAmount = "1";
		await screen.PostOfferAsync();
		Assert.Equal("Enter a minimum fee rate.", screen.OfferError);

		screen.OfferFeeRate = "1";
		await screen.PostOfferAsync();
		Assert.Equal("Enter a sell rate.", screen.OfferError);

		screen.OfferSellRate = "2";
		await screen.PostOfferAsync();
		Assert.Equal("Enter a buy rate.", screen.OfferError);

		screen.OfferBuyRate = "3";
		await screen.PostOfferAsync();
		Assert.Equal("The sell rate cannot be lower than the buy rate.", screen.OfferError);

		screen.ToggleAllCommand.Execute(null);
		screen.ToggleAllCommand.Execute(null);
		await screen.PostOfferAsync();
		Assert.Equal("Select the coins to offer.", screen.OfferError);

		Assert.Empty(screen.Offers);
		Assert.Empty(_market.Offers);
	}

	/// <summary>
	/// A posted offer is listed under the form with what it tells, its coins cannot be picked again, the next three
	/// coins are picked, and the rates stay for the next offer. Cancel takes it back.
	/// </summary>
	[Fact]
	public async Task OfferIsPostedListedAndTakenBackAsync()
	{
		var screen = new MakerScreenViewModel(_market);
		screen.OfferFeeRate = "0.7";
		screen.OfferSellRate = "2.6";
		screen.OfferBuyRate = "1.3";
		screen.OfferAmount = "2.5";

		await screen.PostOfferAsync();

		Assert.False(screen.HasOfferError);
		Assert.False(screen.IsBusy);

		var card = Assert.Single(screen.Offers);
		Assert.Matches("^[a-z]+-[a-z]+$", card.Alias);
		Assert.Equal("active", card.Status);
		Assert.False(card.HasProblem);
		Assert.Equal("3 Matched", card.Coins);
		Assert.Equal(("2.50000000", "3.23784587"), (card.Amount, card.Total));
		Assert.Equal("8.4", card.Points);
		Assert.Equal(("0.7 sat/vB", "1.3 sats / AP", "2.6 sats / AP", "1.3 sats / AP"), (card.FeeRate, card.Spread, card.SellRate, card.BuyRate));

		// The coins of the offer are taken, and the next three of different origins are picked.
		var rows = screen.Coins.ToDictionary(row => row.Id);
		Assert.All(new[] { "13", "10", "2" }, id => Assert.True(rows[id].IsTaken));
		Assert.All(new[] { "13", "10", "2" }, id => Assert.False(rows[id].CanToggle));
		Assert.Equal(["1", "3", "9"], screen.Coins.Where(row => row.IsSelected).Select(row => row.Id).Order());

		// The rates stay, and the amount is what the newly picked coins hold: 1.20382563 + 0.30929659 + 0.24766418.
		Assert.Equal(("0.7", "2.6", "1.3"), (screen.OfferFeeRate, screen.OfferSellRate, screen.OfferBuyRate));
		Assert.Equal("1.76078640", screen.OfferAmount);

		// A second offer next to the first.
		await screen.PostOfferAsync();
		Assert.Equal(2, screen.Offers.Count);
		Assert.NotEqual(screen.Offers[0].Alias, screen.Offers[1].Alias);

		// Taken back: its coins can be picked again.
		await screen.CancelOfferAsync(card.Id);

		Assert.Single(screen.Offers);
		rows = screen.Coins.ToDictionary(row => row.Id);
		Assert.All(new[] { "13", "10", "2" }, id => Assert.False(rows[id].IsTaken));
		Assert.All(new[] { "1", "3", "9" }, id => Assert.True(rows[id].IsTaken));
	}

	[Fact]
	public async Task OfferThatTheMarketDoesNotTakeSaysWhatTheMarketSaidAsync()
	{
		var market = new RefusingMarket();
		var screen = new MakerScreenViewModel(market);
		screen.OfferFeeRate = "0.6";
		screen.OfferSellRate = "2.6";
		screen.OfferBuyRate = "1.3";

		await screen.PostOfferAsync();

		Assert.Equal("The offer was not posted. No Nostr relay took it: relay.example: refused", screen.OfferError);
		Assert.Empty(screen.Offers);
		Assert.False(screen.IsBusy);

		// The picked coins and the form are what they were.
		Assert.Equal(3, screen.Coins.Count(row => row.IsSelected));
		Assert.Equal("3.23784587", screen.OfferAmount);
		Assert.Equal("0.6", screen.OfferFeeRate);
	}

	/// <summary>
	/// A wallet whose coins have no anonymity points can offer them all the same. Such an offer has no points to sell:
	/// it lists a sell rate of 0, and the box of the sell rate is not the maker's to fill.
	/// </summary>
	[Fact]
	public async Task OfferOfCoinsWithoutPointsListsASellRateOfZeroAsync()
	{
		var market = new PlainWalletMarket();
		var screen = new MakerScreenViewModel(market);

		// The three coins are picked, with points or without, and the ones without are yellow. None is greyed out.
		Assert.Equal(["x", "y", "z"], screen.Coins.Select(row => row.Id));
		Assert.All(screen.Coins, row => Assert.True(row.CanToggle));
		Assert.All(screen.Coins, row => Assert.False(row.IsBarred));
		Assert.All(screen.Coins, row => Assert.True(row.IsSelected));
		Assert.Equal([true, true, false], screen.Coins.Select(row => row.HasNoPoints));

		// (0 × 0.5 + 0 × 0.3 + 2 × 0.1) ÷ 0.9 = 0.22
		Assert.Equal("Offer 0.2 AP", screen.OfferButtonText);
		Assert.Equal("0.90000000", screen.OfferAmount);
		Assert.True(screen.IsSellRateEnabled);
		Assert.Null(screen.SellRateNote);

		screen.OfferFeeRate = "0.6";
		screen.OfferSellRate = "2.6";
		screen.OfferBuyRate = "1.3";

		// Without the coin that has points, the offer has none to sell.
		screen.ToggleCommand.Execute("z");

		Assert.Equal("Offer 0.0 AP", screen.OfferButtonText);
		Assert.Equal("0.80000000", screen.OfferAmount);
		Assert.Equal("0", screen.OfferSellRate);
		Assert.False(screen.IsSellRateEnabled);
		Assert.Equal("The picked coins have no anonymity points to sell, so the offer lists a sell rate of 0.", screen.SellRateNote);

		// What is typed into the box is not taken.
		screen.OfferSellRate = "5";
		Assert.Equal("0", screen.OfferSellRate);

		// With the coin that has points again, the sell rate is what it was.
		screen.ToggleCommand.Execute("z");
		Assert.True(screen.IsSellRateEnabled);
		Assert.Equal("2.6", screen.OfferSellRate);

		screen.ToggleCommand.Execute("z");
		await screen.PostOfferAsync();

		Assert.False(screen.HasOfferError);

		var draft = Assert.Single(market.Posted);
		Assert.Equal(["x", "y"], draft.CoinIds.Order());
		Assert.Equal(80_000_000, draft.Amount);
		Assert.Equal(0m, draft.Points);
		Assert.Equal(0m, draft.SellRate);
		Assert.Equal((0.6m, 1.3m), (draft.FeeRate, draft.BuyRate));
		Assert.Equal(2, draft.MatchedInputs);
	}

	/// <summary>The screen follows the market: what another part of the application does with the coins shows without being asked for.</summary>
	[Fact]
	public async Task ScreenFollowsTheMarketAsync()
	{
		using var disposables = new CompositeDisposable();
		var screen = new MakerScreenViewModel(_market);
		screen.Activate(disposables);

		// The rates are typed, so the screen is the user's from here on.
		screen.OfferFeeRate = "0.9";

		// An offer that was not posted from this screen.
		var other = new MakerScreenViewModel(_market);
		other.OfferFeeRate = "0.6";
		other.OfferSellRate = "2.6";
		other.OfferBuyRate = "1.3";
		await other.PostOfferAsync();

		Assert.Single(screen.Offers);
		Assert.True(screen.Coins.Single(row => row.Id == "13").IsTaken);

		// The coins that this screen had picked went into that offer. Nothing picks others in their place.
		Assert.DoesNotContain(screen.Coins, row => row.IsSelected);
		Assert.Equal("", screen.OfferAmount);
		Assert.Equal("0.9", screen.OfferFeeRate);

		// A coin that the wallet locks in a bond meanwhile is on top of the list, with a padlock in place of a tick.
		var bondPage = new BondScreenViewModel(_market, _ => Task.FromResult(true), () => Task.FromResult(true));
		await bondPage.LockBondAsync();

		var bond = screen.Coins[0];
		Assert.True(bond.IsBond);
		Assert.False(bond.CanToggle);
		Assert.Equal("2,016", bond.LockText);
	}

	/// <summary>
	/// The screen of a wallet is made when the wallet is opened, before the wallet has told its coins. As long as
	/// nothing was set on it, it opens anew with the coins that there are when it shows, and when more arrive.
	/// </summary>
	[Fact]
	public void ScreenThatWasMadeBeforeTheWalletToldItsCoinsOpensWithThem()
	{
		var market = new LateWalletMarket();
		var screen = new MakerScreenViewModel(market);

		Assert.Empty(screen.Coins);
		Assert.Equal("", screen.OfferAmount);
		Assert.False(screen.IsSample);

		market.Tell(
			book: true,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("q", "second", 20_000_000, 0m));

		using var disposables = new CompositeDisposable();
		screen.Activate(disposables);

		// Both coins are picked, with points or without: (3 × 0.5 + 0 × 0.2) ÷ 0.7 = 2.14
		Assert.Equal([("p", true, true), ("q", true, true)], screen.Coins.Select(row => (row.Id, row.IsSelected, row.CanToggle)));
		Assert.Equal("0.70000000", screen.OfferAmount);
		Assert.Equal("Offer 2.1 AP", screen.OfferButtonText);

		// The book proposes no rates: they are the maker's to type.
		Assert.Equal(("", "", ""), (screen.OfferFeeRate, screen.OfferSellRate, screen.OfferBuyRate));

		// A coin that arrives while the screen shows is picked with the others.
		market.Tell(
			book: true,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("q", "second", 20_000_000, 0m),
			new MarketCoin("r", "third", 30_000_000, 1m));

		Assert.Equal("1.00000000", screen.OfferAmount);
		Assert.All(screen.Coins, row => Assert.True(row.IsSelected));
	}

	/// <summary>What the user set on the screen is theirs: the wallet and the relays may tell what they like, it stays.</summary>
	[Fact]
	public void ScreenThatTheUserSetStaysAsTheySetIt()
	{
		var market = new LateWalletMarket();
		var screen = new MakerScreenViewModel(market);

		market.Tell(
			book: false,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("r", "third", 30_000_000, 1m));

		using var disposables = new CompositeDisposable();
		screen.Activate(disposables);

		Assert.Equal("0.80000000", screen.OfferAmount);

		// One coin less, and a rate of the user's own.
		screen.ToggleCommand.Execute("p");
		screen.OfferFeeRate = "4";

		Assert.Equal("0.30000000", screen.OfferAmount);

		// Another coin arrives, and the book: neither picks coins anew, nor sets the amount or the rate back.
		market.Tell(
			book: true,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("r", "third", 30_000_000, 1m),
			new MarketCoin("s", "fourth", 90_000_000, 2m));

		Assert.Equal(("0.30000000", "4"), (screen.OfferAmount, screen.OfferFeeRate));
		Assert.Equal(["r"], screen.Coins.Where(row => row.IsSelected).Select(row => row.Id));
		Assert.Equal(3, screen.Coins.Count);
	}
}
