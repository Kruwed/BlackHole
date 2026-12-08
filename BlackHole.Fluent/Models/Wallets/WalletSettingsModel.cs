using ReactiveUI;
using System.Reactive.Linq;
using BlackHole.Blockchain.Keys;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Helpers;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

[AppLifetime]
public partial class WalletSettingsModel : ReactiveObject
{
	private readonly IServices _services;
	private readonly KeyManager _keyManager;
	private bool _isDirty;

	[AutoNotify] private bool _isNewWallet;
	[AutoNotify] private bool _preferPsbtWorkflow;

	public WalletSettingsModel(IServices services, KeyManager keyManager, bool isNewWallet = false)
	{
		_services = services;
		_keyManager = keyManager;

		_isNewWallet = isNewWallet;
		_isDirty = isNewWallet;

		_preferPsbtWorkflow = _keyManager.PreferPsbtWorkflow;

		this.WhenAnyValue(x => x.PreferPsbtWorkflow)
			.Skip(1)
			.Do(_ => SetValues())
			.Subscribe();
	}

	public int MinGapLimit => _keyManager.MinGapLimit;

	/// <summary>
	/// Saves to current configuration to file.
	/// </summary>
	/// <returns>The unique ID of the wallet.</returns>
	public WalletId Save()
	{
		if (_isDirty)
		{
			_keyManager.ToFile();

			if (IsNewWallet)
			{
				_services.AddWallet(_keyManager);
				IsNewWallet = false;
			}

			_isDirty = false;
		}

		return _services.GetWalletByName(_keyManager.WalletName).WalletId;
	}

	private void SetValues()
	{
		_keyManager.PreferPsbtWorkflow = PreferPsbtWorkflow;
		_isDirty = true;
	}

	public void RescanWallet(uint startingHeight, int minGapLimit)
	{
		_keyManager.SetResyncParameters(startingHeight + Constants.ResyncHeightMargin, minGapLimit);
	}
}
