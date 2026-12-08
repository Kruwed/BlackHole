using NBitcoin;

namespace BlackHole.Fluent.ViewModels.Wallets;

public interface IWalletViewModel
{
	void SelectTransaction(uint256 txid);
}
