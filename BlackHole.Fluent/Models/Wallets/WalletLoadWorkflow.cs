using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading.Tasks;
using ReactiveUI;
using BlackHole.BitcoinRpc;
using BlackHole.Fluent.Extensions;
using BlackHole.Logging;
using BlackHole.Services;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

/// <param name="Target"><c>null</c> means that no value is available yet.</param>
public record SyncProgressCardModel(uint Initial, uint Current, uint? Target)
{
	public bool IsTargetKnown => Target is not null;

	public double Percent => Target switch
	{
		null => 0,
		0 => 0,
		{ } target when target <= Initial => Current >= target ? 100 : 0,
		{ } target => Math.Clamp(100.0 * ((double)Current - Initial) / (target - Initial), 0, 100)
	};

	public bool IsComplete => IsTargetKnown && Percent >= 100;
}

/// <param name="ChainTip">Height of the best block of the Bitcoin full node, <c>null</c> if the node was not reached yet.</param>
/// <param name="Blocks">Progress of the blocks processed by the wallet.</param>
/// <param name="Node">Progress of the Bitcoin full node downloading the blockchain, <c>null</c> if the node was not reached yet.</param>
/// <param name="IsWaitingForNode"><c>true</c> while the node has not reached the block the wallet starts at, so the wallet has nothing to process yet.</param>
public record WalletLoadProgress(uint? ChainTip, SyncProgressCardModel Blocks, SyncProgressCardModel? Node, bool IsWaitingForNode, uint WalletStartHeight);

public partial class WalletLoadWorkflow
{
	private readonly IServices _services;
	private readonly CompositeDisposable _disposables = new();
	private readonly Wallet _wallet;
	private readonly Subject<WalletLoadProgress> _progress;
	[AutoNotify] private bool _isLoading;

	// The height the progress of syncing the wallet is measured from.
	private readonly uint _walletStartHeight;

	// What the Bitcoin full node reported the last time it was asked, null if it did not answer.
	private ConnectedRpcStatus? _nodeStatus;

	public WalletLoadWorkflow(IServices services, Wallet wallet)
	{
		_services = services;
		_wallet = wallet;
		_progress = new();

		_walletStartHeight = wallet.KeyManager.GetBestHeight();

		LoadCompleted = services.EventBus.AsObservable<WalletLoaded>()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Where(x => x.Wallet == _wallet)
			.Select(x => x.Wallet.Loaded)
			.ToSignal();
	}

	public IObservable<WalletLoadProgress> Progress => _progress;

	public IObservable<Unit> LoadCompleted { get; }

	public void Start()
	{
		Observable.FromAsync(() => Task.CompletedTask)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Take(1)
			.SubscribeAsync(_ => LoadWalletAsync())
			.DisposeWith(_disposables);

		_services.EventBus.AsObservable<RpcStatusChanged>()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(x => _nodeStatus = x.Status.Match<ConnectedRpcStatus?>(status => status, _ => null))
			.DisposeWith(_disposables);

		Observable.Interval(TimeSpan.FromSeconds(1))
			.StartWith(0)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(_ => UpdateProgress())
			.DisposeWith(_disposables);
	}

	public void Stop()
	{
		_disposables.Dispose();
	}

	private async Task LoadWalletAsync()
	{
		IsLoading = true;

		try
		{
			await Task.Run(async () => await _services.StartWalletAsync(_wallet));
		}
		catch (OperationCanceledException ex)
		{
			Logger.LogTrace(ex);
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
		}
	}

	private void UpdateProgress()
	{
		var nodeTipHeight = _services.GetTipHeight();

		// Avoid showing a progress of 100% when the Bitcoin full node was not reached yet.
		uint? chainTip = nodeTipHeight > 0 ? nodeTipHeight : null;

		// The node downloads the blockchain from the first block, the wallet starts at a later one (a new wallet starts where Taproot was activated).
		// Until the node gets there, its own progress is all there is to show.
		var nodeBlocks = _nodeStatus is { } nodeStatus ? (uint)nodeStatus.Blocks : nodeTipHeight;
		var isWaitingForNode = _nodeStatus is not null && nodeBlocks < _walletStartHeight;

		SyncProgressCardModel? node = _nodeStatus is { } status
			? new SyncProgressCardModel(0, (uint)status.Blocks, status.Headers > 0 ? (uint)Math.Max(status.Headers, status.Blocks) : null)
			: null;

		_progress.OnNext(new WalletLoadProgress(
			ChainTip: chainTip,
			Blocks: new SyncProgressCardModel(_walletStartHeight, _wallet.KeyManager.GetBestHeight(), isWaitingForNode ? null : chainTip),
			Node: node,
			IsWaitingForNode: isWaitingForNode,
			WalletStartHeight: _walletStartHeight));
	}
}
