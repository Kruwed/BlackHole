using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using NBitcoin;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Dialogs.Base;
using BlackHole.Fluent.ViewModels.Wallets.Coins;

namespace BlackHole.Fluent.ViewModels.Wallets.Coinjoins;

/// <summary>
/// Lets the user select the coins that take part in the next single round coinjoin.
/// </summary>
[NavigationMetaData(
	Title = "Select Coins to Coinjoin",
	Caption = "",
	IconName = "wallet_action_coinjoin",
	NavBarPosition = NavBarPosition.None,
	Searchable = false,
	NavigationTarget = NavigationTarget.DialogScreen)]
public partial class SelectCoinjoinCoinsViewModel : DialogViewModelBase<IEnumerable<CoinModel>>
{
	public SelectCoinjoinCoinsViewModel(UiContext uiContext, IWalletModel wallet, WalletCoinjoinModel coinjoin) : base(uiContext)
	{
		MaxSelectableCoins = coinjoin.MaxSelectableCoins;

		// Only the coins that can be registered in a round are offered: confirmed, mature and not banned ones.
		var selectableCoins = coinjoin.GetSelectableCoins().ToHashSet();

		CoinList = new CoinListViewModel(
			uiContext,
			wallet.Coins,
			[],
			allowCoinjoiningCoinSelection: false,
			allowSelection: true,
			filter: coin => selectableCoins.Contains(coin.Outpoint));

		var selection = CoinList.Selection.ToObservableChangeSet().ToCollection();

		SelectedAmount = selection.Select(c => c.Any() ? Amount.Create(c.Sum(x => x.Amount)) : null);

		SelectedCount = selection.Select(c => c.Count);

		IsTooManySelected = selection.Select(c => c.Count > MaxSelectableCoins);

		var nextCommandCanExecute = selection.Select(c => c.Count > 0 && c.Count <= MaxSelectableCoins);

		NextCommand = ReactiveCommand.Create(() => Close(DialogResultKind.Normal, CoinList.Selection.ToList()), nextCommandCanExecute);

		SetupCancel(enableCancel: true, enableCancelOnEscape: true, enableCancelOnPressed: true);
	}

	public CoinListViewModel CoinList { get; }

	public int MaxSelectableCoins { get; }

	public IObservable<Amount?> SelectedAmount { get; }

	public IObservable<int> SelectedCount { get; }

	public IObservable<bool> IsTooManySelected { get; }

	protected override void OnNavigatedFrom(bool isInHistory)
	{
		if (!isInHistory)
		{
			CoinList.Dispose();
		}

		base.OnNavigatedFrom(isInHistory);
	}
}
