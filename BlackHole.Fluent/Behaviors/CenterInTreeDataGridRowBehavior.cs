using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Xaml.Interactions.Custom;

namespace BlackHole.Fluent.Behaviors;

/// <summary>
/// Moves the control sideways, so that it is in the middle of the row of the <see cref="Avalonia.Controls.TreeDataGrid"/> it is in.
/// </summary>
/// <remarks>
/// A control can only be aligned in its own cell, and the middle of a cell is not the middle of the row:
/// the other cells of the row are on one side of it and their width depends on the columns and on the width of the window.
/// </remarks>
public class CenterInTreeDataGridRowBehavior : AttachedToVisualTreeBehavior<Control>
{
	protected override IDisposable OnAttachedToVisualTreeOverride()
	{
		if (AssociatedObject is not { } control)
		{
			return Disposable.Empty;
		}

		var translation = new TranslateTransform();
		control.RenderTransform = translation;

		void Center(object? sender, EventArgs e)
		{
			if (control.FindAncestorOfType<TreeDataGridRow>() is not { } row || control.GetVisualParent() is not { } parent)
			{
				return;
			}

			// Where the control is without the translation: its bounds are in the coordinates of its parent and they are not affected by the translation.
			if (parent.TranslatePoint(control.Bounds.Center, row) is not { } center)
			{
				return;
			}

			// Whole pixels keep the text sharp.
			var x = Math.Round((row.Bounds.Width / 2) - center.X);

			if (translation.X != x)
			{
				translation.X = x;
			}
		}

		// The place of the cell in the row is known only after the layout, and it changes with the width of the row.
		control.LayoutUpdated += Center;
		Center(control, EventArgs.Empty);

		return Disposable.Create(() => control.LayoutUpdated -= Center);
	}
}
