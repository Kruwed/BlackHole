using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace BlackHole.Fluent.TreeDataGrid;

internal class TextElementFactory : TreeDataGridElementFactory
{
	protected override Control CreateElement(object? data)
	{
		if (data is StyledTextCell cell)
		{
			return cell.Type switch
			{
				TextCellType.Amount => new TreeDataGridAmountTextCell(),
				TextCellType.Date => new TreeDataGridDateTextCell(),
				_ => new TreeDataGridStyledTextCell()
			};
		}

		return base.CreateElement(data);
	}

	protected override string GetDataRecycleKey(object? data)
	{
		if (data is StyledTextCell cell)
		{
			return cell.Type switch
			{
				TextCellType.Amount => typeof(TreeDataGridAmountTextCell).FullName!,
				TextCellType.Date => typeof(TreeDataGridDateTextCell).FullName!,
				_ => typeof(TreeDataGridStyledTextCell).FullName!
			};
		}

		return base.GetDataRecycleKey(data);
	}
}
