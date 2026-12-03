using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace WalletWasabi.Fluent.Controls;

public class TileButton : Button
{
	public static readonly StyledProperty<int> IconSizeProperty =
		AvaloniaProperty.Register<TileButton, int>(nameof(IconSize), 40);

	public static readonly StyledProperty<string> TextProperty =
		AvaloniaProperty.Register<TileButton, string>(nameof(Text));

	public static readonly StyledProperty<Geometry> IconProperty =
		AvaloniaProperty.Register<TileButton, Geometry>(nameof(Icon));

	public static readonly StyledProperty<IImage?> PictureProperty =
		AvaloniaProperty.Register<TileButton, IImage?>(nameof(Picture));

	public int IconSize
	{
		get => GetValue(IconSizeProperty);
		set => SetValue(IconSizeProperty, value);
	}

	public string Text
	{
		get => GetValue(TextProperty);
		set => SetValue(TextProperty, value);
	}

	public Geometry Icon
	{
		get => GetValue(IconProperty);
		set => SetValue(IconProperty, value);
	}

	/// <summary>
	/// A picture that the tile shows in the place of its icon, as high as an icon and as wide as its file makes it.
	/// An icon is a shape that the application draws in its own colour. A picture is shown as its file has it: it is
	/// for what is not a shape of the application, like the logo of something else, and it is the file that gives it
	/// the colour of the icons.
	/// </summary>
	public IImage? Picture
	{
		get => GetValue(PictureProperty);
		set => SetValue(PictureProperty, value);
	}
}
