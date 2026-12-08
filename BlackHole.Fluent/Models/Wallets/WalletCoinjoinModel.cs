using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using NBitcoin;
using ReactiveUI;
using BlackHole.Fluent.Infrastructure;
using BlackHole.WabiSabi.Client.CoinJoin.Manager;
using BlackHole.WabiSabi.Client.CoinJoinProgressEvents;
using BlackHole.WabiSabi.Client.StatusChangedEvents;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

/// <summary>
/// Coinjoins are started by the user for a selection of coins and they consist of a single round:
/// they are over as soon as one coinjoin transaction is broadcast.
/// </summary>
[AppLifetime]
public partial class WalletCoinjoinModel : ReactiveObject
{
	private readonly Wallet _wallet;
	private readonly CoinJoinManager _coinJoinManager;
	[AutoNotify] private bool _isCoinjoining;

	public WalletCoinjoinModel(Wallet wallet, CoinJoinManager coinjoinManager)
	{
		_wallet = wallet;
		_coinJoinManager = coinjoinManager;

		StatusUpdated = Observable
			.FromEventPattern<StatusChangedEventArgs>(_coinJoinManager, nameof(CoinJoinManager.StatusChanged))
			.Where(x => x.EventArgs.Wallet == wallet)
			.Select(x => x.EventArgs)
			.Where(x => x is WalletStartedCoinJoinEventArgs or WalletStoppedCoinJoinEventArgs or StartErrorEventArgs
				or CoinJoinStatusEventArgs or CompletedEventArgs or StartedEventArgs)
			.ObserveOn(RxApp.MainThreadScheduler);

		var coinjoinInputStarted =
			StatusUpdated.OfType<CoinJoinStatusEventArgs>()
						 .Where(e => e.CoinJoinProgressEventArgs is EnteringInputRegistrationPhase)
						 .Select(_ => true);

		var coinjoinStarted =
			StatusUpdated.OfType<StartedEventArgs>()
				.Select(_ => true);

		var coinjoinStopped =
			StatusUpdated.OfType<WalletStoppedCoinJoinEventArgs>()
				.Select(_ => false);

		var coinjoinCompleted =
			StatusUpdated.OfType<CompletedEventArgs>()
				.Select(_ => false);

		IsRunning =
			coinjoinInputStarted.Merge(coinjoinStopped)
				.Merge(coinjoinCompleted)
						   .ObserveOn(RxApp.MainThreadScheduler);

		IsRunning.BindTo(this, x => x.IsCoinjoining);

		IsStarted =
			coinjoinStarted.Merge(coinjoinStopped)
				.ObserveOn(RxApp.MainThreadScheduler);
	}

	/// <summary>Maximum number of coins that can be selected for a coinjoin.</summary>
	public int MaxSelectableCoins => CoinJoinManager.MaxInputsRegistrableByWallet;

	public IObservable<StatusChangedEventArgs> StatusUpdated { get; }

	/// <summary><c>true</c> while the wallet participates in a round.</summary>
	public IObservable<bool> IsRunning { get; }

	/// <summary><c>true</c> from the moment the user starts a coinjoin until its coinjoin transaction is made or the coinjoin is stopped.</summary>
	public IObservable<bool> IsStarted { get; }

	/// <summary>Gets the coins of the wallet that can be selected for a coinjoin.</summary>
	public IEnumerable<OutPoint> GetSelectableCoins() =>
		_coinJoinManager.GetSelectableCoins(_wallet).Select(x => x.Outpoint).ToArray();

	/// <summary>Starts a single round coinjoin with the coins selected by the user.</summary>
	public void Start(IEnumerable<OutPoint> selectedCoins)
	{
		_coinJoinManager.RequestCoinJoinStart(_wallet, selectedCoins);
	}

	public void Stop()
	{
		_coinJoinManager.RequestCoinJoinStop(_wallet);
	}
}
