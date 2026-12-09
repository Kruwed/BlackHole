using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.ViewModels.Dialogs.Base;

namespace BlackHole.Fluent.ViewModels.Settings;

[AppLifetime]
[NavigationMetaData(
	Title = "Settings",
	Caption = "Manage the settings of the application",
	Order = 1,
	Category = "General",
	Keywords = new[] { "Settings", "General", "User", "Interface", "Advanced" },
	IconName = "nav_settings_24_regular",
	IconNameFocused = "nav_settings_24_filled",
	Searchable = false,
	NavBarPosition = NavBarPosition.Bottom,
	NavigationTarget = NavigationTarget.DialogScreen,
	NavBarSelectionMode = NavBarSelectionMode.Button)]
public partial class SettingsPageViewModel : DialogViewModelBase<Unit>
{
	[AutoNotify] private bool _isModified;
	[AutoNotify] private int _selectedTab;

	public SettingsPageViewModel(UiContext uiContext) : base(uiContext)
	{
		_selectedTab = 0;

		SetupCancel(enableCancel: false, enableCancelOnEscape: true, enableCancelOnPressed: true);

		BitcoinTabSettings = new BitcoinTabSettingsViewModel(UiContext, UiContext.ApplicationSettings);
		CoordinatorTabSettings = new CoordinatorTabSettingsViewModel(UiContext, UiContext.ApplicationSettings);
		ConnectionsSettingsTab = new ConnectionsSettingsTabViewModel(UiContext, UiContext.ApplicationSettings);
		WalletTabSettings = new WalletTabSettingsViewModel(UiContext);

		RestartCommand = ReactiveCommand.Create(() => AppLifetimeHelper.Shutdown(withShutdownPrevention: true, restart: true));
		NextCommand = ReactiveCommand.Create(() => Close());

		// Show restart message when needed
		UiContext.ApplicationSettings.IsRestartNeeded
									 .BindTo(this, x => x.IsModified);

		// Show restart notification when needed only if this page is not active.
		UiContext.ApplicationSettings.IsRestartNeeded
				 .Where(x => x && !IsActive)
				 .Do(_ => NotificationHelpers.Show(new RestartViewModel(UiContext, "To apply the new setting, Black Hole needs to be restarted")))
				 .Subscribe();
	}

	public bool IsReadOnly => UiContext.ApplicationSettings.IsOverridden;

	public ICommand RestartCommand { get; }

	public BitcoinTabSettingsViewModel BitcoinTabSettings { get; }
	public CoordinatorTabSettingsViewModel CoordinatorTabSettings { get; }
	public ConnectionsSettingsTabViewModel ConnectionsSettingsTab { get; }
	public WalletTabSettingsViewModel WalletTabSettings { get; }

	protected override void OnNavigatedFrom(bool isInHistory)
	{
		base.OnNavigatedFrom(isInHistory);

		if (!isInHistory)
		{
			WalletTabSettings.Clear();
		}
	}

	public async Task Activate()
	{
		WalletTabSettings.Refresh();
		await NavigateDialogAsync(this);
	}

	public async Task ActivateCoordinatorTabAsync()
	{
		SelectedTab = 1;
		WalletTabSettings.Refresh();
		await NavigateDialogAsync(this);
	}
}
