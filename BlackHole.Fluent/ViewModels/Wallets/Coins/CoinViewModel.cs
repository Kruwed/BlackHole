using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using ReactiveUI;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets.Coins;

public class CoinViewModel : CoinListItem
{
	public CoinViewModel(UiContext uiContext, CoinModel coin, bool canSelectWhenCoinjoining) : base(uiContext)
	{
		Coin = coin;
		BtcAddress = coin.BtcAddress;
		Amount = new Amount(coin.Amount);
		IsSelected = false;

		// The state of the coin changes while it is listed: it gets confirmed, it joins and leaves rounds, it gets banned.
		UpdateStatus();
		this.WhenAnyValue(
				x => x.Coin.IsCoinJoinInProgress,
				x => x.Coin.IsBanned,
				x => x.Coin.IsConfirmed,
				x => x.Coin.Confirmations,
				x => x.Coin.BannedUntilUtcToolTip)
			.Skip(1)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(_ => UpdateStatus())
			.DisposeWith(_disposables);

		this.WhenAnyValue(x => x.CanBeSelected)
			.Where(b => !b)
			.Do(_ => IsSelected = false)
			.Subscribe();

		if (!canSelectWhenCoinjoining)
		{
			this.WhenAnyValue(x => x.Coin.IsCoinJoinInProgress, b => !b).BindTo(this, x => x.CanBeSelected).DisposeWith(_disposables);
		}
	}

	public CoinModel Coin { get; }

	public override string Key => Coin.Key.ToString();

	/// <summary>
	/// A coin has one symbol. What is happening to the coin comes first: a coin in a round or a banned coin does not show that it is confirmed.
	/// </summary>
	private void UpdateStatus()
	{
		Status = Coin switch
		{
			{ IsCoinJoinInProgress: true } => CoinStatus.Coinjoining,
			{ IsBanned: true } => CoinStatus.Banned,
			{ IsConfirmed: true } => CoinStatus.Confirmed,
			_ => CoinStatus.Pending
		};

		StatusToolTip = Status switch
		{
			CoinStatus.Coinjoining => "Coinjoining",
			CoinStatus.Banned => Coin.BannedUntilUtcToolTip,
			CoinStatus.Confirmed => $"{Coin.Confirmations} confirmation{TextHelpers.AddSIfPlural((int)Coin.Confirmations)}",
			_ => "Pending"
		};
	}
}
