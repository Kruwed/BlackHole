using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using NBitcoin;
using ReactiveUI;
using System.Reactive.Linq;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.Services;

namespace BlackHole.Fluent.Models.Wallets;

public partial class CoinModel : ReactiveObject
{
	private readonly IServices _services;
	private bool _subscribedToCoinChanges;

	[AutoNotify] private bool _isCoinJoinInProgress;
	[AutoNotify] private bool _isBanned;
	[AutoNotify] private string? _bannedUntilUtcToolTip;
	[AutoNotify] private string? _confirmedToolTip;
	[AutoNotify] private uint _confirmations;
	[AutoNotify] private bool _isConfirmed;
	[AutoNotify] private decimal? _anonymityPoints;

	public CoinModel(SmartCoin coin, Network network, IServices services)
	{
		_services = services;
		Coin = coin;
		Amount = coin.Amount;
		BtcAddress = coin.ScriptPubKey.GetDestinationAddress(network)?.ToString();

		Key = coin.Outpoint.GetHashCode();

		IsConfirmed = coin.Confirmed;
		AnonymityPoints = coin.AnonymityPoints;
		IsCoinJoinInProgress = coin.CoinJoinInProgress;
		IsBanned = coin.IsBanned;
		BannedUntilUtcToolTip = GetBannedToolTip(coin.BannedUntilUtc);

		var confirmations = coin.GetConfirmations(services.GetTipHeight());
		Confirmations = confirmations;
		ConfirmedToolTip = TextHelpers.GetConfirmationText(confirmations);
	}

	private SmartCoin Coin { get; }

	public Money Amount { get; }

	public string? BtcAddress { get; }

	public int Key { get; }

	public OutPoint Outpoint => Coin.Outpoint;

	/// <summary>Subscribes to property changes of underlying SmartCoin.</summary>
	/// <remarks>This method is not thread safe. Make sure it's not called concurrently.</remarks>
	public void SubscribeToCoinChanges(CompositeDisposable disposable)
	{
		if (_subscribedToCoinChanges)
		{
			return;
		}

		disposable.Add(Disposable.Create(() => _subscribedToCoinChanges = false));

		this.WhenAnyValue(c => c.Coin.Confirmed).BindTo(this, x => x.IsConfirmed).DisposeWith(disposable);
		this.WhenAnyValue(c => c.Coin.AnonymityPoints).BindTo(this, x => x.AnonymityPoints).DisposeWith(disposable);
		this.WhenAnyValue(c => c.Coin.CoinJoinInProgress).BindTo(this, x => x.IsCoinJoinInProgress).DisposeWith(disposable);
		this.WhenAnyValue(c => c.Coin.BannedUntilUtc).Subscribe(x => BannedUntilUtcToolTip = GetBannedToolTip(x)).DisposeWith(disposable);

		// A ban ends when its time is up. Nothing changes on the coin then, so a timer tells when it is over.
		this.WhenAnyValue(c => c.Coin.BannedUntilUtc)
			.Select(bannedUntil => bannedUntil is { } until && until > DateTimeOffset.UtcNow
				? Observable.Timer(until, RxApp.MainThreadScheduler).Select(_ => false).StartWith(true)
				: Observable.Return(false))
			.Switch()
			.BindTo(this, x => x.IsBanned)
			.DisposeWith(disposable);

		// The number of the confirmations grows with every new block.
		this.WhenAnyValue(c => c.Coin.Height).ToSignal()
			.Merge(_services.EventBus.AsObservable<NetworkTipHeightChanged>().ToSignal())
			.Select(_ => Coin.GetConfirmations(_services.GetTipHeight()))
			.Subscribe(
				confirmations =>
				{
					Confirmations = confirmations;
					ConfirmedToolTip = TextHelpers.GetConfirmationText(confirmations);
				}).DisposeWith(disposable);

		_subscribedToCoinChanges = true;
	}

	private static string? GetBannedToolTip(DateTimeOffset? bannedUntil) =>
		bannedUntil is { } until ? $"Banned from coinjoining until {until.ToUserFacingString()}" : null;

	public bool IsSameAddress(CoinModel anotherCoin) => anotherCoin.Coin.HdPubKey == Coin.HdPubKey;

	public bool IsSame(CoinModel anotherCoin) => anotherCoin.Coin.Outpoint == Coin.Outpoint;

	// TODO: Leaky abstraction. This shouldn't exist.
	public SmartCoin GetSmartCoin() => Coin;
}
