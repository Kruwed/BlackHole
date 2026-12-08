using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading.Tasks;
using ReactiveUI;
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
public record WalletLoadProgress(uint? ChainTip, SyncProgressCardModel Blocks);

public partial class WalletLoadWorkflow
{
	private readonly IServices _services;
	private readonly CompositeDisposable _disposables = new();
	private readonly Wallet _wallet;
	private readonly Subject<WalletLoadProgress> _progress;
	[AutoNotify] private bool _isLoading;

	// The height the progress of syncing the wallet is measured from.
	private readonly uint _walletStartHeight;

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

		_progress.OnNext(new WalletLoadProgress(
			ChainTip: chainTip,
			Blocks: new SyncProgressCardModel(_walletStartHeight, _wallet.KeyManager.GetBestHeight(), chainTip)));
	}
}
