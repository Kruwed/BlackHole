using Avalonia;
using Avalonia.Controls;
using Avalonia.Dialogs;
using Avalonia.Media;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("linux")]

namespace BlackHole.Fluent.Desktop.Extensions;

public static class AppBuilderExtension
{
	public static AppBuilder SetupAppBuilder(this AppBuilder appBuilder)
	{
		return appBuilder
			.UsePlatformDetect()
			.UseManagedSystemDialogs<Window>()
			.WithInterFont()
			.With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter, $Default" })
			.With(new SkiaOptions { MaxGpuResourceSizeBytes = 2560 * 1600 * 4 * 12 })
			.With(new X11PlatformOptions
			{
				// The GPU is used when it is available, otherwise the interface is rendered by the CPU.
				RenderingMode = new[] { X11RenderingMode.Glx, X11RenderingMode.Software },
				WmClass = "Black Hole"
			});
	}
}
