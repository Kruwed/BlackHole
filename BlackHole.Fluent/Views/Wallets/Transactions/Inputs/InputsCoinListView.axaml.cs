using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace BlackHole.Fluent.Views.Wallets.Transactions.Inputs;

public class InputsCoinListView : UserControl
{
	public InputsCoinListView()
	{
		InitializeComponent();
	}

	private void InitializeComponent()
	{
		AvaloniaXamlLoader.Load(this);
	}
}
