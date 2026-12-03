using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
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

	// How the names of the pictures of a row of boxes begin: the upper row connects, the lower row runs something.
	private const string Connects = "Connect";
	private const string RunsSomething = "Run";

	[Fact]
	public void EveryFileThatAScreenNamesIsCarriedByTheApplication()
	{
		var named = ReadNamedAssets();

		// The pictures of the boxes are among the names: that is how the test knows that it still sees what the screens name.
		Assert.Contains("/Assets/Tiles/RunTor.png", named);
		Assert.Contains("/Assets/Tiles/RunNode.png", named);
		Assert.Contains("/Assets/Tiles/RunNostr.png", named);
		Assert.Contains("/Assets/Tiles/RunCoordinator.png", named);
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
	/// The logos of the boxes that run something are equally high on the screen. A box shows a picture as high as an
	/// icon, whatever the size of its file, so the logos have to fill their files alike: the files are equally high, and
	/// the logos begin in the same row and end in the same row. The files are equally wide too: a box that is too
	/// narrow for its picture makes the picture smaller, and it makes pictures that are equally wide smaller alike.
	/// </summary>
	[Fact]
	public void TheLogosOfTheBoxesThatRunSomethingAreEquallyHigh()
	{
		var logos = new List<(string Asset, Picture Picture, int First, int Last)>();

		foreach (var asset in ReadPicturesOfTheBoxes(RunsSomething))
		{
			var picture = ReadPicture(asset);
			var parts = ReadParts(picture);

			Assert.True(parts.Count >= 3, $"{asset} does not show a logo between arrows.");

			var logo = parts.Skip(1).SkipLast(1).ToList();

			logos.Add((asset, picture, logo.Min(part => part.Top), logo.Max(part => part.Bottom)));
		}

		Assert.True(logos.Count > 1, "There is one picture at most, so there is nothing to compare.");

		var one = logos[0];

		foreach (var other in logos)
		{
			Assert.True(
				other.Picture.Height == one.Picture.Height && other.First == one.First && other.Last == one.Last,
				$"The logo of {other.Asset} is in the rows {other.First} to {other.Last} of {other.Picture.Height}, and the one of {one.Asset} in the rows {one.First} to {one.Last} of {one.Picture.Height}: a box does not show them equally high.");

			Assert.True(
				other.Picture.Width == one.Picture.Width,
				$"{other.Asset} is {other.Picture.Width} wide and {one.Asset} is {one.Picture.Width}: a box that is too narrow for them does not make them smaller alike.");
		}
	}

	/// <summary>
	/// A box that connects shows the head and shoulders of somebody, the arrows and a logo, side by side. The head and
	/// shoulders are as high as the logo beside them: they begin in the same row and end in the same row. The files of
	/// these pictures are equally large, so that a box that is too narrow for them makes them smaller alike.
	/// </summary>
	[Fact]
	public void TheHeadAndShouldersAreAsHighAsTheLogoBesideThem()
	{
		var pictures = new List<(string Asset, Picture Picture)>();

		foreach (var asset in ReadPicturesOfTheBoxes(Connects))
		{
			var picture = ReadPicture(asset);
			var parts = ReadParts(picture);

			Assert.True(parts.Count >= 3, $"{asset} does not show head and shoulders, arrows and a logo side by side.");

			var person = parts[0];
			var logo = parts.Skip(2).ToList();
			var (first, last) = (logo.Min(part => part.Top), logo.Max(part => part.Bottom));

			Assert.True(
				person.Top == first && person.Bottom == last,
				$"The head and shoulders of {asset} are in the rows {person.Top} to {person.Bottom}, and the logo beside them is in the rows {first} to {last}.");

			pictures.Add((asset, picture));
		}

		Assert.True(pictures.Count > 1, "There is one picture at most, so there is nothing to compare.");

		var one = pictures[0];

		foreach (var other in pictures)
		{
			Assert.True(
				other.Picture.Width == one.Picture.Width && other.Picture.Height == one.Picture.Height,
				$"{other.Asset} is {other.Picture.Width} by {other.Picture.Height} and {one.Asset} is {one.Picture.Width} by {one.Picture.Height}: a box that is too narrow for them does not make them smaller alike.");
		}
	}

	/// <summary>
	/// Every picture has the same two arrows, one that goes there above one that comes back. A box that connects has
	/// them once, between the head and shoulders and the logo: somebody connects to what the logo stands for. A box
	/// that runs something has them at both sides of its logo: what the application runs takes what others send it.
	/// </summary>
	[Fact]
	public void TheArrowsAreAtBothSidesOfWhatTheApplicationRuns()
	{
		var arrows = new List<(string Asset, string Where, string Drawing)>();

		foreach (var asset in ReadPicturesOfTheBoxes(Connects))
		{
			var picture = ReadPicture(asset);
			var parts = ReadParts(picture);

			Assert.True(parts.Count >= 3, $"{asset} does not show head and shoulders, arrows and a logo side by side.");

			arrows.Add((asset, "in the middle", Draw(picture, parts[1])));
		}

		foreach (var asset in ReadPicturesOfTheBoxes(RunsSomething))
		{
			var picture = ReadPicture(asset);
			var parts = ReadParts(picture);

			Assert.True(parts.Count >= 3, $"{asset} does not show a logo between arrows.");

			arrows.Add((asset, "at the left", Draw(picture, parts[0])));
			arrows.Add((asset, "at the right", Draw(picture, parts[^1])));

			// The logo is in the middle between its arrows.
			Assert.True(
				parts[1].Left - parts[0].Right == parts[^1].Left - parts[^2].Right,
				$"The logo of {asset} is not as far from the arrows at its left as from the ones at its right.");
		}

		var one = arrows[0];

		foreach (var other in arrows)
		{
			Assert.True(
				other.Drawing == one.Drawing,
				$"What {other.Asset} shows {other.Where} is not what {one.Asset} shows {one.Where}: these are not the same arrows, or not at the same height.");
		}
	}

	/// <summary>
	/// The pictures that the boxes of the settings show, by the names that the screen has for them: all of them, or
	/// the ones of the boxes of one row, which begin alike.
	/// </summary>
	private static List<string> ReadPicturesOfTheBoxes(string row = "")
	{
		var pictures = ReadNamedAssets().Where(asset => asset.StartsWith($"/Assets/Tiles/{row}", StringComparison.Ordinal)).ToList();

		Assert.NotEmpty(pictures);

		return pictures;
	}

	/// <summary>
	/// What stands side by side in a picture, from left to right: the stretches of its columns that show something,
	/// with columns that show nothing between them. A logo can be more than one of them.
	/// </summary>
	private static List<Part> ReadParts(Picture picture)
	{
		var parts = new List<Part>();
		int? begun = null;

		for (var x = 0; x <= picture.Width; x++)
		{
			var shows = x < picture.Width && Enumerable.Range(0, picture.Height).Any(y => picture.At(x, y).Shows > 0);

			if (shows)
			{
				begun ??= x;
			}
			else if (begun is { } left)
			{
				var right = x - 1;
				var rows = Enumerable.Range(0, picture.Height)
					.Where(y => Enumerable.Range(left, right - left + 1).Any(column => picture.At(column, y).Shows > 0))
					.ToList();

				parts.Add(new Part(left, right, rows[0], rows[^1]));
				begun = null;
			}
		}

		return parts;
	}

	/// <summary>
	/// What a part of a picture shows, pixel by pixel, with its size and the row that it begins in.
	/// </summary>
	private static string Draw(Picture picture, Part part)
	{
		var drawing = new StringBuilder($"{part.Right - part.Left + 1} wide, rows {part.Top} to {part.Bottom}:");

		for (var y = part.Top; y <= part.Bottom; y++)
		{
			for (var x = part.Left; x <= part.Right; x++)
			{
				drawing.Append(picture.At(x, y).Shows.ToString("X2"));
			}
		}

		return drawing.ToString();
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
	/// A part of a picture: the columns and the rows that it reaches from and to.
	/// </summary>
	private sealed record Part(int Left, int Right, int Top, int Bottom);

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
