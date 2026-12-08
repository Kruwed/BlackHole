using Avalonia.Data.Converters;

namespace BlackHole.Fluent.Converters;

public static class FeeRateConverters
{
	public static FuncValueConverter<decimal, string> FeeRateConverter { get; } =
		new(feeRate => $"{feeRate:0.0#####} sat/vByte");
}
