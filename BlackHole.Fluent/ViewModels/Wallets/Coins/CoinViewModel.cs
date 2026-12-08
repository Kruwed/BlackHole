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
		IsConfirmed = coin.IsConfirmed;
		IsBanned = coin.IsBanned;
		var confirmationCount = coin.Confirmations;
		ConfirmationStatus = $"{confirmationCount} confirmation{TextHelpers.AddSIfPlural((int)confirmationCount)}";
		BannedUntilUtcToolTip = coin.BannedUntilUtcToolTip;
		BannedUntilUtc = coin.BannedUntilUtc;
		IsSelected = false;
		this.WhenAnyValue(x => x.Coin.IsCoinJoinInProgress).BindTo(this, x => x.IsCoinjoining).DisposeWith(_disposables);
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

	public string ShortenedAddress => BtcAddress is { } address ? Address.ShortenAddress(address) : "";

	public override string Key => Coin.Key.ToString();
}
