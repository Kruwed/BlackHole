using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Fluent.ViewModels.Wallets;

namespace BlackHole.Fluent.ViewModels.NavBar;

/// <summary>
/// Holds the wallet and which one is selected. There is no sidebar anymore: the settings are opened from the header.
/// </summary>
[AppLifetime]
public partial class NavBarViewModel : ViewModelBase, IWalletSelector
{
	[AutoNotify] private WalletPageViewModel? _selectedWallet;

	public NavBarViewModel(UiContext uiContext) : base(uiContext)
	{
		UiContext.WalletRepository
			.Wallets
			.Connect()
			.Transform(newWallet => new WalletPageViewModel(UiContext, newWallet))
			.AutoRefresh(x => x.IsLoggedIn)
			.SortAndBind(
				out var wallets,
				SortExpressionComparer< WalletPageViewModel>
					.Descending(i => i.IsLoggedIn)
					.ThenByAscending(x => x.WalletModel.Name)
			)
			.Subscribe();

		Wallets = wallets;
	}

	public ReadOnlyObservableCollection<WalletPageViewModel> Wallets { get; }

	// AutoInterfaces (such as IWalletModel) cannot be seen by AutoNotifyGenerator.
	public IWalletModel? SelectedWalletModel
	{
		get;
		set => this.RaiseAndSetIfChanged(ref field, value);
	}

	IWalletViewModel? IWalletSelector.SelectedWallet => SelectedWallet?.WalletViewModel;

	public void Activate()
	{
		this.WhenAnyValue(x => x.SelectedWallet)
			.Buffer(2, 1)
			.Select(buffer => (OldValue: buffer[0], NewValue: buffer[1]))
			.ObserveOn(RxApp.MainThreadScheduler)
			.Do(x =>
			{
				if (x.OldValue is { } a)
				{
					a.IsSelected = false;
				}

				if (x.NewValue is { } b)
				{
					b.IsSelected = true;
				}
			})
			.Subscribe();

		this.WhenAnyValue(x => x.SelectedWallet!.WalletModel)
			.BindTo(this, x => x.SelectedWalletModel);

		SelectedWallet = Wallets.FirstOrDefault();
	}

	IWalletViewModel? IWalletNavigation.To(IWalletModel wallet)
	{
		SelectedWallet = Wallets.First(x => x.WalletModel.Name == wallet.Name);
		return SelectedWallet.WalletViewModel;
	}
}
