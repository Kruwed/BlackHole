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
using BlackHole.Fluent.ViewModels.Wallets.Settings;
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
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _hasMusicBoxBeenDisplayed;
	[AutoNotify] private bool _isMusicBoxFlyoutDisplayed;

	/// <summary>The tab that is shown: History (0), Coins (1) or Market (2).</summary>
	[AutoNotify] private int _selectedTab;

	public const int HistoryTab = 0;
	public const int CoinsTab = 1;

	// This proxy fixes a stack overflow bug in Avalonia
	public bool IsMusicBoxFlyoutOpenedProxy
	{
		get => IsMusicBoxFlyoutDisplayed;
		set => IsMusicBoxFlyoutDisplayed = value;
	}

	private string _title = "";
	[AutoNotify(SetterModifier = AccessModifier.Protected)] private bool _loaded;

	public WalletViewModel(UiContext uiContext, IWalletModel walletModel, Wallet wallet) : base(uiContext)
	{
		WalletModel = walletModel;
		Wallet = wallet;

		Settings = new WalletSettingsViewModel(UiContext, WalletModel);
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

		IsMusicBoxVisible = this.WhenAnyValue(
			 x => x.HasMusicBoxBeenDisplayed,
			 x => x.IsSelected,
			 x => x.IsWalletBalanceZero,
			 x => x.IsPointerOver,
			 x => x.IsMusicBoxFlyoutDisplayed,
			 (hasBeenDisplayed, isSelected, hasNoBalance, isPointerOver, isMusicBoxFlyoutDisplayed) =>
			 {
				 if (!hasBeenDisplayed)
				 {
					 if (!WalletModel.IsCoinJoinEnabled)
					 {
						 // If there is no coordinator configured and it's the first time, display MusicBox even without pointer over
						 Task.Run(() => DelaySwitchHasMusicBoxBeenDisplayedAsync(CancellationToken.None));
						 return isSelected && !WalletModel.IsCoinJoinEnabled;
					 }

					 HasMusicBoxBeenDisplayed = true;
				 }

				 if (!WalletModel.IsCoinJoinEnabled)
				 {
					 return isSelected && !WalletModel.IsCoinJoinEnabled && (isPointerOver || isMusicBoxFlyoutDisplayed);
				 }

				 return isSelected && !hasNoBalance && !WalletModel.IsWatchOnlyWallet;
			 });

		// Coins are never selected automatically: the coins the user checked on the Coins tab are the ones that are spent.
		SendCommand = ReactiveCommand.Create(() =>
		{
			var coins = CoinList!.Selection.GetSmartCoins().ToList();

			if (coins.Count == 0)
			{
				// Nothing to spend yet, so the user is taken to where the coins are selected.
				SelectedTab = CoinsTab;
				return;
			}

			Navigate().To().Send(WalletModel, new SendFlowModel(Wallet, WalletModel, coins, UiContext.Services));
		});

		ReceiveCommand = ReactiveCommand.Create(() => Navigate().To().Receive(WalletModel));

		WalletInfoCommand = ReactiveCommand.CreateFromTask(async () =>
		{
			if (await AuthorizeForPasswordAsync())
			{
				Navigate().To().WalletInfo(WalletModel);
			}
		});


		WalletSettingsCommand = ReactiveCommand.Create(
			() =>
			{
				Settings.SelectedTab = 0;
				Navigate(NavigationTarget.DialogScreen).To(Settings);
			});

		// Coins that are being coinjoined cannot be selected.
		CoinList = new CoinListViewModel(uiContext, WalletModel.Coins, new List<CoinModel>(), allowCoinjoiningCoinSelection: false, allowSelection: true);

		SelectionSummary = CoinList.Selection
			.ToObservableChangeSet()
			.ToCollection()
			.Select(coins => coins.Count == 0
				? "Check the coins to send or to coinjoin"
				: $"{coins.Count} coin{TextHelpers.AddSIfPlural(coins.Count)} selected: {Amount.Create(coins.TotalAmount()).FormattedBtc} BTC")
			.ObserveOn(RxApp.MainThreadScheduler);

		CoinJoinStateViewModel = WalletModel.IsCoinJoinEnabled
			? new CoinJoinStateViewModel(uiContext, WalletModel, Wallet, WalletModel.Coinjoin!)
			: null;

		// The checked coins are submitted into the next round. A coinjoin that is running has to end before another one is started.
		var canCoinjoin = CoinJoinStateViewModel?.WhenAnyValue(x => x.StopVisible, isRunning => !isRunning) ?? Observable.Return(false);
		CoinjoinCommand = ReactiveCommand.CreateFromTask(CoinjoinSelectedCoinsAsync, canCoinjoin.ObserveOn(RxApp.MainThreadScheduler));

		CoinJoinPaymentsCommand = ReactiveCommand.Create(() => Navigate(NavigationTarget.DialogScreen).To().CoinJoinPayments(WalletModel, Wallet));

		NavigateToCoordinatorSettingsCommand = ReactiveCommand.CreateFromTask(async () =>
		{
			if (UiContext.MainViewModel is { } mainViewModel)
			{
				await mainViewModel.SettingsPage.ActivateCoordinatorTabAsync();
			}
		});


		this.WhenAnyValue(x => x.Settings.PreferPsbtWorkflow)
			.Do(x => this.RaisePropertyChanged(nameof(PreferPsbtWorkflow)))
			.Subscribe();

		this.WhenAnyValue(x => x.WalletModel.Name).BindTo(this, x => x.Title);
	}

	// TODO: Remove this
	public Wallet Wallet { get; }

	public IWalletModel WalletModel { get; }

	public bool IsLoggedIn => WalletModel.Auth.IsLoggedIn;

	public bool PreferPsbtWorkflow => WalletModel.Settings.PreferPsbtWorkflow;

	public bool IsWatchOnly => WalletModel.IsWatchOnlyWallet;

	public IObservable<bool> IsMusicBoxVisible { get; }

	public CoinJoinStateViewModel? CoinJoinStateViewModel { get; private set; }

	public WalletSettingsViewModel Settings { get; private set; }

	public HistoryViewModel History { get; }

	/// <summary>The coins the wallet owns, shown on the Coins tab.</summary>
	public CoinListViewModel CoinList { get; }

	/// <summary>How many coins are checked on the Coins tab and how much they are worth.</summary>
	public IObservable<string> SelectionSummary { get; }

	public ICommand SendCommand { get; private set; }

	public ICommand CoinjoinCommand { get; }

	public ICommand? BroadcastPsbtCommand { get; set; }

	public ICommand ReceiveCommand { get; private set; }

	public ICommand WalletInfoCommand { get; private set; }

	public ICommand WalletSettingsCommand { get; private set; }

	public ICommand CoinJoinPaymentsCommand { get; private set; }

	public ICommand NavigateToCoordinatorSettingsCommand { get; }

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

		coinJoinState.Start(selectedCoins.Select(x => x.Outpoint).ToArray());
	}

	private async Task<bool> AuthorizeForPasswordAsync()
	{
		if (WalletModel.Auth.HasPassword)
		{
			return await Navigate().To().PasswordAuthDialog(WalletModel).GetResultAsync();
		}

		return true;
	}

	private async Task DelaySwitchHasMusicBoxBeenDisplayedAsync(CancellationToken cancellationToken)
	{
		await Task.Delay(10000, cancellationToken);
		HasMusicBoxBeenDisplayed = true;
	}
}
