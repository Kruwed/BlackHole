using NBitcoin;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Cache;
using BlackHole.Models;
using BlackHole.Services;

namespace BlackHole.Blockchain.Mempool;

public class MempoolService(EventBus eventBus)
{
	private readonly MemoryCache<uint256, bool> _cache = new(TimeSpan.FromMinutes(30));

	/// <summary>Transactions that we would reply to INV messages.</summary>
	/// <remarks>Guarded by <see cref="_broadcastStoreLock"/>.</remarks>
	private readonly List<TransactionBroadcastEntry> _broadcastStore = new();

	/// <summary>Guards <see cref="_broadcastStore"/>.</summary>
	private readonly Lock _broadcastStoreLock = new();

	public void ReportSuccessfullyBroadcastedTransaction(SmartTransaction transaction) =>
		eventBus.Publish(new NewTransactionInMempool(transaction));

	public bool TryAddToBroadcastStore(SmartTransaction transaction)
	{
		lock (_broadcastStoreLock)
		{
			if (_broadcastStore.Any(x => x.Is(transaction.Transaction.GetWitHash())))
			{
				return false;
			}

			var entry = new TransactionBroadcastEntry(transaction);
			_broadcastStore.Add(entry);
			return true;
		}
	}

	public bool TryGetFromBroadcastStore(uint256 transactionHash, [NotNullWhen(true)] out TransactionBroadcastEntry? entry)
	{
		lock (_broadcastStoreLock)
		{
			entry = _broadcastStore.FirstOrDefault(x => x.Is(transactionHash));
			return entry is not null;
		}
	}

	public bool IsProcessed(uint256 txid)
	{
		return _cache.TryGet(txid, out _);
	}

	public void Process(Transaction tx)
	{
		var txId = tx.GetHash();
		if (_cache.TryAdd(txId, true, TimeSpan.FromHours(1)))
		{
			var txAdded = new SmartTransaction(tx, Height.Mempool);
			eventBus.Publish(new NewTransactionInMempool(txAdded));
		}
	}

	public bool TrySpend(SmartCoin coin, SmartTransaction tx)
	{
		var spent = false;
		lock (_broadcastStoreLock)
		{
			foreach (var foundCoin in _broadcastStore
				.SelectMany(x => x.Transaction.WalletInputs)
				.Concat(_broadcastStore.SelectMany(x => x.Transaction.WalletOutputs))
				.Where(x => x == coin))
			{
				foundCoin.SpenderTransaction = tx;
				spent = true;
			}
		}
		return spent;
	}
}
