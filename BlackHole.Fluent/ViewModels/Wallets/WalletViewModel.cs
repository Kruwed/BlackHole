using System.Collections.Generic;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using NBitcoin;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Transactions;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Fluent.ViewModels.Wallets.Coins;
using BlackHole.Fluent.ViewModels.Wallets.Home.History;
using BlackHole.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets;

[AppLifetime]
public partial class WalletViewModel : RoutableViewModel, IWalletViewModel
{

	[AutoNotify(SetterModifier = AccessModifier.Protected)] private bool _isCoinJoining;

	[AutoNotify(SetterModifier = AccessModifier.Protected)] private bool _isLoading;
	[AutoNotify] private bool _isPointerOver;
	[AutoNotify] private bool _isSelected;
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _isSendButtonVisible;
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _isCoinjoinButtonVisible;

	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _isWalletBalanceZero;

	/// <summary>The tab that is shown: History (0), Coins (1) or Market (2).</summary>
	[AutoNotify] private int _selectedTab;

	public const int HistoryTab = 0;
	public const int CoinsTab = 1;

	private static readonly TimeSpan CoinjoinBoxLingerTime = TimeSpan.FromSeconds(15);

	private string _title = "";
	[AutoNotify(SetterModifier = AccessModifier.Protected)] private bool _loaded;

	public WalletViewModel(UiContext uiContext, IWalletModel walletModel, Wallet wallet) : base(uiContext)
	{
		WalletModel = walletModel;
		Wallet = wallet;

		History = new HistoryViewModel(UiContext, WalletModel);

		walletModel.HasBalance
			.Select(x => !x)
			.BindTo(this, x => x.IsWalletBalanceZero);

		walletModel.IsCoinjoinRunning
			.BindTo(this, x => x.IsCoinJoining);

		this.WhenAnyValue(x => x.IsWalletBalanceZero)
			.Subscribe(_ =>
			{
				IsSendButtonVisible = !IsWalletBalanceZero && !WalletModel.IsWatchOnlyWallet;
				IsCoinjoinButtonVisible = IsSendButtonVisible && WalletModel.IsCoinJoinEnabled;
			});

		// A new address is generated right away: every address is handed out only once.
		ReceiveCommand = ReactiveCommand.Create(() => Navigate().To().ReceiveAddress(WalletModel, WalletModel.Addresses.NextReceiveAddress(), isNewAddress: true));

		// Coins that are being coinjoined cannot be selected.
		CoinList = new CoinListViewModel(uiContext, WalletModel.Coins, new List<CoinModel>(), allowCoinjoiningCoinSelection: false, allowSelection: true);

		// Coins are never selected automatically: the coins the user checked on the Coins tab are the ones that are spent.
		// Sending and coinjoining need coins, so their buttons are greyed out until a coin is checked.
		var isAnyCoinSelected = CoinList.Selection
			.ToObservableChangeSet()
			.ToCollection()
			.Select(coins => coins.Count > 0)
			.StartWith(false)
			.DistinctUntilChanged()
			.ObserveOn(RxApp.MainThreadScheduler);

		SendCommand = ReactiveCommand.Create(() =>
		{
			var coins = CoinList.Selection.GetSmartCoins().ToList();

			if (coins.Count == 0)
			{
				// Nothing to spend yet, so the user is taken to where the coins are selected.
				SelectedTab = CoinsTab;
				return;
			}

			Navigate().To().Send(WalletModel, new SendFlowModel(Wallet, WalletModel, coins, UiContext.Services));
		},
		isAnyCoinSelected);

		SelectionSummary = CoinList.Selection
			.ToObservableChangeSet()
			.ToCollection()
			.Select(coins => coins.Count == 0 ? "" : $"{coins.Count} selected")
			.StartWith("")
			.ObserveOn(RxApp.MainThreadScheduler);

		SelectedAmount = CoinList.Selection
			.ToObservableChangeSet()
			.ToCollection()
			.Select(Amount? (coins) => coins.Count == 0 ? null : Amount.Create(coins.TotalAmount()))
			.StartWith((Amount?)null)
			.ObserveOn(RxApp.MainThreadScheduler);

		CoinCountSummary = CoinList.CoinItems
			.ToObservableChangeSet()
			.AutoRefreshOnObservable(coin => coin.Coin.WhenAnyValue(x => x.IsConfirmed))
			.ToCollection()
			.Select(coins =>
			{
				var unconfirmedCount = coins.Count(coin => !coin.Coin.IsConfirmed);
				var total = $"{coins.Count} coin{TextHelpers.AddSIfPlural(coins.Count)}";

				return unconfirmedCount > 0 ? $"{total} ({unconfirmedCount} unconfirmed)" : total;
			})
			.StartWith("0 coins")
			.ObserveOn(RxApp.MainThreadScheduler);

		CoinJoinStateViewModel = WalletModel.IsCoinJoinEnabled
			? new CoinJoinStateViewModel(uiContext, WalletModel, Wallet, WalletModel.Coinjoin!)
			: null;

		// The coinjoin box is shown from the moment the user starts a coinjoin. It goes away at once when the user stops the coinjoin.
		// If the coinjoin ends by itself, it stays for a while to show how it ended.
		var isCoinjoinStarted = CoinJoinStateViewModel?.WhenAnyValue(x => x.StopVisible) ?? Observable.Return(false);
		IsTimerBoxVisible = isCoinjoinStarted
			.Select(isStarted => isStarted
				? Observable.Return(true)
				: CoinJoinStateViewModel is { EndedWithMessage: true }
					? Observable.Return(false).Delay(CoinjoinBoxLingerTime, RxApp.MainThreadScheduler)
					: Observable.Return(false))
			.Switch()
			.StartWith(false)
			.DistinctUntilChanged()
			.CombineLatest(this.WhenAnyValue(x => x.IsSelected), (isShown, isSelected) => isShown && isSelected)
			.ObserveOn(RxApp.MainThreadScheduler);

		// The checked coins are submitted into the next round. A coinjoin that is running has to end before another one is started.
		var canCoinjoin = CoinJoinStateViewModel?.WhenAnyValue(x => x.StopVisible, isRunning => !isRunning) ?? Observable.Return(false);
		// The command returns right away, so the button is not greyed out while the dialog that starts the coinjoin is open.
		CoinjoinCommand = ReactiveCommand.Create(
			() => RxApp.MainThreadScheduler.Schedule(async () => await CoinjoinSelectedCoinsAsync()),
			canCoinjoin.CombineLatest(isAnyCoinSelected, (canStart, isAnySelected) => canStart && isAnySelected).ObserveOn(RxApp.MainThreadScheduler));



		this.WhenAnyValue(x => x.WalletModel.Name).BindTo(this, x => x.Title);
	}

	// TODO: Remove this
	public Wallet Wallet { get; }

	public IWalletModel WalletModel { get; }

	public bool IsLoggedIn => WalletModel.Auth.IsLoggedIn;

	public bool IsWatchOnly => WalletModel.IsWatchOnlyWallet;

	public IObservable<bool> IsTimerBoxVisible { get; }

	public CoinJoinStateViewModel? CoinJoinStateViewModel { get; private set; }

	public HistoryViewModel History { get; }

	/// <summary>The coins the wallet owns, shown on the Coins tab.</summary>
	public CoinListViewModel CoinList { get; }

	/// <summary>How many coins are checked on the Coins tab, empty if no coin is checked.</summary>
	public IObservable<string> SelectionSummary { get; }

	/// <summary>The value of the checked coins, or <c>null</c> when no coin is checked.</summary>
	public IObservable<Amount?> SelectedAmount { get; }

	/// <summary>How many coins the wallet has and how many of them are unconfirmed.</summary>
	public IObservable<string> CoinCountSummary { get; }

	public IObservable<Amount> Balance => WalletModel.Balances;

	public ICommand SendCommand { get; private set; }

	public ICommand CoinjoinCommand { get; }

	public ICommand ReceiveCommand { get; private set; }

	public override string Title
	{
		get => _title;
		protected set => this.RaiseAndSetIfChanged(ref _title, value);
	}

	public void SelectTransaction(uint256 txid)
	{
		RxApp.MainThreadScheduler.Schedule(async () =>
		{
			SelectedTab = HistoryTab;
			await Task.Delay(500);
			History.SelectTransaction(txid);
		});
	}

	public void NavigateAndHighlight(uint256 txid)
	{
		Navigate().To(this, NavigationMode.Clear);

		SelectTransaction(txid);
	}

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		History.Activate(disposables);

		WalletModel.Loaded
			.BindTo(this, x => x.Loaded)
			.DisposeWith(disposables);
	}

	private async Task CoinjoinSelectedCoinsAsync()
	{
		if (CoinJoinStateViewModel is not { } coinJoinState || WalletModel.Coinjoin is not { } coinjoin)
		{
			return;
		}

		var selectedCoins = CoinList.Selection.ToList();

		if (selectedCoins.Count == 0)
		{
			// Nothing to coinjoin yet, so the user is taken to where the coins are selected.
			SelectedTab = CoinsTab;
			return;
		}

		if (selectedCoins.Count > coinjoin.MaxSelectableCoins)
		{
			await ShowErrorAsync(
				"Coinjoin",
				$"At most {coinjoin.MaxSelectableCoins} coins can take part in a single round, but {selectedCoins.Count} are selected.",
				"Too many coins are selected");
			return;
		}

		// Only confirmed, mature and not banned coins can be registered in a round.
		var registrableCoins = coinjoin.GetSelectableCoins().ToHashSet();
		var rejectedCount = selectedCoins.Count(x => !registrableCoins.Contains(x.Outpoint));

		if (rejectedCount > 0)
		{
			await ShowErrorAsync(
				"Coinjoin",
				$"{rejectedCount} of the selected coins cannot be coinjoined now. Only confirmed, mature and not banned coins can take part in a round.",
				"The selected coins cannot be coinjoined");
			return;
		}

		// The last step before the round: payments can be added to the coinjoin, then the user starts it or changes their mind.
		var isConfirmed = await Navigate(NavigationTarget.DialogScreen).To().CoinJoinPayments(WalletModel, Wallet, startsCoinjoin: true).GetResultAsync();

		if (!isConfirmed)
		{
			return;
		}

		coinJoinState.Start(selectedCoins.Select(x => x.Outpoint).ToArray());
	}

}
