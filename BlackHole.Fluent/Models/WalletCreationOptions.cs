using BlackHole.Blockchain.Keys;
using BlackHole.Wallets;
using BlackHole.Wallets.Slip39;

namespace BlackHole.Fluent.Models;

public abstract record WalletCreationOptions
{
	/// <summary>The application has a single wallet, so its name is fixed.</summary>
	public string WalletName => WalletManager.DefaultWalletName;

	public record AddNewWallet(MultiShareBackup? SelectedWalletBackup = null) : WalletCreationOptions
	{
		public AddNewWallet WithNewWalletBackup()
		{
			var multiShareBackupSettings = new MultiShareBackupSettings();

			var multiShareBackup = new MultiShareBackup(
				Settings: multiShareBackupSettings,
				Shares: Shamir.Generate(
					multiShareBackupSettings.Threshold,
					multiShareBackupSettings.Shares,
					WalletGenerator.GenerateShamirEntropy()),
				Password: "");

			return this with { SelectedWalletBackup = multiShareBackup };
		}
	}

	public record RecoverWallet(
		MultiShareBackup? WalletBackup = null,
		int? MinGapLimit = null,
		uint? BirthHeight = null) : WalletCreationOptions;
}
