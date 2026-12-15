using Microsoft.Extensions.Hosting;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.Mempool;
using BlackHole.Blockchain.TransactionProcessing;
using BlackHole.Blockchain.Transactions;
using BlackHole.Crypto.Randomness;
using System.Threading.Channels;
using BlackHole.FeeRateEstimation;
using BlackHole.JoinMarket;
using BlackHole.Models;
using BlackHole.Services;
using BlackHole.Userfacing;
using BlackHole.WabiSabi.Client;
using BlackHole.WabiSabi.Client.Batching;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using static BlackHole.Logging.LoggerTools;

namespace BlackHole.Wallets;

public delegate Wallet WalletFactory(KeyManager keyManager);

public class Wallet : BackgroundService
{
	private readonly ComposedDisposable _disposables = new();

	public static WalletFactory CreateFactory(
		Network network, AllTransactionStore transactionStore, ChainTip chainTip,
		MempoolService mempoolService, ServiceConfiguration serviceConfiguration, IRPCClient? rpcClient,
		EventBus eventBus)
	{
		return keyManager =>
		{
			var walletId = new WalletId(Guid.NewGuid());
			var transactionProcessor = new TransactionProcessor(transactionStore, mempoolService, keyManager, eventBus);
			var walletBlockProcessor = new WalletBlockProcessor(keyManager, transactionStore, transactionProcessor, rpcClient, chainTip, eventBus);

			return new Wallet(walletId, network, keyManager, transactionStore, chainTip, transactionProcessor, walletBlockProcessor, serviceConfiguration, rpcClient, eventBus);
		};
	}

	private Wallet(
		WalletId walletId,
		Network network,
		KeyManager keyManager,
		AllTransactionStore transactionStore,
		ChainTip chainTip,
		TransactionProcessor transactionProcessor,
		WalletBlockProcessor walletBlockProcessor,
		ServiceConfiguration serviceConfiguration,
		IRPCClient? rpcClient,
		EventBus eventBus)
	{
		WalletId = walletId;
		Network = network;
		KeyManager = keyManager;
		TransactionStore = transactionStore;
		Password = "";
		ChainTip = chainTip;
		TransactionProcessor = transactionProcessor;
		WalletBlockProcessor = walletBlockProcessor;
		ServiceConfiguration = serviceConfiguration;
		RpcClient = rpcClient;
		_eventBus = eventBus;

		Coins = TransactionProcessor.Coins;

		BatchedPayments = new PaymentBatch(Coins);
		DestinationProvider = new InternalDestinationProvider(KeyManager);
		OutputProvider = new PaymentAwareOutputProvider(DestinationProvider, BatchedPayments, RandomnessProviders.Secure);

		_eventBus.Subscribe<MiningFeeRatesChanged>(e => FeeRateEstimations = e.AllFeeEstimate)
			.DisposeUsing(_disposables);

		_eventBus.Subscribe<WalletRelevantTransactionProcessed>(e =>
			{
				if (e.WalletName == WalletName)
				{
					WalletRelevantTransactionProcessed(e.Result);
				}
			})
			.DisposeUsing(_disposables);

		_eventBus.Subscribe<NewTransactionInMempool>(e => Mempool_TransactionReceived(e.Transaction))
			.DisposeUsing(_disposables);

		// A new block can confirm a transaction, and the node finds the origins of a confirmed transaction without an index.
		_eventBus.Subscribe<BlockProcessed>(_ => _anonymityPointsWork.Writer.TryWrite(true))
			.DisposeUsing(_disposables);
	}

	/// <summary>Holds at most one request to look for coins whose anonymity points are not known. More requests while one waits add nothing.</summary>
	private readonly Channel<bool> _anonymityPointsWork = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

	private readonly EventBus _eventBus;
	public AllTransactionStore TransactionStore { get; }
	public ChainTip ChainTip { get; }

	public WalletId WalletId { get; }
	public bool Loaded { get; private set; }
	public KeyManager KeyManager { get; }
	public ServiceConfiguration ServiceConfiguration { get; }
	public FeeRateEstimations? FeeRateEstimations { get; private set; }
	public string WalletName => KeyManager.WalletName;

	public CoinsRegistry Coins { get; }

	public Network Network { get; }
	public TransactionProcessor TransactionProcessor { get; }

	public WalletBlockProcessor WalletBlockProcessor { get; }

	/// <summary>The Bitcoin full node the wallet is connected to, <c>null</c> if none is configured.</summary>
	public IRPCClient? RpcClient { get; }

	public bool IsLoggedIn { get; private set; }
	public string Password { get; set; }

	public IKeyChain? KeyChain { get; private set; }

	public IDestinationProvider DestinationProvider { get; }

	public OutputProvider OutputProvider { get; }
	public PaymentBatch BatchedPayments { get; }

	public ICoinsView GetAllCoins() => Coins.AsAllCoinsView();

	/// <summary>
	/// Get all the transactions associated to the wallet ordered by blockchain.
	/// </summary>
	public IEnumerable<SmartTransaction> GetTransactions()
	{
		var walletTransactions = new HashSet<SmartTransaction>();

		foreach (SmartCoin coin in GetAllCoins())
		{
			walletTransactions.Add(coin.Transaction);
			if (coin.SpenderTransaction is not null)
			{
				walletTransactions.Add(coin.SpenderTransaction);
			}
		}

		return walletTransactions.OrderByBlockchain().ToList();
	}

	/// <summary>
	/// Get all wallet transactions along with corresponding amounts ordered by blockchain.
	/// </summary>
	/// <param name="sortForUi"><c>true</c> to sort by "first seen", "height", and "block index", <c>false</c> to sort by "height", "block index", and "first seen".</param>
	/// <remarks>Transaction amount specifies how it affected your final wallet balance (spend some bitcoin, received some bitcoin, or no change).</remarks>
	public List<TransactionSummary> BuildHistorySummary(bool sortForUi = false)
	{
		Dictionary<uint256, TransactionSummary> mapByTxid = new();

		foreach (SmartCoin coin in GetAllCoins())
		{
			if (mapByTxid.TryGetValue(coin.TransactionId, out TransactionSummary? found)) // If found then update.
			{
				found.Amount += coin.Amount;
			}
			else
			{
				mapByTxid.Add(coin.TransactionId, new TransactionSummary(coin.Transaction, coin.Amount));
			}

			if (coin.SpenderTransaction is { } spenderTransaction)
			{
				var spenderTxId = spenderTransaction.GetHash();

				if (mapByTxid.TryGetValue(spenderTxId, out TransactionSummary? foundSpenderCoin)) // If found then update.
				{
					foundSpenderCoin.Amount -= coin.Amount;
				}
				else
				{
					mapByTxid.Add(spenderTxId, new TransactionSummary(spenderTransaction, Money.Zero - coin.Amount));
				}
			}
		}

		return sortForUi
			? mapByTxid.Values.OrderBy(x => x.FirstSeen).ThenBy(x => x.Height).ThenBy(x => x.BlockIndex).ToList()
			: mapByTxid.Values.OrderByBlockchain().ToList();
	}

	/// <summary>Gets a receive address that was never handed out before.</summary>
	public HdPubKey GetNextReceiveAddress() => KeyManager.GetNextReceiveKey();

	/// <remarks>Note that the operation is slow (i.e. hundreds of milliseconds or more). Do not run on the UI thread.</remarks>
	public bool TryLogin(string password)
	{
		if (KeyManager.IsWatchOnly)
		{
			IsLoggedIn = true;
			Password = "";
		}
		else if (PasswordHelper.TryPassword(KeyManager, password))
		{
			IsLoggedIn = true;
			Password = password;
			KeyChain = new KeyChain(KeyManager, Password);
		}

		return IsLoggedIn;
	}

	public void Logout()
	{
		IsLoggedIn = false;
	}

	/// <inheritdoc/>
	public override async Task StartAsync(CancellationToken cancellationToken)
	{
		// Make sure that the keys are asserted in case of an empty HdPubKeys array.
		KeyManager.GetKeys();

		// The transactions we already know must be loaded before the blocks are processed.
		TransactionProcessor.Process(TransactionStore.ConfirmedStore.GetTransactions());

		await WalletBlockProcessor.StartAsync(cancellationToken).ConfigureAwait(false);
		Logger.LogTrace(FormatLog("Wallet block processor is started.", this));

		Logger.LogTrace(FormatLog("Waiting for initial synchronization to finish.", this));
		await WalletBlockProcessor.InitialSynchronizationFinished.WaitAsync(cancellationToken).ConfigureAwait(false);
		Logger.LogTrace(FormatLog("State is loaded.", this));

		LoadDummyMempool();

		await base.StartAsync(cancellationToken).ConfigureAwait(false);

		Loaded = true;
		_eventBus.Publish(new WalletLoaded(this));
	}

	/// <inheritdoc />
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		Logger.LogInfo(FormatLog("is fully synchronized.", this));

		if (RpcClient is null)
		{
			return;
		}

		// Let the wallet finish starting: the lookups below are not part of loading it.
		await Task.Yield();

		var resolver = new TransactionPointsResolver(RpcClient, TransactionStore);
		_anonymityPointsWork.Writer.TryWrite(true);

		try
		{
			await foreach (var _ in _anonymityPointsWork.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
			{
				await UpdateAnonymityPointsAsync(resolver, stoppingToken).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
			// The wallet is stopping.
		}
	}

	/// <summary>Gives every unspent coin the anonymity points it carries, as far as the node can tell the origins of its transaction.</summary>
	private async Task UpdateAnonymityPointsAsync(TransactionPointsResolver resolver, CancellationToken cancellationToken)
	{
		var isAnyUpdated = false;
		foreach (var coin in Coins.Where(x => x.AnonymityPoints is null).ToArray())
		{
			try
			{
				// What is kept for a transaction is the limit that its inputs set. What a coin carries within that limit
				// follows from the outputs of the transaction.
				var maximumScore = KeyManager.GetTransactionPoints(coin.TransactionId);
				if (maximumScore is null)
				{
					maximumScore = await resolver.TryGetMaximumScoreAsync(coin.Transaction, cancellationToken).ConfigureAwait(false);
					if (maximumScore is null)
					{
						continue;
					}

					KeyManager.AddTransactionPoints(coin.TransactionId, maximumScore.Value);
				}

				coin.AnonymityPoints = AnonymityPoints.CoinPoints(maximumScore.Value, coin.Transaction.Transaction, coin.Index);
				isAnyUpdated = true;
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				Logger.LogWarning(FormatLog(ex.ToString(), this));
			}
		}

		if (isAnyUpdated)
		{
			_eventBus.Publish(new AnonymityPointsUpdated(WalletName));
		}
	}

	public string AddCoinJoinPayment(IDestination destination, Money amount)
	{
		var paymentId = BatchedPayments.AddPayment(destination, amount);
		_eventBus.Publish(new PaymentBatchChanged(BatchedPayments.GetPayments()));
		return paymentId.ToString();
	}

	public void CancelCoinJoinPayment(Guid paymentId)
	{
		BatchedPayments.AbortPayment(paymentId);
		_eventBus.Publish(new PaymentBatchChanged(BatchedPayments.GetPayments()));
	}

	public void AddCoinjoinCosts(uint256 transactionId, CoinjoinCosts coinjoinCosts)
	{
		KeyManager.AddCoinjoinCosts(transactionId, coinjoinCosts);
		_eventBus.Publish(new CoinjoinCostsAdded(WalletName, transactionId, coinjoinCosts));
	}

	/// <inheritdoc/>
	public override async Task StopAsync(CancellationToken cancel)
	{
		await base.StopAsync(cancel).ConfigureAwait(false);
		await WalletBlockProcessor.StopAsync(cancel).ConfigureAwait(false);
		WalletBlockProcessor.Dispose();

		_disposables.Dispose();
	}

	private void WalletRelevantTransactionProcessed(ProcessedResult e)
	{
		try
		{
			if (BatchedPayments.TryResolvePaymentsWithTransaction(e.Transaction))
			{
				_eventBus.Publish(new PaymentBatchChanged(BatchedPayments.GetPayments()));
			}

			_anonymityPointsWork.Writer.TryWrite(true);
		}
		catch (Exception ex)
		{
			Logger.LogError(FormatLog(ex.ToString(), this));
		}
	}

	private void Mempool_TransactionReceived(SmartTransaction tx)
	{
		try
		{
			if (!TransactionProcessor.IsAware(tx.GetHash()))
			{
				TransactionProcessor.Process(tx);
			}
		}
		catch (Exception ex)
		{
			Logger.LogWarning(FormatLog(ex.ToString(), this));
		}
	}

	private void LoadDummyMempool()
	{
		if (TransactionStore.MempoolStore.IsEmpty())
		{
			return;
		}

		// The wallet is fully synchronized at this point, so the mempool can be cleaned.
		var txsToProcess = new List<SmartTransaction>();
		foreach (var tx in TransactionStore.MempoolStore.GetTransactions())
		{
			var txid = tx.GetHash();
			if (DateTimeOffset.UtcNow - tx.FirstSeen < TimeSpan.FromDays(ServiceConfiguration.DropUnconfirmedTransactionsAfterDays))
			{
				txsToProcess.Add(tx);
			}
			else
			{
				if (TransactionStore.MempoolStore.TryRemove(txid, out _))
				{
					Logger.LogInfo(FormatLog($"Transaction {txid} dropped after {ServiceConfiguration.DropUnconfirmedTransactionsAfterDays} days being unconfirmed.", this));
				}
			}
		}

		TransactionProcessor.Process(txsToProcess);
	}
}
