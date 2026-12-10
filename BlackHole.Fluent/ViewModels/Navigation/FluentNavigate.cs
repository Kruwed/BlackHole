using NBitcoin;
using System.Collections.Generic;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Fluent.Models.Transactions;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.AddWallet;
using BlackHole.Fluent.ViewModels.AddWallet.Create;
using BlackHole.Fluent.ViewModels.CoinControl;
using BlackHole.Fluent.ViewModels.Dialogs;
using BlackHole.Fluent.ViewModels.Dialogs.Authorization;
using BlackHole.Fluent.ViewModels.Login;
using BlackHole.Fluent.ViewModels.NavBar;
using BlackHole.Fluent.ViewModels.Settings;
using BlackHole.Fluent.ViewModels.Wallets;
using BlackHole.Fluent.ViewModels.Wallets.CoinJoinPayment;
using BlackHole.Fluent.ViewModels.Wallets.Home.History.Details;
using BlackHole.Fluent.ViewModels.Wallets.Home.History.Features;
using BlackHole.Fluent.ViewModels.Wallets.Receive;
using BlackHole.Fluent.ViewModels.Wallets.Send;
using BlackHole.Fluent.ViewModels.Wallets.Settings;
using BlackHole.Wallets;
using System.Threading.Tasks;
using BlackHole.Blockchain.TransactionBuilding;

namespace BlackHole.Fluent.ViewModels.Navigation;

public delegate Task<string?> ShowQrCodeCameraDialog(RoutableViewModel routableViewModel, Network network);

public partial class FluentNavigate
{
	public FluentNavigate(UiContext uiContext)
	{
		UiContext = uiContext;
	}

	public UiContext UiContext { get; }

	private async Task<string?> ShowQrCodeCameraDialogAsync(RoutableViewModel routableViewModel, Network network)
	{
		return await routableViewModel.Navigate().To().ShowQrCameraDialog(network).GetResultAsync();
	}

	public FluentDialog<string?> ShowQrCameraDialog(Network network, NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new ShowQrCameraDialogViewModel(UiContext, network);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<string?>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public void TransactionDetails(IWalletModel wallet, RegularTransactionModel model, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new TransactionDetailsViewModel(UiContext, wallet, model), navigationMode);
	}

	public FluentDialog<bool> PasswordAuthDialog(IWalletModel wallet, string continueText = "Continue", NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new PasswordAuthDialogViewModel(UiContext, wallet, continueText);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<bool>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public void SpeedUpTransactionDialog(IWalletModel wallet, SpeedUpTransactionResult speedUpTransactionResult, bool areWePayingTheFee, NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new SpeedUpTransactionDialogViewModel(UiContext, wallet, speedUpTransactionResult, areWePayingTheFee), navigationMode);
	}

	public FluentDialog<bool> ShowErrorDialog(string message, string title, string caption, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new ShowErrorDialogViewModel(UiContext, message, title, caption);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<bool>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public FluentDialog<System.Reactive.Unit> AddWalletPage(NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new AddWalletPageViewModel(UiContext);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<System.Reactive.Unit>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public FluentDialog<IEnumerable<SmartCoin>> SelectCoinsDialog(IWalletModel wallet, IList<CoinModel> selectedCoins, SendFlowModel sendFlow, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new SelectCoinsDialogViewModel(UiContext, wallet, selectedCoins, sendFlow);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<IEnumerable<SmartCoin>>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public void TransactionPreview(IWalletModel walletModel, SendFlowModel sendFlow, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new TransactionPreviewViewModel(UiContext, walletModel, sendFlow), navigationMode);
	}

	public FluentDialog<string?> CreatePasswordDialog(string title, string caption = "", bool enableEmpty = true, NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new CreatePasswordDialogViewModel(UiContext, title, caption, enableEmpty);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<string?>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public void SendSuccess(SmartTransaction finalTransaction, string? title = null, string? caption = null, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new SendSuccessViewModel(UiContext, finalTransaction, title, caption), navigationMode);
	}

	public FluentDialog<(int MinGapLimit, uint BirthHeight)?> AdvancedRecoveryOptions(int minGapLimit, uint birthHeight, NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new AdvancedRecoveryOptionsViewModel(UiContext, minGapLimit, birthHeight);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<(int, uint)?>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public void RecoverMultiShareWallet(WalletCreationOptions.RecoverWallet options, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new RecoverMultiShareWalletViewModel(UiContext, options), navigationMode);
	}

	public void CancelTransactionDialog(IWalletModel wallet, CancellingTransaction cancellingTransaction, NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new CancelTransactionDialogViewModel(UiContext, wallet, cancellingTransaction), navigationMode);
	}

	public FluentDialog<ResyncWalletDialogResult?> ResyncWallet(uint birthHeight, int minGapLimit, NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new ResyncWalletViewModel(UiContext, birthHeight, minGapLimit);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<ResyncWalletDialogResult?>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public void ConfirmMultiShare(WalletCreationOptions.AddNewWallet options, Dictionary<int, List<RecoveryWordViewModel>> wordsDictionary, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new ConfirmMultiShareViewModel(UiContext, options, wordsDictionary), navigationMode);
	}

	public void MultiShare(WalletCreationOptions.AddNewWallet options, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new MultiShareViewModel(UiContext, options), navigationMode);
	}

	public void ReceiveAddress(IWalletModel wallet, IAddress model, bool isNewAddress = false, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new ReceiveAddressViewModel(UiContext, wallet, model, isNewAddress), navigationMode);
	}

	public void ShuttingDown(ApplicationViewModel applicationViewModel, bool restart, NavigationTarget navigationTarget = NavigationTarget.CompactDialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new ShuttingDownViewModel(UiContext, applicationViewModel, restart), navigationMode);
	}

	public FluentDialog<bool> CoinJoinPayments(IWalletModel walletModel, Wallet wallet, bool startsCoinjoin = false, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var dialog = new CoinJoinPaymentsViewModel(UiContext, walletModel, wallet, ShowQrCodeCameraDialogAsync, startsCoinjoin);
		var target = UiContext.Navigate(navigationTarget);
		target.To(dialog, navigationMode);

		return new FluentDialog<bool>(target.NavigateDialogAsync(dialog, navigationMode));
	}

	public void CoinJoinDetails(IWalletModel wallet, CoinJoinTransactionModel transaction, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new CoinJoinDetailsViewModel(UiContext, wallet, transaction), navigationMode);
	}

	public void Send(IWalletModel walletModel, SendFlowModel parameters, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		var viewModel = new SendViewModel(UiContext, walletModel, parameters, ShowQrCodeCameraDialogAsync);
		UiContext.Navigate(navigationTarget).To(viewModel, navigationMode);
	}

	public void AddedWalletPage(WalletSettingsModel walletSettings, WalletCreationOptions options, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new AddedWalletPageViewModel(UiContext, walletSettings, options), navigationMode);
	}

	public void ReceiveAddresses(IWalletModel wallet, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new ReceiveAddressesViewModel(UiContext, wallet), navigationMode);
	}

	public void MultiShareOptions(WalletCreationOptions.AddNewWallet options, NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new MultiShareOptionsViewModel(UiContext, options), navigationMode);
	}

	public void Success(NavigationTarget navigationTarget = NavigationTarget.DialogScreen, NavigationMode navigationMode = NavigationMode.Normal)
	{
		UiContext.Navigate(navigationTarget).To(new SuccessViewModel(UiContext), navigationMode);
	}

}

