using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace BlackHole.Fluent.Views.Wallets;

public class WalletView : UserControl
{
	public WalletView()
	{
		InitializeComponent();
	}

	private void InitializeComponent()
	{
		AvaloniaXamlLoader.Load(this);
	}
}
