using System.Reactive;
using System.Threading.Tasks;
using System.Windows.Input;
using ReactiveUI;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Dialogs;

namespace BlackHole.Fluent.ViewModels.Wallets.Receive;

public delegate void AddressAction(IAddress address);

public partial class AddressViewModel : ViewModelBase
{
	[AutoNotify] private string _addressText;

	public AddressViewModel(UiContext uiContext, AddressAction onShow, IAddress address) : base(uiContext)
	{
		Address = address;
		_addressText = address.ShortenedText;

		CopyAddressCommand = ReactiveCommand.CreateFromTask(() => UiContext.Clipboard.SetTextAsync(Address.Text));
		HideAddressCommand = ReactiveCommand.CreateFromTask(PromptHideAddressAsync);
		NavigateCommand = ReactiveCommand.Create(() => onShow(address));
	}

	private IAddress Address { get; }

	public ICommand CopyAddressCommand { get; }

	public ICommand HideAddressCommand { get; }

	public ReactiveCommand<Unit, Unit> NavigateCommand { get; }

	private async Task PromptHideAddressAsync()
	{
		var result = await UiContext.Navigate().NavigateDialogAsync(new ConfirmHideAddressViewModel(UiContext, Address.Text));

		if (result.Result == false)
		{
			return;
		}

		Address.Hide();

		var isAddressCopied = await UiContext.Clipboard.GetTextAsync() == Address.Text;

		if (isAddressCopied)
		{
			await UiContext.Clipboard.ClearAsync();
		}
	}
}
