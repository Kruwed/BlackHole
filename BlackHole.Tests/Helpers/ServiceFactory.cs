using NBitcoin;
using System.Collections.Generic;
using System.Linq;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;

namespace BlackHole.Tests.Helpers;

public static class ServiceFactory
{
	public static TransactionFactory CreateTransactionFactory(
		(int KeyIndex, decimal Amount, bool Confirmed)[] coins,
		bool watchOnly = false)
	{
		KeyManager keyManager = watchOnly ? CreateWatchOnlyKeyManager() : CreateKeyManager();
		SmartCoin[] sCoins = CreateCoins(keyManager, coins);
		var coinsView = new CoinsView(sCoins);
#pragma warning disable CA2000 // Dispose objects before losing scope - test helper, ownership transferred to TransactionFactory
		var mockTransactionStore = new AllTransactionStore(".", Network.Main);
#pragma warning restore CA2000
		return new TransactionFactory(Network.Main, keyManager, coinsView, mockTransactionStore);
	}

	public static SmartCoin[] CreateCoins(
		KeyManager keyManager,
		(int KeyIndex, decimal Amount, bool Confirmed)[] coins)
	{
		var keys = keyManager.GetKeys(isInternal: false).Take(coins.Length).ToArray();
		var sCoins = new List<SmartCoin>(coins.Length);

		foreach (var c in coins)
		{
			sCoins.Add(BitcoinFactory.CreateSmartCoin(keys[c.KeyIndex], c.Amount, c.Confirmed));
		}

		var uniqueCoins = sCoins.Distinct().Count();
		if (uniqueCoins != sCoins.Count)
		{
			throw new InvalidOperationException($"Coin clones have been detected. Number of all coins:{sCoins.Count}, unique coins:{uniqueCoins}.");
		}

		return sCoins.ToArray();
	}

	/// <summary>Creates a key manager from a random seed, or from the given one.</summary>
	public static KeyManager CreateKeyManager(string password = "blahblahblah", byte[]? seed = null)
	{
		seed ??= RandomUtils.GetBytes(32);
		return KeyManager.CreateNew(seed, password, Network.Main);
	}

	public static KeyManager CreateWatchOnlyKeyManager()
	{
		ExtKey extKey = ExtKey.CreateFromSeed(RandomUtils.GetBytes(32));
		var accountKeyPath = KeyManager.GetAccountKeyPath(Network.Main);
		return CreateNewWatchOnly(extKey.Derive(accountKeyPath).Neuter());
	}

	public static KeyManager CreateNewWatchOnly(ExtPubKey extPubKey, string? filePath = null, int? minGapLimit = null)
	{
		var network = Network.Main;
		var blockchainState = new BlockchainState(network);
		return new KeyManager(null, null, null, extPubKey, minGapLimit, blockchainState, filePath);
	}
}
