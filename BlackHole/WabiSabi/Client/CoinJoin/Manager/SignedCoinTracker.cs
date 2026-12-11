using System.Collections.Concurrent;
using BlackHole.WabiSabi.Client.CoinJoin.Client;

namespace BlackHole.WabiSabi.Client.CoinJoin.Manager;

/// <summary>
/// Keeps the coins that signed a coinjoin transaction in progress until the wallet learns what happened to them.
/// </summary>
/// <remarks>
/// When a round ends with a broadcast transaction, or when its end is not known, the coins that signed may already be spent by a transaction
/// that has not reached the wallet. The <see cref="CoinJoinClient"/> leaves such coins in progress, so they do not look spendable,
/// and here they wait until the wallet sees them spent.
/// The wait has a time limit, because the transaction may never arrive: for example another participant can double spend one of its inputs.
/// </remarks>
public class SignedCoinTracker(TimeSpan releaseTimeout)
{
	private readonly ConcurrentDictionary<SmartCoin, DateTimeOffset> _releaseTimes = new();

	/// <summary>Takes over the coins that were left in progress when their round ended.</summary>
	public void Track(IEnumerable<SmartCoin> coins, DateTimeOffset now)
	{
		foreach (var coin in coins)
		{
			_releaseTimes[coin] = now + releaseTimeout;
		}
	}

	/// <summary>Releases the coins that the wallet sees spent and the ones whose time is up.</summary>
	public void ReleaseSpentAndExpired(DateTimeOffset now)
	{
		foreach (var (coin, releaseTime) in _releaseTimes)
		{
			if ((coin.IsSpent() || now >= releaseTime) && _releaseTimes.TryRemove(coin, out _))
			{
				coin.CoinJoinInProgress = false;
			}
		}
	}
}
