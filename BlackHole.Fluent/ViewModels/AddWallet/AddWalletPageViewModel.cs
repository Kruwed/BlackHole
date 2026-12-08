using System.Reactive;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using System.Windows.Input;
using BlackHole.Fluent.ViewModels.Dialogs.Base;

namespace BlackHole.Fluent.ViewModels.AddWallet;

/// <summary>
/// The application has a single wallet. This page is shown when the wallet does not exist yet.
/// </summary>
[NavigationMetaData(
	Title = "Set Up Wallet",
	Caption = "Create or recover the wallet",
	Order = 2,
	Category = "General",
	Keywords = new[]
		{ "Wallet", "Create", "New", "Recover" },
	IconName = "nav_add_circle_24_regular",
	IconNameFocused = "nav_add_circle_24_filled",
	NavigationTarget = NavigationTarget.DialogScreen,
	NavBarPosition = NavBarPosition.None,
	NavBarSelectionMode = NavBarSelectionMode.Button)]
public partial class AddWalletPageViewModel : DialogViewModelBase<Unit>
{
	public AddWalletPageViewModel(UiContext uiContext) : base(uiContext)
	{
		CreateWalletCommand = ReactiveCommand.Create(OnCreateWallet);

		RecoverWalletCommand = ReactiveCommand.Create(OnRecoverWallet);
	}

	public ICommand CreateWalletCommand { get; }

	public ICommand RecoverWalletCommand { get; }

	private void OnCreateWallet()
	{
		// The number of shares and the threshold are chosen on the next page. They are preset to 1 and 1: a single set of 20 words.
		var options = new WalletCreationOptions.AddNewWallet().WithNewWalletBackup();
		Navigate().To().MultiShareOptions(options);
	}

	private void OnRecoverWallet()
	{
		Navigate().To().RecoverMultiShareWallet(new WalletCreationOptions.RecoverWallet());
	}

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		base.OnNavigatedTo(isInHistory, disposables);

		// The wallet must be set up before anything else can be done.
		SetupCancel(enableCancel: false, enableCancelOnEscape: false, enableCancelOnPressed: false);
	}

	public async Task Activate()
	{
		var mainViewModel = UiContext.MainViewModel
			?? throw new InvalidOperationException("MainViewModel is not initialized.");

		mainViewModel.IsOobeBackgroundVisible = true;
		await NavigateDialogAsync(this, NavigationTarget.DialogScreen);
		mainViewModel.IsOobeBackgroundVisible = false;
	}
}
