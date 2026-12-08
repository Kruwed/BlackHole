using System.Reactive;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using System.Windows.Input;
using ReactiveUI;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.UI;
using BlackHole.Fluent.ViewModels.Dialogs.Base;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Logging;

namespace BlackHole.Fluent.ViewModels.NodeSetup;

/// <summary>
/// The wallet synchronizes with a Bitcoin full node. This page is shown before the wallet is set up, to choose that node.
/// </summary>
[NavigationMetaData(Title = "Set Up Node", NavigationTarget = NavigationTarget.DialogScreen)]
public partial class NodeSetupPageViewModel : DialogViewModelBase<Unit>
{
	public NodeSetupPageViewModel(UiContext uiContext) : base(uiContext)
	{
		CreateNodeCommand = ReactiveCommand.CreateFromTask(OnCreateNodeAsync);
		ConnectToNodeCommand = ReactiveCommand.CreateFromTask(OnConnectToNodeAsync);
	}

	public ICommand CreateNodeCommand { get; }

	public ICommand ConnectToNodeCommand { get; }

	private async Task OnCreateNodeAsync()
	{
		var settings = UiContext.ApplicationSettings;
		IsBusy = true;

		try
		{
			// The node starts to synchronize right away. It is started with the application from now on.
			var isInUse = await Task.Run(() => UiContext.Services.StartBitcoinNodeAsync(settings.BitcoinNodeDataDir));
			settings.RunBitcoinNode = true;

			if (!isInUse)
			{
				AppLifetimeHelper.Shutdown(withShutdownPrevention: true, restart: true);
				return;
			}

			Close();
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
			await ShowErrorAsync(Title, ex.Message, "The node could not be started.");
		}
		finally
		{
			IsBusy = false;
		}
	}

	private async Task OnConnectToNodeAsync()
	{
		var result = await NavigateDialogAsync(new ConnectToNodeViewModel(UiContext), NavigationTarget.DialogScreen);
		if (result.Result)
		{
			Close();
		}
	}

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		base.OnNavigatedTo(isInHistory, disposables);

		// The node must be chosen before anything else can be done.
		SetupCancel(enableCancel: false, enableCancelOnEscape: false, enableCancelOnPressed: false);
	}
}
