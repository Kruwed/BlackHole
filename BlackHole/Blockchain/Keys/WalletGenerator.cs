using NBitcoin;
using System.IO;
using System.Linq;
using BlackHole.Models;
using BlackHole.Userfacing;
using BlackHole.Wallets.Slip39;

namespace BlackHole.Blockchain.Keys;

public class WalletGenerator
{
	// By default the backup is a single share (20 words). Splitting it into more shares is an explicit choice.
	public const byte DefaultShamirShares = 1;
	public const byte DefaultShamirThreshold = 1;
	public const int MinShamirShares = 1;
	public const int MaxShamirShares = 16;
	public const int MinShamirThreshold = 1;
	public const int MaxShamirThreshold = 16;

	private static readonly string[] ReservedFileNames = new string[]
	{
			"CON", "PRN", "AUX", "NUL",
			"COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
			"LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
	};

	public WalletGenerator(string walletsDir, Network network)
	{
		WalletsDir = walletsDir;
		Network = network;
	}

	public string WalletsDir { get; private set; }
	public Network Network { get; private set; }
	public uint TipHeight { get; set; }

	/// <summary>
	/// Generates a new wallet that is backed up by SLIP39 shares.
	/// </summary>
	/// <param name="password">Encrypts the wallet file. It is not part of the backup.</param>
	/// <param name="shares">The shares to create the wallet from, or <c>null</c> to generate new ones.</param>
	/// <returns>The wallet and all the shares of its backup.</returns>
	public (KeyManager KeyManager, Share[] Shares) GenerateWallet(string walletName, string password, Share[]? shares = null, byte threshold = DefaultShamirThreshold, byte shareCount = DefaultShamirShares)
	{
		string walletFilePath = GetWalletFilePath(walletName, WalletsDir);

		PasswordHelper.AssertCorrectPassword(password);

		shares ??= Shamir.Generate(threshold, shareCount, GenerateShamirEntropy());

		// The height is unknown when the Bitcoin node is not reachable. In that case it is set by the first synchronization.
		ChainHeight? birthHeight = TipHeight > 0 ? new ChainHeight(TipHeight) : null;

		// Any subset of the shares that reaches the threshold recovers the same secret.
		var sharesToCombine = shares.Take(shares[0].MemberThreshold).ToArray();
		var km = KeyManager.CreateNew(sharesToCombine, password, Network, birthHeight: birthHeight);

		km.SetFilePath(walletFilePath);
		km.ToFile();
		return (km, shares);
	}

	/// <summary>
	/// Recovers a wallet from SLIP39 shares.
	/// </summary>
	/// <param name="password">Encrypts the wallet file. It is not part of the backup.</param>
	public KeyManager RecoverWallet(string walletName, string password, Share[] shares, int minGapLimit = KeyManager.AbsoluteMinGapLimit, ChainHeight? birthHeight = null)
	{
		string walletFilePath = GetWalletFilePath(walletName, WalletsDir);

		PasswordHelper.AssertCorrectPassword(password);

		return KeyManager.Recover(shares, password, Network, walletFilePath, minGapLimit, birthHeight);
	}

	public static string GetWalletFilePath(string walletName, string walletsDir)
	{
		if (!ValidateWalletName(walletName))
		{
			throw new ArgumentException("Invalid wallet name.");
		}

		string walletFilePath = Path.Combine(walletsDir, $"{walletName}.json");
		if (File.Exists(walletFilePath))
		{
			throw new ArgumentException("Wallet name is already taken.");
		}

		return walletFilePath;
	}

	public static bool ValidateWalletName(string walletName)
	{
		if (string.IsNullOrWhiteSpace(walletName))
		{
			return false;
		}
		var invalidChars = Path.GetInvalidFileNameChars();
		var isValid = !walletName.Any(c => invalidChars.Contains(c)) && !walletName.EndsWith('.');
		var isReserved = ReservedFileNames.Any(w => walletName.ToUpper() == w || walletName.ToUpper().StartsWith(w + "."));
		return isValid && !isReserved;
	}

	public static byte[] GenerateShamirEntropy()
	{
		return RandomUtils.GetBytes(128 / 8);
	}
}
