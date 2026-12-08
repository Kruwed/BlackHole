using System.Reactive.Linq;
using System.Windows.Input;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Navigation;

namespace BlackHole.Fluent.ViewModels.Wallets.Settings;

[AppLifetime]
[NavigationMetaData(
	Title = "Wallet Settings",
	Caption = "Display wallet settings",
	IconName = "nav_wallet_24_regular",
	Order = 2,
	Category = "Wallet",
	Keywords = new[] { "Wallet", "Settings", },
	NavBarPosition = NavBarPosition.None,
	NavigationTarget = NavigationTarget.DialogScreen,
	Searchable = false)]
public partial class WalletSettingsViewModel : RoutableViewModel
{
	[AutoNotify] private bool _preferPsbtWorkflow;
	[AutoNotify] private int _selectedTab;

	public WalletSettingsViewModel(UiContext uiContext, IWalletModel walletModel) : base(uiContext)
	{
		_preferPsbtWorkflow = walletModel.Settings.PreferPsbtWorkflow;
		_selectedTab = 0;
		IsWatchOnly = walletModel.IsWatchOnlyWallet;

		SetupCancel(enableCancel: true, enableCancelOnEscape: true, enableCancelOnPressed: true);

		NextCommand = ReactiveCommand.Create(() =>
		{
			walletModel.Settings.Save();
			Navigate().Back();
		});

		ResyncWalletCommand = ReactiveCommand.CreateFromTask(async () =>
		{
			var result = await UiContext.Navigate().To().ResyncWallet(walletModel.GetWalletStats().BirthHeight, walletModel.Settings.MinGapLimit).GetResultAsync();
			if (result is not null)
			{
				walletModel.Settings.RescanWallet(result.StartingHeight, result.MinGapLimit);
				UiContext.Navigate(MetaData.NavigationTarget).Clear();
				AppLifetimeHelper.Shutdown(withShutdownPrevention: true, restart: true);
			}
		});

		this.WhenAnyValue(x => x.PreferPsbtWorkflow)
			.Skip(1)
			.Subscribe(value =>
			{
				walletModel.Settings.PreferPsbtWorkflow = value;
				walletModel.Settings.Save();
			});
	}

	public bool IsWatchOnly { get; }

	public ICommand ResyncWalletCommand { get; }
}
