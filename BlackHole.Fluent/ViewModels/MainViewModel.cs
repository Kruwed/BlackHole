using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using NBitcoin;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Dialogs.Base;
using BlackHole.Services;
using BlackHole.Fluent.ViewModels.NavBar;
using BlackHole.Fluent.ViewModels.NodeSetup;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Fluent.ViewModels.Settings;
using BlackHole.Fluent.ViewModels.StatusIcon;
using BlackHole.Fluent.ViewModels.Wallets;
using BlackHole.Fluent.ViewModels.Wallets.Notifications;
using BlackHole.Helpers;

namespace BlackHole.Fluent.ViewModels;

[AppLifetime]
public partial class MainViewModel : ViewModelBase
{
	[AutoNotify] private string _title = "Black Hole";
	[AutoNotify] private WindowState _windowState;
	[AutoNotify] private bool _isOobeBackgroundVisible;
	[AutoNotify] private bool _isCoinJoinActive;
	[AutoNotify(SetterModifier = AccessModifier.Private)] private WalletViewModel? _loadedWallet;

	public MainViewModel(UiContext uiContext) : base(uiContext)
	{
		UiContext.SetMainViewModel(this);

		ApplyUiConfigWindowState();

		DialogScreen = new DialogScreenViewModel(UiContext);
		FullScreen = new DialogScreenViewModel(UiContext, NavigationTarget.FullScreen);
		CompactDialogScreen = new DialogScreenViewModel(UiContext, NavigationTarget.CompactDialogScreen);
		NavBar = new NavBarViewModel(UiContext);
		MainScreen = new TargettedNavigationStack(UiContext, NavigationTarget.HomeScreen);
		UiContext.RegisterNavigation(new NavigationState(UiContext, MainScreen, DialogScreen, FullScreen, CompactDialogScreen, NavBar));

		NavBar.Activate();

		StatusIcon = new StatusIconViewModel(UiContext);

		SettingsPage = new SettingsPageViewModel(UiContext);
		Notifications = new WalletNotificationsViewModel(UiContext, NavBar);

		NavigationManager.RegisterType(NavBar);

		this.RegisterAllViewModels(UiContext);

		this.WhenAnyValue(x => x.WindowState)
			.Where(state => state != WindowState.Minimized)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(state => UiContext.ApplicationSettings.WindowState = state);

		IsMainContentEnabled =
			this.WhenAnyValue(
					x => x.DialogScreen.IsDialogOpen,
					x => x.FullScreen.IsDialogOpen,
					x => x.CompactDialogScreen.IsDialogOpen,
					(dialogIsOpen, fullScreenIsOpen, compactIsOpen) => !(dialogIsOpen || fullScreenIsOpen || compactIsOpen))
				.ObserveOn(RxApp.MainThreadScheduler);

		CurrentWallet =
			this.WhenAnyValue(x => x.MainScreen.CurrentPage)
				.WhereNotNull()
				.OfType<WalletViewModel>();

		// The header shows the balance as soon as the wallet is loaded, whichever page is open.
		Balance =
			this.WhenAnyValue(x => x.NavBar.SelectedWallet, x => x.NavBar.SelectedWallet!.WalletViewModel, (_, walletViewModel) => walletViewModel)
				.Select(walletViewModel => walletViewModel is null
					? Observable.Return<Amount?>(null)
					: walletViewModel.WalletModel.Balances.Select(Amount? (amount) => amount))
				.Switch()
				.ObserveOn(RxApp.MainThreadScheduler);

		// The header selects the tab of the wallet once the wallet is loaded.
		this.WhenAnyValue(x => x.NavBar.SelectedWallet, x => x.NavBar.SelectedWallet!.WalletViewModel, (_, walletViewModel) => walletViewModel)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(walletViewModel => LoadedWallet = walletViewModel);

		OpenSettingsCommand = ReactiveCommand.CreateFromTask(SettingsPage.Activate);

		IsOobeBackgroundVisible = UiContext.ApplicationSettings.Oobe;
		RxApp.MainThreadScheduler.Schedule(async () =>
		{
			// The wallet must be set up before anything else can be done.
			if (!UiContext.WalletRepository.HasWallet)
			{
				IsOobeBackgroundVisible = true;

				// The wallet synchronizes with a Bitcoin full node, which is chosen first.
				if (!UiContext.ApplicationSettings.RunBitcoinNode)
				{
					await UiContext.Navigate().NavigateDialogAsync(new NodeSetupPageViewModel(UiContext));
				}

				await UiContext.Navigate().To().AddWalletPage().GetResultAsync();
			}

			if (UiContext.WalletRepository.HasWallet)
			{
				UiContext.ApplicationSettings.Oobe = false;
				IsOobeBackgroundVisible = false;
			}
		});

		NetworkBadgeName =
			UiContext.ApplicationSettings.Network == Network.Main
			? ""
			: UiContext.ApplicationSettings.Network.Name;
	}

	public IObservable<bool> IsMainContentEnabled { get; }

	public string NetworkBadgeName { get; }

	public IObservable<WalletViewModel> CurrentWallet { get; }

	/// <summary>The balance of the wallet, or <c>null</c> while the wallet is not loaded.</summary>
	public IObservable<Amount?> Balance { get; }

	public ICommand OpenSettingsCommand { get; }

	public TargettedNavigationStack MainScreen { get; }

	public DialogScreenViewModel DialogScreen { get; }
	public DialogScreenViewModel FullScreen { get; }
	public DialogScreenViewModel CompactDialogScreen { get; }
	public NavBarViewModel NavBar { get; }
	public StatusIconViewModel StatusIcon { get; }
	public SettingsPageViewModel SettingsPage { get; }
	public WalletNotificationsViewModel Notifications { get; }

	public bool IsDialogOpen()
	{
		return DialogScreen.IsDialogOpen
			   || FullScreen.IsDialogOpen
			   || CompactDialogScreen.IsDialogOpen;
	}

	public void ShowDialogAlert()
	{
		if (CompactDialogScreen.IsDialogOpen)
		{
			CompactDialogScreen.ShowAlert = false;
			CompactDialogScreen.ShowAlert = true;
			return;
		}

		if (DialogScreen.IsDialogOpen)
		{
			DialogScreen.ShowAlert = false;
			DialogScreen.ShowAlert = true;
			return;
		}

		if (FullScreen.IsDialogOpen)
		{
			FullScreen.ShowAlert = false;
			FullScreen.ShowAlert = true;
		}
	}

	public void ClearStacks()
	{
		MainScreen.Clear();
		DialogScreen.Clear();
		FullScreen.Clear();
		CompactDialogScreen.Clear();
	}

	public void Initialize()
	{
		UiContext.WalletRepository.Wallets
			.Connect()
			.FilterOnObservable(x => x.IsCoinjoinRunning)
			.ToCollection()
			.Select(x => x.Count != 0)
			.BindTo(this, x => x.IsCoinJoinActive);

		Notifications.StartListening();

		if (UiContext.ApplicationSettings.Network != Network.Main)
		{
			Title += $" - {UiContext.ApplicationSettings.Network}";
		}
	}

	public void ApplyUiConfigWindowState()
	{
		WindowState = UiContext.ApplicationSettings.WindowState;
	}
}
