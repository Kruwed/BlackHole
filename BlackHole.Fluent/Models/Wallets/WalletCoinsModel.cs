using System.Collections.Generic;
using System.Linq;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.ViewModels.Wallets.Send;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

public partial class WalletCoinsModel(Wallet wallet, IWalletModel walletModel, IServices services)
	: CoinListModel(wallet, walletModel, services)
{
	public List<CoinModel> GetSpentCoins(UnsignedTransactionResult? transaction)
	{
		var coins = (transaction?.SpentCoins ?? new List<SmartCoin>()).ToList();
		return coins.Select(GetCoinModel).ToList();
	}

	public bool AreEnoughToCreateTransaction(TransactionInfo transactionInfo, IEnumerable<CoinModel> coins)
	{
		return TransactionHelpers.TryBuildTransactionWithoutPrevTx(Wallet.KeyManager, transactionInfo, Wallet.Coins, coins.GetSmartCoins(), Wallet.Password, out _);
	}

	protected override CoinModel[] CreateCoinModels()
	{
		return Wallet.Coins.Select(CreateCoinModel).ToArray();
	}
}
