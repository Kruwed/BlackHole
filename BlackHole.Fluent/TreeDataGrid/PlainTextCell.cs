using Avalonia.Controls.Models.TreeDataGrid;

namespace BlackHole.Fluent.TreeDataGrid;

internal class PlainTextCell : ICell
{
	public PlainTextCell(string? value)
	{
		Value = value;
	}

	public bool CanEdit => false;

	public BeginEditGestures EditGestures => BeginEditGestures.None;

	public string? Value { get; }

	object? ICell.Value => Value;
}
