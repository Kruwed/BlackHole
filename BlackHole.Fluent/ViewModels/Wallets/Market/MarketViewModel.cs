using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using NBitcoin;
using ReactiveUI;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.JoinMarket;
using BlackHole.Services;
using BlackHole.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets.Market;

/// <summary>
/// The Market tab: the offers of the makers as they are listed on the relays, and the offers of this wallet.
/// </summary>
public partial class MarketViewModel : ViewModelBase, IDisposable
{
	private readonly CompositeDisposable _disposables = new();
	private readonly Wallet _wallet;
	private readonly OfferBook? _offerBook;
	private readonly MakerService? _makerService;

	/// <summary>The wallet lists its offers.</summary>
	[AutoNotify] private bool _isMakerEnabled;

	/// <summary>Sats the wallet pays for a point it gains, as typed.</summary>
	[AutoNotify] private string _buyRate;

	/// <summary>Sats the wallet asks for a point it loses, as typed.</summary>
	[AutoNotify] private string _sellRate;

	/// <summary>The lowest mining fee rate of a coinjoin the wallet joins, in sats for a virtual byte, as typed.</summary>
	[AutoNotify] private string _minFeeRate;

	/// <summary>The highest mining fee rate of a coinjoin the wallet joins where it pays a part of the fee, as typed.</summary>
	[AutoNotify] private string _maxFeeRate;

	/// <summary>The kinds of offers the wallet lists by itself.</summary>
	[AutoNotify] private bool _offerEntry;

	[AutoNotify] private bool _offerSplit;
	[AutoNotify] private bool _offerMerge;

	/// <summary>The payment of an Exit offer, as typed: where it goes and how many BTC.</summary>
	[AutoNotify] private string _paymentAddress = "";

	[AutoNotify] private string _paymentAmount = "";

	/// <summary>The payment the wallet offers to make, empty if there is none.</summary>
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _paymentStatus = "";

	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _hasPayment;

	/// <summary>What the wallet lists, or why it lists nothing.</summary>
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _makerStatus = "";
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _bookStatus = "";
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _hasOffers;

	/// <summary>Checks or unchecks all the offers of other makers at once.</summary>
	[AutoNotify] private bool _areAllChecked;

	/// <summary>What became of the coinjoin the owner started as a taker.</summary>
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _takerStatus = "";

	/// <summary>Which offers were left out of that coinjoin and why, one in a line.</summary>
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string? _takerDetails;

	/// <summary>A coinjoin with makers is being made.</summary>
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _isTaking;

	/// <summary>There are offers of other makers to take.</summary>
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _canTake;

	private readonly TakerService? _takerService;
	private readonly Func<IReadOnlyList<SmartCoin>> _getSelectedCoins;

	/// <param name="getSelectedCoins">The coins that are checked on the Coins tab.</param>
	public MarketViewModel(UiContext uiContext, Wallet wallet, Func<IReadOnlyList<SmartCoin>> getSelectedCoins) : base(uiContext)
	{
		_wallet = wallet;
		_getSelectedCoins = getSelectedCoins;
		_takerService = uiContext.Services.GetHostedService<TakerService>();
		TakeCommand = ReactiveCommand.CreateFromTask(TakeAsync, this.WhenAnyValue(x => x.CanTake, x => x.IsTaking, (canTake, isTaking) => canTake && !isTaking));
		OfferPaymentCommand = ReactiveCommand.Create(OfferPayment);
		RemovePaymentCommand = ReactiveCommand.Create(RemovePayment);
		_offerBook = uiContext.Services.GetHostedService<OfferBook>();
		_makerService = uiContext.Services.GetHostedService<MakerService>();
		IsMarketAvailable = _offerBook is not null && _makerService is not null;

		var settings = wallet.KeyManager.GetMakerSettings();
		_isMakerEnabled = settings.Enabled;
		_buyRate = settings.BuyRate.Satoshi.ToString(CultureInfo.InvariantCulture);
		_sellRate = settings.SellRate.Satoshi.ToString(CultureInfo.InvariantCulture);
		_minFeeRate = settings.MinFeeRate.ToString(CultureInfo.InvariantCulture);
		_maxFeeRate = settings.MaxFeeRate.ToString(CultureInfo.InvariantCulture);
		_offerEntry = settings.OfferEntry;
		_offerSplit = settings.OfferSplit;
		_offerMerge = settings.OfferMerge;

		if (!IsMarketAvailable)
		{
			BookStatus = "The market is turned off: it needs Tor and at least one relay.";
			return;
		}

		// What the owner decides is saved and listed as soon as it is a complete answer: all the fields are numbers.
		this.WhenAnyValue(x => x.IsMakerEnabled, x => x.BuyRate, x => x.SellRate, x => x.MinFeeRate, x => x.MaxFeeRate).ToSignal()
			.Merge(this.WhenAnyValue(x => x.OfferEntry, x => x.OfferSplit, x => x.OfferMerge).ToSignal())
			.Skip(2)
			.Do(_ => _isEdited = true)
			.Throttle(TimeSpan.FromMilliseconds(700))
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(_ => SaveSettings())
			.DisposeWith(_disposables);

		this.WhenAnyValue(x => x.AreAllChecked)
			.Skip(1)
			.Subscribe(isChecked =>
			{
				foreach (var offer in Offers.Where(x => x.CanBeTaken))
				{
					offer.IsChecked = isChecked;
				}
			})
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

	/// <summary>
	/// Starts a coinjoin as the taker with the coins checked on the Coins tab: with the offers that are checked,
	/// or with whichever of the listed offers are worth it when none is checked.
	/// </summary>
	public ICommand TakeCommand { get; }

	/// <summary>Lists an Exit offer that makes the payment that is typed.</summary>
	public ICommand OfferPaymentCommand { get; }

	/// <summary>Takes the payment of the Exit offer back.</summary>
	public ICommand RemovePaymentCommand { get; }

	private async Task TakeAsync()
	{
		var coins = _getSelectedCoins();
		if (coins.Count == 0)
		{
			TakerStatus = "Check the coins for the coinjoin on the Coins tab first.";
			TakerDetails = null;
			return;
		}

		if (_wallet.FeeRateEstimations?.GetFeeRate(TakerService.DefaultConfirmationTarget) is not { } feeRate)
		{
			TakerStatus = "The mining fee rate is not known yet.";
			TakerDetails = null;
			return;
		}

		IsTaking = true;
		TakerDetails = null;
		try
		{
			// Makers come and go: the offers are read again right before they are taken.
			var checkedKeys = Offers.Where(x => x.IsChecked && x.CanBeTaken).Select(x => x.Offer.Key).ToHashSet();
			TakerStatus = "Reading the offers…";
			try
			{
				await _offerBook!.TriggerAndWaitRoundAsync(TimeSpan.FromSeconds(90));
			}
			catch (OperationCanceledException)
			{
				// The relays did not answer in time. The offers that are known are tried.
			}

			var listed = _offerBook!.Offers.Where(x => x.MakerId != _makerService!.MakerId).ToArray();
			var offers = checkedKeys.Count == 0 ? listed : listed.Where(x => checkedKeys.Contains(x.Key)).ToArray();
			if (offers.Length == 0)
			{
				TakerStatus = "No coinjoin: the offers are not listed any more.";
				return;
			}

			TakerStatus = $"Asking {offers.Length} maker{TextHelpers.AddSIfPlural(offers.Length)}…";
			var result = await Task.Run(() => _takerService!.TakeAsync(_wallet, coins, offers, feeRate, dropCostly: checkedKeys.Count == 0, CancellationToken.None));
			var makers = result.Plan.Participants.Count - 1;
			var balance = result.Plan.TakerBalance;
			var taker = result.Plan.Taker;
			TakerStatus =
				$"Coinjoin broadcast with {makers} maker{TextHelpers.AddSIfPlural(makers)}: your coins went from {AnonymityPoints.ToDisplayString(taker.ContributedPoints)} to {AnonymityPoints.ToDisplayString(taker.ReceivedPoints)} AP, " +
				(balance >= Money.Zero ? $"earned {balance.Satoshi:N0} sats." : $"cost {(-balance).Satoshi:N0} sats.") +
				(result.LeftOut.Count > 0 ? $" {result.LeftOut.Count} offer{TextHelpers.AddSIfPlural(result.LeftOut.Count)} left out." : "");
			TakerDetails = result.LeftOut.Count > 0
				? string.Join("\n", result.LeftOut.Select(x => $"{x.Key[..8]}…{x.Key[x.Key.LastIndexOf(':')..]}  {x.Value}"))
				: null;
		}
		catch (Exception ex)
		{
			TakerStatus = $"No coinjoin: {ex.Message}";
		}
		finally
		{
			IsTaking = false;
		}
	}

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

		if (!decimal.TryParse(MinFeeRate.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var minFeeRate)
			|| !decimal.TryParse(MaxFeeRate.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var maxFeeRate)
			|| !MakerSettings.IsValidFeeRateRange(minFeeRate, maxFeeRate))
		{
			MakerStatus = $"The fee rates are numbers from {MakerSettings.DefaultMinFeeRate:0} to {MakerSettings.HighestFeeRate:N0} sat/vB, the lowest first.";
			return;
		}

		Apply(_wallet.KeyManager.GetMakerSettings() with
		{
			Enabled = IsMakerEnabled,
			BuyRate = buyRate,
			SellRate = sellRate,
			MinFeeRate = minFeeRate,
			MaxFeeRate = maxFeeRate,
			OfferEntry = OfferEntry,
			OfferSplit = OfferSplit,
			OfferMerge = OfferMerge
		});
	}

	private void OfferPayment()
	{
		if (!decimal.TryParse(PaymentAmount.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var btc)
			|| btc <= 0
			|| btc > BlackHole.Helpers.Constants.MaximumNumberOfBitcoins)
		{
			MakerStatus = "The amount of the payment is a number of BTC.";
			return;
		}

		var payment = new ExitPayment(PaymentAddress.Trim(), Money.Coins(btc));
		if (MakerLiquidity.TryGetPaymentScript(payment, _wallet.Network) is null)
		{
			MakerStatus = "The payment of an Exit offer goes to a Taproot address.";
			return;
		}

		if (payment.Amount < Settlement.MinOutput)
		{
			MakerStatus = $"The smallest payment is {Settlement.MinOutput.Satoshi} sats.";
			return;
		}

		PaymentAddress = "";
		PaymentAmount = "";
		Apply(_wallet.KeyManager.GetMakerSettings() with { Payment = payment });
		UpdateMaker(_makerService!.Status);
	}

	private void RemovePayment()
	{
		Apply(_wallet.KeyManager.GetMakerSettings() with { Payment = null });
		UpdateMaker(_makerService!.Status);
	}

	private void Apply(MakerSettings settings)
	{
		if (settings != _wallet.KeyManager.GetMakerSettings())
		{
			_wallet.KeyManager.SetMakerSettings(settings);
			MakerStatus = settings.Enabled ? "Listing the offers…" : "Removing the offers…";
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
		var settings = _wallet.KeyManager.GetMakerSettings();

		// The settings can also be changed from outside, over the RPC interface.
		if (!_isEdited)
		{
			IsMakerEnabled = settings.Enabled;
			BuyRate = settings.BuyRate.Satoshi.ToString(CultureInfo.InvariantCulture);
			SellRate = settings.SellRate.Satoshi.ToString(CultureInfo.InvariantCulture);
			MinFeeRate = settings.MinFeeRate.ToString(CultureInfo.InvariantCulture);
			MaxFeeRate = settings.MaxFeeRate.ToString(CultureInfo.InvariantCulture);
			OfferEntry = settings.OfferEntry;
			OfferSplit = settings.OfferSplit;
			OfferMerge = settings.OfferMerge;
			_isEdited = false;
		}

		// A payment is gone from the settings when a coinjoin that makes it spent its coin.
		HasPayment = settings.Payment is not null;
		PaymentStatus = settings.Payment is { } payment
			? $"Pays {payment.Amount.ToFormattedString()} BTC to {payment.Address[..12]}…{payment.Address[^6..]}{(payment.Coin is null ? "" : " (signed)")}"
			: "";

		var offers = MakerLiquidity.SelectOffers(_wallet.Coins, settings, _wallet.Network);
		var offered = string.Join("  ·  ", offers.Select(x => $"{x.Kind} {x.Value.ToFormattedString()} BTC"));

		MakerStatus = status.State switch
		{
			MakerState.Listed => $"Listed:  {string.Join("  ·  ", (status.Offers ?? []).Select(x => $"{x.Kind} {x.Value.ToFormattedString()} BTC"))}",
			MakerState.NothingToOffer when settings.Payment is not null =>
				"Nothing to offer: no confirmed matched coin is large enough for the payment, and there is no coin for the kinds that are checked.",
			MakerState.NothingToOffer => "Nothing to offer: the wallet has no confirmed coin for the kinds of offers that are checked.",
			MakerState.Locked => "The offers are not listed while the wallet is locked.",
			MakerState.NotReachable => "The offers cannot be listed: takers reach a maker through Tor.",
			MakerState.Failed => $"The offers could not be listed: {status.Error}",
			_ when settings.Enabled => "Listing the offers…",
			_ => offers.Count == 0 ? "No coin to offer" : $"Can offer:  {offered}"
		};
	}

	private void UpdateBook()
	{
		var now = DateTimeOffset.UtcNow;
		var offers = _offerBook!.Offers;
		var checkedKeys = Offers.Where(x => x.IsChecked).Select(x => x.Offer.Key).ToHashSet();

		Offers.Clear();
		foreach (var offer in offers)
		{
			var isOwn = offer.MakerId == _makerService!.MakerId;
			Offers.Add(new OfferViewModel(offer, isOwn, now) { IsChecked = !isOwn && (AreAllChecked || checkedKeys.Contains(offer.Key)) });
		}

		HasOffers = Offers.Count > 0;
		CanTake = _takerService is not null && Offers.Any(x => !x.IsOwn);
		BookStatus = (_offerBook.LastUpdate, HasOffers) switch
		{
			(null, _) => "Reading the offers from the relays…",
			(_, false) => "No offers are listed.",
			_ => ""
		};
	}

	public void Dispose() => _disposables.Dispose();
}
