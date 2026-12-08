using System.Threading.Tasks;
using System.Windows.Input;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Userfacing;

namespace BlackHole.Fluent.ViewModels.Login;

[NavigationMetaData(Title = "")]
public partial class LoginViewModel : RoutableViewModel
{
	[AutoNotify] private string _password;
	[AutoNotify] private bool _isPasswordNeeded;
	[AutoNotify] private string _errorMessage;

	public LoginViewModel(UiContext uiContext, IWalletModel wallet) : base(uiContext)
	{
		_password = "";
		_errorMessage = "";
		IsPasswordNeeded = !wallet.IsWatchOnlyWallet;
		WalletName = wallet.Name;

		NextCommand = ReactiveCommand.CreateFromTask(async () => await OnNextAsync(wallet));

		OkCommand = ReactiveCommand.Create(OnOk);

		EnableAutoBusyOn(NextCommand);
	}

	public string WalletName { get; }

	public ICommand OkCommand { get; }

	private async Task OnNextAsync(IWalletModel walletModel)
	{
		if (PasswordHelper.IsTrimmable(Password))
		{
			ErrorMessage = PasswordHelper.WhitespaceMessage;
			return;
		}

		var success = await walletModel.Auth.TryLoginAsync(Password);

		if (!success)
		{
			ErrorMessage = "The password is incorrect!";
			return;
		}

		walletModel.Auth.CompleteLogin();
	}

	private void OnOk()
	{
		Password = "";
		ErrorMessage = "";
	}
}
