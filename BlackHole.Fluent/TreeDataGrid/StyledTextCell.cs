using Avalonia.Controls.Models.TreeDataGrid;

namespace BlackHole.Fluent.TreeDataGrid;

internal class StyledTextCell : ICell
{
	public StyledTextCell(string? value, TextCellType type)
	{
		Value = value;
		Type = type;
	}

	public bool CanEdit => false;

	public BeginEditGestures EditGestures => BeginEditGestures.None;

	public string? Value { get; }

	public TextCellType Type { get; }

	object? ICell.Value => Value;
}
