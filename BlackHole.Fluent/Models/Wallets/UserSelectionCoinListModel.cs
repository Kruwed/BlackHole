using System.Linq;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

public partial class UserSelectionCoinListModel(Wallet wallet, IWalletModel walletModel, SmartCoin[] selectedCoins, IServices services)
	: CoinListModel(wallet, walletModel, services)
{
	protected override CoinModel[] CreateCoinModels()
	{
		return selectedCoins.Select(CreateCoinModel).ToArray();
	}
}
