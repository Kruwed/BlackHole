using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Fluent.ViewModels.Wallets;

namespace BlackHole.Fluent.ViewModels.Settings;

/// <summary>
/// The keys of the wallet and the tools of the wallet. The wallet was unlocked when it was opened, so the password is not asked again.
/// </summary>
public partial class WalletTabSettingsViewModel : ViewModelBase
{
	[AutoNotify(SetterModifier = AccessModifier.Private)] private WalletInfoModel? _info;
	[AutoNotify] private bool _showSensitiveData;

	private WalletViewModel? _wallet;

	public WalletTabSettingsViewModel(UiContext uiContext) : base(uiContext)
	{
		var isWalletLoaded = this.WhenAnyValue(x => x.Info).Select(info => info is not null);

		ResyncWalletCommand = ReactiveCommand.CreateFromTask(ResyncWalletAsync, isWalletLoaded);
	}

	public ICommand ResyncWalletCommand { get; }

	/// <summary>Reads the keys of the wallet. Called when the settings are opened, the private keys are hidden again each time.</summary>
	public void Refresh()
	{
		_wallet = UiContext.MainViewModel?.NavBar.SelectedWallet?.WalletViewModel;

		ShowSensitiveData = false;
		Info = _wallet?.WalletModel.GetWalletInfo();
	}

	/// <summary>Forgets the keys of the wallet. Called when the settings are closed.</summary>
	public void Clear()
	{
		ShowSensitiveData = false;
		Info = null;
	}

	private async Task ResyncWalletAsync()
	{
		if (_wallet is not { } wallet)
		{
			return;
		}

		var walletModel = wallet.WalletModel;
		var result = await UiContext.Navigate().To().ResyncWallet(walletModel.GetWalletStats().BirthHeight, walletModel.Settings.MinGapLimit).GetResultAsync();

		if (result is not null)
		{
			walletModel.Settings.RescanWallet(result.StartingHeight, result.MinGapLimit);
			UiContext.Navigate(NavigationTarget.DialogScreen).Clear();
			AppLifetimeHelper.Shutdown(withShutdownPrevention: true, restart: true);
		}
	}
}
