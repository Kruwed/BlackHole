using BlackHole.Blockchain.Keys;
using BlackHole.Wallets.Slip39;

namespace BlackHole.Fluent.Models;

public record MultiShareBackupSettings(
	byte Threshold = WalletGenerator.DefaultShamirThreshold,
	byte Shares = WalletGenerator.DefaultShamirShares);

/// <summary>
/// SLIP39 backup of a wallet. It is the only kind of backup that is supported.
/// </summary>
/// <param name="Password">Encrypts the wallet file. It is not part of the backup: the shares alone recover the wallet.</param>
public record MultiShareBackup(
	MultiShareBackupSettings Settings,
	string Password,
	Share[] Shares,
	byte CurrentShare = 0,
	byte CurrentSharePage = 0);
