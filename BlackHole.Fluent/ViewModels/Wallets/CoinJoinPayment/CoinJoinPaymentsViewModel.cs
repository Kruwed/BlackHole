using System.Collections.ObjectModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Validation;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Userfacing;
using BlackHole.WabiSabi.Client.Batching;
using Address = BlackHole.Userfacing.Address;
using Constants = BlackHole.Helpers.Constants;
using System.Reactive.Disposables.Fluent;
using System.Windows.Input;
using Avalonia.Threading;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Dialogs.Base;
using BlackHole.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets.CoinJoinPayment;

[NavigationMetaData(Title = "Coinjoin Payments", NavigationTarget = NavigationTarget.DialogScreen)]
public partial class CoinJoinPaymentsViewModel : DialogViewModelBase<bool>
{
	private readonly Wallet _wallet;
	private readonly IWalletModel _walletModel;
	private readonly DispatcherTimer _refreshTimer;
	private readonly ShowQrCodeCameraDialog _showQrCodeCameraDialog;
	private Address? _parsedAddress;

	[AutoNotify] private string _to = "";
	[AutoNotify] private decimal? _amountBtc;

	[AutoNotify] private ObservableCollection<CoinJoinPaymentViewModel> _pendingPayments = new();
	[AutoNotify] private ObservableCollection<CoinJoinPaymentViewModel> _inProgressPayments = new();
	[AutoNotify] private ObservableCollection<CoinJoinPaymentViewModel> _completedPayments = new();
	[AutoNotify] private bool _hasAnyPayments;
	[AutoNotify] private bool _hasPendingPayments;
	[AutoNotify] private bool _hasInProgressPayments;
	[AutoNotify] private bool _hasCompletedPayments;
	[AutoNotify] private int _totalPaymentCount;

	/// <summary>
	/// The menu of the Coinjoin button. Before a coinjoin it is the last step: the user can add payments and then starts the coinjoin or changes their mind.
	/// While a coinjoin is running the payments can still be changed, and the menu is where the coinjoin is stopped.
	/// The result is <c>true</c> if the user chose to start, or to stop, the coinjoin.
	/// </summary>
	public CoinJoinPaymentsViewModel(UiContext uiContext, IWalletModel walletModel, Wallet wallet, CoinJoinStateViewModel coinJoinState, ShowQrCodeCameraDialog showQrCodeCameraDialog) : base(uiContext)
	{
		_showQrCodeCameraDialog = showQrCodeCameraDialog;
		StopsCoinjoin = coinJoinState.IsStarted;

		_wallet = wallet;
		_walletModel = walletModel;

		SetupCancel(enableCancel: true, enableCancelOnEscape: true, enableCancelOnPressed: true);

		// A coinjoin cannot be stopped once its round is under way, the button is greyed out then.
		var canExecuteNext = StopsCoinjoin ? coinJoinState.CanStop.ObserveOn(RxApp.MainThreadScheduler) : Observable.Return(true);
		NextCommand = ReactiveCommand.Create(() => Close(DialogResultKind.Normal, true), canExecuteNext);

		// The reason is told while the coinjoin is there but it cannot be stopped.
		IsStopUnavailable = StopsCoinjoin
			? coinJoinState.WhenAnyValue(x => x.IsStarted).CombineLatest(coinJoinState.CanStop, (isStarted, canStop) => isStarted && !canStop).ObserveOn(RxApp.MainThreadScheduler)
			: Observable.Return(false);

		this.ValidateProperty<CoinJoinPaymentsViewModel, string>(x => x.To, ValidateToField);
		this.ValidateProperty<CoinJoinPaymentsViewModel, decimal?>(x => x.AmountBtc, ValidateAmount);

		this.WhenAnyValue<CoinJoinPaymentsViewModel, string>(x => x.To)
			.Skip(1)
			.Subscribe(ParseToField);

		var canAddPayment = this.WhenAnyValue(
				x => x.AmountBtc,
				x => x.To)
			.Select<(decimal?, string), bool>(_ => !string.IsNullOrWhiteSpace(To) && AmountBtc > 0 && !Validations.AnyErrors);

		// The payment is added to the queue that is listed below the fields.
		AddPaymentCommand = ReactiveCommand.CreateFromTask(OnAddPaymentAsync, canAddPayment);
		PasteCommand = ReactiveCommand.CreateFromTask(OnPasteAsync);
		QrCommand = ReactiveCommand.Create(ShowQrCameraDialogAsync);
		CancelPaymentCommand = ReactiveCommand.Create<CoinJoinPaymentViewModel>(OnCancelPayment);

		_refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
		_refreshTimer.Tick += (_, _) => RefreshPayments();
	}

	public ICommand AddPaymentCommand { get; }
	public ICommand CancelPaymentCommand { get; }

	public ICommand PasteCommand { get; }

	public ICommand QrCommand { get; }

	public bool IsQrButtonVisible => UiContext.QrCodeReader.IsPlatformSupported;

	/// <summary><c>true</c> if a coinjoin was running when the menu was opened, so the menu stops it instead of starting one.</summary>
	public bool StopsCoinjoin { get; }

	public string NextText => StopsCoinjoin ? "Stop coinjoin" : "Start coinjoin";

	/// <summary>Whether the running coinjoin cannot be stopped at the moment.</summary>
	public IObservable<bool> IsStopUnavailable { get; }

	public int MaxPaymentsPerRound => 4;

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		base.OnNavigatedTo(isInHistory, disposables);

		RefreshPayments();
		_refreshTimer.Start();

#pragma warning disable CA2000 // Dispose objects before losing scope
		Disposable.Create(() => _refreshTimer.Stop())
			.DisposeWith(disposables);
#pragma warning restore CA2000 // Dispose objects before losing scope
	}

	private async Task ShowQrCameraDialogAsync()
	{
		var textContext = await _showQrCodeCameraDialog(this, _walletModel.Network);

		if (!string.IsNullOrWhiteSpace(textContext))
		{
			To = textContext;
		}
	}

	private async Task OnPasteAsync()
	{
		var text = await ApplicationHelper.GetTextAsync();
		if (!string.IsNullOrWhiteSpace(text))
		{
			To = text.Trim();
		}
	}

	private void ParseToField(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			_parsedAddress = null;
			return;
		}

		var result = AddressParser.Parse(text.Trim(), _walletModel.Network);
		if (result.IsOk)
		{
			_parsedAddress = result.Value;

			// If it's a BIP21 URI with an amount, fill in the amount
			if (_parsedAddress is Address.Bip21Uri bip21 && bip21.Amount.HasValue)
			{
				AmountBtc = bip21.Amount.Value;
			}
		}
		else
		{
			_parsedAddress = null;
		}
	}

	private void ValidateToField(IValidationErrors errors)
	{
		if (string.IsNullOrWhiteSpace(To))
		{
			return;
		}

		var parseResult = AddressParser.Parse(To.Trim(), _walletModel.Network);
		if (!parseResult.IsOk)
		{
			errors.Add(ErrorSeverity.Error, parseResult.Error);
			return;
		}

		// Silent payments are not supported for CoinJoin payments
		if (parseResult.Value is Address.SilentPayment)
		{
			errors.Add(ErrorSeverity.Error, "Silent payments are not supported for coinjoin payments.");
			return;
		}

		if (parseResult.Value is Address.Bip21Uri { Address: Address.SilentPayment })
		{
			errors.Add(ErrorSeverity.Error, "Silent payments are not supported for coinjoin payments.");
		}
	}

	private void ValidateAmount(IValidationErrors errors)
	{
		if (AmountBtc is null)
		{
			return;
		}

		if (AmountBtc > Constants.MaximumNumberOfBitcoins)
		{
			errors.Add(ErrorSeverity.Error, "Amount must be less than the total supply of BTC.");
		}
		else if (AmountBtc < PaymentBatch.MinimumPaymentAmount.ToDecimal(MoneyUnit.BTC))
		{
			// Zero is below the minimum like any other small amount, so the message stays the same while the amount is being typed.
			errors.Add(ErrorSeverity.Error, $"Amount must be at least {PaymentBatch.MinimumPaymentAmount.ToDecimal(MoneyUnit.BTC)} BTC.");
		}
	}

	private async Task OnAddPaymentAsync()
	{
		if (AmountBtc is not { } amountBtc || _parsedAddress is null)
		{
			return;
		}

		var amount = new Money(amountBtc, MoneyUnit.BTC);
		IDestination? destination = _parsedAddress switch
		{
			Address.Bitcoin bitcoin => bitcoin.Address,
			Address.Bip21Uri { Address: Address.Bitcoin bitcoin } => bitcoin.Address,
			_ => null
		};

		if (destination is null)
		{
			return;
		}

		try
		{
			_wallet.AddCoinJoinPayment(destination, amount);

			// The payment is in the queue below, the fields are ready for the next one.
			To = "";
			AmountBtc = null;
			ClearValidations();
			RefreshPayments();
		}
		catch (Exception ex)
		{
			await ShowErrorAsync("Error", ex.Message, "Failed to add payment");
		}
	}

	private void OnCancelPayment(CoinJoinPaymentViewModel payment)
	{
		try
		{
			_wallet.CancelCoinJoinPayment(payment.Id);
			RefreshPayments();
		}
		catch (InvalidOperationException)
		{
			// Payment is no longer pending or was not found
			RefreshPayments();
		}
	}

	private void RefreshPayments()
	{
		var payments = _wallet.BatchedPayments.GetPayments();
		var network = _walletModel.Network;

		var pending = new ObservableCollection<CoinJoinPaymentViewModel>();
		var inProgress = new ObservableCollection<CoinJoinPaymentViewModel>();
		var completed = new ObservableCollection<CoinJoinPaymentViewModel>();

		foreach (var payment in payments)
		{
			var vm = new CoinJoinPaymentViewModel(UiContext, payment, network);
			if (vm.IsPending)
			{
				pending.Add(vm);
			}
			else if (vm.IsInProgress)
			{
				inProgress.Add(vm);
			}
			else if (vm.IsFinished)
			{
				completed.Add(vm);
			}
		}

		PendingPayments = pending;
		InProgressPayments = inProgress;
		CompletedPayments = completed;

		HasPendingPayments = pending.Count > 0;
		HasInProgressPayments = inProgress.Count > 0;
		HasCompletedPayments = completed.Count > 0;
		HasAnyPayments = payments.Count > 0;
		TotalPaymentCount = payments.Count;
	}
}
