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
	/// A picture that the tile shows in the place of its icon, as large as an icon. An icon is a shape in the colour
	/// of the application, and a picture keeps its own colours: it is for the logo of something else.
	/// </summary>
	public IImage? Picture
	{
		get => GetValue(PictureProperty);
		set => SetValue(PictureProperty, value);
	}
}
