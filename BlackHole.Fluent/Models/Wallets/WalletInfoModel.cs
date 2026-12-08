using NBitcoin;
using BlackHole.Userfacing;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

public partial class WalletInfoModel
{
	public WalletInfoModel(Wallet wallet)
	{
		var network = wallet.Network;
		if (!wallet.KeyManager.IsWatchOnly)
		{
			var secret = PasswordHelper.GetMasterExtKey(wallet.KeyManager, wallet.Password);

			ExtendedMasterPrivateKey = secret.GetWif(network).ToWif();
			ExtendedAccountPrivateKey = secret.Derive(wallet.KeyManager.AccountKeyPath).GetWif(network).ToWif();
		}

		ExtendedAccountPublicKey = wallet.KeyManager.ExtPubKey.ToString(network);
		AccountKeyPath = $"m/{wallet.KeyManager.AccountKeyPath}";
		MasterKeyFingerprint = wallet.KeyManager.MasterFingerprint?.ToString();
	}

	/// <summary>Extended public key of the Taproot account.</summary>
	public string ExtendedAccountPublicKey { get; }

	public string AccountKeyPath { get; }

	public string? MasterKeyFingerprint { get; }

	public string? ExtendedMasterPrivateKey { get; }

	public string? ExtendedAccountPrivateKey { get; }
}
