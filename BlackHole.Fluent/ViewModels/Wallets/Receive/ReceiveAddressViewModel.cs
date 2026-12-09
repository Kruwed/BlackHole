using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Windows.Input;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Navigation;

namespace BlackHole.Fluent.ViewModels.Wallets.Receive;

[NavigationMetaData(Title = "Receive Address")]
public partial class ReceiveAddressViewModel : RoutableViewModel
{
	private readonly IWalletModel _wallet;

	/// <param name="isNewAddress"><c>true</c> if the address was generated for this screen, <c>false</c> if it was picked from the addresses that await payment.</param>
	public ReceiveAddressViewModel(UiContext uiContext, IWalletModel wallet, IAddress model, bool isNewAddress = false) : base(uiContext)
	{
		IsNewAddress = isNewAddress;
		_wallet = wallet;
		Model = model;
		Address = model.Text;

		SetupCancel(enableCancel: false, enableCancelOnEscape: true, enableCancelOnPressed: true);

		// A new address is the first screen of the dialog, there is nothing to go back to.
		EnableBack = !isNewAddress;

		ShowExistingAddressesCommand = ReactiveCommand.Create(() => UiContext.Navigate(NavigationTarget.DialogScreen).To().ReceiveAddresses(_wallet));

		HasOtherUnusedAddresses = _wallet.Addresses.Unused
			.ToObservableChangeSet()
			.ToCollection()
			.Select(addresses => IsNewAddress && addresses.Any(address => !Equals(address, Model)))
			.ObserveOn(RxApp.MainThreadScheduler);

		CopyAddressCommand = ReactiveCommand.CreateFromTask(() =>
			UiContext.Clipboard.SetTextAsync(Address));

		NextCommand = CancelCommand;

		QrCode = UiContext.QrCodeGenerator.Generate(model.Text.ToUpperInvariant());
	}

	public ICommand CopyAddressCommand { get; }

	public ICommand ShowExistingAddressesCommand { get; }

	public bool IsNewAddress { get; }

	/// <summary><c>true</c> if there are addresses awaiting payment besides the one that is shown.</summary>
	public IObservable<bool> HasOtherUnusedAddresses { get; }

	public string Address { get; }

	public IObservable<bool[,]> QrCode { get; }

	private IAddress Model { get; }

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		_wallet.Addresses.Unused
			.ToObservableChangeSet()
			.ObserveOn(RxApp.MainThreadScheduler)
			.OnItemRemoved(
				address =>
				{
					if (Equals(address, Model))
					{
						// The address was paid, so it must not be handed out anymore.
						Navigate().Clear();
					}
				})
			.Subscribe()
			.DisposeWith(disposables);

		base.OnNavigatedTo(isInHistory, disposables);
	}
}
