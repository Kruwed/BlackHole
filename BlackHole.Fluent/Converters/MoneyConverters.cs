using Avalonia.Data.Converters;
using NBitcoin;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;

namespace BlackHole.Fluent.Converters;

public static class MoneyConverters
{
	private const string BtcAscii = "\u20bf ";

	public static readonly IValueConverter ToBtcRelevantOnly =
		new FuncValueConverter<Money, string?>(n => GetRelevantPart(n, BtcAscii));

	public static readonly IValueConverter ToBtcIrrelevantOnly =
		new FuncValueConverter<Money, string?>(n => GetIrrelevantPart(n, BtcAscii));

	/// <summary>Same as <see cref="ToBtcRelevantOnly"/>, without the Bitcoin symbol.</summary>
	public static readonly IValueConverter ToBtcRelevantOnlyNoSymbol =
		new FuncValueConverter<Money, string?>(n => GetRelevantPart(n, ""));

	/// <summary>Same as <see cref="ToBtcIrrelevantOnly"/>, without the Bitcoin symbol.</summary>
	public static readonly IValueConverter ToBtcIrrelevantOnlyNoSymbol =
		new FuncValueConverter<Money, string?>(n => GetIrrelevantPart(n, ""));

	/// <summary>The part of the amount that starts at its first digit that is not zero.</summary>
	private static string? GetRelevantPart(Money? n, string symbol)
	{
		if (n?.Satoshi == 0)
		{
			return "0";
		}

		var fullString = n?.ToBtcWithUnit();
		if (fullString is null)
		{
			return null;
		}

		var result = fullString;
		foreach (var t in fullString)
		{
			if (t is '+' or '-' or '0' or '.' or ' ')
			{
				result = result[1..];
				continue;
			}

			break;
		}

		if (n?.Satoshi is >= 100000000 or <= -100000000)
		{
			result = symbol + result;
		}

		return result;
	}

	/// <summary>The leading zeros of the amount.</summary>
	private static string? GetIrrelevantPart(Money? n, string symbol)
	{
		switch (n?.Satoshi)
		{
			case 0:
				return symbol;
			case >= 100000000 or <= -100000000:
				return "";
		}

		var fullString = n?.ToBtcWithUnit();
		if (fullString is null)
		{
			return null;
		}

		var result = symbol;
		foreach (var t in fullString)
		{
			switch (t)
			{
				case '0' or '.' or ' ':
					result += t;
					continue;
				case '-' or '+':
					continue;
			}

			break;
		}

		return result;
	}

	public static readonly IValueConverter ToSign =
		new FuncValueConverter<Money, string?>(n =>
		{
			if (n is null)
			{
				return null;
			}

			var result = n.Satoshi switch
			{
				0 => "  ",
				> 0 => "+",
				< 0 => "-"
			};

			return result + " ";
		});

	public static readonly IValueConverter ToFeeWithoutUnit =
		new FuncValueConverter<Money?, string?>(n => n?.ToFeeDisplayUnitRawString());
}
