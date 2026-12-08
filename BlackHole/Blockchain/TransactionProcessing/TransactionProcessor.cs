using BlackHole.Blockchain.Mempool;
using BlackHole.Blockchain.Transactions;
using BlackHole.Cache;
using BlackHole.Models;
using BlackHole.Services;

namespace BlackHole.Blockchain.TransactionProcessing;

public class TransactionProcessor(
	AllTransactionStore transactionStore,
	MempoolService? mempoolService,
	KeyManager keyManager,
	EventBus eventBus)
{
	/// <remarks>Intentionally, <c>static</c> to avoid modifying smart transactions from multiple threads.</remarks>
	private static object Lock { get; } = new();

	private static readonly TimeSpan AwareExpiration = TimeSpan.FromMinutes(30);

	public AllTransactionStore TransactionStore { get; } = transactionStore;
	private readonly MemoryCache<uint256, bool> _aware = new(AwareExpiration);

	public KeyManager KeyManager { get; } = keyManager;

	public CoinsRegistry Coins { get; } = new();

	public IEnumerable<ProcessedResult> Process(IEnumerable<SmartTransaction> txs)
	{
		var results = new List<ProcessedResult>();

		lock (Lock)
		{
			foreach (var tx in txs)
			{
				results.Add(ProcessNoLock(tx));
			}
		}

		foreach (var result in results.Where(x => x.IsNews))
		{
			eventBus.Publish(new WalletRelevantTransactionProcessed(KeyManager.WalletName, result));
		}

		return results;
	}

	public IEnumerable<ProcessedResult> Process(params SmartTransaction[] txs)
		=> Process(txs as IEnumerable<SmartTransaction>);

	/// <summary>
	/// Was the transaction already processed by the transaction processor?
	/// </summary>
	public bool IsAware(uint256 tx)
	{
		lock (Lock)
		{
			return _aware.TryGet(tx, out _);
		}
	}

	public ProcessedResult Process(SmartTransaction tx)
	{
		ProcessedResult result;
		lock (Lock)
		{
			_aware.TryAdd(tx.GetHash(), true, AwareExpiration);
			result = ProcessNoLock(tx);
		}

		if (result.IsNews)
		{
			eventBus.Publish(new WalletRelevantTransactionProcessed(KeyManager.WalletName, result));
		}

		return result;
	}

	private ProcessedResult ProcessNoLock(SmartTransaction tx)
	{
		var result = new ProcessedResult(tx);

		// The wallet only has Taproot keys, so we do not care about non-witness transactions.
		if (!tx.Transaction.SegWitInvolved())
		{
			return result;
		}

		uint256 txId = tx.GetHash();

		// Unconfirmed transactions come from untrusted peers, so never let one spend our coins without our signatures.
		// Context: https://github.com/spesmilo/electrum/security/advisories/GHSA-6jp4-8v48-cc5v
		var myInputs = Coins.GetMyInputs(tx);
		if (!tx.Confirmed && !AreSignaturesValid(tx.Transaction, myInputs))
		{
			return result;
		}

		// If we already have the transaction, then let's work on that.
		if (mempoolService?.TryGetFromBroadcastStore(txId, out var foundEntry) is true)
		{
			// If we already have the transaction in the broadcast store, then let's work on that.
			foundEntry.Transaction.TryUpdate(tx);
			tx = foundEntry.Transaction;
			result = new ProcessedResult(tx);
		}

		if (TransactionStore.TryGetTransaction(txId, out var foundTx))
		{
			foundTx.TryUpdate(tx);
			tx = foundTx;
			result = new ProcessedResult(tx);
		}

		if (!tx.Transaction.IsCoinBase && !Coins.IsKnown(txId)) // Transactions we already have and processed would be "double spends" but they shouldn't.
		{
			var doubleSpentSpenders = new List<SmartCoin>();
			var doubleSpentCoins = new List<SmartCoin>();
			foreach (var txIn in tx.Transaction.Inputs)
			{
				if (Coins.TryGetCoinsByInputPrevOut(txIn.PrevOut, out var coins))
				{
					doubleSpentSpenders.AddRange(coins);
				}

				if (Coins.TryGetByOutPoint(txIn.PrevOut, out var coin) && coin.IsSpent())
				{
					doubleSpentCoins.Add(coin);
				}
			}

			var doubleSpentTransactions = doubleSpentCoins.Select(x => x.SpenderTransaction!).Concat(doubleSpentSpenders.Select(x => x.Transaction)).ToHashSet();

			if (doubleSpentTransactions.Count > 0)
			{
				tx.SetReplacement();
			}

			if (tx.Height == Height.Mempool)
			{
				// if the received transaction is spending at least one input already
				// spent by a previous unconfirmed transaction then it is not considered a double
				// spending transaction but a replacement transaction.
				var isReplacementTx = doubleSpentSpenders.Count != 0;
				if (isReplacementTx)
				{
					// Undo the replaced transaction by removing the coins it created (if other coin
					// spends it, remove that too and so on) and restoring those that it replaced.
					// After undoing the replaced transaction it will process the replacement transaction.
					var replacedTxId = doubleSpentSpenders.First().TransactionId;
					var (replaced, restored) = Coins.Undo(replacedTxId);

					result.ReplacedCoins.AddRange(replaced);
					result.RestoredCoins.AddRange(restored);
				}
			}
			else // new confirmation always enjoys priority
			{
				foreach (var doubleSpentTx in doubleSpentTransactions)
				{
					var unconfirmedDoubleSpentTxId = doubleSpentTx.GetHash();
					if (TransactionStore.MempoolStore.TryGetTransaction(unconfirmedDoubleSpentTxId, out var replacedTx) && replacedTx.IsReplacement)
					{
						var (replaced, restored) = Coins.Undo(unconfirmedDoubleSpentTxId);

						result.ReplacedCoins.AddRange(replaced);
						result.RestoredCoins.AddRange(restored);
					}
					else
					{
						// remove double spent spenders recursively (if other coin spends it, remove that too and so on), will add later if they came to our keys
						foreach (var doubleSpentTxid in doubleSpentSpenders.Select(x => x.TransactionId).Distinct())
						{
							Coins.Undo(doubleSpentTxid);
						}

						result.SuccessfullyDoubleSpentCoins.AddRange(doubleSpentSpenders);
					}
				}
			}

			// Recursively double spent transactions could be here.
			foreach (var doubleSpentTx in result.ReplacedCoins.Select(coin => coin.Transaction))
			{
				doubleSpentTransactions.Add(doubleSpentTx);
			}

			foreach (var replacedTransactionId in doubleSpentTransactions.Select(x => x.GetHash()))
			{
				TransactionStore.MempoolStore.TryRemove(replacedTransactionId, out _);
			}
		}

		for (var i = 0U; i < tx.Transaction.Outputs.Count; i++)
		{
			// If transaction received to any of the wallet keys:
			var output = tx.Transaction.Outputs[i];
			if (KeyManager.TryGetKeyForScriptPubKey(output.ScriptPubKey, out HdPubKey? foundKey))
			{
				KeyManager.SetKeyState(KeyState.Used, foundKey);

				SmartCoin newCoin = new(tx, i, foundKey);

				result.ReceivedCoins.Add(newCoin);

				// If we did not have it.
				if (Coins.TryAdd(newCoin))
				{
					result.NewlyReceivedCoins.Add(newCoin);
				}
				else // If we had this coin already.
				{
					if (newCoin.Height != Height.Mempool) // Update the height of this old coin we already had.
					{
						if (Coins.AsAllCoinsView().TryGetByOutPoint(new OutPoint(txId, i), out var oldCoin)) // Just to be sure, it is a concurrent collection.
						{
							result.NewlyConfirmedReceivedCoins.Add(newCoin);
							oldCoin.Height = newCoin.Height;
						}
					}
				}
			}
		}

		// If spends any of our coin
		foreach (var coin in myInputs)
		{
			var alreadyKnown = coin.SpenderTransaction == tx;
			result.SpentCoins.Add(coin);
			Coins.Spend(coin, tx);
			mempoolService?.TrySpend(coin, tx);
			result.RestoredCoins.Remove(coin);

			if (!alreadyKnown)
			{
				result.NewlySpentCoins.Add(coin);
			}

			if (tx.Confirmed)
			{
				result.NewlyConfirmedSpentCoins.Add(coin);
			}
		}

		if (tx.WalletInputs.Count != 0 || tx.WalletOutputs.Count != 0)
		{
			TransactionStore.AddOrUpdate(tx);
		}

		return result;
	}

	private static bool AreSignaturesValid(Transaction tx, IReadOnlyList<SmartCoin> myInputs)
	{
		var myCoins = myInputs.DistinctBy(x => x.Outpoint).ToDictionary(x => x.Outpoint, x => x.Coin);
		var allInputsAreMine = tx.Inputs.All(x => myCoins.ContainsKey(x.PrevOut));
		var precomputedData = allInputsAreMine
			? tx.PrecomputeTransactionData(tx.Inputs.Select(x => myCoins[x.PrevOut].TxOut).ToArray())
			: tx.PrecomputeTransactionData();

		// Taproot signatures commit to every spent output, so we can only verify them when all the inputs are ours.
		// We never RBF a transaction with foreign inputs, so skipping those cannot trick us into signing a payment.
		return tx.Inputs.AsIndexedInputs().All(input =>
			!myCoins.TryGetValue(input.PrevOut, out var coin)
			|| (!allInputsAreMine && coin.ScriptPubKey.IsScriptType(ScriptType.Taproot))
			|| input.VerifyScript(coin, ScriptVerify.Standard, precomputedData, out _));
	}

	public void UndoBlock(ChainHeight blockHeight)
	{
		Coins.SwitchToUnconfirmFromBlock(blockHeight);
	}
}
