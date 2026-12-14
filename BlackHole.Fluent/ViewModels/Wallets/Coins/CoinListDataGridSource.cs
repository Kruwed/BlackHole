using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Templates;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Views.CoinControl.Core.Cells;

namespace BlackHole.Fluent.ViewModels.Wallets.Coins;

public static class CoinListDataGridSource
{
	public static HierarchicalTreeDataGridSource<CoinListItem> Create(IEnumerable<CoinListItem> source, bool allowSelection)
	{
		// [Column]			[View]					[Header]	[Width]		[CanUserSort]
		// Selection		SelectionCellView		-			Auto		false
		// Amount			AmountCellView			Amount		Auto		true
		// Indicators		IndicatorsCellView		-			Auto		true
		// Points			PointsCellView			-			Auto		true
		// Address			AddressCellView			Address		*			true
		var result = new HierarchicalTreeDataGridSource<CoinListItem>(source);

		if (allowSelection)
		{
			result.Columns.Add(SelectionColumn());
		}

		result.Columns.Add(AmountColumn());
		result.Columns.Add(IndicatorsColumn());
		result.Columns.Add(PointsColumn());
		result.Columns.Add(AddressColumn());

		return result;
	}

	private static IColumn<CoinListItem> IndicatorsColumn()
	{
		return new HierarchicalExpanderColumn<CoinListItem>(
			new TemplateColumn<CoinListItem>(
				null,
				new FuncDataTemplate<CoinListItem>((_, _) => new IndicatorsCellView(), true),
				null,
				GridLength.Auto,
				new TemplateColumnOptions<CoinListItem>
				{
					CompareAscending = Sort<CoinListItem>.Ascending(x => x.Status),
					CompareDescending = Sort<CoinListItem>.Descending(x => x.Status)
				}),
			group => group.Children,
			node => node.HasChildren(),
			node => node.IsExpanded);
	}

	private static TemplateColumn<CoinListItem> SelectionColumn()
	{
		return new TemplateColumn<CoinListItem>(
			null,
			new FuncDataTemplate<CoinListItem>(
				(_, _) => new SelectionCellView(),
				true),
			null,
			GridLength.Auto);
	}

	private static IColumn<CoinListItem> AmountColumn()
	{
		return new TemplateColumn<CoinListItem>(
			null,
			new FuncDataTemplate<CoinListItem>((_, _) => new AmountCellView(), true),
			null,
			GridLength.Auto,
			new TemplateColumnOptions<CoinListItem>
			{
				CompareAscending = Sort<CoinListItem>.Ascending(x => x.Amount.Btc),
				CompareDescending = Sort<CoinListItem>.Descending(x => x.Amount.Btc)
			});
	}

	private static IColumn<CoinListItem> PointsColumn()
	{
		return new TemplateColumn<CoinListItem>(
			null,
			new FuncDataTemplate<CoinListItem>((_, _) => new PointsCellView(), true),
			null,
			GridLength.Auto,
			new TemplateColumnOptions<CoinListItem>
			{
				CompareAscending = Sort<CoinListItem>.Ascending(x => x.Points ?? -1),
				CompareDescending = Sort<CoinListItem>.Descending(x => x.Points ?? -1)
			});
	}

	private static IColumn<CoinListItem> AddressColumn()
	{
		return new TemplateColumn<CoinListItem>(
			null,
			new FuncDataTemplate<CoinListItem>((_, _) => new AddressCellView(), true),
			null,
			GridLength.Star,
			new TemplateColumnOptions<CoinListItem>
			{
				CompareAscending = Sort<CoinListItem>.Ascending(x => x.BtcAddress ?? ""),
				CompareDescending = Sort<CoinListItem>.Descending(x => x.BtcAddress ?? "")
			});
	}
}
