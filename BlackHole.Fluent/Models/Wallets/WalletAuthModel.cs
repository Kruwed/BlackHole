using System.Threading.Tasks;
using BlackHole.Userfacing;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

public partial class WalletAuthModel : ReactiveObject
{
	private readonly Wallet _wallet;
	[AutoNotify] private bool _isLoggedIn;

	public WalletAuthModel(Wallet wallet)
	{
		_wallet = wallet;
	}

	public bool HasPassword => !string.IsNullOrEmpty(_wallet.Password);

	public async Task LoginAsync(string password)
	{
		// Do not block the UI thread for non-trivial time.
		var isPasswordCorrect = await Task.Run(() => _wallet.TryLogin(password));
		if (!isPasswordCorrect)
		{
			throw new InvalidOperationException("Incorrect password.");
		}

		CompleteLogin();
	}

	public async Task<bool> TryLoginAsync(string password)
	{
		// Do not block the UI thread for non-trivial time.
		var isPasswordCorrect = await Task.Run(() => _wallet.TryLogin(password));
		return isPasswordCorrect;
	}

	public async Task<bool> TryPasswordAsync(string password)
	{
		// Do not block the UI thread for non-trivial time.
		return await Task.Run(() => PasswordHelper.TryPassword(_wallet.KeyManager, password));
	}

	public void CompleteLogin()
	{
		IsLoggedIn = true;
	}

	public void Logout()
	{
		_wallet.Logout();
		IsLoggedIn = false;
	}
}
