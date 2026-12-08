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

	public ReceiveAddressViewModel(UiContext uiContext, IWalletModel wallet, IAddress model) : base(uiContext)
	{
		_wallet = wallet;
		Model = model;
		Address = model.Text;
		ShortenedAddress = model.ShortenedText;

		SetupCancel(enableCancel: false, enableCancelOnEscape: true, enableCancelOnPressed: true);

		EnableBack = true;

		CopyAddressCommand = ReactiveCommand.CreateFromTask(() =>
			UiContext.Clipboard.SetTextAsync(Address));

		NextCommand = CancelCommand;

		QrCode = UiContext.QrCodeGenerator.Generate(model.Text.ToUpperInvariant());
	}

	public ICommand CopyAddressCommand { get; }

	public string Address { get; }
	public string ShortenedAddress { get; }
	public bool AddressHasBeenShortened => Address != ShortenedAddress;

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
						Navigate().BackTo<ReceiveViewModel>();
					}
				})
			.Subscribe()
			.DisposeWith(disposables);

		base.OnNavigatedTo(isInHistory, disposables);
	}
}
