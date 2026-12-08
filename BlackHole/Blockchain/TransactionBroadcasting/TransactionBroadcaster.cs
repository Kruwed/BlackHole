using System.Net.Sockets;
using NBitcoin.RPC;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.Mempool;
using BlackHole.Blockchain.Transactions;
using BlackHole.Models;

namespace BlackHole.Blockchain.TransactionBroadcasting;

using BroadcastingResult = Result<BroadcastOk, BroadcastError>;


public abstract record BroadcastOk
{
	public record BroadcastByRpc : BroadcastOk;
}

public abstract record BroadcastError
{
	public record SpentError : BroadcastError;
	public record RpcError(string RpcErrorMessage) : BroadcastError;
	public record Unknown(string Message) : BroadcastError;
	public record AggregatedErrors(BroadcastError[] Errors) : BroadcastError;
	public record Timeout(string Message) : BroadcastError;
}

public interface IBroadcaster
{
	Task<BroadcastingResult> BroadcastAsync(SmartTransaction tx, CancellationToken cancellationToken);
}

public class RpcBroadcaster(IRPCClient rpcClient) : IBroadcaster
{
	public async Task<BroadcastingResult> BroadcastAsync(SmartTransaction tx, CancellationToken cancellationToken)
	{
		Logger.LogInfo($"Trying to broadcast transaction via RPC:{tx.GetHash()}.");
		try
		{
			await rpcClient.SendRawTransactionAsync(tx.Transaction, cancellationToken).ConfigureAwait(false);
			return BroadcastingResult.Ok(new BroadcastOk.BroadcastByRpc());
		}
		catch (RPCException ex)
		{
			// RPCCodeMessage only describes the error code; the node's reason is in Message.
			return BroadcastingResult.Fail(new BroadcastError.RpcError($"{ex.RPCCodeMessage} ({ex.Message})"));
		}
		catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionRefused)
		{
			return BroadcastingResult.Fail(
				new BroadcastError.RpcError("Failed to connect to Bitcoin RPC. Connection refused."));
		}
		catch (Exception ex)
		{
			return BroadcastingResult.Fail(new BroadcastError.Unknown(ex.Message));
		}
	}
}

public class TransactionBroadcaster(IBroadcaster[] broadcasters, MempoolService mempoolService)
{
	public async Task SendTransactionAsync(SmartTransaction tx, CancellationToken cancellationToken = default)
	{
		var rpcErrors = new List<string>();
		foreach (var broadcaster in broadcasters)
		{
			BroadcastingResult result = await broadcaster.BroadcastAsync(tx, cancellationToken).ConfigureAwait(false);
			if (result.IsOk)
			{
				ReportSuccessfulBroadcast(result.Value, tx.GetHash());
				BelieveTransaction(tx);
				return;
			}

			ReportError(result.Error);
			if (result.Error is BroadcastError.RpcError rpcError)
			{
				rpcErrors.Add(rpcError.RpcErrorMessage);
			}
		}

		// Name the node's reason, so the caller sees why the transaction was rejected.
		throw new InvalidOperationException(rpcErrors.Count == 0
			? "Error while sending transaction."
			: $"Error while sending transaction: {string.Join("; ", rpcErrors)}");
	}

	private void ReportError(BroadcastError broadcastError)
	{
		switch (broadcastError)
		{
			case BroadcastError.RpcError rpcError:
				Logger.LogInfo($"Failed to broadcast transaction via RPC. Reason: {rpcError.RpcErrorMessage}.");
				break;
			case BroadcastError.Timeout _:
				Logger.LogWarning("The transaction might have been broadcast but the propagation was not confirmed in time.");
				break;
			case BroadcastError.SpentError _:
				Logger.LogError("Failed to broadcast transaction. There are spent inputs.");
				break;
			case BroadcastError.Unknown unknown:
				Logger.LogInfo($"Failed to broadcast transaction: {unknown.Message}.");
				break;
			case BroadcastError.AggregatedErrors aggregatedErrors:
				foreach (var error in aggregatedErrors.Errors)
				{
					ReportError(error);
				}
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(broadcastError));
		}
	}

	private	void ReportSuccessfulBroadcast(BroadcastOk ok, uint256 txId)
	{
		switch (ok)
		{
			case BroadcastOk.BroadcastByRpc:
				Logger.LogInfo($"Transaction is successfully broadcast {txId} by the Bitcoin full node RPC interface.");
				break;
		}
	}

	private void BelieveTransaction(SmartTransaction transaction)
	{
		if (transaction.Height == Height.Unknown)
		{
			transaction.SetUnconfirmed();
		}

		mempoolService.TryAddToBroadcastStore(transaction);
		mempoolService.ReportSuccessfullyBroadcastedTransaction(transaction);
	}
}
