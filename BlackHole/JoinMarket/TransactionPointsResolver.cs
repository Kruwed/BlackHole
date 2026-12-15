using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.Transactions;

namespace BlackHole.JoinMarket;

/// <summary>
/// Finds the most a coin of a transaction can carry: what its inputs weigh together. The weights of the inputs come from
/// the transactions that created them, which mostly belong to other people, so they are asked from the Bitcoin full node.
/// </summary>
public class TransactionPointsResolver(IRPCClient rpcClient, ITransactionStore transactionStore)
{
	/// <summary>Half of the default work queue of the node.</summary>
	private const int BatchSize = 8;

	/// <returns>
	/// See <see cref="AnonymityPoints.MaximumScore(Transaction, IReadOnlyDictionary{uint256, Transaction})"/>,
	/// or <c>null</c> when the node cannot give all the origin transactions (yet).
	/// </returns>
	public async Task<decimal?> TryGetMaximumScoreAsync(SmartTransaction transaction, CancellationToken cancellationToken)
	{
		var tx = transaction.Transaction;
		if (tx.IsCoinBase || AnonymityPoints.OutputScores(tx).Sum() == 0)
		{
			// No output has a match, so none carries points whatever the inputs are.
			return 0;
		}

		try
		{
			var origins = await GetOriginTransactionsAsync(transaction, cancellationToken).ConfigureAwait(false);
			return origins is null ? null : AnonymityPoints.MaximumScore(tx, origins);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			Logger.LogDebug($"The anonymity points of transaction {transaction.GetHash()} are not known yet: {ex.Message}");
			return null;
		}
	}

	private async Task<Dictionary<uint256, Transaction>?> GetOriginTransactionsAsync(SmartTransaction transaction, CancellationToken cancellationToken)
	{
		var origins = new Dictionary<uint256, Transaction>();
		var missing = new List<uint256>();

		foreach (var txid in transaction.Transaction.Inputs.Select(x => x.PrevOut.Hash).Distinct())
		{
			if (transactionStore.TryGetTransaction(txid, out var known))
			{
				origins[txid] = known.Transaction;
			}
			else
			{
				missing.Add(txid);
			}
		}

		if (missing.Count == 0)
		{
			return origins;
		}

		// A node without a transaction index finds a confirmed transaction only when it is told the block.
		// The block of the spending transaction remembers at what height every spent output was created.
		Dictionary<uint256, uint256>? blockHashes = null;
		if (transaction.BlockHash is { } blockHash)
		{
			blockHashes = await GetOriginBlockHashesAsync(transaction, blockHash, cancellationToken).ConfigureAwait(false);
		}

		foreach (var chunk in missing.Chunk(BatchSize))
		{
			var batch = rpcClient.PrepareBatch();
			var tasks = chunk
				.Select(txid => blockHashes is not null && blockHashes.TryGetValue(txid, out var originBlockHash)
					? batch.GetRawTransactionAsync(txid, originBlockHash, cancellationToken)
					: batch.GetRawTransactionAsync(txid, throwIfNotFound: false, cancellationToken)) // Unconfirmed, or the node has an index.
				.ToArray();
			await batch.SendBatchAsync(cancellationToken).ConfigureAwait(false);

			foreach (var (txid, origin) in chunk.Zip(await Task.WhenAll(tasks).ConfigureAwait(false)))
			{
				// What the node sends is checked: the id of a transaction commits to its outputs.
				if (origin is null || origin.GetHash() != txid)
				{
					return null;
				}

				origins[txid] = origin;
			}
		}

		return origins;
	}

	private async Task<Dictionary<uint256, uint256>> GetOriginBlockHashesAsync(SmartTransaction transaction, uint256 blockHash, CancellationToken cancellationToken)
	{
		var heights = await rpcClient.GetPrevoutHeightsAsync(transaction.GetHash(), blockHash, cancellationToken).ConfigureAwait(false);

		var hashByHeight = new Dictionary<int, uint256>();
		foreach (var height in heights.Distinct())
		{
			hashByHeight[height] = await rpcClient.GetBlockHashAsync(height, cancellationToken).ConfigureAwait(false);
		}

		var result = new Dictionary<uint256, uint256>();
		foreach (var (input, height) in transaction.Transaction.Inputs.Zip(heights))
		{
			result[input.PrevOut.Hash] = hashByHeight[height];
		}

		return result;
	}
}
