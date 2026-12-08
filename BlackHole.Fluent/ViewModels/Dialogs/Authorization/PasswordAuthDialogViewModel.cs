using System.Threading.Tasks;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Userfacing;

namespace BlackHole.Fluent.ViewModels.Dialogs.Authorization;

[NavigationMetaData(Title = "Enter your password", NavigationTarget = NavigationTarget.CompactDialogScreen)]
public partial class PasswordAuthDialogViewModel : AuthorizationDialogBase
{
	private static readonly string IncorrectPassword = $"The password is incorrect.{Environment.NewLine}Please try again.";

	private readonly IWalletModel _wallet;
	[AutoNotify] private string _password;

	public PasswordAuthDialogViewModel(UiContext uiContext, IWalletModel wallet, string continueText = "Continue") : base(uiContext)
	{
		ContinueText = continueText;

		_wallet = wallet;
		_password = "";

		SetupCancel(enableCancel: true, enableCancelOnEscape: true, enableCancelOnPressed: true);

		EnableBack = false;

		AuthorizationFailedMessage = IncorrectPassword;
	}

	public string ContinueText { get; init; }

	protected override async Task<bool> AuthorizeAsync()
	{
		if (PasswordHelper.IsTrimmable(Password))
		{
			AuthorizationFailedMessage = PasswordHelper.WhitespaceMessage;
			return false;
		}

		var success = await _wallet.Auth.TryPasswordAsync(Password);
		AuthorizationFailedMessage = IncorrectPassword;
		Password = "";
		return success;
	}
}
