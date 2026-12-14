using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using ReactiveUI;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.JoinMarket;

namespace BlackHole.Fluent.ViewModels.Wallets.Coins;

public partial class CoinViewModel : CoinListItem
{
	/// <summary>
	/// The user selected the coin for the coinjoin that is started. The coin belongs to that coinjoin until it is stopped or it is done,
	/// also while the coin waits to be registered in a round.
	/// </summary>
	[AutoNotify] private bool _isReservedForCoinjoin;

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

		// The points of a matched coin arrive later: the Bitcoin full node is asked where the inputs of its transaction come from.
		this.WhenAnyValue(x => x.Coin.AnonymityPoints)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(UpdatePoints)
			.DisposeWith(_disposables);

		this.WhenAnyValue(x => x.CanBeSelected)
			.Where(b => !b)
			.Do(_ => IsSelected = false)
			.Subscribe();

		if (!canSelectWhenCoinjoining)
		{
			// A coin that belongs to a coinjoin cannot be used for anything else: the coin is in a round, or it waits for one
			// because the user selected it for the coinjoin that is started. The round reports from its own thread.
			CanBeSelected = !coin.IsCoinJoinInProgress;
			this.WhenAnyValue(
					x => x.Coin.IsCoinJoinInProgress,
					x => x.IsReservedForCoinjoin,
					(isCoinJoinInProgress, isReservedForCoinjoin) => !isCoinJoinInProgress && !isReservedForCoinjoin)
				.ObserveOn(RxApp.MainThreadScheduler)
				.BindTo(this, x => x.CanBeSelected)
				.DisposeWith(_disposables);
		}
	}

	public CoinModel Coin { get; }

	public override string Key => Coin.Key.ToString();

	private void UpdatePoints(decimal? points)
	{
		Points = points;
		PointsText = points is { } known ? $"{AnonymityPoints.ToDisplayString(known)} AP" : "? AP";
		PointsToolTip = points switch
		{
			null => "The anonymity points of this coin are not known yet",
			0 => "This coin carries no anonymity points",
			_ => $"This coin carries {AnonymityPoints.ToDisplayString(points.Value)} anonymity point{(points.Value == 1 ? "" : "s")}"
		};
	}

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
