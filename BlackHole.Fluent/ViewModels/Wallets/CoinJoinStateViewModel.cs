using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.State;
using BlackHole.Fluent.ViewModels.Wallets.Coinjoins;
using BlackHole.WabiSabi.Client.CoinJoinProgressEvents;
using BlackHole.WabiSabi.Client.StatusChangedEvents;
using BlackHole.WabiSabi.Coordinator.Rounds;
using BlackHole.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets;

/// <summary>
/// Controls the coinjoin of the wallet. A coinjoin is started by the user for the coins the user selects
/// and it is over after a single coinjoin transaction.
/// </summary>
[AppLifetime]
public partial class CoinJoinStateViewModel : ViewModelBase
{
	private const string WaitingMessage = "Awaiting coinjoin";
	private const string CoinjoinMiningFeeRateTooHighMessage = "Mining fee rate was too high, retrying...";
	private const string MinInputCountTooLowMessage = "Min input count was too low, retrying...";
	private const string StoppedMessage = "Coinjoin is stopped";
	private const string PressPlayToStartMessage = "Press Play to select coins";
	private const string RoundSucceedMessage = "Coinjoin successful!";
	private const string RoundFinishedMessage = "Round ended, awaiting next round";
	private const string AbortedNotEnoughAlicesMessage = "Insufficient participants, retrying...";
	private const string CoinJoinInProgress = "Coinjoin in progress";
	private const string InputRegistrationMessage = "Awaiting other participants";
	private const string WaitingForBlameRoundMessage = "Awaiting the blame round";
	private const string WaitingRoundMessage = "Awaiting a round";
	private const string NoCoinsEligibleToMixMessage = "The selected coins cannot be coinjoined";
	private const string UserInSendWorkflowMessage = "Awaiting closure of send dialog";
	private const string GeneralErrorMessage = "Awaiting valid conditions";
	private const string NoCoordinatorConfiguredMessage = "No coordinator is configured. Set one in the settings";
	private const string WaitingForConfirmedFunds = "The selected coins are not confirmed";
	private const string CoinsRejectedMessage = "The selected coins are rejected from coinjoining";
	private const string OnlyImmatureCoinsAvailableMessage = "The selected coins are immature";
	private const string CoordinatorLiedMessage = "Coordinator lied and might be malicious!";

	private readonly IWalletModel _wallet;
	private readonly Wallet _walletInstance;
	private readonly StateMachine<State, Trigger> _stateMachine;
	private readonly DispatcherTimer _countdownTimer;

	[AutoNotify] private bool _playVisible;
	[AutoNotify] private bool _playEnabled = true;
	[AutoNotify] private bool _stopSpreading;
	[AutoNotify] private bool _stopVisible;
	[AutoNotify] private string _currentStatus = "";
	[AutoNotify] private double _progressValue;
	[AutoNotify] private string _leftText = "";
	[AutoNotify] private string _rightText = "";
	[AutoNotify] private bool _isInCriticalPhase;
	[AutoNotify] private bool _isCountDownDelayHappening;

	private DateTimeOffset _countDownStartTime;
	private DateTimeOffset _countDownEndTime;

	/// <summary>The message to show once the coinjoin is stopped, if stopping has a reason the user should know about.</summary>
	private string? _stopReason;

	public CoinJoinStateViewModel(UiContext uiContext, IWalletModel wallet, Wallet walletInstance, WalletCoinjoinModel walletCoinjoinModel) : base(uiContext)
	{
		_wallet = wallet;
		_walletInstance = walletInstance;

		walletCoinjoinModel.StatusUpdated
					   .Do(ProcessStatusChange)
					   .Subscribe();

		var initialState = wallet.IsWatchOnlyWallet ? State.Disabled : State.Stopped;

		_stateMachine = new StateMachine<State, Trigger>(initialState);

		ConfigureStateMachine();

		PlayCommand = ReactiveCommand.CreateFromTask(async () =>
		{
			// Coins are never selected automatically: the user decides which coins take part in the coinjoin.
			var dialog = new SelectCoinjoinCoinsViewModel(UiContext, _wallet, walletCoinjoinModel);
			var result = await UiContext.Navigate().NavigateDialogAsync(dialog, NavigationTarget.DialogScreen);

			if (result.Result is { } selectedCoins)
			{
				var outpoints = selectedCoins.Select(x => x.Outpoint).ToArray();
				if (outpoints.Length > 0)
				{
					_stopReason = null;
					walletCoinjoinModel.Start(outpoints);
				}
			}
		});

		var stopCommandCanExecute =
			this.WhenAnyValue(
				x => x.IsInCriticalPhase,
				x => x.StopSpreading,
				(isInCriticalPhase, stopSpreading) => !isInCriticalPhase && !stopSpreading);

		StopCommand = ReactiveCommand.Create(walletCoinjoinModel.Stop, stopCommandCanExecute);

		_countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
		_countdownTimer.Tick += (_, _) => _stateMachine.Fire(Trigger.Tick);

		_stateMachine.Start();

		NavigateToCoordinatorSettingsCommand = ReactiveCommand.CreateFromTask(async () =>
		{
			if (UiContext.MainViewModel is { } mainViewModel)
			{
				await mainViewModel.SettingsPage.ActivateCoordinatorTabAsync();
			}
		});
		CoinJoinPaymentsCommand = ReactiveCommand.Create(() => UiContext.Navigate(NavigationTarget.DialogScreen).To().CoinJoinPayments(_wallet, _walletInstance));
	}

	private enum State
	{
		Invalid = 0,
		Disabled,
		Stopped,
		Playing,
	}

	private enum Trigger
	{
		Invalid = 0,
		Tick,
		WalletStartedCoinJoin,
		WalletStoppedCoinJoin,
	}

	private bool IsCountDownFinished => GetRemainingTime() <= TimeSpan.Zero;

	private bool IsCounting => _countdownTimer.IsEnabled;

	public ICommand PlayCommand { get; }

	public ICommand StopCommand { get; }
	public ICommand NavigateToCoordinatorSettingsCommand { get; }
	public ICommand CoinJoinPaymentsCommand { get; }

	private void ConfigureStateMachine()
	{
		_stateMachine.Configure(State.Disabled);

		_stateMachine.Configure(State.Stopped)
			.Permit(Trigger.WalletStartedCoinJoin, State.Playing)
			.OnEntry(() =>
			{
				StopCountDown();
				StopSpreading = false;
				StopVisible = false;
				PlayVisible = true;
				PlayEnabled = true;
				CurrentStatus = _stopReason ?? StoppedMessage;
				LeftText = PressPlayToStartMessage;
			})
			.OnExit(() => LeftText = "");

		_stateMachine.Configure(State.Playing)
			.Permit(Trigger.WalletStoppedCoinJoin, State.Stopped)
			.OnEntry(() =>
			{
				PlayVisible = false;
				StopVisible = true;

				CurrentStatus = WaitingMessage;
			})
			.OnTrigger(Trigger.Tick, UpdateCountDown);
	}

	private void UpdateCountDown()
	{
		IsCountDownDelayHappening = IsCounting && IsCountDownFinished;

		// This case mostly happens when there is some delay between the client and the server,
		// and the countdown has finished but the client hasn't received any new phase changed message.
		if (IsCountDownDelayHappening)
		{
			LeftText = "Waiting for response";
			RightText = "";
			return;
		}

		var format = @"hh\:mm\:ss";
		LeftText = $"{GetElapsedTime().ToString(format)}";
		RightText = $"-{GetRemainingTime().ToString(format)}";
		ProgressValue = GetPercentage();
	}

	private TimeSpan GetElapsedTime() => DateTimeOffset.UtcNow - _countDownStartTime;

	private TimeSpan GetRemainingTime() => _countDownEndTime - DateTimeOffset.UtcNow;

	private TimeSpan GetTotalTime() => _countDownEndTime - _countDownStartTime;

	private double GetPercentage() => GetElapsedTime().TotalSeconds / GetTotalTime().TotalSeconds * 100;

	private void ProcessStatusChange(StatusChangedEventArgs e)
	{
		switch (e)
		{
			case WalletStartedCoinJoinEventArgs:
				_stateMachine.Fire(Trigger.WalletStartedCoinJoin);
				break;

			case WalletStoppedCoinJoinEventArgs:
				_stateMachine.Fire(Trigger.WalletStoppedCoinJoin);
				break;

			case StartErrorEventArgs start:
				var message = start.Error switch
				{
					CoinjoinError.NoCoinsEligibleToMix => NoCoinsEligibleToMixMessage,
					CoinjoinError.NoConfirmedCoinsEligibleToMix => WaitingForConfirmedFunds,
					CoinjoinError.UserInSendWorkflow => UserInSendWorkflowMessage,
					CoinjoinError.UserWasntInRound => RoundFinishedMessage,
					CoinjoinError.CoinsRejected => CoinsRejectedMessage,
					CoinjoinError.OnlyImmatureCoinsAvailable => OnlyImmatureCoinsAvailableMessage,
					CoinjoinError.MiningFeeRateTooHigh => CoinjoinMiningFeeRateTooHighMessage,
					CoinjoinError.MinInputCountTooLow => MinInputCountTooLowMessage,
					CoinjoinError.CoordinatorLiedAboutInputs => CoordinatorLiedMessage,
					CoinjoinError.NoCoordinatorConfigured => NoCoordinatorConfiguredMessage,
					_ => GeneralErrorMessage
				};

				// These errors end the coinjoin, so the reason stays visible after it is stopped.
				if (start.Error is CoinjoinError.NoCoinsEligibleToMix
					or CoinjoinError.NoConfirmedCoinsEligibleToMix
					or CoinjoinError.CoinsRejected
					or CoinjoinError.OnlyImmatureCoinsAvailable
					or CoinjoinError.CoordinatorLiedAboutInputs
					or CoinjoinError.NoCoordinatorConfigured)
				{
					_stopReason = message;
				}

				CurrentStatus = message;
				StopCountDown();
				break;

			case CoinJoinStatusEventArgs coinJoinStatusEventArgs:
				OnCoinJoinPhaseChanged(coinJoinStatusEventArgs.CoinJoinProgressEventArgs);
				break;
		}
	}

	private void OnCoinJoinPhaseChanged(CoinJoinProgressEventArgs coinJoinProgress)
	{
		switch (coinJoinProgress)
		{
			case RoundEnded roundEnded:
				if (roundEnded.IsStopped)
				{
					StopSpreading = true;
				}
				else
				{
					if (roundEnded.LastRoundState.EndRoundState == EndRoundState.TransactionBroadcasted)
					{
						// The single round coinjoin is done.
						_stopReason = RoundSucceedMessage;
					}

					CurrentStatus = roundEnded.LastRoundState.EndRoundState switch
					{
						EndRoundState.TransactionBroadcasted => RoundSucceedMessage,
						EndRoundState.AbortedNotEnoughAlices => AbortedNotEnoughAlicesMessage,
						_ => RoundFinishedMessage
					};
					StopCountDown();
				}
				break;

			case EnteringOutputRegistrationPhase outputRegPhase:
				_countDownEndTime = outputRegPhase.TimeoutAt + outputRegPhase.RoundState.CoinjoinState.Parameters.TransactionSigningTimeout;
				break;

			case EnteringSigningPhase signingPhase:
				_countDownEndTime = signingPhase.TimeoutAt;
				break;

			case EnteringInputRegistrationPhase inputRegPhase:
				StartCountDown(
					message: InputRegistrationMessage,
					start: inputRegPhase.TimeoutAt - inputRegPhase.RoundState.InputRegistrationTimeout,
					end: inputRegPhase.TimeoutAt);
				break;

			case WaitingForBlameRound waitingForBlameRound:
				StartCountDown(message: WaitingForBlameRoundMessage, start: DateTimeOffset.UtcNow, end: waitingForBlameRound.TimeoutAt);
				break;

			case WaitingForRound:
				CurrentStatus = WaitingRoundMessage;
				StopCountDown();
				break;

			case EnteringConnectionConfirmationPhase confirmationPhase:

				var startTime = confirmationPhase.TimeoutAt - confirmationPhase.RoundState.CoinjoinState.Parameters.ConnectionConfirmationTimeout;
				var totalEndTime = confirmationPhase.TimeoutAt +
								   confirmationPhase.RoundState.CoinjoinState.Parameters.OutputRegistrationTimeout +
								   confirmationPhase.RoundState.CoinjoinState.Parameters.TransactionSigningTimeout;

				StartCountDown(
					message: CoinJoinInProgress,
					start: startTime,
					end: totalEndTime);

				break;

			case EnteringCriticalPhase:
				IsInCriticalPhase = true;
				break;

			case LeavingCriticalPhase:
				IsInCriticalPhase = false;
				break;
		}
	}

	private void StartCountDown(string message, DateTimeOffset start, DateTimeOffset end)
	{
		CurrentStatus = message;
		_countDownStartTime = start;
		_countDownEndTime = end;
		UpdateCountDown(); // force the UI to apply the changes at the same time.
		_countdownTimer.Start();
	}

	private void StopCountDown()
	{
		_countdownTimer.Stop();
		IsCountDownDelayHappening = false;
		_countDownStartTime = DateTimeOffset.MinValue;
		_countDownEndTime = DateTimeOffset.MinValue;
		LeftText = "";
		RightText = "";
		ProgressValue = 0;
	}
}
