using System.Reactive.Disposables;
using System.Threading.Tasks;
using NBitcoin.RPC;
using ReactiveUI;
using BlackHole.Fluent.Models.UI;
using BlackHole.Fluent.ViewModels.Dialogs.Base;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Fluent.ViewModels.Settings;

namespace BlackHole.Fluent.ViewModels.NodeSetup;

/// <summary>
/// Asks for the RPC interface of the user's own Bitcoin full node.
/// </summary>
[NavigationMetaData(Title = "Connect to Node", NavigationTarget = NavigationTarget.DialogScreen)]
public partial class ConnectToNodeViewModel : DialogViewModelBase<bool>
{
	public ConnectToNodeViewModel(UiContext uiContext) : base(uiContext)
	{
		// The fields are the ones of the settings: what is typed here is saved there.
		Bitcoin = new BitcoinTabSettingsViewModel(uiContext, uiContext.ApplicationSettings);

		var canContinue = Bitcoin.WhenAnyValue(
			x => x.BitcoinRpcUri,
			x => x.BitcoinRpcCredentialString,
			(uri, credentials) =>
				!string.IsNullOrWhiteSpace(uri)
				&& Uri.TryCreate(uri, UriKind.Absolute, out _)
				&& (string.IsNullOrWhiteSpace(credentials) || RPCCredentialString.TryParse(credentials, out _)));

		NextCommand = ReactiveCommand.CreateFromTask(OnNextAsync, canContinue);
	}

	public BitcoinTabSettingsViewModel Bitcoin { get; }

	private async Task OnNextAsync()
	{
		try
		{
			UiContext.Services.ConnectToBitcoinNode(Bitcoin.BitcoinRpcUri, Bitcoin.BitcoinRpcCredentialString);
		}
		catch (Exception ex)
		{
			await ShowErrorAsync(Title, ex.Message, "The node cannot be used.");
			return;
		}

		Close(result: true);
	}

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		base.OnNavigatedTo(isInHistory, disposables);

		SetupCancel(enableCancel: false, enableCancelOnEscape: false, enableCancelOnPressed: false, escapeGoesBack: true);
		EnableBack = true;
	}
}
