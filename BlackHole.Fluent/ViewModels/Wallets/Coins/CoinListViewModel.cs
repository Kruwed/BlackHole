using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using Avalonia.Controls;
using BlackHole.Fluent.Controls.Sorting;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets.Coins;

/// <summary>
/// List of coins where the user can select the coins to use. Coins are only ever selected by the user.
/// </summary>
public class CoinListViewModel : ViewModelBase, IDisposable
{
	private readonly CompositeDisposable _disposables = new();
	private readonly ReadOnlyObservableCollection<CoinListItem> _itemsCollection;
	private readonly bool _allowCoinjoiningCoinSelection;
	private readonly Func<CoinModel, bool> _filter;
	private bool? _areAllSelected = false;

	/// <param name="filter">Only the coins that satisfy the condition are listed, <c>null</c> to list all the coins.</param>
	[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Uses DisposeWith()")]
	public CoinListViewModel(
		UiContext uiContext,
		ICoinListModel availableCoins,
		IList<CoinModel> initialCoinSelection,
		bool allowCoinjoiningCoinSelection,
		bool allowSelection = true,
		Func<CoinModel, bool>? filter = null) : base(uiContext)
	{
		_allowCoinjoiningCoinSelection = allowCoinjoiningCoinSelection;
		_filter = filter ?? (_ => true);

		var viewModels = new SourceList<CoinViewModel>().DisposeWith(_disposables);

		var coinItems = viewModels.Connect().AddKey(model => model.Coin.Key);

		coinItems.OnItemAdded(model => model.Coin.SubscribeToCoinChanges(_disposables))
			.Subscribe()
			.DisposeWith(_disposables);

		viewModels.Connect()
			.Sort(SortExpressionComparer<CoinViewModel>.Descending(x => x.Amount.Btc))
			.DisposeMany()
			.Transform(x => (CoinListItem)x)
			.Bind(out _itemsCollection)
			.Subscribe()
			.DisposeWith(_disposables);

		coinItems
			.Bind(out var coinItemsCollection)
			.Subscribe()
			.DisposeWith(_disposables);

		coinItems.AutoRefresh(x => x.IsSelected)
			.Filter(x => x.IsSelected == true)
			.Transform(x => x.Coin)
			.Bind(out var selection)
			.Subscribe()
			.DisposeWith(_disposables);

		Selection = selection;

		// Keeps the checkbox that selects all the coins in line with the checkboxes of the coins.
		coinItems.AutoRefresh(x => x.IsSelected)
			.AutoRefresh(x => x.CanBeSelected)
			.ToCollection()
			.Select(GetAreAllSelected)
			.Subscribe(value =>
			{
				_areAllSelected = value;
				this.RaisePropertyChanged(nameof(AreAllSelected));
			})
			.DisposeWith(_disposables);

		availableCoins.List
			.Connect(suppressEmptyChangeSets: false)
			.ToCollection()
			.Do(
				coins =>
				{
					IList<CoinModel> oldSelection = Selection.ToArray();
					Rebuild(viewModels, coins);
					UpdateSelection(coinItemsCollection, oldSelection);
				})
			.Subscribe()
			.DisposeWith(_disposables);

		TreeDataGridSource = CoinListDataGridSource.Create(_itemsCollection, allowSelection);
		TreeDataGridSource.DisposeWith(_disposables);
		CoinItems = coinItemsCollection;

		Sortables =
		[
			new SortableItem("Status") { SortByAscendingCommand = ReactiveCommand.Create(() => TreeDataGridSource.SortBy(TreeDataGridSource.Columns[0], ListSortDirection.Ascending)), SortByDescendingCommand = ReactiveCommand.Create(() => TreeDataGridSource.SortBy(TreeDataGridSource.Columns[0], ListSortDirection.Descending)) },
			new SortableItem("Amount") { SortByAscendingCommand = ReactiveCommand.Create(() => TreeDataGridSource.SortBy(TreeDataGridSource.Columns[1], ListSortDirection.Ascending)), SortByDescendingCommand = ReactiveCommand.Create(() => TreeDataGridSource.SortBy(TreeDataGridSource.Columns[1], ListSortDirection.Descending)) },
			new SortableItem("Address") { SortByAscendingCommand = ReactiveCommand.Create(() => TreeDataGridSource.SortBy(TreeDataGridSource.Columns[2], ListSortDirection.Ascending)), SortByDescendingCommand = ReactiveCommand.Create(() => TreeDataGridSource.SortBy(TreeDataGridSource.Columns[2], ListSortDirection.Descending)) },
		];

		UpdateSelection(CoinItems, initialCoinSelection);
	}

	public ReadOnlyObservableCollection<CoinViewModel> CoinItems { get; }

	public ReadOnlyObservableCollection<CoinModel> Selection { get; }

	/// <summary>
	/// <c>true</c> if all the coins that can be selected are selected, <c>false</c> if none of them is and <c>null</c> if only some of them are.
	/// Setting it selects or deselects all the coins.
	/// </summary>
	public bool? AreAllSelected
	{
		get => _areAllSelected;
		set
		{
			var select = value == true;

			foreach (var coin in CoinItems)
			{
				coin.IsSelected = select && coin.CanBeSelected;
			}
		}
	}

	public HierarchicalTreeDataGridSource<CoinListItem> TreeDataGridSource { get; }

	public IEnumerable<SortableItem> Sortables { get; private set; }

	public void Dispose()
	{
		_disposables.Dispose();
	}

	private static void UpdateSelection(IEnumerable<CoinViewModel> coinItems, IEnumerable<CoinModel> selectedCoins)
	{
		var selectedSmartCoins = selectedCoins.GetSmartCoins().ToList();

		var coinsToSelect = coinItems.Where(x => selectedSmartCoins.Contains(x.Coin.GetSmartCoin()));

		foreach (var coinItem in coinsToSelect)
		{
			coinItem.IsSelected = true;
		}
	}

	private static bool? GetAreAllSelected(IReadOnlyCollection<CoinViewModel> coins)
	{
		var selected = coins.Count(x => x.IsSelected == true);

		if (selected == 0)
		{
			return false;
		}

		return selected == coins.Count(x => x.CanBeSelected) ? true : null;
	}

	private void Rebuild(ISourceList<CoinViewModel> source, IEnumerable<CoinModel> coins)
	{
		var newItems = coins
			.Where(_filter)
			.Select(coin => new CoinViewModel(UiContext, coin, _allowCoinjoiningCoinSelection));

		source.EditDiff(newItems, new LambdaComparer<CoinViewModel>((a, b) => Equals(a?.Key, b?.Key)));
	}
}
