using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace BlackHole.Fluent.Views.Settings;

public class SettingsPageView : UserControl
{
	public SettingsPageView()
	{
		InitializeComponent();
	}

	private void InitializeComponent()
	{
		AvaloniaXamlLoader.Load(this);
	}
}
