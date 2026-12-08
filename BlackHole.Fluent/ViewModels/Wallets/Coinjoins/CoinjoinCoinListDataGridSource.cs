using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Templates;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Views.Wallets.Coinjoins.Cells;

namespace BlackHole.Fluent.ViewModels.Wallets.Coinjoins;

public static class CoinjoinCoinListDataGridSource
{
	public static HierarchicalTreeDataGridSource<CoinjoinCoinListItem> Create(IEnumerable<CoinjoinCoinListItem> source)
	{
		// [Column]			[View]					[Header]	[Width]		[MinWidth]		[MaxWidth]	[CanUserSort]
		// Expander		-						-			Auto		-				-			false
		// Amount			AmountColumnView		Amount		8 Star		-				-			true
		var result = new HierarchicalTreeDataGridSource<CoinjoinCoinListItem>(source)
		{
			Columns =
			{
				ExpanderColumn(),
				AmountColumn(),
			}
		};
		return result;
	}

	private static IColumn<CoinjoinCoinListItem> AmountColumn()
	{
		return new TemplateColumn<CoinjoinCoinListItem>(
			null,
			new FuncDataTemplate<CoinjoinCoinListItem>((item, _) => item is { IsChild: true } ? new AmountCellView() : new TextCellView()),
			null,
			new GridLength(8, GridUnitType.Star),
			new TemplateColumnOptions<CoinjoinCoinListItem>
			{
				CompareAscending = Sort<CoinjoinCoinListItem>.Ascending(x => x.Amount.Btc),
				CompareDescending = Sort<CoinjoinCoinListItem>.Descending(x => x.Amount.Btc)
			});
	}

	private static IColumn<CoinjoinCoinListItem> ExpanderColumn()
	{
		return new HierarchicalExpanderColumn<CoinjoinCoinListItem>(
			new TemplateColumn<CoinjoinCoinListItem>(
				null,
				new FuncDataTemplate<CoinjoinCoinListItem>((_, _) => new Panel(), true),
				null,
				GridLength.Auto),
			group => group.Children,
			node => true,
			node => node.IsExpanded);
	}
}
