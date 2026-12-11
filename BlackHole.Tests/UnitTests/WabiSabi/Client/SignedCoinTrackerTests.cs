using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Tests.Helpers;
using BlackHole.WabiSabi.Client.CoinJoin.Manager;
using Xunit;

namespace BlackHole.Tests.UnitTests.WabiSabi.Client;

/// <summary>
/// The coins that signed a broadcast coinjoin transaction stay in progress until the wallet sees them spent.
/// </summary>
public class SignedCoinTrackerTests
{
	private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromMinutes(10);
	private static readonly DateTimeOffset RoundEnd = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

	[Fact]
	public void CoinStaysInProgressWhileItsTransactionIsAwaited()
	{
		var coin = CreateSignedCoin();
		var tracker = new SignedCoinTracker(ReleaseTimeout);
		tracker.Track([coin], RoundEnd);

		tracker.ReleaseSpentAndExpired(RoundEnd);
		tracker.ReleaseSpentAndExpired(RoundEnd + ReleaseTimeout - TimeSpan.FromSeconds(1));

		Assert.True(coin.CoinJoinInProgress);
	}

	[Fact]
	public void CoinIsReleasedOnceTheWalletSeesItSpent()
	{
		var spentCoin = CreateSignedCoin();
		var awaitedCoin = CreateSignedCoin();
		var tracker = new SignedCoinTracker(ReleaseTimeout);
		tracker.Track([spentCoin, awaitedCoin], RoundEnd);

		spentCoin.SpenderTransaction = BitcoinFactory.CreateSmartTransaction();
		tracker.ReleaseSpentAndExpired(RoundEnd + TimeSpan.FromSeconds(10));

		Assert.False(spentCoin.CoinJoinInProgress);
		Assert.True(awaitedCoin.CoinJoinInProgress);
	}

	[Fact]
	public void CoinIsReleasedWhenTheTransactionNeverArrives()
	{
		var coin = CreateSignedCoin();
		var tracker = new SignedCoinTracker(ReleaseTimeout);
		tracker.Track([coin], RoundEnd);

		tracker.ReleaseSpentAndExpired(RoundEnd + ReleaseTimeout);

		Assert.False(coin.CoinJoinInProgress);
	}

	[Fact]
	public void ReleasedCoinIsLeftAlone()
	{
		var coin = CreateSignedCoin();
		var tracker = new SignedCoinTracker(ReleaseTimeout);
		tracker.Track([coin], RoundEnd);
		tracker.ReleaseSpentAndExpired(RoundEnd + ReleaseTimeout);

		// The coin is registered in another round later.
		coin.CoinJoinInProgress = true;
		tracker.ReleaseSpentAndExpired(RoundEnd + ReleaseTimeout + ReleaseTimeout);

		Assert.True(coin.CoinJoinInProgress);
	}

	private static SmartCoin CreateSignedCoin()
	{
		var keyManager = ServiceFactory.CreateKeyManager("");
		var coin = BitcoinFactory.CreateSmartCoin(BitcoinFactory.CreateHdPubKey(keyManager), 1m);
		coin.CoinJoinInProgress = true;
		return coin;
	}
}
