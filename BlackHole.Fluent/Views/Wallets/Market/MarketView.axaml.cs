using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace BlackHole.Fluent.Views.Wallets.Market;

public class MarketView : UserControl
{
	public MarketView()
	{
		InitializeComponent();
	}

	private void InitializeComponent()
	{
		AvaloniaXamlLoader.Load(this);
	}
}
