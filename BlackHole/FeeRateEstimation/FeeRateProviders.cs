using BlackHole.BitcoinRpc;

namespace BlackHole.FeeRateEstimation;

public delegate Task<FeeRateEstimations> FeeRateProvider(CancellationToken cancellationToken);

/// <summary>Fee rate estimations come from the Bitcoin full node only. No third party is ever asked.</summary>
public static class FeeRateProviders
{
	public static FeeRateProvider NoneAsync() =>
		_ => Task.FromResult(new FeeRateEstimations(new Dictionary<int, FeeRate>()));

	public static FeeRateProvider RpcAsync(IRPCClient rpcClient) =>
		async cancellationToken =>
		{
			var estimations = await rpcClient.EstimateAllFeeAsync(cancellationToken).ConfigureAwait(false);
			Logger.LogInfo($"Fetched fee rate estimations from RPC node: {estimations}.");
			return estimations;
		};
}
