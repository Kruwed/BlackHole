using Avalonia;
using Avalonia.Styling;

namespace BlackHole.Fluent.Helpers;

public static class ThemeHelper
{
	/// <summary>Applies the only color scheme of the application: the dark one.</summary>
	public static void ApplyTheme()
	{
		if (Application.Current is { } current)
		{
			current.RequestedThemeVariant = ThemeVariant.Dark;
		}
	}
}
