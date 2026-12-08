using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.TransactionProcessing;
using BlackHole.Blockchain.Transactions;
using BlackHole.Blockchain.Transactions.Summary;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.ViewModels.Wallets.Send;
using BlackHole.Services;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

public class WalletTransactionsModel : ReactiveObject, IDisposable
{
	private readonly IServices _services;
	private readonly IWalletModel _walletModel;
	private readonly Wallet _wallet;
	private readonly TransactionTreeBuilder _treeBuilder;
	private readonly CompositeDisposable _disposable = new();

	public WalletTransactionsModel(IServices services, IWalletModel walletModel, Wallet wallet)
	{
		_services = services;
		_walletModel = walletModel;
		_wallet = wallet;
		_treeBuilder = new TransactionTreeBuilder(wallet, services);

		TransactionProcessed =
			services.EventBus.AsObservable<WalletRelevantTransactionProcessed>().ToSignal()
				.Merge(services.EventBus.AsObservable<NetworkTipHeightChanged>().ToSignal())
				.Sample(TimeSpan.FromSeconds(1))
				.ObserveOn(RxApp.MainThreadScheduler)
				.StartWith(Unit.Default);

		NewTransactionArrived =
			services.EventBus.AsObservable<WalletRelevantTransactionProcessed>()
				.Where(x => x.WalletName == wallet.WalletName)
				.Select(x => (walletModel, x.Result))
				.ObserveOn(RxApp.MainThreadScheduler);

		var coinjoinCostsAdded = services.EventBus.AsObservable<CoinjoinCostsAdded>()
			.Where(x => x.WalletName == wallet.WalletName)
			.ToSignal()
			.ObserveOn(RxApp.MainThreadScheduler);

		Cache = TransactionProcessed.Merge(coinjoinCostsAdded)
			.Fetch(BuildSummary, model => model.Id)
			.DisposeWith(_disposable);

		IsEmpty = Cache.Empty();
	}

	public IObservableCache<TransactionModel, uint256> Cache { get; set; }

	public IObservable<bool> IsEmpty { get; }

	public IObservable<Unit> TransactionProcessed { get; }

	public IObservable<(IWalletModel Wallet, ProcessedResult EventArgs)> NewTransactionArrived { get; }

	// The type of a coinjoin group has the same id as its first coinjoin
	public bool TryGetById<T>(uint256 transactionId, [NotNullWhen(true)] out T? transaction) where T : TransactionModel
	{
		var groupedCoinjoins = Cache.Items.OfType<CoinJoinTransactionGroupModel>().SelectMany(x => x.Children);

		transaction = Cache.Items
			.Concat(groupedCoinjoins)
			.OfType<T>()
			.FirstOrDefault(x => x.Id == transactionId);

		return transaction is not null;
	}

	public async Task<SmartTransaction> LoadFromFileAsync(string path)
	{
		var txn = await TransactionHelpers.ParseTransactionAsync(path, _wallet.Network);
		return txn;
	}

	public async Task<(SpeedUpTransactionResult Result, bool AreWePayingTheFee)> CreateSpeedUpTransactionAsync(
		RegularTransactionModel transaction,
		CancellationToken cancellationToken)
	{
		if (!_wallet.TransactionStore.TryGetTransaction(transaction.Id, out var targetTransaction))
		{
			throw new InvalidOperationException($"Transaction not found! ID: {transaction.Id}");
		}

		// If the transaction has CPFPs, then we want to speed them up instead of us.
		// Although this does happen inside the SpeedUpTransaction method, but we want to give the tx that was actually sped up to SpeedUpTransactionDialog.
		if (targetTransaction.TryGetLargestCPFP(_wallet.KeyManager, out var largestCpfp))
		{
			targetTransaction = largestCpfp;
		}

		var speedUpResult = await _wallet.SpeedUpTransactionAsync(targetTransaction, null, cancellationToken);

		var boostingTransaction = speedUpResult.BoostingTransaction;
		var originalForeignAmounts = targetTransaction.ForeignOutputs.Select(x => x.TxOut.Value).OrderBy(x => x).ToArray();
		var boostedForeignAmounts = boostingTransaction.OuterWalletOutputs.Select(x => x.TxOut.Value).OrderBy(x => x).ToArray();

		// Note, if it's CPFP, then it is changed, but we shouldn't bother by it, due to the other condition.
		var areForeignAmountsUnchanged = originalForeignAmounts.SequenceEqual(boostedForeignAmounts);

		// If the foreign outputs are unchanged or we have an output, then we are paying the fee.
		var areWePayingTheFee = areForeignAmountsUnchanged || boostingTransaction.InnerWalletOutputs.Any();

		return (speedUpResult, areWePayingTheFee);
	}

	public CancellingTransaction CreateCancellingTransaction(RegularTransactionModel transaction)
	{
		if (!_wallet.TransactionStore.TryGetTransaction(transaction.Id, out var targetTransaction))
		{
			throw new InvalidOperationException($"Transaction not found! ID: {transaction.Id}");
		}

		var cancellingTransaction = _wallet.CancelTransaction(targetTransaction);

		return new CancellingTransaction(transaction, cancellingTransaction, Amount.Create(cancellingTransaction.Fee));
	}

	public async Task SendAsync(SignedTransactionResult signedTransactionResult)
	{
		await _services.SendTransactionAsync(signedTransactionResult.Transaction);
	}

	private IEnumerable<TransactionModel> BuildSummary()
	{
		var orderedRawHistoryList = _wallet.BuildHistorySummary(sortForUi: true);
		return _treeBuilder.Build(orderedRawHistoryList);
	}

	public IEnumerable<BitcoinAddress> GetDestinationAddresses(uint256 id)
	{
		if (!_wallet.TransactionStore.TryGetTransaction(id, out var smartTransaction))
		{
			throw new InvalidOperationException($"Transaction not found! ID: {id}");
		}

		List<IInput> inputs = smartTransaction.GetInputs().ToList();
		List<Output> outputs = smartTransaction.GetOutputs(_wallet.Network).ToList();

		return GetDestinationAddresses(inputs, outputs);
	}

	private IEnumerable<BitcoinAddress> GetDestinationAddresses(ICollection<IInput> inputs, ICollection<Output> outputs)
	{
		var myOwnInputs = inputs.OfType<KnownInput>().ToList();
		var foreignInputs = inputs.OfType<ForeignInput>().ToList();
		var myOwnOutputs = outputs.OfType<OwnOutput>().ToList();
		var foreignOutputs = outputs.OfType<ForeignOutput>().ToList();

		// All inputs and outputs are my own, transaction is a self-spend.
		if (foreignInputs.Count == 0 && foreignOutputs.Count == 0)
		{
			// Classic self-spend to one or more external addresses.
			if (myOwnOutputs.Any(x => !x.IsInternal))
			{
				// Destinations are the external addresses.
				return myOwnOutputs.Where(x => !x.IsInternal).Select(x => x.DestinationAddress);
			}

			// Edge-case: self-spend to one or more internal addresses.
			// We can't know the destinations, return all the outputs.
			return myOwnOutputs.Select(x => x.DestinationAddress);
		}

		// All inputs are foreign but some outputs are my own, someone is sending coins to me.
		if (myOwnInputs.Count == 0 && myOwnOutputs.Count != 0)
		{
			// All outputs that are my own are the destinations.
			return myOwnOutputs.Select(x => x.DestinationAddress);
		}

		// I'm sending a transaction to someone else.
		// All outputs that are not my own are the destinations.
		return foreignOutputs.Select(x => x.DestinationAddress);
	}

	public void Dispose() => _disposable.Dispose();
}
