using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Avalonia.Platform;
using WalletWasabi.Fluent.Controls;
using Xunit;

namespace WalletWasabi.Tests.UnitTests.Controls;

/// <summary>
/// A screen names a picture by where it lies among the files that the application carries, and a screen that names a
/// file that is not there cannot be shown at all. Boxes of the settings show pictures, and the settings are the first
/// screen of the application.
/// </summary>
public class ScreenAssetsTests
{
	private static readonly Assembly Application = typeof(TileButton).Assembly;

	[Fact]
	public void EveryFileThatAScreenNamesIsCarriedByTheApplication()
	{
		var named = ReadNamedAssets();

		// The pictures of the boxes are among the names: that is how the test knows that it still sees what the screens name.
		Assert.Contains("/Assets/Tiles/Tor.png", named);
		Assert.Contains("/Assets/Tiles/Nostr.png", named);
		Assert.Contains("/Assets/Tiles/WabiSabi.jpg", named);

		var carried = new StandardAssetLoader(Application);

		foreach (var asset in named)
		{
			var address = new Uri($"avares://{Application.GetName().Name}{asset}");

			Assert.True(carried.Exists(address), $"A screen names {asset}, and the application does not carry it.");

			using var content = carried.Open(address);
			Assert.True(content.Length > 0, $"{asset} is empty.");
		}
	}

	/// <summary>
	/// The texts of the compiled application that name one of its files. A compiled screen keeps such a name the way
	/// it is written in the screen.
	/// </summary>
	private static List<string> ReadNamedAssets()
	{
		using var file = File.OpenRead(Application.Location);
		using var compiled = new PEReader(file);
		var metadata = compiled.GetMetadataReader();

		var named = new List<string>();

		for (var text = metadata.GetNextHandle(default(UserStringHandle)); !text.IsNil; text = metadata.GetNextHandle(text))
		{
			if (metadata.GetUserString(text) is var value && value.StartsWith("/Assets/", StringComparison.Ordinal))
			{
				named.Add(value);
			}
		}

		return named;
	}
}
