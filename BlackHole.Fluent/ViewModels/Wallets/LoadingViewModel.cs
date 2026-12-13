using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Navigation;

namespace BlackHole.Fluent.ViewModels.Wallets;

[NavigationMetaData(Title = "")]
public partial class LoadingViewModel : RoutableViewModel
{
	private readonly IWalletModel _wallet;

	[AutoNotify] private bool _isLoading;
	[AutoNotify] private string _status = "";

	// Sync progress card models (initial, current, target - percent/isComplete are calculated)
	[AutoNotify] private SyncProgressCardModel _blocks = new(0, 0, null);
	[AutoNotify] private SyncProgressCardModel _node = new(0, 0, null);
	[AutoNotify] private bool _isNodeKnown;

	public LoadingViewModel(UiContext uiContext, IWalletModel wallet) : base(uiContext)
	{
		_wallet = wallet;
	}

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		_wallet.Loader.Progress
			.Do(p => UpdateStatus(p))
			.Subscribe()
			.DisposeWith(disposables);
	}

	private void UpdateStatus(WalletLoadProgress progress)
	{
		Blocks = progress.Blocks;
		IsNodeKnown = progress.Node is not null;
		if (progress.Node is { } node)
		{
			Node = node;
		}

		Status = progress switch
		{
			{ IsWaitingForNode: true, Node: { Target: { } target } nodeProgress } =>
				$"Your Bitcoin full node is downloading the blockchain — block {nodeProgress.Current:N0} of {target:N0} ({nodeProgress.Percent:0.0}%). The wallet starts at block {progress.WalletStartHeight:N0}",
			{ IsWaitingForNode: true } =>
				$"Your Bitcoin full node is looking for peers to download the blockchain from. The wallet starts at block {progress.WalletStartHeight:N0}",
			{ ChainTip: { } chainTip } =>
				$"Downloading blocks from your Bitcoin full node — Latest block: {chainTip:N0}",
			_ => "Connecting to your Bitcoin full node"
		};
	}
}
