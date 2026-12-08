using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace BlackHole.Fluent.Views.CoinControl.Core.Cells;

public class AmountCellView : UserControl
{
	public AmountCellView()
	{
		InitializeComponent();
	}

	private void InitializeComponent()
	{
		AvaloniaXamlLoader.Load(this);
	}
}
