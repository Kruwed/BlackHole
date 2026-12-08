using System.Collections.Generic;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using System.Windows.Input;
using NBitcoin;
using NBitcoin.Policy;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.Transactions;
using BlackHole.Exceptions;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.Transactions;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Dialogs.Authorization;
using BlackHole.Fluent.ViewModels.Dialogs.Base;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Logging;
using BlackHole.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets.Send;

[NavigationMetaData(Title = "Transaction Preview")]
public partial class TransactionPreviewViewModel : RoutableViewModel
{
	private readonly Stack<(UnsignedTransactionResult, TransactionInfo)> _undoHistory;
	private readonly Wallet _wallet;
	private readonly IWalletModel _walletModel;
	private readonly SendFlowModel _sendFlow;
	private TransactionInfo _info;
	private TransactionInfo _currentTransactionInfo;
	[AutoNotify] private UnsignedTransactionResult? _transaction;
	[AutoNotify] private string _nextButtonText;
	[AutoNotify] private bool _canUndo;
	[AutoNotify] private bool _isFeeAdjustable = true;
	[AutoNotify] private string _feeAdjustToolTip = "Change transaction fee";

	public TransactionPreviewViewModel(UiContext uiContext, IWalletModel walletModel, SendFlowModel sendFlow) : base(uiContext)
	{
		_undoHistory = new();
		_wallet = sendFlow.Wallet;
		_walletModel = walletModel;
		_sendFlow = sendFlow;

		_info = _sendFlow.TransactionInfo ?? throw new InvalidOperationException($"Missing required TransactionInfo.");
		_currentTransactionInfo = _info.Clone();

		TransactionSummary = new TransactionSummaryViewModel(uiContext, this, walletModel, _info);

		SetupCancel(enableCancel: true, enableCancelOnEscape: true, enableCancelOnPressed: false);
		EnableBack = true;

		if (PreferPsbtWorkflow)
		{
			SkipCommand = ReactiveCommand.CreateFromTask(OnConfirmAsync);
			NextCommand = ReactiveCommand.CreateFromTask(OnExportPsbtAsync);

			_nextButtonText = "Save PSBT file";
		}
		else
		{
			NextCommand = ReactiveCommand.CreateFromTask(OnConfirmAsync);

			_nextButtonText = "Confirm";
		}

		AdjustFeeCommand = ReactiveCommand.CreateFromTask(OnAdjustFeeAsync);

		UndoCommand = ReactiveCommand.Create(
				() =>
				{
					if (_undoHistory.TryPop(out var previous))
					{
						_info = previous.Item2;
						UpdateTransaction(previous.Item1, false);
						CanUndo = _undoHistory.Count != 0;
					}
				});

		ChangeCoinsCommand = ReactiveCommand.CreateFromTask(OnChangeCoinsAsync);
	}

	public TransactionSummaryViewModel TransactionSummary { get; }

	public bool PreferPsbtWorkflow => _walletModel.Settings.PreferPsbtWorkflow;

	public ICommand AdjustFeeCommand { get; }

	public ICommand ChangeCoinsCommand { get; }

	public ICommand UndoCommand { get; }

	private async Task OnExportPsbtAsync()
	{
		if (Transaction is { })
		{
			bool saved = false;
			try
			{
				saved = await TransactionHelpers.ExportTransactionToBinaryAsync(Transaction);
			}
			catch (Exception ex)
			{
				Logger.LogError(ex);
				await ShowErrorAsync("Transaction Export", ex.ToUserFriendlyString(), "Black Hole was unable to export the PSBT.");
			}

			if (saved)
			{
				Navigate().To().Success();
			}
		}
	}

	private void UpdateTransaction(UnsignedTransactionResult unsignedTransaction, bool addToUndoHistory = true)
	{
		if (addToUndoHistory)
		{
			AddToUndoHistory();
		}

		Transaction = unsignedTransaction;
		_currentTransactionInfo = _info.Clone();

		UpdateFeeAdjustability();

		TransactionSummary.UpdateTransaction(unsignedTransaction, _info);
	}

	private void UpdateFeeAdjustability()
	{
		if (Transaction is null || !_info.IsPayToMany)
		{
			IsFeeAdjustable = true;
			FeeAdjustToolTip = "Change transaction fee";
			return;
		}

		var hasSubtractFee = _info.SubtractFee || _info.AdditionalRecipients.Any(r => r.IsSubtractFee);

		if (hasSubtractFee)
		{
			IsFeeAdjustable = true;
			FeeAdjustToolTip = "Change transaction fee";
			return;
		}

		// Check if the transaction has a change output (a wallet output that isn't a recipient destination)
		var destinationScripts = _info.AllRecipients
			.Select(r => r.Destination.GetScriptPubKey())
			.ToHashSet();
		var hasChange = Transaction.InnerWalletOutputs
			.Any(c => !destinationScripts.Contains(c.ScriptPubKey));

		if (hasChange)
		{
			IsFeeAdjustable = true;
			FeeAdjustToolTip = "Change transaction fee";
		}
		else
		{
			// No change output and no SubtractFee — the fee is fixed to the leftover.
			IsFeeAdjustable = false;
			FeeAdjustToolTip = "Fee adjustment is not available because the difference between your inputs and payments is too small. Go back and adjust amounts or use Max on a recipient.";
		}
	}

	private async Task OnAdjustFeeAsync()
	{
		DialogViewModelBase<FeeRate> feeDialog = _info.IsCustomFeeUsed
			? new CustomFeeRateDialogViewModel(UiContext, _info)
			: new SendFeeViewModel(UiContext, _wallet, _info, false);

		var feeDialogResult = await NavigateDialogAsync(feeDialog, feeDialog.DefaultTarget);

		if (feeDialogResult.Kind == DialogResultKind.Normal &&
			feeDialogResult.Result is { } feeRate &&
			feeRate != _info.FeeRate) // Prevent rebuild if the selected fee did not change.
		{
			_info.FeeRate = feeRate;
			await BuildAndUpdateAsync();
		}
	}

	private async Task BuildAndUpdateAsync()
	{
		var newTransaction = await BuildTransactionAsync();

		if (newTransaction is { })
		{
			UpdateTransaction(newTransaction);
		}
	}

	/// <summary>Lets the user change which of the coins selected at the beginning are spent by the transaction.</summary>
	private async Task OnChangeCoinsAsync()
	{
		var currentCoins = _info.Coins.Select(_sendFlow.CoinList.GetCoinModel).ToList();

		var selectedCoins = await Navigate().To().SelectCoinsDialog(_walletModel, currentCoins, _sendFlow).GetResultAsync();

		if (selectedCoins is { })
		{
			if (_info.Coins.ToHashSet().SetEquals(selectedCoins))
			{
				return;
			}

			_info.Coins = selectedCoins;
			await BuildAndUpdateAsync();
		}
	}

	private async Task<bool> InitialiseTransactionAsync()
	{
		if (_info.FeeRate == FeeRate.Zero)
		{
			var feeDialogResult = await NavigateDialogAsync(new SendFeeViewModel(UiContext, _wallet, _info, true));
			if (feeDialogResult.Kind == DialogResultKind.Normal && feeDialogResult.Result is { } newFeeRate)
			{
				_info.FeeRate = newFeeRate;
			}
			else
			{
				return false;
			}
		}

		// Coins are never selected automatically: the transaction spends the coins the user selected.
		if (!_info.Coins.Any())
		{
			_info.Coins = _sendFlow.AvailableCoins.ToArray();
		}

		return true;
	}

	private async Task<UnsignedTransactionResult?> BuildTransactionAsync()
	{
		if (!await InitialiseTransactionAsync())
		{
			return null;
		}

		try
		{
			IsBusy = true;

			return await Task.Run(() => TransactionHelpers.BuildTransaction(_wallet, _info));
		}
		catch (Exception ex) when (ex is NotEnoughFundsException or TransactionFeeOverpaymentException || (ex is InvalidTxException itx && itx.Errors.OfType<FeeTooHighPolicyError>().Any()))
		{
			if (await TransactionFeeHelper.TrySetMaxFeeRateAsync(UiContext, _wallet, _info))
			{
				return await BuildTransactionAsync();
			}

			await ShowErrorAsync(
				"Transaction Building",
				"The selected coins are not enough to cover the payment and the transaction fee. Go back and select more coins or lower the amount.",
				"Black Hole was unable to create your transaction.");

			return null;
		}
		catch (InsufficientBalanceException)
		{
			if (await TransactionFeeHelper.TrySetMaxFeeRateAsync(UiContext, _wallet, _info))
			{
				return await BuildTransactionAsync();
			}

			await ShowErrorAsync(
				"Transaction Building",
				"The selected coins are not enough to cover the payment and the transaction fee. Go back and select more coins or lower the amount.",
				"Black Hole was unable to create your transaction.");

			return null;
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);

			await ShowErrorAsync(
				"Transaction Building",
				ex.ToUserFriendlyString(),
				"Black Hole was unable to create your transaction.");

			return null;
		}
		finally
		{
			IsBusy = false;
		}
	}

	private async Task InitialiseViewModelAsync()
	{
		if (await BuildTransactionAsync() is { } initialTransaction)
		{
			UpdateTransaction(initialTransaction);
		}
		else
		{
			Navigate().Back();
		}
	}

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		base.OnNavigatedTo(isInHistory, disposables);

		if (!isInHistory)
		{
			RxApp.MainThreadScheduler.Schedule(async () => await InitialiseViewModelAsync());
		}
	}

	private async Task OnConfirmAsync()
	{
		try
		{
			var unsignedResult = await Task.Run(() => TransactionHelpers.BuildTransaction(_wallet, _info));
			var signedResult = await AuthorizeAndSignAsync(unsignedResult);
			if (signedResult is { })
			{
				IsBusy = true;

				await SendTransactionAsync(signedResult.Transaction);
				Navigate().To().SendSuccess(signedResult.Transaction);
			}
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
			await ShowErrorAsync(
				"Transaction",
				ex.ToUserFriendlyString(),
				"Black Hole was unable to send your transaction.");
		}
		finally
		{
			IsBusy = false;
		}
	}

	/// <returns>The signed transaction, or <c>null</c> if the user did not authorize it.</returns>
	private async Task<SignedTransactionResult?> AuthorizeAndSignAsync(UnsignedTransactionResult unsignedResult)
	{
		// Ask for the password of the wallet, if there is one.
		if (_walletModel.Auth.HasPassword)
		{
			var authDialog = new PasswordAuthDialogViewModel(UiContext, _walletModel, "Send");
			var authDialogResult = await NavigateDialogAsync(authDialog, authDialog.DefaultTarget, NavigationMode.Clear);

			if (!authDialogResult.Result)
			{
				return null;
			}
		}

		var keyChain = _wallet.KeyChain ?? throw new InvalidOperationException("Cannot sign: wallet is read-only.");
		return unsignedResult.Sign(keyChain);
	}

	private async Task SendTransactionAsync(SmartTransaction transaction)
	{
		await UiContext.Services.SendTransactionAsync(transaction);
	}

	private void AddToUndoHistory()
	{
		if (Transaction is { })
		{
			_undoHistory.Push((Transaction, _currentTransactionInfo));
			CanUndo = true;
		}
	}
}
