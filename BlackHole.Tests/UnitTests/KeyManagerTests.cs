using NBitcoin;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BlackHole.Blockchain.Keys;
using BlackHole.Models;
using BlackHole.Tests.Helpers;
using BlackHole.WabiSabi.Client;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.Wallets.Slip39;
using Xunit;

namespace BlackHole.Tests.UnitTests;

public class KeyManagerTests
{
	[Fact]
	public async Task DefaultBackupIsASingleShareOfTwentyWordsAsync()
	{
		var walletsDir = await Common.GetEmptyWorkDirAsync();
		var (keyManager, shares) = new WalletGenerator(walletsDir, Network.Main).GenerateWallet("Wallet", "password");

		var share = Assert.Single(shares);
		Assert.Equal(1, share.MemberThreshold);
		Assert.Equal(20, share.ToMnemonic(WordList.Wordlist).Split(' ').Length);

		// The single share alone recovers the wallet, whatever the password is.
		var recovered = KeyManager.Recover(shares, "", Network.Main);
		Assert.Equal(keyManager.GetNextReceiveKey().P2Taproot, recovered.GetNextReceiveKey().P2Taproot);
	}

	[Fact]
	public void CanCreateNewFromShares()
	{
		var seed = RandomUtils.GetBytes(32);
		var shares = Shamir.Generate(threshold: 2, shares: 3, seed);

		var manager = KeyManager.CreateNew(shares[..2], "password", Network.Main);

		Assert.NotNull(manager.ChainCode);
		Assert.NotNull(manager.EncryptedSecret);
		Assert.NotNull(manager.MasterFingerprint);
		Assert.False(manager.IsWatchOnly);
		Assert.False(manager.IsRecoverySkipPending);

		// Only Taproot keys are supported.
		Assert.Equal(new KeyPath("m/86h/0h/0h"), manager.AccountKeyPath);
		Assert.Equal(ExtKey.CreateFromSeed(seed).Derive(manager.AccountKeyPath).Neuter(), manager.ExtPubKey);
		Assert.All(manager.GetKeys(), key => Assert.StartsWith("86'/0'/0'/", key.FullKeyPath.ToString()));

		// Any combination of enough shares gives the same wallet.
		var sameManager = KeyManager.CreateNew(shares[1..], "password", Network.Main);
		Assert.Equal(manager.ExtPubKey, sameManager.ExtPubKey);
		Assert.Equal(manager.MasterFingerprint, sameManager.MasterFingerprint);
	}

	[Fact]
	public void PasswordIsNotPartOfTheBackup()
	{
		var seed = RandomUtils.GetBytes(32);
		var shares = Shamir.Generate(threshold: 2, shares: 3, seed);

		var manager = KeyManager.CreateNew(shares[..2], "password", Network.Main);

		// The shares alone recover the wallet: the password only encrypts the wallet file.
		var recoveredWithOtherPassword = KeyManager.Recover(shares[1..], "another password", Network.Main);
		var recoveredWithoutPassword = KeyManager.Recover([shares[2], shares[0]], "", Network.Main);

		Assert.Equal(manager.ExtPubKey, recoveredWithOtherPassword.ExtPubKey);
		Assert.Equal(manager.ExtPubKey, recoveredWithoutPassword.ExtPubKey);
		Assert.Equal(
			manager.GetMasterExtKey("password").PrivateKey,
			recoveredWithOtherPassword.GetMasterExtKey("another password").PrivateKey);

		// The password still protects the secret of the wallet file.
		Assert.ThrowsAny<Exception>(() => manager.GetMasterExtKey("wrong password"));
	}

	[Fact]
	public void CanRecover()
	{
		var seed = RandomUtils.GetBytes(32);
		var manager = KeyManager.CreateNew(seed, "password", Network.Main);
		var recovered = KeyManager.Recover(seed, "password", Network.Main, filePath: null, minGapLimit: 500);

		Assert.Equal(manager.ChainCode, recovered.ChainCode);
		Assert.Equal(manager.ExtPubKey, recovered.ExtPubKey);
		Assert.Equal(manager.AccountKeyPath, recovered.AccountKeyPath);
		Assert.True(recovered.IsRecoverySkipPending);
		Assert.Equal(500, recovered.MinGapLimit);

		// A recovered wallet scans the blockchain from the activation of Taproot unless the user knows better.
		Assert.Equal(KeyManager.GetEarliestHeight(Network.Main), recovered.GetBestHeight());
		Assert.Equal(new Height.ChainHeight(709_631), recovered.GetBestHeight());

		Assert.Equal(
			manager.GetKeys(isInternal: false).Select(x => x.PubKey),
			recovered.GetKeys(isInternal: false).Take(KeyManager.AbsoluteMinGapLimit).Select(x => x.PubKey));
	}

	[Fact]
	public void GapLimitIsAtLeast210()
	{
		Assert.Equal(210, KeyManager.AbsoluteMinGapLimit);

		var manager = ServiceFactory.CreateKeyManager("");
		Assert.Equal(210, manager.MinGapLimit);
		Assert.Equal(210, manager.GetKeys(KeyState.Clean, isInternal: false).Length);
		Assert.Equal(210, manager.GetKeys(KeyState.Clean, isInternal: true).Length);

		// The gap limit cannot be lowered.
		var recovered = KeyManager.Recover(RandomUtils.GetBytes(32), "", Network.Main, filePath: null, minGapLimit: 21);
		Assert.Equal(210, recovered.MinGapLimit);

		recovered.SetResyncParameters(recovered.GetBestHeight(), newMinGapLimit: 1);
		Assert.Equal(210, recovered.MinGapLimit);

		// There are always 210 clean keys after the last key that was handed out or used.
		var lastKey = manager.GetKeys(isInternal: false).Last();
		manager.SetKeyState(KeyState.Used, lastKey);
		var externalKeys = manager.GetKeys(isInternal: false);
		Assert.Equal(420, externalKeys.Length);
		Assert.All(externalKeys.Skip(210), key => Assert.Equal(KeyState.Clean, key.KeyState));
	}

	[Fact]
	public void ReceiveKeysAreNeverHandedOutTwice()
	{
		var filePath = Path.Combine(Common.GetWorkDir(), "Wallet.json");
		DeleteFileAndDirectoryIfExists(filePath);

		var manager = KeyManager.CreateNew(RandomUtils.GetBytes(32), "", Network.Main, filePath);

		var key1 = manager.GetNextReceiveKey();
		var key2 = manager.GetNextReceiveKey();

		Assert.NotEqual(key1, key2);
		Assert.Equal(0, key1.Index);
		Assert.Equal(1, key2.Index);
		Assert.False(key1.IsInternal);
		Assert.Equal(KeyState.Locked, key1.KeyState);
		Assert.Equal(KeyState.Locked, key2.KeyState);

		// The handed out keys are remembered after a restart.
		var sameManager = KeyManager.FromFile(filePath);
		var key3 = sameManager.GetNextReceiveKey();
		Assert.Equal(2, key3.Index);
		Assert.NotEqual(key1.PubKey, key3.PubKey);
		Assert.NotEqual(key2.PubKey, key3.PubKey);

		DeleteFileAndDirectoryIfExists(filePath);
	}

	[Fact]
	public void CoinJoinKeysAreNeverReused()
	{
		var filePath = Path.Combine(Common.GetWorkDir(), "Wallet.json");
		DeleteFileAndDirectoryIfExists(filePath);

		var manager = KeyManager.CreateNew(RandomUtils.GetBytes(32), "", Network.Main, filePath);

		// Keys of a round that failed.
		var failedRoundKeys = manager.GetNextCoinJoinKeys(5);
		Assert.Equal(5, failedRoundKeys.Distinct().Count());
		Assert.All(failedRoundKeys, key => Assert.True(key.IsInternal));
		Assert.All(failedRoundKeys, key => Assert.Equal(KeyState.Locked, key.KeyState));

		// The next round gets new keys even though the keys of the failed round never received coins.
		var nextRoundKeys = manager.GetNextCoinJoinKeys(5);
		Assert.Empty(failedRoundKeys.Intersect(nextRoundKeys));
		Assert.Equal(Enumerable.Range(0, 5), failedRoundKeys.Select(x => x.Index));
		Assert.Equal(Enumerable.Range(5, 5), nextRoundKeys.Select(x => x.Index));

		// The destination provider used by the coinjoin client behaves the same way.
		var destinationProvider = new InternalDestinationProvider(manager);
		var scripts1 = destinationProvider.GetNextDestinations(3).Select(x => x.ScriptPubKey).ToArray();
		var scripts2 = destinationProvider.GetNextDestinations(3).Select(x => x.ScriptPubKey).ToArray();
		Assert.Empty(scripts1.Intersect(scripts2));
		Assert.All(scripts1.Concat(scripts2), script => Assert.True(script.IsScriptType(ScriptType.Taproot)));
		Assert.Empty(failedRoundKeys.Concat(nextRoundKeys).Select(x => x.P2Taproot).Intersect(scripts1.Concat(scripts2)));

		// The keys that were handed out are remembered after a restart.
		var sameManager = KeyManager.FromFile(filePath);
		var keysAfterRestart = sameManager.GetNextCoinJoinKeys(5);
		Assert.Equal(Enumerable.Range(16, 5), keysAfterRestart.Select(x => x.Index));

		// The change keys of ordinary transactions are not taken from the keys that were handed out either.
		Assert.Equal(21, sameManager.GetNextChangeKey().Index);

		// The wallet still recognizes coins that are received to the handed out keys.
		Assert.True(sameManager.TryGetKeyForScriptPubKey(failedRoundKeys[0].P2Taproot, out var foundKey));
		Assert.Equal(failedRoundKeys[0].PubKey, foundKey.PubKey);

		DeleteFileAndDirectoryIfExists(filePath);
	}

	[Fact]
	public void RecoverySkips105KeysAfterTheLastUsedKey()
	{
		Assert.Equal(105, KeyManager.RecoverySkippedKeyCount);

		var filePath = Path.Combine(Common.GetWorkDir(), "Wallet.json");
		DeleteFileAndDirectoryIfExists(filePath);

		var manager = KeyManager.Recover(RandomUtils.GetBytes(32), "", Network.Main, filePath);
		Assert.True(manager.IsRecoverySkipPending);

		// The synchronization found that the receive keys 3 and 7 were used. No change or coinjoin key was used.
		var externalKeys = manager.GetKeys(isInternal: false);
		manager.SetKeyState(KeyState.Used, externalKeys[3]);
		manager.SetKeyState(KeyState.Used, externalKeys[7]);

		Assert.True(manager.SkipKeysAfterRecovery());
		Assert.False(manager.IsRecoverySkipPending);

		// 105 keys are skipped after the last used one, and the wallet continues from there.
		externalKeys = manager.GetKeys(isInternal: false);
		Assert.All(externalKeys.Where(x => x.Index is > 7 and <= 112), key => Assert.Equal(KeyState.Skipped, key.KeyState));
		Assert.Equal(113, manager.GetNextReceiveKey().Index);
		Assert.Equal(114, manager.GetNextReceiveKey().Index);

		// The unused keys before the last used one are not handed out either: the original wallet may have handed them out.
		Assert.Equal(KeyState.Skipped, externalKeys[0].KeyState);
		Assert.Equal(KeyState.Used, externalKeys[3].KeyState);
		Assert.Equal(KeyState.Used, externalKeys[7].KeyState);
		Assert.Equal(105 + 6, externalKeys.Count(x => x.KeyState == KeyState.Skipped));

		// The coinjoin keys are skipped the same way.
		var coinjoinKeys = manager.GetNextCoinJoinKeys(2);
		Assert.Equal(new[] { 105, 106 }, coinjoinKeys.Select(x => x.Index));

		// The full gap limit is still watched after the skipped keys.
		Assert.Equal(210, manager.GetKeys(isInternal: false).Reverse().TakeWhile(x => x.KeyState == KeyState.Clean).Count());

		// The keys are skipped only once.
		Assert.False(manager.SkipKeysAfterRecovery());
		var sameManager = KeyManager.FromFile(filePath);
		Assert.False(sameManager.IsRecoverySkipPending);
		Assert.False(sameManager.SkipKeysAfterRecovery());
		Assert.Equal(115, sameManager.GetNextReceiveKey().Index);

		// Coins received to skipped keys are still recognized.
		Assert.True(sameManager.TryGetKeyForScriptPubKey(externalKeys[50].P2Taproot, out _));

		DeleteFileAndDirectoryIfExists(filePath);
	}

	[Fact]
	public void PendingRecoverySkipSurvivesRestart()
	{
		var filePath = Path.Combine(Common.GetWorkDir(), "Wallet.json");
		DeleteFileAndDirectoryIfExists(filePath);

		KeyManager.Recover(RandomUtils.GetBytes(32), "", Network.Main, filePath);

		// The application was closed before the first synchronization finished.
		var sameManager = KeyManager.FromFile(filePath);
		Assert.True(sameManager.IsRecoverySkipPending);
		Assert.True(sameManager.SkipKeysAfterRecovery());
		Assert.Equal(105, sameManager.GetNextReceiveKey().Index);

		DeleteFileAndDirectoryIfExists(filePath);
	}

	[Fact]
	public void NewWalletDoesNotSkipKeys()
	{
		var manager = ServiceFactory.CreateKeyManager("");

		Assert.False(manager.IsRecoverySkipPending);
		Assert.False(manager.SkipKeysAfterRecovery());
		Assert.Equal(0, manager.GetNextReceiveKey().Index);
		Assert.Equal(0, manager.GetNextCoinJoinKeys(1)[0].Index);
	}

	[Fact]
	public void CanSerialize()
	{
		string password = "password";

		var filePath = Path.Combine(Common.GetWorkDir(), "Wallet.json");
		DeleteFileAndDirectoryIfExists(filePath);

		Assert.Throws<FileNotFoundException>(() => KeyManager.FromFile(filePath));

		var manager = KeyManager.CreateNew(RandomUtils.GetBytes(32), password, Network.Main, filePath);
		KeyManager.FromFile(filePath);

		manager.ToFile();

		manager.ToFile(); // assert it does not throw

		for (int i = 0; i < 300; i++)
		{
			if (Random.Shared.Next(2) == 0)
			{
				manager.GetNextReceiveKey();
			}
			else
			{
				manager.GetNextCoinJoinKeys(1);
			}
		}

		foreach (var key in manager.GetKeys(KeyState.Locked).Where(x => x.Index % 3 == 0))
		{
			manager.SetKeyState(KeyState.Used, key);
		}

		manager.ToFile();

		Assert.True(File.Exists(filePath));

		var sameManager = KeyManager.FromFile(filePath);

		Assert.Equal(manager.ChainCode, sameManager.ChainCode);
		Assert.Equal(manager.EncryptedSecret, sameManager.EncryptedSecret);
		Assert.Equal(manager.ExtPubKey, sameManager.ExtPubKey);
		Assert.Equal(manager.AccountKeyPath, sameManager.AccountKeyPath);
		Assert.Equal(manager.MasterFingerprint, sameManager.MasterFingerprint);
		Assert.Equal(manager.MinGapLimit, sameManager.MinGapLimit);
		Assert.Equal(
			manager.GetKeys().Select(x => (x.PubKey, x.FullKeyPath, x.KeyState)).OrderBy(x => x.FullKeyPath.ToString()),
			sameManager.GetKeys().Select(x => (x.PubKey, x.FullKeyPath, x.KeyState)).OrderBy(x => x.FullKeyPath.ToString()));

		DeleteFileAndDirectoryIfExists(filePath);
	}

	[Fact]
	public void CanSerializeCoinjoinCosts()
	{
		var filePath = "wallet-coinjoin-costs.json";
		var transactionId = uint256.One;

		// Add costs and serialize.
		{
			var manager = KeyManager.CreateNew(RandomUtils.GetBytes(32), "", Network.Main, filePath);
			manager.AddCoinjoinCosts(transactionId, new CoinjoinCosts(Money.Satoshis(690), Money.Satoshis(10), Money.Satoshis(50_000)));
		}

		// Check that the costs entry is serialized and present.
		{
			var sameManager = KeyManager.FromFile(filePath);

			// Present.
			var costs = sameManager.GetCoinjoinCosts(transactionId);
			Assert.NotNull(costs);
			Assert.Equal(Money.Satoshis(690), costs.MiningFee);
			Assert.Equal(Money.Satoshis(10), costs.WastedDust);
			Assert.Equal(Money.Satoshis(50_000), costs.PaymentsTotal);

			// Not present.
			costs = sameManager.GetCoinjoinCosts(uint256.Zero);
			Assert.Null(costs);
		}

		DeleteFileAndDirectoryIfExists(filePath);
	}

	[Fact]
	public void RecordingTheCostsOfTheSameCoinjoinTwiceKeepsOneRecord()
	{
		// A round can be reported more than once - the costs belong to the transaction, so the last word wins.
		var manager = ServiceFactory.CreateKeyManager("");
		var transactionId = uint256.Parse("0000000000000000000000000000000000000000000000000000000000000002");

		manager.AddCoinjoinCosts(transactionId, new CoinjoinCosts(Money.Satoshis(100), Money.Zero, Money.Zero));
		manager.AddCoinjoinCosts(transactionId, new CoinjoinCosts(Money.Satoshis(200), Money.Zero, Money.Zero));

		Assert.Equal(Money.Satoshis(200), manager.GetCoinjoinCosts(transactionId)?.MiningFee);
	}

	[Fact]
	public void CanSerializeHeight()
	{
		var filePath = "wallet-serialization.json";
		var manager = KeyManager.CreateNew(RandomUtils.GetBytes(32), "", Network.Main, filePath, birthHeight: new Height.ChainHeight(800_000));
		Assert.Equal(new Height.ChainHeight(800_000), manager.GetBirthHeight());
		Assert.Equal(new Height.ChainHeight(800_000), manager.GetBestHeight());

		manager.SetBestHeight(new Height.ChainHeight(850_000));

		var sameManager = KeyManager.FromFile(filePath);
		Assert.Equal(new Height.ChainHeight(800_000), sameManager.GetBirthHeight());
		Assert.True(sameManager.GetBestHeight() <= new Height.ChainHeight(850_000));
		Assert.True(sameManager.GetBestHeight() >= new Height.ChainHeight(849_000));

		DeleteFileAndDirectoryIfExists(filePath);
	}

	[Fact]
	public void BirthHeightCanBeSetLater()
	{
		// The height of the blockchain is not known when a wallet is created before the full node is reached.
		var manager = ServiceFactory.CreateKeyManager("");
		Assert.Null(manager.GetBirthHeight());

		manager.SetBirthHeight(new Height.ChainHeight(900_000));

		Assert.Equal(new Height.ChainHeight(900_000), manager.GetBirthHeight());
		Assert.Equal(new Height.ChainHeight(900_000), manager.GetBestHeight());
	}

	[Fact]
	public void WatchOnlyWalletHasNoSecrets()
	{
		var manager = ServiceFactory.CreateWatchOnlyKeyManager();

		Assert.True(manager.IsWatchOnly);
		Assert.Null(manager.EncryptedSecret);
		Assert.ThrowsAny<Exception>(() => manager.GetMasterExtKey(""));
		Assert.Equal(210, manager.GetKeys(KeyState.Clean, isInternal: false).Length);
	}

	[Fact]
	public void CanGetSecrets()
	{
		var manager = ServiceFactory.CreateKeyManager("password");
		var key = manager.GetNextReceiveKey();

		var secret = Assert.Single(manager.GetSecrets("password", key.P2Taproot));
		Assert.Equal(key.PubKey, secret.PubKey);
	}

	private static void DeleteFileAndDirectoryIfExists(string filePath)
	{
		var dir = Path.GetDirectoryName(filePath);

		if (File.Exists(filePath))
		{
			File.Delete(filePath);
		}

		if (dir is not null && Directory.Exists(dir))
		{
			if (Directory.GetFiles(dir).Length == 0)
			{
				Directory.Delete(dir);
			}
		}
	}
}
