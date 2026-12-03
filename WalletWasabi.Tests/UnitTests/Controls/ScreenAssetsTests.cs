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
		Assert.Contains("/Assets/Tiles/ConnectTor.png", named);
		Assert.Contains("/Assets/Tiles/ConnectNode.png", named);
		Assert.Contains("/Assets/Tiles/ConnectNostr.png", named);
		Assert.Contains("/Assets/Tiles/ConnectCoordinator.png", named);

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

		foreach (var asset in ReadPicturesOfTheBoxes())
		{
			var picture = ReadPicture(asset);
			var solid = 0;

			for (var y = 0; y < picture.Height; y++)
			{
				for (var x = 0; x < picture.Width; x++)
				{
					var pixel = picture.At(x, y);

					if (pixel.Shows > 0)
					{
						Assert.True(pixel.Red == Red && pixel.Green == Green && pixel.Blue == Blue, $"{asset} has another colour than the orange of the icons, at {x}, {y}.");
					}

					if (x == 0 || y == 0 || x == picture.Width - 1 || y == picture.Height - 1)
					{
						Assert.True(pixel.Shows == 0, $"{asset} is not transparent at its edge, at {x}, {y}.");
					}

					if (pixel.Shows == byte.MaxValue)
					{
						solid++;
					}
				}
			}

			Assert.True(solid > 0, $"{asset} shows nothing.");
		}
	}

	/// <summary>
	/// The pictures of the boxes are equally high on the screen. A box shows a picture as high as an icon, whatever the
	/// size of its file, so what the pictures show has to fill their files alike: the files are equally high, and what
	/// they show begins in the same row and ends in the same row.
	/// </summary>
	[Fact]
	public void ThePicturesOfTheBoxesAreEquallyHigh()
	{
		var filled = new List<(string Asset, int Height, int First, int Last)>();

		foreach (var asset in ReadPicturesOfTheBoxes())
		{
			var picture = ReadPicture(asset);
			var rows = Enumerable.Range(0, picture.Height)
				.Where(y => Enumerable.Range(0, picture.Width).Any(x => picture.At(x, y).Shows > 0))
				.ToList();

			Assert.True(rows.Count > 0, $"{asset} shows nothing.");

			filled.Add((asset, picture.Height, rows[0], rows[^1]));
		}

		Assert.True(filled.Count > 1, "There is one picture at most, so there is nothing to compare.");

		var one = filled[0];

		foreach (var other in filled)
		{
			Assert.True(
				other.Height == one.Height && other.First == one.First && other.Last == one.Last,
				$"{other.Asset} shows something in the rows {other.First} to {other.Last} of {other.Height}, and {one.Asset} in the rows {one.First} to {one.Last} of {one.Height}: a box does not show them equally high.");
		}
	}

	/// <summary>
	/// The pictures that the boxes of the settings show, by the names that the screen has for them.
	/// </summary>
	private static List<string> ReadPicturesOfTheBoxes()
	{
		var pictures = ReadNamedAssets().Where(asset => asset.StartsWith("/Assets/Tiles/", StringComparison.Ordinal)).ToList();

		Assert.NotEmpty(pictures);

		return pictures;
	}

	/// <summary>
	/// Reads a picture with the library that the application reads it with.
	/// </summary>
	private static Picture ReadPicture(string asset)
	{
		using var content = new StandardAssetLoader(Application).Open(new Uri($"avares://{Application.GetName().Name}{asset}"));
		using var data = SKData.Create(content);
		using var codec = SKCodec.Create(data);

		Assert.True(codec is not null, $"{asset} is not a picture that the application can read.");

		// The colours as the file has them, not weighed by how much of them shows.
		var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
		using var bitmap = new SKBitmap(info);

		Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels()));
		Assert.Equal(info.Width * 4, bitmap.RowBytes);

		return new Picture(info.Width, info.Height, bitmap.GetPixelSpan().ToArray());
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

	/// <summary>
	/// A picture as its file has it.
	/// </summary>
	private sealed class Picture
	{
		private readonly byte[] _pixels;

		public Picture(int width, int height, byte[] pixels)
		{
			Width = width;
			Height = height;
			_pixels = pixels;
		}

		public int Width { get; }

		public int Height { get; }

		/// <summary>
		/// The colour of a pixel, and how much of the pixel shows: nothing of it at 0 and all of it at 255.
		/// </summary>
		public (byte Red, byte Green, byte Blue, byte Shows) At(int x, int y)
		{
			var at = ((y * Width) + x) * 4;

			return (_pixels[at], _pixels[at + 1], _pixels[at + 2], _pixels[at + 3]);
		}
	}
}
