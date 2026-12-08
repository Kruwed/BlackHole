using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Wallets;

namespace BlackHole.Fluent.ViewModels.Navigation;

public interface IWalletNavigation
{
	IWalletViewModel? To(IWalletModel wallet);
}

public interface IWalletSelector : IWalletNavigation
{
	IWalletViewModel? SelectedWallet { get; }

	IWalletModel? SelectedWalletModel { get; }
}
