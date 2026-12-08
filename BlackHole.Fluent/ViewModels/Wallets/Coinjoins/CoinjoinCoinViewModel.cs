using System.Linq;
using NBitcoin;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Fluent.Models.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets.Coinjoins;

public class CoinjoinCoinViewModel : CoinjoinCoinListItem
{
    public CoinjoinCoinViewModel(UiContext uiContext, SmartCoin coin, Network network) : base(uiContext)
    {
		Coin = coin;
		Amount = new Amount(coin.Amount);
		BtcAddress = coin.ScriptPubKey.GetDestinationAddress(network)?.ToString();
		TitleText = "";
	}

	public CoinjoinCoinViewModel(UiContext uiContext, CoinjoinCoinViewModel[] coins, int coinjoinInputCount) : base(uiContext)
	{
		Amount = new Amount(coins.Sum(x => x.Amount.Btc));
		Children = coins;
		TotalCoinsOnSideCount = coinjoinInputCount;
		IsExpanded = false;
		TitleText = $"{Children.Count} out of {TotalCoinsOnSideCount}";
	}
	public SmartCoin? Coin { get; }
}
