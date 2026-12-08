using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using BlackHole.BitcoinRpc;
using BlackHole.Fluent.Extensions;
using BlackHole.Helpers;
using BlackHole.Services;

namespace BlackHole.Fluent.Models.Wallets;

public partial class HealthMonitor : ReactiveObject
{
	[AutoNotify] private decimal _priorityFee;
	[AutoNotify] private uint _blockchainTip;
	[AutoNotify] private uint _clientTip;
	[AutoNotify] private TorStatus _torStatus;
	[AutoNotify] private Result<ConnectedRpcStatus, string> _bitcoinRpcStatus;
	[AutoNotify] private HealthMonitorState _state;

	private const string NoBitcoinRpcConfigured = "Not configured";
	private const string NoBitcoinRpcDetected = "Not detected";

	public HealthMonitor(IServices services)
	{
		// Do not make it dynamic, because if you change this config settings only next time will it activate.
		UseTor = services.GetUseTor();
		TorStatus = UseTor == TorMode.Disabled ? TorStatus.TurnedOff : TorStatus.NotRunning;

		var isNodeConfigured = services.Config.RunBitcoinNode || !string.IsNullOrWhiteSpace(services.Config.BitcoinRpcUri);
		var statusMessage = isNodeConfigured ? NoBitcoinRpcDetected : NoBitcoinRpcConfigured;
		_bitcoinRpcStatus = Result<ConnectedRpcStatus, string>.Fail(statusMessage);

		// Priority Fee
		services.EventBus.AsObservable<MiningFeeRatesChanged>()
			.Select(e => e.AllFeeEstimate.Estimations.FirstOrDefault(x => x.Key == 2).Value)
			.WhereNotNull()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(priorityFee => PriorityFee = priorityFee.SatoshiPerByte);

		// Blockchain Tip
		services.EventBus.AsObservable<NetworkTipHeightChanged>()
			.Select(value => value.Height)
			.WhereNotNull()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(blockchainTip => BlockchainTip = blockchainTip);

		// Local Tip
		services.EventBus.AsObservable<ClientTipHeightChanged>()
			.Select(value => value.Height)
			.WhereNotNull()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(clientTip => ClientTip = clientTip);

		// Tor Status
		services.EventBus.AsObservable<TorConnectionStateChanged>()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Select(status => (UseTor, status.IsTorRunning) switch
			{
				(TorMode.Disabled, _) => TorStatus.TurnedOff,
				(_, true) => TorStatus.Running,
				(_, false) => TorStatus.NotRunning
			})
			.BindTo(this, x => x.TorStatus)
			.DisposeWith(Disposables);

		// Bitcoin Core Status
		services.EventBus.AsObservable<RpcStatusChanged>()
			.Select(x => x.Status)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(x => BitcoinRpcStatus = x)
			.DisposeWith(Disposables);

		// State
		this.WhenAnyValue(
				x => x.TorStatus,
				x => x.BlockchainTip,
				x => x.ClientTip,
				x => x.BitcoinRpcStatus)
			.Throttle(TimeSpan.FromMilliseconds(100))
			.ObserveOn(RxApp.MainThreadScheduler)
			.Select(_ => GetState())
			.BindTo(this, x => x.State)
			.DisposeWith(Disposables);
	}

	public TorMode UseTor { get; }

	private CompositeDisposable Disposables { get; } = new();

	public void Dispose()
	{
		Disposables.Dispose();
	}

	private HealthMonitorState GetState()
	{
		var torConnected = UseTor == TorMode.Disabled || TorStatus == TorStatus.Running;

		// The Bitcoin full node is the only source of blockchain data, so the wallet is not ready without it.
		return _bitcoinRpcStatus.Match(
			r => !r.Synchronized
				? HealthMonitorState.BitcoinRpcSynchronizing
				: !torConnected || BlockchainTip == 0 || BlockchainTip > ClientTip
					? HealthMonitorState.Loading
					: HealthMonitorState.Ready,
			e => HealthMonitorState.BitcoinRpcIssueDetected);
	}
}
