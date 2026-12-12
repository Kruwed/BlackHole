using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using BlackHole.Exceptions;
using BlackHole.Services;
using BlackHole.WabiSabi.Client.Banning;
using BlackHole.WabiSabi.Client.Batching;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Client.CoinJoinProgressEvents;
using BlackHole.WabiSabi.Client.RoundStateAwaiters;
using BlackHole.WabiSabi.Client.StatusChangedEvents;
using BlackHole.WabiSabi.Coordinator.PostRequests;
using static BlackHole.Logging.LoggerTools;

namespace BlackHole.WabiSabi.Client.CoinJoin.Manager;

public delegate Task<IEnumerable<Wallet>> WalletProvider();

/// <summary>
/// Runs single round coinjoins with the coins the user selected.
/// </summary>
/// <remarks>
/// A coinjoin is started by the user for a set of coins the user selected. The manager participates in rounds until one coinjoin
/// transaction that spends those coins is broadcast, then it stops. Rounds that fail are retried with the same coins, but
/// the output addresses registered in a failed round are never registered again.
/// </remarks>
public class CoinJoinManager : BackgroundService
{
	/// <summary>Maximum number of coins that can be registered in a single round.</summary>
	public const int MaxInputsRegistrableByWallet = 10;

	private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

	/// <summary>
	/// The longest time the coins that signed a broadcast coinjoin transaction are kept in progress, while the wallet has not seen the transaction.
	/// </summary>
	private static readonly TimeSpan SignedCoinsReleaseTimeout = TimeSpan.FromMinutes(10);

	public CoinJoinManager(
		WalletProvider getWallets,
		CoordinatorConnection? coordinator,
		CoinJoinConfiguration coinJoinConfiguration,
		InputVerifier inputVerifier,
		EventBus eventBus)
	{
		_state = new();
		_getWalletsAsync = getWallets;
		_coordinator = coordinator;
		_coinJoinConfiguration = coinJoinConfiguration;
		_inputVerifier = inputVerifier;
		_serverTipHeightChangeSubscription = eventBus.Subscribe<NetworkTipHeightChanged>(h => _serverTipHeight = h.Height);
		_mailboxProcessor = new MailboxProcessor<CoinJoinCommand>(nameof(CoinJoinManager), HandleCoinJoinCommandsAsync, cancellationToken: _stopCts.Token);
	}

	public event EventHandler<StatusChangedEventArgs>? StatusChanged;

	private readonly ManagerState _state;
	private readonly SignedCoinTracker _signedCoins = new(SignedCoinsReleaseTimeout);
	public ImmutableDictionary<WalletId, ImmutableList<SmartCoin>> CoinsInCriticalPhase => _state.CoinsInCriticalPhase;
	private readonly WalletProvider _getWalletsAsync;
	private volatile CoordinatorConnection? _coordinator;
	private readonly InputVerifier _inputVerifier;
	private volatile CoinJoinConfiguration _coinJoinConfiguration;

	/// <summary>
	/// The coordinator the next coinjoin is made with. <c>null</c> if no coordinator is configured.
	/// </summary>
	/// <remarks>It can be replaced at any time. A coinjoin that is in progress finishes with the coordinator it was started with.</remarks>
	public CoordinatorConnection? Coordinator
	{
		get => _coordinator;
		set => _coordinator = value;
	}

	/// <summary>
	/// The settings the next coinjoin is made with.
	/// </summary>
	/// <remarks>They can be replaced at any time. A coinjoin that is in progress keeps the settings it was started with.</remarks>
	public CoinJoinConfiguration Configuration
	{
		get => _coinJoinConfiguration;
		set => _coinJoinConfiguration = value;
	}
	private uint _serverTipHeight;
	private readonly MailboxProcessor<CoinJoinCommand> _mailboxProcessor;
	private readonly CancellationTokenSource _stopCts = new();

	public CoinJoinClientState HighestCoinJoinClientState => _state.CoinJoinClientStates.Values.Any()
		? _state.CoinJoinClientStates.Values.MaxBy(s => (int)s)
		: CoinJoinClientState.Idle;

	private readonly IDisposable _serverTipHeightChangeSubscription;

	#region Public API (Start | Stop | TryGetWalletStatus)

	/// <summary>
	/// Starts a single round coinjoin with the coins selected by the user.
	/// </summary>
	/// <param name="selectedCoins">The coins to register. No other coin of the wallet is ever registered.</param>
	public void RequestCoinJoinStart(Wallet wallet, IEnumerable<OutPoint> selectedCoins)
	{
		var selection = selectedCoins.Distinct().ToImmutableArray();

		if (selection.IsEmpty)
		{
			throw new ArgumentException("No coin was selected for the coinjoin.", nameof(selectedCoins));
		}

		if (selection.Length > MaxInputsRegistrableByWallet)
		{
			throw new ArgumentException($"At most {MaxInputsRegistrableByWallet} coins can be selected for a coinjoin.", nameof(selectedCoins));
		}

		_mailboxProcessor.Post(new StartCoinJoinCommand(wallet, selection));
	}

	public void RequestCoinJoinStop(Wallet wallet)
	{
		_mailboxProcessor.Post(new StopCoinJoinCommand(wallet));
	}

	public CoinJoinClientState GetCoinjoinClientState(WalletId walletId)
	{
		if (_state.CoinJoinClientStates.TryGetValue(walletId, out var coinJoinClientState))
		{
			return coinJoinClientState;
		}
		throw new ArgumentException($"Wallet {walletId} is not tracked.");
	}

	/// <summary>Gets the coins of the wallet that the user can select for a coinjoin.</summary>
	public ImmutableArray<SmartCoin> GetSelectableCoins(Wallet wallet) =>
		[.. wallet.Coins.Available().Where(coin => IsSelectable(coin))];

	#endregion Public API (Start | Stop | TryGetWalletStatus)

	private bool IsSelectable(SmartCoin coin) =>
		coin.Confirmed
		&& coin.ScriptType == ScriptType.Taproot
		&& !IsBanned(coin.Outpoint)
		&& !(_serverTipHeight > 0 && coin.Transaction.IsImmature(_serverTipHeight));

	private bool IsBanned(OutPoint outpoint) =>
		_coordinator?.CoinPrison.IsBanned(outpoint) ?? false;

	public override Task StartAsync(CancellationToken cancellationToken)
	{
		_mailboxProcessor.Start();
		return base.StartAsync(cancellationToken);
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var monitorCoinJoinTask = Task.Run(() => MonitorAndHandlingCoinJoinFinalizationAsync(stoppingToken), stoppingToken);

		await WaitAndHandleResultOfTasksAsync(nameof(monitorCoinJoinTask), monitorCoinJoinTask).ConfigureAwait(false);
	}

	public override Task StopAsync(CancellationToken cancellationToken)
	{
		_stopCts.Cancel();
		return base.StopAsync(cancellationToken);
	}

	private async Task HandleCoinJoinCommandsAsync(Mailbox<CoinJoinCommand> mailbox, CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{
			try
			{
				var command = await mailbox.ReceiveAsync(cancellationToken).ConfigureAwait(false);

				switch (command)
				{
					case StartCoinJoinCommand startCommand:
						HandleStartCoinJoinCommand(startCommand, cancellationToken);
						break;

					case StopCoinJoinCommand stopCommand:
						HandleStopCoinJoinCommand(stopCommand);
						break;
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				Logger.LogDebug("Handling of commands in CoinJoinManager was stopped.");
			}
			catch (Exception e)
			{
				Logger.LogError($"Error while handling CoinJoin command: {e}");
			}
		}

		foreach (var trackedRetry in _state.TrackedRetries.Values)
		{
			trackedRetry.CancellationTokenSource.Cancel();
			trackedRetry.CancellationTokenSource.Dispose();
		}

		await WaitAndHandleResultOfTasksAsync(nameof(_state.TrackedRetries), _state.TrackedRetries.Values.Select(x => x.Task).ToArray()).ConfigureAwait(false);
	}

	private void HandleStartCoinJoinCommand(StartCoinJoinCommand startCommand, CancellationToken cancellationToken)
	{
		var walletToStart = startCommand.Wallet;
		var selectedCoins = startCommand.SelectedCoins;

		// The coordinator and the settings of this very moment are used. They may be changed while the application runs.
		if (_coordinator is not { } coordinator)
		{
			Logger.LogInfo(FormatLog("Cannot start coinjoin, because no coordinator is configured.", walletToStart));
			TryRemoveTrackedRetry(walletToStart);
			NotifyCoinJoinStartError(walletToStart, CoinjoinError.NoCoordinatorConfigured);
			NotifyWalletStoppedCoinJoin(walletToStart);
			return;
		}

		var coinJoinTrackerFactory = new CoinJoinTrackerFactory(coordinator, _coinJoinConfiguration, _inputVerifier, cancellationToken);

		if (_state.TrackedCoinJoins.ContainsKey(walletToStart.WalletId))
		{
			Logger.LogDebug(FormatLog("Cannot start coinjoin, because it is already running.", walletToStart));
			return;
		}

		// A retry may be waiting and this start replaces it. It is the retry itself, unless it comes with other coins.
		var isRetry = TryRemoveTrackedRetry(walletToStart, out var replacedRetry) && replacedRetry.SelectedCoins.SequenceEqual(selectedCoins);

		IEnumerable<SmartCoin> SanityChecksAndGetCoinCandidatesFunc()
		{
			if (_state.WalletsBlockedByUi.ContainsKey(walletToStart.WalletId))
			{
				throw new CoinJoinClientException(CoinjoinError.UserInSendWorkflow);
			}

			return GetSelectedCoinCandidates(walletToStart, selectedCoins);
		}

		var coinJoinTracker = coinJoinTrackerFactory.CreateAndStart(walletToStart, selectedCoins, SanityChecksAndGetCoinCandidatesFunc);

		if (!_state.TrackedCoinJoins.TryAdd(walletToStart.WalletId, coinJoinTracker))
		{
			// This should never happen.
			Logger.LogError(FormatLog($"{nameof(CoinJoinTracker)} was already added.", walletToStart));
			coinJoinTracker.Stop();
			coinJoinTracker.Dispose();
			return;
		}

		coinJoinTracker.WalletCoinJoinProgressChanged += CoinJoinTracker_WalletCoinJoinProgressChanged;

		if (!isRetry)
		{
			NotifyWalletStartedCoinJoin(walletToStart, selectedCoins);
		}

		NotifyCoinJoinStarted(walletToStart, TimeSpan.MaxValue);

		Logger.LogDebug(FormatLog($"{nameof(CoinJoinClient)} started with {selectedCoins.Length} selected coin(s).", walletToStart));
	}

	private void HandleStopCoinJoinCommand(StopCoinJoinCommand stopCommand)
	{
		var walletToStop = stopCommand.Wallet;

		if (TryRemoveTrackedRetry(walletToStop))
		{
			// A retry is only scheduled once the last attempt is over, so nothing is running and nothing will be started.
			// The finished attempt may not be cleaned up yet, but it will not tell that the coinjoin is stopped: it expects the retry to carry on.
			NotifyWalletStoppedCoinJoin(walletToStop);
		}
		else if (_state.TrackedCoinJoins.TryGetValue(walletToStop.WalletId, out var coinJoinTrackerToStop))
		{
			coinJoinTrackerToStop.Stop();
			if (coinJoinTrackerToStop.InCriticalCoinJoinState)
			{
				Logger.LogWarning(FormatLog("Coinjoin is in critical phase, it cannot be stopped - it won't restart later.", walletToStop));
			}
		}
	}

	/// <summary>
	/// Gets the coins selected by the user that can be registered right now.
	/// </summary>
	/// <exception cref="CoinJoinClientException">If none of the selected coins can be registered.</exception>
	private SmartCoin[] GetSelectedCoinCandidates(Wallet wallet, ImmutableArray<OutPoint> selectedCoins)
	{
		var selectedSmartCoins = selectedCoins
			.Select(outpoint => wallet.Coins.TryGetByOutPoint(outpoint, out var coin) ? coin : null)
			.Where(coin => coin is not null && !coin.IsSpent())
			.Cast<SmartCoin>()
			.ToArray();

		if (selectedSmartCoins.Length == 0)
		{
			throw new CoinJoinClientException(CoinjoinError.NoCoinsEligibleToMix, "The selected coins were spent.");
		}

		var candidates = selectedSmartCoins.Where(IsSelectable).ToArray();
		if (candidates.Length > 0)
		{
			return candidates;
		}

		if (selectedSmartCoins.Any(x => !x.Confirmed))
		{
			throw new CoinJoinClientException(CoinjoinError.NoConfirmedCoinsEligibleToMix, "The selected coins are not confirmed.");
		}

		if (selectedSmartCoins.Any(x => IsBanned(x.Outpoint)))
		{
			throw new CoinJoinClientException(CoinjoinError.CoinsRejected, "The selected coins are banned by the coordinator.");
		}

		if (_serverTipHeight > 0 && selectedSmartCoins.Any(x => x.Transaction.IsImmature(_serverTipHeight)))
		{
			throw new CoinJoinClientException(CoinjoinError.OnlyImmatureCoinsAvailable, "The selected coins are immature.");
		}

		throw new CoinJoinClientException(CoinjoinError.NoCoinsEligibleToMix, "None of the selected coins can be registered.");
	}

	private bool TryRemoveTrackedRetry(Wallet wallet) => TryRemoveTrackedRetry(wallet, out _);

	private bool TryRemoveTrackedRetry(Wallet wallet, [NotNullWhen(true)] out TrackedRetry? trackedRetry)
	{
		if (_state.TrackedRetries.TryRemove(wallet.WalletId, out trackedRetry))
		{
			trackedRetry.CancellationTokenSource.Cancel();
			trackedRetry.CancellationTokenSource.Dispose();
			return true;
		}
		return false;
	}

	/// <summary>
	/// Tries again with the same selection of coins after a delay, because the last round did not produce a coinjoin transaction.
	/// </summary>
	private void ScheduleRetry(Wallet wallet, ImmutableArray<OutPoint> selectedCoins, CancellationToken stoppingToken)
	{
		TryRemoveTrackedRetry(wallet);

#pragma warning disable CA2000 // Dispose objects before losing scope
		var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
#pragma warning restore CA2000 // Dispose objects before losing scope
		var retryToken = linkedCts.Token;

		var retryTask = new Task(
			async () =>
			{
				try
				{
					await Task.Delay(RetryDelay, retryToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					return;
				}

				// The start command takes over the tracked retry, unless the retry was cancelled in the meantime.
				if (_state.TrackedRetries.ContainsKey(wallet.WalletId))
				{
					_mailboxProcessor.Post(new StartCoinJoinCommand(wallet, selectedCoins));
				}
			},
			retryToken);

		if (_state.TrackedRetries.TryAdd(wallet.WalletId, new TrackedRetry(retryTask, selectedCoins, linkedCts)))
		{
			retryTask.Start();
		}
		else
		{
			linkedCts.Dispose();
			Logger.LogInfo(FormatLog("Coinjoin retry was already scheduled.", wallet));
		}
	}

	private async Task MonitorAndHandlingCoinJoinFinalizationAsync(CancellationToken stoppingToken)
	{
		while (!stoppingToken.IsCancellationRequested)
		{
			// Handles coinjoin finalization and notification.
			var finishedCoinJoins = _state.TrackedCoinJoins
				.Where(x => x.Value.IsCompleted)
				.Select(x => x.Value)
				.ToImmutableArray();

			foreach (var finishedCoinJoin in finishedCoinJoins)
			{
				await HandleCoinJoinFinalizationAsync(finishedCoinJoin, stoppingToken).ConfigureAwait(false);
			}

			_signedCoins.ReleaseSpentAndExpired(DateTimeOffset.UtcNow);

			// Updates coinjoin client states.
			var wallets = await _getWalletsAsync().ConfigureAwait(false);

			_state.CoinJoinClientStates = GetCoinJoinClientStates(wallets);
			_state.CoinsInCriticalPhase = GetCoinsInCriticalPhase(wallets);

			await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
		}
	}

	private ImmutableDictionary<WalletId, ImmutableList<SmartCoin>> GetCoinsInCriticalPhase(IEnumerable<Wallet> wallets)
	{
		var coinsUsedInCoinjoins = ImmutableDictionary.CreateBuilder<WalletId, ImmutableList<SmartCoin>>();

		foreach (var wallet in wallets)
		{
			ImmutableList<SmartCoin> coinsInCoinjoin = [];

			if (_state.TrackedCoinJoins.TryGetValue(wallet.WalletId, out var coinJoinTracker) && !coinJoinTracker.IsCompleted)
			{
				coinsInCoinjoin = coinJoinTracker.CoinsInCriticalPhase;
			}

			coinsUsedInCoinjoins.Add(wallet.WalletId, coinsInCoinjoin);
		}

		return coinsUsedInCoinjoins.ToImmutable();
	}

	private ImmutableDictionary<WalletId, CoinJoinClientState> GetCoinJoinClientStates(IEnumerable<Wallet> wallets)
	{
		var coinJoinClientStates = ImmutableDictionary.CreateBuilder<WalletId, CoinJoinClientState>();
		foreach (var wallet in wallets)
		{
			var clientState = CoinJoinClientState.Idle;

			if (_state.TrackedCoinJoins.TryGetValue(wallet.WalletId, out var coinJoinTracker) && !coinJoinTracker.IsCompleted)
			{
				clientState = coinJoinTracker.InCriticalCoinJoinState
					? CoinJoinClientState.InCriticalPhase
					: CoinJoinClientState.InProgress;
			}
			else if (_state.TrackedRetries.ContainsKey(wallet.WalletId))
			{
				// Waiting for the next attempt of the same single round coinjoin.
				clientState = CoinJoinClientState.InProgress;
			}

			coinJoinClientStates.Add(wallet.WalletId, clientState);
		}

		return coinJoinClientStates.ToImmutable();
	}

	private async Task HandleCoinJoinFinalizationAsync(CoinJoinTracker finishedCoinJoin, CancellationToken cancellationToken)
	{
		var wallet = finishedCoinJoin.Wallet;
		var destinationProvider = wallet.OutputProvider.DestinationProvider;
		var batchedPayments = wallet.BatchedPayments;
		CoinJoinClientException? cjClientException = null;
		var isCoinJoinDone = false;
		var forceStop = false;
		try
		{
			var result = await finishedCoinJoin.CoinJoinTask.ConfigureAwait(false);
			if (result is SuccessfulCoinJoinResult successfulCoinjoin)
			{
				var coinjoinTxId = successfulCoinjoin.UnsignedCoinJoin.GetHash();
				var paymentsTotal = Money.Satoshis(batchedPayments.GetPayments()
					.Where(p => p.State switch
					{
						SignedUnknownPayment signed => signed.TransactionId == coinjoinTxId,
						FinishedPayment finished => finished.TransactionId == coinjoinTxId,
						_ => false
					})
					.Sum(p => p.Amount));
				batchedPayments.MovePaymentsToFinished(coinjoinTxId);
				MarkDestinationsUsed(destinationProvider, successfulCoinjoin.OutputScripts);
				wallet.AddCoinjoinCosts(coinjoinTxId, successfulCoinjoin.Costs with { PaymentsTotal = paymentsTotal });
				isCoinJoinDone = true;
				Logger.LogInfo(FormatLog($"{nameof(CoinJoinClient)} finished. Coinjoin transaction was broadcast.", wallet));
			}
			else
			{
				Logger.LogInfo(FormatLog($"{nameof(CoinJoinClient)} finished. Coinjoin transaction was not broadcast.", wallet));
			}
		}
		catch (UnknownRoundEndingException ex)
		{
			// The round ending is unknown - the transaction might have been broadcast.
			// Signed payments go back to pending, but they are only paid again in a transaction
			// that conflicts with this one.
			// The coinjoin is not retried: the selected coins may already be spent by a transaction we do not know about yet.
			MarkDestinationsUsed(destinationProvider, ex.OutputScripts);
			forceStop = true;
			Logger.LogWarning(FormatLog($"Round ending unknown: {ex.Message}", wallet));
		}
		catch (CoinJoinClientException clientException)
		{
			cjClientException = clientException;
			if (cjClientException.CoinjoinError is CoinjoinError.CoordinatorLiedAboutInputs)
			{
				Logger.LogError(cjClientException);
				forceStop = true;
			}
			else
			{
				Logger.LogDebug(cjClientException);
			}
		}
		catch (InvalidOperationException ioe)
		{
			Logger.LogWarning(ioe);
		}
		catch (OperationCanceledException)
		{
			if (finishedCoinJoin.IsStopped)
			{
				Logger.LogInfo($"{nameof(CoinJoinClient)} stopped.", wallet);
			}
			else
			{
				Logger.LogInfo($"{nameof(CoinJoinClient)} was cancelled.", wallet);
			}
		}
		catch (UnexpectedRoundPhaseException e)
		{
			// `UnexpectedRoundPhaseException` indicates an error in the protocol however,
			// temporarily we are shortening the circuit by aborting the rounds if
			// there are Alices that didn't confirm.
			Logger.LogInfo(FormatLog($"{nameof(CoinJoinClient)} failed with exception: '{e}'", wallet));
		}
		catch (WabiSabiProtocolException wpe) when (wpe.ErrorCode == WabiSabiProtocolErrorCode.WrongPhase)
		{
			// This can happen when the coordinator aborts the round in Signing phase because of detected double spend.
			Logger.LogInfo(FormatLog($"{nameof(CoinJoinClient)} failed with: '{wpe.Message}'", wallet));
		}
		catch (Exception e)
		{
			Logger.LogError(FormatLog($"{nameof(CoinJoinClient)} failed with exception: '{e}'", wallet));
		}
		finally
		{
			batchedPayments.MovePaymentsToPending();
		}

		// If any coins were marked for banning, store them to file
		if (finishedCoinJoin.BannedCoins.Count != 0)
		{
			foreach (var info in finishedCoinJoin.BannedCoins)
			{
				finishedCoinJoin.Coordinator.CoinPrison.Ban(info.Coin, info.BanUntilUtc);
			}
		}

		NotifyCoinJoinCompletion(finishedCoinJoin);

		// The selected coins can only be tried again if they are still there and they are allowed to be registered.
		var isSelectionUnusable = cjClientException?.CoinjoinError
			is CoinjoinError.NoCoinsEligibleToMix
			or CoinjoinError.CoinsRejected
			or CoinjoinError.OnlyImmatureCoinsAvailable
			or CoinjoinError.NoConfirmedCoinsEligibleToMix;

		// A single round coinjoin is over when:
		// - The coinjoin transaction was broadcast.
		// - Stop was requested by the user or the application is shutting down.
		// - The selected coins cannot be registered anymore or it is not safe to try again.
		if (isCoinJoinDone
			|| forceStop
			|| finishedCoinJoin.IsStopped
			|| cancellationToken.IsCancellationRequested)
		{
			NotifyWalletStoppedCoinJoin(wallet);
		}
		else if (isSelectionUnusable)
		{
			NotifyCoinJoinStartError(wallet, cjClientException!.CoinjoinError);
			NotifyWalletStoppedCoinJoin(wallet);
		}
		else
		{
			// The round failed (or no suitable round was found), so no coinjoin transaction was made yet. Try again with the same coins.
			// New output addresses are generated for the next round, the ones registered in the failed round are never used again.
			if (cjClientException is not null)
			{
				NotifyCoinJoinStartError(wallet, cjClientException.CoinjoinError);
			}

			Logger.LogInfo(FormatLog($"No coinjoin transaction was made. Trying again in {RetryDelay.TotalSeconds} seconds.", wallet));
			ScheduleRetry(wallet, finishedCoinJoin.SelectedCoins, cancellationToken);
		}

		if (!_state.TrackedCoinJoins.TryRemove(wallet.WalletId, out _))
		{
			Logger.LogWarning(FormatLog("Was not removed from tracked wallet list. Will retry in a few seconds.", wallet));
		}
		else
		{
			finishedCoinJoin.WalletCoinJoinProgressChanged -= CoinJoinTracker_WalletCoinJoinProgressChanged;
			finishedCoinJoin.Dispose();
		}
	}

	/// <summary>
	/// Mark all the outputs we had in the coinjoin used.
	/// </summary>
	private void MarkDestinationsUsed(IDestinationProvider destinationProvider, ImmutableList<Script> outputs)
	{
		destinationProvider.TrySetScriptStates(KeyState.Used, outputs);
	}

	private void NotifyWalletStartedCoinJoin(Wallet openedWallet, ImmutableArray<OutPoint> selectedCoins) =>
		StatusChanged.SafeInvoke(this, new WalletStartedCoinJoinEventArgs(openedWallet, selectedCoins));

	private void NotifyWalletStoppedCoinJoin(Wallet openedWallet) =>
		StatusChanged.SafeInvoke(this, new WalletStoppedCoinJoinEventArgs(openedWallet));

	private void NotifyCoinJoinStarted(Wallet openedWallet, TimeSpan registrationTimeout) =>
		StatusChanged.SafeInvoke(this, new StartedEventArgs(openedWallet, registrationTimeout));

	private void NotifyCoinJoinStartError(Wallet openedWallet, CoinjoinError error) =>
		StatusChanged.SafeInvoke(this, new StartErrorEventArgs(openedWallet, error));

	private void NotifyCoinJoinCompletion(CoinJoinTracker finishedCoinJoin)
	{
		CompletionStatus status = finishedCoinJoin.CoinJoinTask.Status switch
		{
			TaskStatus.RanToCompletion when finishedCoinJoin.CoinJoinTask.Result is SuccessfulCoinJoinResult => CompletionStatus.Success,
			TaskStatus.Canceled => CompletionStatus.Canceled,
			TaskStatus.Faulted => CompletionStatus.Failed,
			_ => CompletionStatus.Unknown
		};

		CompletedEventArgs e = new(finishedCoinJoin.Wallet, status);
		StatusChanged.SafeInvoke(this, e);
	}

	private void NotifyCoinJoinStatusChanged(Wallet wallet, CoinJoinProgressEventArgs coinJoinProgressEventArgs) =>
		StatusChanged.SafeInvoke(
			this,
			new CoinJoinStatusEventArgs(wallet, coinJoinProgressEventArgs));

	private static async Task WaitAndHandleResultOfTasksAsync(string logPrefix, params Task[] tasks)
	{
		foreach (var task in tasks)
		{
			try
			{
				await task.ConfigureAwait(false);
				Logger.LogInfo($"Task '{logPrefix}' finished successfully.");
			}
			catch (OperationCanceledException)
			{
				Logger.LogInfo($"Task '{logPrefix}' finished successfully by cancellation.");
			}
			catch (Exception ex)
			{
				Logger.LogInfo($"Task '{logPrefix}' finished but with an error: '{ex}'.");
			}
		}
	}

	/// <summary>Gets the coins of the coinjoin that is running or waiting for its next attempt, if there is any.</summary>
	private ImmutableArray<OutPoint>? GetOngoingSelection(WalletId walletId) =>
		_state.TrackedCoinJoins.TryGetValue(walletId, out var tracker)
			? tracker.SelectedCoins
			: _state.TrackedRetries.TryGetValue(walletId, out var retry)
				? retry.SelectedCoins
				: null;

	public void WalletEnteredSendWorkflow(WalletId walletId)
	{
		_state.WalletsBlockedByUi.TryAdd(walletId, new UiBlockedStateHolder(SelectionToRestart: null));
	}

	public void WalletLeftSendWorkflow(Wallet wallet)
	{
		if (!_state.WalletsBlockedByUi.TryRemove(wallet.WalletId, out _))
		{
			Logger.LogDebug(FormatLog("Wallet was not in send workflow but left it.", wallet));
		}
	}

	/// <summary>The user is about to send a transaction, so the ongoing coinjoin is stopped. It is not started again.</summary>
	public Task WalletEnteredSendingAsync(Wallet wallet)
	{
		if (!_state.WalletsBlockedByUi.ContainsKey(wallet.WalletId))
		{
			Logger.LogDebug(FormatLog("Wallet tried to enter sending but it was not in the send workflow.", wallet));
			return Task.CompletedTask;
		}

		RequestCoinJoinStop(wallet);
		return Task.CompletedTask;
	}

	public async Task SignalToStopCoinjoinsAsync()
	{
		foreach (var wallet in await _getWalletsAsync().ConfigureAwait(false))
		{
			if (GetOngoingSelection(wallet.WalletId) is { } selection)
			{
				_state.WalletsBlockedByUi[wallet.WalletId] = new UiBlockedStateHolder(selection);
				RequestCoinJoinStop(wallet);
			}
		}
	}

	public async Task RestartAbortedCoinjoinsAsync()
	{
		foreach (var wallet in await _getWalletsAsync().ConfigureAwait(false))
		{
			if (_state.WalletsBlockedByUi.TryRemove(wallet.WalletId, out var stateHolder) && stateHolder.SelectionToRestart is { } selection)
			{
				RequestCoinJoinStart(wallet, selection);
			}
		}
	}

	private void CoinJoinTracker_WalletCoinJoinProgressChanged(object? sender, CoinJoinProgressEventArgs e)
	{
		if (sender is not Wallet wallet)
		{
			throw new InvalidOperationException("Sender must be a wallet.");
		}

		if (e is CoinsLeftInProgress coinsLeftInProgress)
		{
			// The wallet has not seen the transaction that spends the coins yet. They are released once it has.
			_signedCoins.Track(coinsLeftInProgress.Coins, DateTimeOffset.UtcNow);
		}

		NotifyCoinJoinStatusChanged(wallet, e);
	}

	public override void Dispose()
	{
		_mailboxProcessor.Dispose();
		_stopCts.Dispose();
		_serverTipHeightChangeSubscription.Dispose();
		base.Dispose();
	}

	private record CoinJoinCommand(Wallet Wallet);
	private record StartCoinJoinCommand(Wallet Wallet, ImmutableArray<OutPoint> SelectedCoins) : CoinJoinCommand(Wallet);
	private record StopCoinJoinCommand(Wallet Wallet) : CoinJoinCommand(Wallet);

	private record TrackedRetry(Task Task, ImmutableArray<OutPoint> SelectedCoins, CancellationTokenSource CancellationTokenSource);

	/// <param name="SelectionToRestart">The coins of the coinjoin that was aborted and that is started again when the UI stops blocking, if any.</param>
	private record UiBlockedStateHolder(ImmutableArray<OutPoint>? SelectionToRestart);

	/// <param name="WalletsBlockedByUi">
	/// The Dictionary is used for tracking the wallets that are blocked from CJs by UI.
	/// Right now, the Shutdown prevention and the Send workflow can block the CJs.
	/// </param>
	private record ManagerState(
		ConcurrentDictionary<WalletId, CoinJoinTracker> TrackedCoinJoins,
		ConcurrentDictionary<WalletId, TrackedRetry> TrackedRetries,
		ConcurrentDictionary<WalletId, UiBlockedStateHolder> WalletsBlockedByUi)
	{
		public ImmutableDictionary<WalletId, CoinJoinClientState> CoinJoinClientStates { get; set; } = [];
		public ImmutableDictionary<WalletId, ImmutableList<SmartCoin>> CoinsInCriticalPhase { get; set; } = [];

		public ManagerState() : this(
			new ConcurrentDictionary<WalletId, CoinJoinTracker>(),
			new ConcurrentDictionary<WalletId, TrackedRetry>(),
			new ConcurrentDictionary<WalletId, UiBlockedStateHolder>())
		{
		}
	}
}

/// <param name="DustForfeitLimit">Most that a coinjoin may give up to the miners in order to fit the whole amount into standard denominations. <c>null</c> means the default.</param>
public record CoinJoinConfiguration(string CoordinatorIdentifier, decimal MaxCoinJoinMiningFeeRate, int AbsoluteMinInputCount, bool AllowSoloCoinjoining, Money? DustForfeitLimit = null);
