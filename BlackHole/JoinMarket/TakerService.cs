using Microsoft.Extensions.Hosting;
using BlackHole.Blockchain.TransactionBroadcasting;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Crypto.Randomness;
using BlackHole.FeeRateEstimation;
using BlackHole.Models;
using BlackHole.Wallets;

namespace BlackHole.JoinMarket;

/// <summary>The taker side of a wallet: makes a coinjoin with offers of makers and broadcasts it.</summary>
public class TakerService(IMakerTransport transport, IMakerInputVerifier inputVerifier, TransactionBroadcaster broadcaster, Network network) : BackgroundService
{
	/// <summary>A coinjoin with makers confirms within about this many blocks unless the owner says otherwise.</summary>
	public const int DefaultConfirmationTarget = 6;

	/// <summary>
	/// The mining fee rate of a coinjoin when the owner chooses none: what is estimated for <see cref="DefaultConfirmationTarget"/>,
	/// but not less than the lowest rate an offer can name. Below that every maker would refuse.
	/// </summary>
	/// <returns><c>null</c> while there are no estimations.</returns>
	public static FeeRate? GetDefaultFeeRate(FeeRateEstimations? estimations) =>
		estimations is not null && estimations.Estimations.Any(x => x.Key <= DefaultConfirmationTarget)
			? FeeRate.Max(estimations.GetFeeRate(DefaultConfirmationTarget), new FeeRate(MakerSettings.LowestFeeRate))
			: null;

	protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;

	/// <summary>Makes the coinjoin and broadcasts it. The coins of the taker are kept from other uses meanwhile.</summary>
	/// <exception cref="InvalidOperationException">There is no coinjoin. The message tells why.</exception>
	/// <param name="dropCostly">See <see cref="TakerClient.CreateCoinjoinAsync"/>.</param>
	public async Task<TakerResult> TakeAsync(Wallet wallet, IReadOnlyList<SmartCoin> coins, IReadOnlyList<MakerOffer> offers, FeeRate feeRate, bool dropCostly, CancellationToken cancellationToken)
	{
		if (wallet.KeyChain is null)
		{
			throw new InvalidOperationException("The wallet is locked.");
		}

		if (coins.Any(x => !x.IsAvailable() || x.IsBanned))
		{
			throw new InvalidOperationException("A selected coin is spent or is in a coinjoin already.");
		}

		foreach (var coin in coins)
		{
			coin.CoinJoinInProgress = true;
		}

		try
		{
			var client = new TakerClient(transport, inputVerifier, network, RandomnessProviders.Secure);
			var result = await client.CreateCoinjoinAsync(new MarketWallet(wallet), coins, offers, feeRate, dropCostly, cancellationToken).ConfigureAwait(false);

			await broadcaster.SendTransactionAsync(new SmartTransaction(result.Transaction, Height.Mempool), cancellationToken).ConfigureAwait(false);
			Logger.LogInfo($"Coinjoin {result.Transaction.GetHash()} with {result.Plan.Participants.Count - 1} maker(s) was broadcast. Its coins carry up to {AnonymityPoints.ToDisplayString(result.Plan.Participants.SelectMany(x => x.Outputs).Max(x => x.Points))} anonymity points.");
			return result;
		}
		finally
		{
			foreach (var coin in coins)
			{
				coin.CoinJoinInProgress = false;
			}
		}
	}
}
