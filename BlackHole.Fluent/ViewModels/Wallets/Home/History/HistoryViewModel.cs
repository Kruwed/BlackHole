using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using NBitcoin;
using BlackHole.Fluent.Controls.Sorting;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.TreeDataGrid;
using BlackHole.Fluent.ViewModels.Wallets.Home.History.HistoryItems;
using BlackHole.Fluent.Views.Wallets.Home.History.Columns;

namespace BlackHole.Fluent.ViewModels.Wallets.Home.History;

[AppLifetime]
public partial class HistoryViewModel : ActivatableViewModel
{
	private readonly IWalletModel _wallet;

	[AutoNotify(SetterModifier = AccessModifier.Private)]
	private HierarchicalTreeDataGridSource<HistoryItemViewModelBase>? _source; // This will get its value as soon as this VM is activated.

	[AutoNotify(SetterModifier = AccessModifier.Private)]
	private bool _isTransactionHistoryEmpty;

	public HistoryViewModel(UiContext uiContext, IWalletModel wallet) : base(uiContext)
	{
		_wallet = wallet;

		_wallet.Transactions.Cache.Connect()
			.Transform(x => CreateViewModel(x))
			.SortAndBind(
				Transactions,
				SortExpressionComparer<HistoryItemViewModelBase>
					.Ascending(x => x.Transaction.IsConfirmed)
					.ThenByDescending(x => x.Transaction.OrderIndex)
			)
		.Subscribe();

		_wallet.Transactions.IsEmpty
			.BindTo(this, x => x.IsTransactionHistoryEmpty);
	}

	public IObservableCollection<HistoryItemViewModelBase> Transactions { get; } = new ObservableCollectionExtended<HistoryItemViewModelBase>();

	private static IColumn<HistoryItemViewModelBase> IndicatorsColumn()
	{
		return new HierarchicalExpanderColumn<HistoryItemViewModelBase>(
			new TemplateColumn<HistoryItemViewModelBase>(
				null,
				new FuncDataTemplate<HistoryItemViewModelBase>((node, ns) => new IndicatorsColumnView(), true),
				null,
				options: new TemplateColumnOptions<HistoryItemViewModelBase>
				{
					CanUserResizeColumn = false,
					CanUserSortColumn = false,
				},
				width: new GridLength(0, GridUnitType.Auto)),
			x => x.Children,
			x => x.HasChildren(),
			x => x.IsExpanded);
	}

	private static IColumn<HistoryItemViewModelBase> DateColumn()
	{
		return new StyledTextColumn<HistoryItemViewModelBase>(
			"Date / Time",
			x => x.Transaction.DateString,
			type: TextCellType.Date,
			options: new ColumnOptions<HistoryItemViewModelBase>
			{
				CanUserResizeColumn = false,
				CanUserSortColumn = false,
			},
			width: new GridLength(0, GridUnitType.Auto));
	}

	private static IColumn<HistoryItemViewModelBase> AmountColumn()
	{
		return new TemplateColumn<HistoryItemViewModelBase>(
			null,
			new FuncDataTemplate<HistoryItemViewModelBase>((x, _) => new AmountColumnView(), true),
			null,
			new GridLength(1, GridUnitType.Star),
			new TemplateColumnOptions<HistoryItemViewModelBase>
			{
				CanUserResizeColumn = false,
				CanUserSortColumn = false,
			});
	}

	private IColumn<HistoryItemViewModelBase> ActionsColumn()
	{
		return new TemplateColumn<HistoryItemViewModelBase>(
			"Actions",
			new FuncDataTemplate<HistoryItemViewModelBase>((node, ns) => new ActionsColumnView(), true),
			options: new TemplateColumnOptions<HistoryItemViewModelBase>
			{
				CanUserResizeColumn = false,
				CanUserSortColumn = false,
			},
			width: new GridLength(0, GridUnitType.Auto));
	}

	public void SelectTransaction(uint256 txid)
	{
		var transactionsSnapshot = Transactions.ToArray();
		var txnItem = transactionsSnapshot.FirstOrDefault(item => item.Transaction.Id == txid);

		if (txnItem is { } && Source?.RowSelection is { } selection)
		{
			// Clear the selection so re-selection will work.
			Dispatcher.UIThread.Post(() => selection.Clear());

			// TDG has a visual glitch, if the item is not visible in the list, it will be glitched when gets expanded.
			// Selecting first the root item, then the child solves the issue.
			var index = transactionsSnapshot.IndexOf(txnItem);
			Dispatcher.UIThread.Post(() => selection.SelectedIndex = new IndexPath(index));

			txnItem.IsFlashing = true;
		}
	}

	protected override void OnActivated(CompositeDisposable disposables)
	{
		base.OnActivated(disposables);

		// [Column]			[View]						[Header]		[Width]		[MinWidth]		[MaxWidth]	[CanUserSort]
		// Indicators		IndicatorsColumnView		-				Auto		80				-			true
		// Date				DateColumnView				Date / Time		Auto		150				-			true
		// Received			ReceivedColumnView			Received (BTC)	Auto		145				210			true
		// Sent				SentColumnView				Sent (BTC)		Auto		145				210			true
		// Balance			BalanceColumnView			Balance (BTC)	Auto		145				210			true

		// NOTE: When changing column width or min width please also change HistoryPlaceholderPanel column widths.
#pragma warning disable CA2000 // Dispose objects before losing scope - disposed with the disposables
		Source = new HierarchicalTreeDataGridSource<HistoryItemViewModelBase>(Transactions)
		{
			Columns =
			{
				IndicatorsColumn(),
				DateColumn(),
				AmountColumn(),
				ActionsColumn(),
			}
		}.DisposeWith(disposables);
#pragma warning restore CA2000 // Dispose objects before losing scope

		Source.RowSelection!.SingleSelect = true;
	}

	public HistoryItemViewModelBase CreateViewModel(TransactionModel transaction, HistoryItemViewModelBase? parent = null)
	{
		HistoryItemViewModelBase viewModel = transaction switch
		{
			CoinJoinTransactionModel coinjoin => new CoinJoinHistoryItemViewModel(UiContext, _wallet, coinjoin),
			RegularTransactionModel { Type: TransactionType.CPFP } cpfp => new SpeedUpHistoryItemViewModel(UiContext, _wallet, cpfp, parent),
			RegularTransactionModel regular => new TransactionHistoryItemViewModel(UiContext, _wallet, regular),
			_ => throw new NotSupportedException($"Unknown kind of history row: {transaction.GetType().Name}.")
		};

		IReadOnlyList<TransactionModel> children = transaction switch
		{
			SpeedUpTransactionGroupModel speedUpGroup => speedUpGroup.Children,
			_ => []
		};

		foreach (var child in children.Reverse())
		{
			var historyItemViewModelBase = CreateViewModel(child, viewModel);
			viewModel.Children.Add(historyItemViewModelBase);
		}

		return viewModel;
	}
}
