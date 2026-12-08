using BlackHole.Blockchain.Mempool;
using BlackHole.Services;

namespace BlackHole.BitcoinRpc;

/// <summary>
/// Learns about unconfirmed transactions by watching the mempool of the Bitcoin full node.
/// </summary>
public static class RpcMempoolMonitor
{
	public static readonly string ServiceName = "BitcoinRpcMempoolMonitor";
	private const int TransactionsPerRequest = 100;

	public record CheckMessage;

	/// <remarks>The state is the set of ids of the transactions that were in the mempool at the last check.</remarks>
	public static MessageHandler<CheckMessage, ImmutableHashSet<uint256>> CreateChecker(IRPCClient rpcClient, MempoolService mempoolService) =>
		(_, knownTxIds, cancellationToken) => CheckMempoolAsync(rpcClient, mempoolService, knownTxIds, cancellationToken);

	private static async Task<ImmutableHashSet<uint256>> CheckMempoolAsync(IRPCClient rpcClient, MempoolService mempoolService, ImmutableHashSet<uint256> knownTxIds, CancellationToken cancellationToken)
	{
		try
		{
			var mempoolTxIds = await rpcClient.GetRawMempoolAsync(cancellationToken).ConfigureAwait(false);
			var newTxIds = mempoolTxIds.Where(txId => !knownTxIds.Contains(txId) && !mempoolService.IsProcessed(txId)).ToArray();

			foreach (var txIds in newTxIds.Chunk(TransactionsPerRequest))
			{
				var transactions = await rpcClient.GetRawTransactionsAsync(txIds, cancellationToken).ConfigureAwait(false);
				foreach (var transaction in transactions)
				{
					mempoolService.Process(transaction);
				}
			}

			return mempoolTxIds.ToImmutableHashSet();
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			Logger.LogDebug($"Failed to read the mempool of the Bitcoin full node: {ex.Message}");
			return knownTxIds;
		}
	}
}
