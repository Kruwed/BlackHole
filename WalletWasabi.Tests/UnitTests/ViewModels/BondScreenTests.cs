using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using WalletWasabi.Fluent.Models.Wallets.Market;
using WalletWasabi.Fluent.ViewModels.Settings;
using WalletWasabi.Fluent.ViewModels.Wallets.Market;
using WalletWasabi.JoinMarket.OrderBook;
using WalletWasabi.JoinMarket.Sample;
using WalletWasabi.Tests.UnitTests.ViewModels.TestDoubles;
using Xunit;

namespace WalletWasabi.Tests.UnitTests.ViewModels;

/// <summary>
/// The page that "Create a Bond" of the settings opens, which is the only place where coins of the wallet are locked
/// in a fidelity bond: the coins of the wallet, and the form that locks the picked ones, or the bond while the wallet
/// has one. The market of these tests is the sample market of the design: 16 coins that hold 5.82541186 BTC.
/// </summary>
public class BondScreenTests
{
	private readonly SampleMarketModel _market = new();
	private readonly List<BondQuote> _questions = [];
	private bool _confirms = true;

	[Fact]
	public void PageIsCalledLikeTheBoxThatOpensIt()
	{
		Assert.Equal("Create a Bond", CreateBondViewModel.PageTitle);
		Assert.Equal("Create a Bond", MarketViewModel.BondTitle);
		Assert.Equal("Tick the coins to lock in the list. Only coins with at least one anonymity point can be locked.", CreateBondViewModel.PageCaption);
	}

	/// <summary>The page opens with the largest coin picked, all of it for two weeks at 1 sat/vB, and nothing locked yet.</summary>
	[Fact]
	public void PageOpensWithTheLargestCoinPickedAndTheFormOfABond()
	{
		var screen = CreateScreen();

		Assert.False(screen.HasBond);
		Assert.Empty(screen.Bonds);
		Assert.Equal(("1.99759426", "2016", "1"), (screen.BondAmount, screen.BondBlocks, screen.BondFeeRate));
		Assert.False(screen.HasBondError);

		// The list: the largest coin first, and only that one picked.
		Assert.Equal(16, screen.Coins.Count);
		Assert.Equal("UTXO", screen.ReferenceHeader);
		Assert.True(screen.IsSortedByAmount);

		var first = screen.Coins[0];
		Assert.Equal(("62a5f470…4a64e5:2", "4", "1.99759426"), (first.Reference, first.Points, first.Amount));
		Assert.Equal([true, false, false], screen.Coins.Take(3).Select(row => row.IsSelected));
		Assert.All(screen.Coins, row => Assert.True(row.CanToggle));
		Assert.True(screen.IsSomeSelected);
	}

	/// <summary>The amount is what the picked coins hold, until another one is typed.</summary>
	[Fact]
	public void TickingACoinMovesTheAmount()
	{
		var screen = CreateScreen();
		var rows = screen.Coins;

		screen.ToggleCommand.Execute(rows[1].Id);

		Assert.Same(rows, screen.Coins);
		Assert.Equal("3.20141989", screen.BondAmount);

		// Every picked coin goes into the bond: none is marked as one that does not count.
		Assert.All(screen.Coins, row => Assert.False(row.IsSharedOrigin || row.IsExtra || row.HasNoPoints));

		screen.BondAmount = "2.5";
		Assert.Equal("2.5", screen.BondAmount);

		screen.ToggleCommand.Execute(rows[2].Id);
		Assert.Equal("3.94398315", screen.BondAmount);

		screen.ToggleAllCommand.Execute(null);
		Assert.True(screen.IsAllSelected);
		Assert.Equal("5.82541186", screen.BondAmount);

		screen.ToggleAllCommand.Execute(null);
		Assert.False(screen.IsAnySelected);
		Assert.Equal("", screen.BondAmount);
	}

	[Fact]
	public void HeadsOfTheListSortItAndPickTheFirstCoinAnew()
	{
		var screen = CreateScreen();

		screen.SortByPointsCommand.Execute(null);

		Assert.True(screen.IsSortedByPoints);
		Assert.Equal("22", screen.Coins[0].Points);
		Assert.Equal([true, false, false], screen.Coins.Take(3).Select(row => row.IsSelected));
		Assert.Equal("0.74256326", screen.BondAmount);

		screen.ToggleAddressesCommand.Execute(null);
		Assert.Equal("Address", screen.ReferenceHeader);
		Assert.StartsWith("bc1", screen.Coins[0].Reference);
	}

	/// <summary>What is typed into a box of the form is taken as a number: digits, and one point where the number can have one.</summary>
	[Fact]
	public void FormTakesNumbers()
	{
		var screen = CreateScreen();

		screen.BondBlocks = "4,320.5";
		Assert.Equal("43205", screen.BondBlocks);

		screen.BondFeeRate = "2.5 sat";
		Assert.Equal("2.5", screen.BondFeeRate);

		screen.BondAmount = "1.123456789";
		Assert.Equal("1.12345678", screen.BondAmount);
	}

	/// <summary>Every message of the form of a bond, as the design words them.</summary>
	[Fact]
	public async Task BondThatCannotBeLockedSaysWhyAsync()
	{
		var screen = CreateScreen();

		screen.BondAmount = "";
		await screen.LockBondAsync();
		Assert.Equal("Enter an amount to lock.", screen.BondError);
		Assert.True(screen.HasBondError);

		// Typing takes the message away.
		screen.BondAmount = "9";
		Assert.False(screen.HasBondError);
		await screen.LockBondAsync();
		Assert.Equal("Amount exceeds the selected coins: 9.00000000 BTC requested, 1.99759426 BTC selected.", screen.BondError);

		screen.BondAmount = "1";
		screen.BondBlocks = "";
		await screen.LockBondAsync();
		Assert.Equal("Enter a lock time in blocks.", screen.BondError);

		screen.BondBlocks = "2016";
		screen.BondFeeRate = "";
		await screen.LockBondAsync();
		Assert.Equal("Enter a fee rate for the bonding transaction.", screen.BondError);

		// Nothing was asked, and nothing was locked.
		Assert.Empty(_questions);
		Assert.Empty(screen.Bonds);
		Assert.False(screen.HasBond);
	}

	/// <summary>Before coins are locked a question states the amount, the lock and the fee. Without a yes nothing is locked.</summary>
	[Fact]
	public async Task BondIsNotLockedWithoutAYesAsync()
	{
		var screen = CreateScreen();
		_confirms = false;

		await screen.LockBondAsync();

		// One coin, all of it: one input and no rest, 11 + 57 + 43 virtual bytes.
		var question = Assert.Single(_questions);
		Assert.Equal("Confirm Bond for 1.99759426 BTC", question.Title);
		Assert.Equal("Locked for 2,016 blocks (2 weeks)", question.LockText);
		Assert.Equal("Fee rate 1 sat/vByte (111 sats)", question.FeeText);

		Assert.False(screen.HasBond);
		Assert.False(screen.HasBondError);
		Assert.False(screen.IsBusy);
		Assert.Equal(16, screen.Coins.Count);
		Assert.Equal("1.99759426", screen.BondAmount);
	}

	/// <summary>
	/// Once a bond exists, the page tells about it in place of the form: its amount, its lock, and where it stands among
	/// the bonds of the book. The bond is on top of the list with a padlock, and nothing is picked next to it.
	/// </summary>
	[Fact]
	public async Task BondIsLockedAndToldAsync()
	{
		var screen = CreateScreen();

		// A part of the two largest coins.
		screen.ToggleCommand.Execute("1");
		screen.BondAmount = "2.91270593";

		await screen.LockBondAsync();

		var question = Assert.Single(_questions);
		Assert.Equal("Confirm Bond for 2.91270593 BTC", question.Title);
		Assert.Equal("Fee rate 1 sat/vByte (211 sats)", question.FeeText);

		Assert.True(screen.HasBond);
		Assert.False(screen.HasBondError);
		Assert.False(screen.IsBusy);

		var card = Assert.Single(screen.Bonds);
		var standing = BondFigures.GetStanding(291_270_593, SampleMarket.Makers);
		Assert.Equal("2.91270593 BTC", card.Amount);
		Assert.Equal("2,016 blocks", card.LockedFor);
		Assert.Equal("2,016 blocks left", card.UnlockTime);
		Assert.Equal($"{standing.Rank} of 217", card.Rank);
		Assert.Equal($"Top {standing.TopPercent}%", card.Percentile);
		Assert.InRange(standing.Rank, 1, 19);
		Assert.False(card.CanRedeem);
		Assert.False(card.HasStatus);

		// The bond on top of the list, with a padlock and the blocks that it is still locked for in place of a tick.
		var bond = screen.Coins[0];
		Assert.True(bond.IsBond);
		Assert.False(bond.IsFree);
		Assert.False(bond.CanToggle);
		Assert.Equal("2,016", bond.LockText);
		Assert.Equal("2.91270593", bond.Amount);

		// The two coins went into the bond, and what was left of them came back.
		Assert.DoesNotContain(screen.Coins, row => row.Id is "13" or "1");
		Assert.Contains(screen.Coins, row => row.Amount == "0.28871185");

		// Nothing is picked while the bond stands, and the form of the next bond would start from its defaults.
		Assert.DoesNotContain(screen.Coins, row => row.IsSelected);
		Assert.Equal(("", "2016", "1"), (screen.BondAmount, screen.BondBlocks, screen.BondFeeRate));

		// The offers of the wallet show the bond in the book.
		Assert.Equal(291_270_593, _market.OwnBond);
	}

	[Fact]
	public async Task BondThatTheWalletCouldNotLockSaysWhyAndGivingUpSaysNothingAsync()
	{
		var market = new RefusingMarket();
		var screen = new BondScreenViewModel(market, _ => Task.FromResult(true), () => Task.FromResult(true));

		await screen.LockBondAsync();
		Assert.Equal("The bond was not locked. Not enough coins.", screen.BondError);
		Assert.False(screen.HasBond);

		// The user gave the password dialog up: that is no error to tell.
		market.LockAnswer = "";
		await screen.LockBondAsync();
		Assert.False(screen.HasBondError);

		// The wallet could not even tell what the bond would cost.
		market.QuoteError = "The Bitcoin node does not answer.";
		await screen.LockBondAsync();
		Assert.Equal("The Bitcoin node does not answer.", screen.BondError);
		Assert.False(screen.IsBusy);

		// The form is what it was.
		Assert.Equal("1.99759426", screen.BondAmount);
	}

	/// <summary>A bond that has unlocked is paid back from its card: the page hands it to the wallet.</summary>
	[Fact]
	public void BondIsHandedToTheWalletToBePaidBack()
	{
		var market = new RefusingMarket();
		var screen = new BondScreenViewModel(market, _ => Task.FromResult(true), () => Task.FromResult(true));
		var bond = new MarketBondInfo("bond:1", 50_000_000, LockedFor: 2016, BlocksLeft: 0, CanRedeem: true, Status: "Unlocked: the coins can be redeemed");

		var card = new BondCardViewModel(bond, BondFigures.GetStanding(bond.Amount, market.Book), screen.RedeemCommand);

		Assert.True(card.CanRedeem);
		Assert.Equal("0 blocks left", card.UnlockTime);
		Assert.Equal("Unlocked: the coins can be redeemed", card.Status);

		card.RedeemCommand.Execute(card.Bond);

		Assert.Same(bond, Assert.Single(market.Redeemed));
	}

	/// <summary>Only coins with at least one anonymity point can be locked: the others are greyed out and cannot be ticked.</summary>
	[Fact]
	public async Task CoinsWithoutAPointCannotBeLockedAsync()
	{
		var market = new PlainWalletMarket();
		var screen = new BondScreenViewModel(market, _ => Task.FromResult(true), () => Task.FromResult(true));

		Assert.Equal(["x", "y", "z"], screen.Coins.Select(row => row.Id));
		Assert.Equal([false, false, true], screen.Coins.Select(row => row.CanToggle));
		Assert.Equal([true, true, false], screen.Coins.Select(row => row.IsBarred));

		// The one coin with points is picked, the smallest of the three.
		Assert.Equal([false, false, true], screen.Coins.Select(row => row.IsSelected));
		Assert.Equal("0.10000000", screen.BondAmount);

		screen.ToggleCommand.Execute("x");
		Assert.False(screen.Coins[0].IsSelected);

		screen.ToggleAllCommand.Execute(null);
		screen.ToggleAllCommand.Execute(null);
		Assert.Equal([false, false, true], screen.Coins.Select(row => row.IsSelected));

		// With nothing picked there is nothing to lock.
		screen.ToggleCommand.Execute("z");
		await screen.LockBondAsync();
		Assert.Equal("Enter an amount to lock.", screen.BondError);
	}

	/// <summary>
	/// The page of a wallet is made when the wallet is opened, before the wallet has told its coins. As long as nothing
	/// was set on it, it opens anew with the coins that there are when it shows: the largest private coin is picked.
	/// </summary>
	[Fact]
	public void PageThatWasMadeBeforeTheWalletToldItsCoinsOpensWithThem()
	{
		var market = new LateWalletMarket();
		var screen = new BondScreenViewModel(market, _ => Task.FromResult(true), () => Task.FromResult(true));

		Assert.Empty(screen.Coins);
		Assert.Equal("", screen.BondAmount);

		market.Tell(
			book: true,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("q", "second", 20_000_000, 0m));

		using var disposables = new CompositeDisposable();
		screen.Activate(disposables);

		Assert.Equal(("0.50000000", "2016", "1"), (screen.BondAmount, screen.BondBlocks, screen.BondFeeRate));
		Assert.Equal([("p", true, true), ("q", false, false)], screen.Coins.Select(row => (row.Id, row.IsSelected, row.CanToggle)));
		Assert.False(screen.HasBondError);

		// A larger private coin that arrives while the page shows is the one that is picked.
		market.Tell(
			book: true,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("q", "second", 20_000_000, 0m),
			new MarketCoin("s", "third", 90_000_000, 2m));

		Assert.Equal("0.90000000", screen.BondAmount);
		Assert.Equal(["s"], screen.Coins.Where(row => row.IsSelected).Select(row => row.Id));
	}

	/// <summary>What the user set on the page is theirs: the wallet may tell what it likes, it stays.</summary>
	[Fact]
	public void PageThatTheUserSetStaysAsTheySetIt()
	{
		var market = new LateWalletMarket();
		var screen = new BondScreenViewModel(market, _ => Task.FromResult(true), () => Task.FromResult(true));

		market.Tell(
			book: false,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("r", "third", 30_000_000, 1m));

		using var disposables = new CompositeDisposable();
		screen.Activate(disposables);

		Assert.Equal("0.50000000", screen.BondAmount);

		// The other coin instead, and a lock time of the user's own.
		screen.ToggleCommand.Execute("p");
		screen.ToggleCommand.Execute("r");
		screen.BondBlocks = "4032";

		Assert.Equal("0.30000000", screen.BondAmount);

		market.Tell(
			book: true,
			new MarketCoin("p", "first", 50_000_000, 3m),
			new MarketCoin("r", "third", 30_000_000, 1m),
			new MarketCoin("s", "fourth", 90_000_000, 2m));

		Assert.Equal(("0.30000000", "4032"), (screen.BondAmount, screen.BondBlocks));
		Assert.Equal(["r"], screen.Coins.Where(row => row.IsSelected).Select(row => row.Id));
		Assert.Equal(3, screen.Coins.Count);
	}

	/// <summary>The page follows the wallet: a bond that was locked while it shows is told without being asked for.</summary>
	[Fact]
	public async Task PageFollowsTheWalletAsync()
	{
		using var disposables = new CompositeDisposable();
		var screen = CreateScreen();
		screen.Activate(disposables);

		var other = CreateScreen();
		await other.LockBondAsync();

		Assert.True(screen.HasBond);
		Assert.Equal("1.99759426 BTC", Assert.Single(screen.Bonds).Amount);
		Assert.True(screen.Coins[0].IsBond);
		Assert.DoesNotContain(screen.Coins, row => row.IsSelected);
	}

	private BondScreenViewModel CreateScreen() =>
		new(
			_market,
			quote =>
			{
				_questions.Add(quote);
				return Task.FromResult(_confirms);
			},
			() => Task.FromResult(true));
}
