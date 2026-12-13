using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using NBitcoin;
using ReactiveUI;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.JoinMarket;
using BlackHole.Services;
using BlackHole.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets.Market;

/// <summary>
/// The Market tab: the offers of the makers as they are listed on the relays, and the offer of this wallet.
/// </summary>
public partial class MarketViewModel : ViewModelBase, IDisposable
{
	private readonly CompositeDisposable _disposables = new();
	private readonly Wallet _wallet;
	private readonly OfferBook? _offerBook;
	private readonly MakerService? _makerService;

	/// <summary>The wallet lists an offer.</summary>
	[AutoNotify] private bool _isMakerEnabled;

	/// <summary>Sats the wallet pays for a point it gains, as typed.</summary>
	[AutoNotify] private string _buyRate;

	/// <summary>Sats the wallet asks for a point it loses, as typed.</summary>
	[AutoNotify] private string _sellRate;

	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _makerStatus = "";
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _liquidity = "";
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _bookStatus = "";
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _hasOffers;

	public MarketViewModel(UiContext uiContext, Wallet wallet) : base(uiContext)
	{
		_wallet = wallet;
		_offerBook = uiContext.Services.GetHostedService<OfferBook>();
		_makerService = uiContext.Services.GetHostedService<MakerService>();
		IsMarketAvailable = _offerBook is not null && _makerService is not null;

		var settings = wallet.KeyManager.GetMakerSettings();
		_isMakerEnabled = settings.Enabled;
		_buyRate = settings.BuyRate.Satoshi.ToString(CultureInfo.InvariantCulture);
		_sellRate = settings.SellRate.Satoshi.ToString(CultureInfo.InvariantCulture);

		if (!IsMarketAvailable)
		{
			BookStatus = "The market is turned off: it needs Tor and at least one relay.";
			return;
		}

		// What the owner decides is saved and listed as soon as it is a complete answer: both rates are numbers.
		this.WhenAnyValue(x => x.IsMakerEnabled, x => x.BuyRate, x => x.SellRate)
			.Skip(1)
			.Do(_ => _isEdited = true)
			.Throttle(TimeSpan.FromMilliseconds(700))
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(_ => SaveSettings())
			.DisposeWith(_disposables);

		var eventBus = uiContext.Services.EventBus;

		eventBus.AsObservable<MakerStatusChanged>()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(e => UpdateMaker(e.Status))
			.DisposeWith(_disposables);

		eventBus.AsObservable<OfferBookChanged>()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(_ => UpdateBook())
			.DisposeWith(_disposables);

		// The coins of the wallet change what it can offer.
		eventBus.AsObservable<WalletRelevantTransactionProcessed>().ToSignal()
			.Merge(eventBus.AsObservable<BlockProcessed>().ToSignal())
			.Throttle(TimeSpan.FromSeconds(1))
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(_ => UpdateMaker(_makerService!.Status))
			.DisposeWith(_disposables);

		UpdateMaker(_makerService!.Status);
		UpdateBook();
	}

	/// <summary>The application has a market: Tor is on and a relay is configured.</summary>
	public bool IsMarketAvailable { get; }

	public ObservableCollection<OfferViewModel> Offers { get; } = [];

	/// <summary>The owner changed something that is not saved yet.</summary>
	private bool _isEdited;

	private void SaveSettings()
	{
		_isEdited = false;

		if (!TryParseRate(BuyRate, out var buyRate) || !TryParseRate(SellRate, out var sellRate))
		{
			MakerStatus = "A rate is a whole number of sats.";
			return;
		}

		var settings = new MakerSettings(IsMakerEnabled, buyRate, sellRate);
		if (settings != _wallet.KeyManager.GetMakerSettings())
		{
			_wallet.KeyManager.SetMakerSettings(settings);
			MakerStatus = IsMakerEnabled ? "Listing the offer…" : "Removing the offer…";
			_makerService?.TriggerRound();
		}
	}

	private static bool TryParseRate(string text, out Money rate)
	{
		rate = Money.Zero;
		if (long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var satoshis) && satoshis <= 100_000_000)
		{
			rate = Money.Satoshis(satoshis);
			return true;
		}

		return false;
	}

	private void UpdateMaker(MakerStatus status)
	{
		// The settings can also be changed from outside, over the RPC interface.
		if (!_isEdited)
		{
			var settings = _wallet.KeyManager.GetMakerSettings();
			IsMakerEnabled = settings.Enabled;
			BuyRate = settings.BuyRate.Satoshi.ToString(CultureInfo.InvariantCulture);
			SellRate = settings.SellRate.Satoshi.ToString(CultureInfo.InvariantCulture);
			_isEdited = false;
		}

		var coins = MakerLiquidity.SelectCoins(_wallet.Coins);
		Liquidity = coins.Length == 0
			? "No matched coin to offer"
			: $"{Money.Satoshis(coins.Sum(x => x.Amount.Satoshi)).ToFormattedString()} BTC in {coins.Length} matched coin{TextHelpers.AddSIfPlural(coins.Length)}";

		MakerStatus = status.State switch
		{
			MakerState.Listed => "Your offer is listed.",
			MakerState.NoMatchedCoins => "Nothing to offer: the wallet has no matched coin that is confirmed.",
			MakerState.NotReachable => "The offer cannot be listed: takers reach a maker through Tor.",
			MakerState.Failed => $"The offer could not be listed: {status.Error}",
			_ => _wallet.KeyManager.GetMakerSettings().Enabled ? "Listing the offer…" : ""
		};
	}

	private void UpdateBook()
	{
		var now = DateTimeOffset.UtcNow;
		var offers = _offerBook!.Offers;

		Offers.Clear();
		foreach (var offer in offers)
		{
			Offers.Add(new OfferViewModel(offer, offer.MakerId == _makerService!.MakerId, now));
		}

		HasOffers = Offers.Count > 0;
		BookStatus = (_offerBook.LastUpdate, HasOffers) switch
		{
			(null, _) => "Reading the offers from the relays…",
			(_, false) => "No offers are listed.",
			_ => ""
		};
	}

	public void Dispose() => _disposables.Dispose();
}
