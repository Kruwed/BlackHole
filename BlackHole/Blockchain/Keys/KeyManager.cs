using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BlackHole.Io;
using BlackHole.Serialization;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.Wallets.Slip39;
using Decode = BlackHole.Serialization.Decode;
using Encode = BlackHole.Serialization.Encode;
using Network = NBitcoin.Network;

namespace BlackHole.Blockchain.Keys;

public class KeyManager
{
	/// <summary>Number of unused keys that are always watched after the last key that was used or handed out.</summary>
	public const int AbsoluteMinGapLimit = 210;

	public const int MaxGapLimit = 10_000;

	/// <summary>
	/// Number of keys that are skipped after the last used key once a recovered wallet finished its first synchronization.
	/// Keys that were handed out (receive addresses, coinjoin output registrations of failed rounds) but never received
	/// funds cannot be told apart from untouched keys during a recovery, so these keys are never handed out again.
	/// </summary>
	public const int RecoverySkippedKeyCount = 105;

	internal KeyManager(
		BitcoinEncryptedSecretNoEC? encryptedSecret,
		byte[]? chainCode,
		HDFingerprint? masterFingerprint,
		ExtPubKey extPubKey,
		int? minGapLimit,
		BlockchainState blockchainState,
		string? filePath = null,
		KeyPath? accountKeyPath = null)
	{
		EncryptedSecret = encryptedSecret;
		ChainCode = chainCode;
		MasterFingerprint = masterFingerprint;
		ExtPubKey = extPubKey;

		MinGapLimit = Math.Max(AbsoluteMinGapLimit, minGapLimit ?? 0);

		_blockchainState = blockchainState;

		AccountKeyPath = accountKeyPath ?? GetAccountKeyPath(_blockchainState.Network);
		_externalKeyGenerator = new HdPubKeyGenerator(ExtPubKey.Derive(0), AccountKeyPath.Derive(0), MinGapLimit);
		_internalKeyGenerator = new HdPubKeyGenerator(ExtPubKey.Derive(1), AccountKeyPath.Derive(1), MinGapLimit);

		SetFilePath(filePath);

		ToFile();
	}

	/// <summary>BIP86 account key path. Only Taproot keys are supported.</summary>
	public static KeyPath GetAccountKeyPath(Network network) =>
		new(network.Name switch
		{
			"signet" => "m/86h/1h/0h",
			"RegTest" => "m/86h/0h/0h",
			"Main" => "m/86h/0h/0h",
			_ => throw new ArgumentException($"Unknown account for network '{network}'.")
		});

	/// <summary>Height before which no block can contain a transaction of a wallet that only uses Taproot keys.</summary>
	public static ChainHeight GetEarliestHeight(Network network) =>
		network == Network.Main
			? new ChainHeight(709_631) // Taproot was activated in block 709,632.
			: ChainHeight.Genesis;

	#region Properties

	/// <remarks><c>null</c> if the watch-only mode is on.</remarks>
	public BitcoinEncryptedSecretNoEC? EncryptedSecret { get; }

	/// <remarks><c>null</c> if the watch-only mode is on.</remarks>
	public byte[]? ChainCode { get; }

	public HDFingerprint? MasterFingerprint { get; private set; }

	/// <summary>Extended public key of the Taproot account.</summary>
	public ExtPubKey ExtPubKey { get; }

	public int MinGapLimit { get; private set; }

	public KeyPath AccountKeyPath { get; }

	private readonly BlockchainState _blockchainState;

	/// <summary><c>true</c> if the wallet was recovered and the keys after the last used one were not skipped yet.</summary>
	public bool IsRecoverySkipPending { get; private set; }

	private Dictionary<uint256, CoinjoinCosts> CoinjoinCosts { get; init; } = new();

	/// <summary>
	/// For the transactions that created the coins of the wallet: the most anonymity points a coin of the transaction can carry,
	/// which is what its inputs count. It never changes, so it is asked from the node once.
	/// </summary>
	private Dictionary<uint256, decimal> TransactionPoints { get; init; } = new();

	public string? FilePath { get; private set; }

	[MemberNotNullWhen(returnValue: false, nameof(EncryptedSecret))]
	[MemberNotNullWhen(returnValue: false, nameof(ChainCode))]
	public bool IsWatchOnly => EncryptedSecret is null;

	private readonly HdPubKeyCache _hdPubKeyCache = new();

	// `_criticalStateLock` is aimed to synchronize read/write access to the "critical" properties:
	// keys (stored in the `_hdPubKeyCache`), minGapLimit, secrets, height, network.
	private readonly Lock _criticalStateLock = new();

	#endregion Properties

	private readonly HdPubKeyGenerator _externalKeyGenerator;
	private readonly HdPubKeyGenerator _internalKeyGenerator;

	public string WalletName => string.IsNullOrWhiteSpace(FilePath) ? "" : Path.GetFileNameWithoutExtension(FilePath);

	/// <summary>Creates a new wallet from SLIP39 shares.</summary>
	/// <param name="password">Encrypts the wallet file. It is NOT part of the backup: the shares alone recover the wallet.</param>
	/// <param name="birthHeight">Height of the blockchain when the wallet is created, <c>null</c> if it is not known.</param>
	public static KeyManager CreateNew(Share[] shares, string password, Network network, string? filePath = null, ChainHeight? birthHeight = null)
	{
		var seed = Shamir.Combine(shares, "");
		return CreateNew(seed, password, network, filePath, birthHeight);
	}

	internal static KeyManager CreateNew(byte[] seed, string password, Network network, string? filePath = null, ChainHeight? birthHeight = null)
	{
		password ??= "";
		var extKey = ExtKey.CreateFromSeed(seed);
		var encryptedSecret = extKey.PrivateKey.GetEncryptedBitcoinSecret(password, network);

		HDFingerprint masterFingerprint = extKey.Neuter().PubKey.GetHDFingerPrint();
		BlockchainState blockchainState = new(network, height: birthHeight, birthHeight: birthHeight);
		KeyPath accountKeyPath = GetAccountKeyPath(network);
		ExtPubKey extPubKey = extKey.Derive(accountKeyPath).Neuter();

		return new KeyManager(encryptedSecret, extKey.ChainCode, masterFingerprint, extPubKey, AbsoluteMinGapLimit, blockchainState, filePath, accountKeyPath);
	}

	/// <summary>Recovers a wallet from SLIP39 shares.</summary>
	/// <param name="password">Encrypts the wallet file. It is NOT part of the backup: the shares alone recover the wallet.</param>
	public static KeyManager Recover(Share[] shares, string password, Network network, string? filePath = null, int minGapLimit = AbsoluteMinGapLimit, ChainHeight? birthHeight = null)
	{
		var seed = Shamir.Combine(shares, "");
		return Recover(seed, password, network, filePath, minGapLimit, birthHeight);
	}

	internal static KeyManager Recover(byte[] seed, string password, Network network, string? filePath = null, int minGapLimit = AbsoluteMinGapLimit, ChainHeight? birthHeight = null)
	{
		password ??= "";
		ExtKey extKey = ExtKey.CreateFromSeed(seed);
		var encryptedSecret = extKey.PrivateKey.GetEncryptedBitcoinSecret(password, network);

		HDFingerprint masterFingerprint = extKey.Neuter().PubKey.GetHDFingerPrint();

		KeyPath accountKeyPath = GetAccountKeyPath(network);
		ExtPubKey extPubKey = extKey.Derive(accountKeyPath).Neuter();

		birthHeight ??= GetEarliestHeight(network);
		var blockchainState = new BlockchainState(network, height: birthHeight, birthHeight: birthHeight);
		var km = new KeyManager(encryptedSecret, extKey.ChainCode, masterFingerprint, extPubKey, minGapLimit, blockchainState, filePath, accountKeyPath)
		{
			IsRecoverySkipPending = true
		};
		km.AssertCleanKeysIndexedNoLock();
		km.ToFile();
		return km;
	}

	public static KeyManager FromFile(string filePath)
	{
		if (!File.Exists(filePath))
		{
			throw new FileNotFoundException($"Wallet file not found at: `{filePath}`.");
		}

		string jsonString = File.SafelyReadAllText(filePath, Encoding.UTF8);

		KeyManager km = JsonDecoder.FromString(jsonString, Decoder)
			?? throw new DataException($"Wallet file at: `{filePath}` is not a valid wallet file or it is corrupted.");

		km.SetFilePath(filePath);

		return km;
	}

	public void SetFilePath(string? filePath)
	{
		FilePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
		if (FilePath is null)
		{
			return;
		}

		IoHelpers.EnsureContainingDirectoryExists(FilePath);
	}

	/// <summary>
	/// Hands out a receive address that was never handed out before.
	/// </summary>
	/// <remarks>The key is locked and stored before it is returned, so it is never handed out twice.</remarks>
	public HdPubKey GetNextReceiveKey() =>
		TakeCleanKeys(_externalKeyGenerator, 1)[0];

	/// <summary>
	/// Gets the next change key. The key is not reserved: it is handed out again until a transaction that uses it is seen.
	/// </summary>
	public HdPubKey GetNextChangeKey() =>
		GetKeys(x => x.KeyState == KeyState.Clean && x.IsInternal).First();

	/// <summary>
	/// Hands out keys for coinjoin output registrations.
	/// </summary>
	/// <remarks>
	/// Every call returns keys that were never handed out before. The keys are locked and stored before they are returned,
	/// so a key that was registered in a round that failed is never registered again.
	/// </remarks>
	public ImmutableArray<HdPubKey> GetNextCoinJoinKeys(int count) =>
		TakeCleanKeys(_internalKeyGenerator, count);

	private ImmutableArray<HdPubKey> TakeCleanKeys(HdPubKeyGenerator generator, int count)
	{
		Guard.InRangeAndNotNull(nameof(count), count, 0, MaxGapLimit);

		lock (_criticalStateLock)
		{
			var keys = ImmutableArray.CreateBuilder<HdPubKey>(count);
			for (var i = 0; i < count; i++)
			{
				AssertCleanKeysIndexedNoLock(generator);
				var key = _hdPubKeyCache.GetView(generator.KeyPath).CleanKeys.MinBy(x => x.Index)
					?? throw new InvalidOperationException("There is no clean key available.");
				key.SetKeyState(KeyState.Locked);
				keys.Add(key);
			}

			// Keep the watched window complete.
			AssertCleanKeysIndexedNoLock(generator);

			if (count > 0)
			{
				ToFileNoLock();
			}

			return keys.MoveToImmutable();
		}
	}

	public ImmutableArray<HdPubKey> GetKeys(Func<HdPubKey, bool>? wherePredicate)
	{
		// BIP44-ish derivation scheme
		// m / purpose' / coin_type' / account' / change / address_index
		lock (_criticalStateLock)
		{
			AssertCleanKeysIndexedNoLock();
			var predicate = wherePredicate ?? (_ => true);
			return _hdPubKeyCache.HdPubKeys.Where(predicate).OrderBy(x => x.Index).ToImmutableArray();
		}
	}

	public ImmutableArray<HdPubKey> GetKeys(KeyState? keyState = null, bool? isInternal = null) =>
		(keyState, isInternal) switch
		{
			(null, null) => GetKeys(x => true),
			(null, { } i) => GetKeys(x => x.IsInternal == i),
			({ } k, null) => GetKeys(x => x.KeyState == k),
			({ } k, { } i) => GetKeys(x => x.IsInternal == i && x.KeyState == k)
		};

	public bool TryGetKeyForScriptPubKey(Script scriptPubKey, [NotNullWhen(true)] out HdPubKey? hdPubKey)
	{
		lock (_criticalStateLock)
		{
			return _hdPubKeyCache.TryGetPubKey(scriptPubKey, out hdPubKey);
		}
	}

	public IEnumerable<Key> GetSecrets(string password, params Script[] scripts)
	{
		ExtKey extKey = GetMasterExtKey(password);

		foreach (HdPubKey key in GetKeys(x => scripts.Contains(x.P2Taproot)))
		{
			yield return extKey.Derive(key.FullKeyPath).PrivateKey;
		}
	}

	private (byte[] PasswordHash, ExtKey MasterKey)? MasterKeyAndPasswordHash { get; set; }

	public ExtKey GetMasterExtKey(string password)
	{
		if (IsWatchOnly)
		{
			throw new SecurityException("This is a watch-only wallet.");
		}

		var passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));

		if (MasterKeyAndPasswordHash is { MasterKey: var masterKey, PasswordHash: var storedPasswordHash })
		{
			if (!CryptographicOperations.FixedTimeEquals(passwordHash, storedPasswordHash))
			{
				throw new SecurityException("Invalid password.");
			}

			return masterKey;
		}

		try
		{
			Key secret = EncryptedSecret.GetKey(password);
			var extKey = new ExtKey(secret, ChainCode);

			MasterFingerprint ??= secret.PubKey.GetHDFingerPrint();
			MasterKeyAndPasswordHash = (passwordHash, extKey);

			return extKey;
		}
		catch (SecurityException ex)
		{
			throw new SecurityException("Invalid password.", ex);
		}
	}

	public void SetKeyState(KeyState newKeyState, HdPubKey hdPubKey)
	{
		if (hdPubKey.KeyState == newKeyState)
		{
			return;
		}

		lock (_criticalStateLock)
		{
			hdPubKey.SetKeyState(newKeyState);
			if (newKeyState is not KeyState.Clean)
			{
				AssertCleanKeysIndexedNoLock(GetHdPubKeyGenerator(hdPubKey.IsInternal));
			}
		}
	}

	private HdPubKeyGenerator GetHdPubKeyGenerator(bool isInternal) =>
		isInternal ? _internalKeyGenerator : _externalKeyGenerator;

	private void AssertCleanKeysIndexedNoLock()
	{
		AssertCleanKeysIndexedNoLock(_internalKeyGenerator);
		AssertCleanKeysIndexedNoLock(_externalKeyGenerator);
	}

	private void AssertCleanKeysIndexedNoLock(HdPubKeyGenerator generator)
	{
		var keys = generator
			.AssertCleanKeysIndexed(_hdPubKeyCache.GetView(generator.KeyPath))
			.Select(CreateHdPubKey)
			.ToArray();

		_hdPubKeyCache.AddRangeKeys(keys);
	}

	/// <summary>
	/// Skips <see cref="RecoverySkippedKeyCount"/> keys after the last used key of the receive and of the change/coinjoin key
	/// chains, so the next keys the wallet hands out are the ones right after the skipped ones. The keys before the last
	/// used one that were not used are skipped too. Skipped keys are still watched.
	/// </summary>
	/// <remarks>It has an effect only once, after a recovered wallet finished its first synchronization.</remarks>
	/// <returns><c>true</c> if the keys were skipped by this call.</returns>
	public bool SkipKeysAfterRecovery()
	{
		lock (_criticalStateLock)
		{
			if (!IsRecoverySkipPending)
			{
				return false;
			}

			foreach (var generator in new[] { _externalKeyGenerator, _internalKeyGenerator })
			{
				AssertCleanKeysIndexedNoLock(generator);
				var view = _hdPubKeyCache.GetView(generator.KeyPath).ToArray();
				var lastUsedIndex = view.Where(x => x.KeyState == KeyState.Used).Select(x => x.Index).MaxOrDefault(-1);

				// Unused keys before the last used one are not handed out either: the wallet continues after the skipped keys.
				// The gap limit is larger than the number of skipped keys, so all the keys to skip are already generated.
				foreach (var key in view.Where(x => x.Index <= lastUsedIndex + RecoverySkippedKeyCount && x.KeyState == KeyState.Clean))
				{
					key.SetKeyState(KeyState.Skipped);
				}

				AssertCleanKeysIndexedNoLock(generator);
			}

			IsRecoverySkipPending = false;
			ToFileNoLock();
			return true;
		}
	}

	public void ToFile()
	{
		lock (_criticalStateLock)
		{
			ToFileNoLock();
		}
	}

	private void ToFileNoLock()
	{
		if (FilePath is not { } filePath)
		{
			return;
		}

		string jsonString = JsonEncoder.ToReadableString(this, EncodeKeyManagerNoLock);
		File.SafelyWriteAllText(filePath, jsonString, Encoding.UTF8);
	}

	#region _blockchainState

	public ChainHeight GetBestHeight()
	{
		lock (_criticalStateLock)
		{
			return _blockchainState.Height;
		}
	}

	public Network GetNetwork()
	{
		return _blockchainState.Network;
	}

	public ChainHeight? GetBirthHeight()
	{
		lock (_criticalStateLock)
		{
			return _blockchainState.BirthHeight;
		}
	}

	/// <summary>Sets the height the wallet was created at. Used when the height was not known at creation time.</summary>
	public void SetBirthHeight(ChainHeight height)
	{
		lock (_criticalStateLock)
		{
			_blockchainState.BirthHeight = height;
			_blockchainState.Height = height;
			ToFileNoLock();
		}
	}

	public void SetBestHeight(ChainHeight height, bool toFile = true)
	{
		lock (_criticalStateLock)
		{
			_blockchainState.Height = height;
			if (toFile)
			{
				ToFileNoLock();
			}
		}
	}

	public void SetResyncParameters(ChainHeight newStartingHeight, int newMinGapLimit)
	{
		lock (_criticalStateLock)
		{
			_blockchainState.Height = newStartingHeight;
			MinGapLimit = Math.Max(AbsoluteMinGapLimit, newMinGapLimit);
			ToFileNoLock();
		}
	}

	public void SetMaxBestHeight(ChainHeight newHeight)
	{
		lock (_criticalStateLock)
		{
			var prevHeight = _blockchainState.Height;
			if (newHeight < prevHeight)
			{
				SetBestHeight(newHeight);
				Logger.LogWarning($"Wallet ({WalletName}) height has been set back by {prevHeight - newHeight}. From {prevHeight} to {newHeight}.");
			}
		}
	}

	#endregion _blockchainState

	private static HdPubKey CreateHdPubKey((KeyPath KeyPath, ExtPubKey ExtPubKey) x) =>
		new(x.ExtPubKey.PubKey, x.KeyPath, KeyState.Clean);

	public CoinjoinCosts? GetCoinjoinCosts(uint256 transactionId)
	{
		lock (_criticalStateLock)
		{
			return CoinjoinCosts.GetValueOrDefault(transactionId);
		}
	}

	public void AddCoinjoinCosts(uint256 transactionId, CoinjoinCosts coinjoinCosts)
	{
		lock (_criticalStateLock)
		{
			CoinjoinCosts[transactionId] = coinjoinCosts;
			ToFileNoLock();
		}
	}

	private JoinMarket.MakerSettings _makerSettings = JoinMarket.MakerSettings.Default;

	public JoinMarket.MakerSettings GetMakerSettings()
	{
		lock (_criticalStateLock)
		{
			return _makerSettings;
		}
	}

	public void SetMakerSettings(JoinMarket.MakerSettings settings)
	{
		lock (_criticalStateLock)
		{
			_makerSettings = settings;
			ToFileNoLock();
		}
	}

	public decimal? GetTransactionPoints(uint256 transactionId)
	{
		lock (_criticalStateLock)
		{
			return TransactionPoints.TryGetValue(transactionId, out var points) ? points : null;
		}
	}

	public void AddTransactionPoints(uint256 transactionId, decimal points)
	{
		lock (_criticalStateLock)
		{
			TransactionPoints[transactionId] = points;
			ToFileNoLock();
		}
	}

	private static JsonNode EncodeKeyManagerNoLock(KeyManager keyManager) =>
		Encode.Object([
			("EncryptedSecret", Encode.Optional(keyManager.EncryptedSecret, Encode.BitcoinEncryptedSecretNoEC)),
			("ChainCode", Encode.Optional(keyManager.ChainCode, Encode.ChainCode)),
			("MasterFingerprint", Encode.Optional(keyManager.MasterFingerprint, Encode.HDFingerprint)),
			("TaprootExtPubKey", Encode.ExtPubKey(keyManager.ExtPubKey)),
			("MinGapLimit", Encode.Int(keyManager.MinGapLimit)),
			("TaprootAccountKeyPath", Encode.KeyPath(keyManager.AccountKeyPath)),
			("BlockchainState", Encode.BlockchainState(keyManager._blockchainState)),
			("RecoverySkipPending", Encode.Bool(keyManager.IsRecoverySkipPending)),
			("CoinjoinCosts", Encode.Array(keyManager.CoinjoinCosts.Select(Encode.CoinjoinCosts))),
			("TransactionPointsRules", Encode.Int(JoinMarket.AnonymityPoints.RulesVersion)),
			("TransactionPoints", Encode.Array(keyManager.TransactionPoints.Select(Encode.TransactionPoints))),
			("MakerSettings", Encode.MakerSettings(keyManager._makerSettings)),
			("HdPubKeys", Encode.Array(keyManager._hdPubKeyCache.HdPubKeys.Select(Encode.HdPubKey)))
		]);

	private static readonly Decoder<KeyManager> Decoder =
		Decode.Object(get =>
		{
			var fingerprint = Decode.Field("MasterFingerprint", Decode.HDFingerprint)(get.Value).Match(v => v, _ => (HDFingerprint?)null);

			var blockchainState = get.Required("BlockchainState", Decode.BlockchainState);
			var network = blockchainState.Network;
			var encryptedSecretDecoder = Decode.String.Map(s => new BitcoinEncryptedSecretNoEC(s, network));
			var km = new KeyManager(
				get.Optional("EncryptedSecret", encryptedSecretDecoder),
				get.Optional("ChainCode", Decode.ByteArray),
				fingerprint,
				get.Required("TaprootExtPubKey", Decode.ExtPubKey),
				get.Optional("MinGapLimit", Decode.Int),
				blockchainState,
				(string?) "",
				get.Optional("TaprootAccountKeyPath", Decode.KeyPath)
			)
			{
				IsRecoverySkipPending = get.Optional("RecoverySkipPending", Decode.Bool, false),
				CoinjoinCosts = get.Optional("CoinjoinCosts", Decode.Array(Decode.CoinjoinCosts))?.ToDictionary() ?? [],
				TransactionPoints = get.Optional("TransactionPointsRules", Decode.Int, 0) == JoinMarket.AnonymityPoints.RulesVersion
					? get.Optional("TransactionPoints", Decode.Array(Decode.TransactionPoints))?.ToDictionary() ?? []
					: [],
				_makerSettings = get.Optional("MakerSettings", Decode.MakerSettings) ?? JoinMarket.MakerSettings.Default
			};
			km._hdPubKeyCache.AddRangeKeys(get.Required("HdPubKeys", Decode.Array(Decode.HdPubKey)));
			return km;
		});
}

public static class HdPubKeyExtensions
{
	public static BitcoinAddress GetAddress(this HdPubKey me, Network network) =>
		me.PubKey.GetAddress(ScriptPubKeyType.TaprootBIP86, network);

	public static Script GetAssumedScriptPubKey(this HdPubKey me) =>
		me.P2Taproot;
}
