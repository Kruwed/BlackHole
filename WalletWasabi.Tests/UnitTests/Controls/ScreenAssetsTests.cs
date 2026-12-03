using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Avalonia.Platform;
using SkiaSharp;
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
		Assert.Contains("/Assets/Tiles/Bitcoin.png", named);
		Assert.Contains("/Assets/Tiles/Nostr.png", named);
		Assert.Contains("/Assets/Tiles/WabiSabi.png", named);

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
	/// The pictures of the boxes have one colour, the orange of the icons of the other boxes, and nothing around what
	/// they show: a box with a picture looks like a box with an icon.
	/// </summary>
	[Fact]
	public void ThePicturesOfTheBoxesAreOrangeOnATransparentGround()
	{
		// The orange of the icons: SystemAccentColor of the application.
		const byte Red = 0xF7;
		const byte Green = 0x93;
		const byte Blue = 0x1A;

		var carried = new StandardAssetLoader(Application);
		var pictures = ReadNamedAssets().Where(asset => asset.StartsWith("/Assets/Tiles/", StringComparison.Ordinal)).ToList();

		Assert.NotEmpty(pictures);

		foreach (var asset in pictures)
		{
			using var content = carried.Open(new Uri($"avares://{Application.GetName().Name}{asset}"));
			using var data = SKData.Create(content);
			using var codec = SKCodec.Create(data);

			Assert.True(codec is not null, $"{asset} is not a picture that the application can read.");

			// The colours as the file has them, and next to each how much of it shows.
			var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
			using var picture = new SKBitmap(info);

			Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, picture.GetPixels()));

			var pixels = picture.GetPixelSpan();
			var solid = 0;

			for (var y = 0; y < info.Height; y++)
			{
				for (var x = 0; x < info.Width; x++)
				{
					var pixel = pixels.Slice((y * info.RowBytes) + (x * 4), 4);
					var shows = pixel[3];

					if (shows > 0)
					{
						Assert.True(pixel[0] == Red && pixel[1] == Green && pixel[2] == Blue, $"{asset} has another colour than the orange of the icons, at {x}, {y}.");
					}

					if (x == 0 || y == 0 || x == info.Width - 1 || y == info.Height - 1)
					{
						Assert.True(shows == 0, $"{asset} is not transparent at its edge, at {x}, {y}.");
					}

					if (shows == byte.MaxValue)
					{
						solid++;
					}
				}
			}

			Assert.True(solid > 0, $"{asset} shows nothing.");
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
