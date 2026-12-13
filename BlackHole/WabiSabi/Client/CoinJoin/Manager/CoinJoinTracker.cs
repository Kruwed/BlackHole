using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Client.CoinJoinProgressEvents;

namespace BlackHole.WabiSabi.Client.CoinJoin.Manager;

public class CoinJoinTracker : IDisposable
{
	private bool _disposedValue;

	public CoinJoinTracker(
		Wallet wallet,
		CoinJoinClient coinJoinClient,
		CoordinatorConnection coordinator,
		ImmutableArray<OutPoint> selectedCoins,
		Func<IEnumerable<SmartCoin>> coinCandidatesFunc,
		CancellationToken cancellationToken)
	{
		Wallet = wallet;
		Coordinator = coordinator;
		_coinJoinClient = coinJoinClient;
		_coinJoinClient.CoinJoinClientProgress += CoinJoinClient_CoinJoinClientProgress;

		SelectedCoins = selectedCoins;
		_cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		CoinJoinTask = coinJoinClient.StartCoinJoinAsync(coinCandidatesFunc, _cancellationTokenSource.Token);
	}

	public event EventHandler<CoinJoinProgressEventArgs>? WalletCoinJoinProgressChanged;

	public ImmutableList<SmartCoin> CoinsInCriticalPhase => _coinJoinClient.CoinsInCriticalPhase;
	private readonly CoinJoinClient _coinJoinClient;
	private readonly CancellationTokenSource _cancellationTokenSource;

	public Wallet Wallet { get; }

	/// <summary>The coordinator this coinjoin is made with.</summary>
	public CoordinatorConnection Coordinator { get; }

	public Task<CoinJoinResult> CoinJoinTask { get; }

	/// <summary>The coins the user selected for this coinjoin.</summary>
	public ImmutableArray<OutPoint> SelectedCoins { get; }

	public bool IsCompleted => CoinJoinTask.IsCompleted;
	public bool InCriticalCoinJoinState { get; private set; }
	public bool IsStopped { get; set; }
	public List<CoinBanned> BannedCoins { get; private set; } = new();

	public void Stop()
	{
		IsStopped = true;
		if (!InCriticalCoinJoinState)
		{
			_cancellationTokenSource.Cancel();
		}
	}

	private void CoinJoinClient_CoinJoinClientProgress(object? sender, CoinJoinProgressEventArgs coinJoinProgressEventArgs)
	{
		switch (coinJoinProgressEventArgs)
		{
			case EnteringCriticalPhase:
				InCriticalCoinJoinState = true;
				break;

			case LeavingCriticalPhase:
				InCriticalCoinJoinState = false;
				break;

			case TransactionSigned transactionSigned:
				// We've signed the transaction - move payments to signed state with the txId.
				// This captures the txId immediately so we can reconcile later if the round
				// outcome is unknown.
				Wallet.BatchedPayments.MovePaymentsToSigned(transactionSigned.TransactionId, transactionSigned.Inputs);
				break;

			case RoundEnded roundEnded:
				if (roundEnded.LastRoundState.EndRoundState != EndRoundState.TransactionBroadcasted)
				{
					Wallet.BatchedPayments.MovePaymentsToPending();
					Wallet.BatchedPayments.MoveSignedPaymentsToPending();
				}

				roundEnded.IsStopped = IsStopped;
				break;

			case CoinBanned coinBanned:
				BannedCoins.Add(coinBanned);
				break;
		}

		WalletCoinJoinProgressChanged?.Invoke(Wallet, coinJoinProgressEventArgs);
	}

	protected virtual void Dispose(bool disposing)
	{
		if (!_disposedValue)
		{
			if (disposing)
			{
				_coinJoinClient.CoinJoinClientProgress -= CoinJoinClient_CoinJoinClientProgress;
				_cancellationTokenSource.Dispose();
			}

			_disposedValue = true;
		}
	}

	public void Dispose()
	{
		Dispose(disposing: true);
		GC.SuppressFinalize(this);
	}
}
