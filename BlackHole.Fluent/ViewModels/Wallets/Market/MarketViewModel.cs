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

	/// <summary>Virtual bytes of mining fee the wallet pays for the first point a coin gains, as typed.</summary>
	[AutoNotify] private string _buyRate;

	/// <summary>Virtual bytes of mining fee the wallet asks for the first point of a coin that loses points, as typed.</summary>
	[AutoNotify] private string _sellRate;

	/// <summary>The mining fee rate the wallet posts with its offers, in sats for a virtual byte, as typed.</summary>
	[AutoNotify] private string _makerFeeRate;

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

	/// <summary>
	/// The mining fee rate of the coinjoin the owner makes as a taker, in sats for a virtual byte, as typed.
	/// Empty: what the node estimates.
	/// </summary>
	[AutoNotify] private string _takerFeeRate = "";

	/// <summary>The fee rate that the empty field stands for, as text: what the node estimates now.</summary>
	[AutoNotify(SetterModifier = AccessModifier.Private)] private string _estimatedFeeRate = "";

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
		_buyRate = CoinjoinMessages.RateToString(settings.BuyRate);
		_sellRate = CoinjoinMessages.RateToString(settings.SellRate);
		_makerFeeRate = settings.FeeRate.ToString(CultureInfo.InvariantCulture);
		_offerEntry = settings.OfferEntry;
		_offerSplit = settings.OfferSplit;
		_offerMerge = settings.OfferMerge;

		if (!IsMarketAvailable)
		{
			BookStatus = "The market is turned off: it needs Tor and at least one relay.";
			return;
		}

		// What the owner decides is saved and listed as soon as it is a complete answer: all the fields are numbers.
		this.WhenAnyValue(x => x.IsMakerEnabled, x => x.BuyRate, x => x.SellRate, x => x.MakerFeeRate).ToSignal()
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

		// The fee rate of the taker's coinjoin unless the owner types one.
		eventBus.AsObservable<MiningFeeRatesChanged>()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(e => UpdateEstimatedFeeRate(e.AllFeeEstimate))
			.DisposeWith(_disposables);
		UpdateEstimatedFeeRate(wallet.FeeRateEstimations);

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

		// The fee rate the owner typed, or else what the node estimates.
		FeeRate feeRate;
		if (string.IsNullOrWhiteSpace(TakerFeeRate))
		{
			if (TakerService.GetDefaultFeeRate(_wallet.FeeRateEstimations) is not { } estimated)
			{
				TakerStatus = "The node has no estimate of the mining fee rate yet: type a fee rate next to the button.";
				TakerDetails = null;
				return;
			}

			feeRate = estimated;
		}
		else
		{
			if (CoinjoinMessages.TryParseFeeRate(TakerFeeRate.Trim()) is not { } typed)
			{
				TakerStatus = $"The fee rate of the coinjoin is a number from {FeeRateLimits}.";
				TakerDetails = null;
				return;
			}

			feeRate = typed;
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
				$"Coinjoin broadcast at {CoinjoinMessages.FeeRateToString(feeRate)} sat/vB with {makers} maker{TextHelpers.AddSIfPlural(makers)}: your coins went from {AnonymityPoints.ToDisplayString(taker.ContributedPoints)} to {AnonymityPoints.ToDisplayString(taker.ReceivedPoints)} AP, " +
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
			MakerStatus = $"A price for points is a number from 0 to {MakerSettings.HighestRate:N0} vB, with up to 3 decimals.";
			return;
		}

		if (!decimal.TryParse(MakerFeeRate.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var feeRate)
			|| !MakerSettings.IsValidFeeRate(feeRate))
		{
			MakerStatus = $"The fee rate is a number from {FeeRateLimits}.";
			return;
		}

		Apply(_wallet.KeyManager.GetMakerSettings() with
		{
			Enabled = IsMakerEnabled,
			BuyRate = buyRate,
			SellRate = sellRate,
			FeeRate = feeRate,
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

	/// <summary>What a fee rate can be, for the owner who typed something else.</summary>
	private static string FeeRateLimits =>
		$"{MakerSettings.LowestFeeRate.ToString(CultureInfo.InvariantCulture)} to {MakerSettings.HighestFeeRate.ToString("N0", CultureInfo.InvariantCulture)} sat/vB, with up to 3 decimals";

	private void UpdateEstimatedFeeRate(BlackHole.FeeRateEstimation.FeeRateEstimations? estimations) =>
		EstimatedFeeRate = TakerService.GetDefaultFeeRate(estimations) is { } estimated
			? CoinjoinMessages.FeeRateToString(estimated)
			: "";

	private static bool TryParseRate(string text, out decimal rate)
	{
		var parsed = CoinjoinMessages.TryParseRate(text.Trim());
		rate = parsed ?? 0;
		return parsed is not null;
	}

	private void UpdateMaker(MakerStatus status)
	{
		var settings = _wallet.KeyManager.GetMakerSettings();

		// The settings can also be changed from outside, over the RPC interface.
		if (!_isEdited)
		{
			IsMakerEnabled = settings.Enabled;
			BuyRate = CoinjoinMessages.RateToString(settings.BuyRate);
			SellRate = CoinjoinMessages.RateToString(settings.SellRate);
			MakerFeeRate = settings.FeeRate.ToString(CultureInfo.InvariantCulture);
			OfferEntry = settings.OfferEntry;
			OfferSplit = settings.OfferSplit;
			OfferMerge = settings.OfferMerge;
			_isEdited = false;
		}

		// A payment is gone from the settings when a coinjoin that makes it spent its coin.
		HasPayment = settings.Payment is not null;
		var offers = MakerLiquidity.SelectOffers(_wallet.Coins, settings, _wallet.Network);

		// A payment of exactly the amount of a matched coin takes the whole coin.
		PaymentStatus = settings.Payment is { } payment
			? (payment.IsWholeCoin || offers.Any(x => x.Kind == OfferKind.Exit && x.Coins[0].Amount == payment.Amount)
					? "Pays out the whole coin of "
					: "Pays ")
				+ $"{payment.Amount.ToFormattedString()} BTC to {payment.Address[..12]}…{payment.Address[^6..]}{(payment.Coin is null ? "" : " (signed)")}"
			: "";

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
