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

	public LoadingViewModel(UiContext uiContext, IWalletModel wallet) : base(uiContext)
	{
		_wallet = wallet;
	}

	public string WalletName => _wallet.Name;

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
		Status = progress.ChainTip is { } chainTip
			? $"Downloading blocks from your Bitcoin full node — Latest block: {chainTip:N0}"
			: "Connecting to your Bitcoin full node";
	}
}
