using System.Globalization;
using System.Linq;
using NBitcoin;
using BlackHole.Blockchain.TransactionBuilding;

namespace BlackHole.Fluent.Extensions;

public static class CurrencyExtensions
{
	private static readonly NumberFormatInfo FormatInfo = new()
	{
		CurrencyGroupSeparator = " ",
		NumberGroupSeparator = " ",
		CurrencyDecimalSeparator = ".",
		NumberDecimalSeparator = "."
	};

	public static Money CalculateDestinationAmount(this UnsignedTransactionResult result, Destination destination)
	{
		var isNormalPayment = result.OuterWalletOutputs.Any();

		if (isNormalPayment)
		{
			return result.OuterWalletOutputs.Sum(x => x.Amount);
		}

		return result.InnerWalletOutputs
			.Where(x =>
			destination is Destination.Loudly loudly && x.ScriptPubKey == loudly.ScriptPubKey
			/* TODO add info to results about what is the change*/)
			.Sum(x => x.Amount);
	}

	public static string FormattedBtc(this decimal amount)
	{
		return string.Format(FormatInfo, "{0:### ### ### ##0.## ### ###}", amount).Trim();
	}

	public static string FormattedBtcFixedFractional(this decimal amount)
	{
		return string.Format(FormatInfo, "{0:### ### ### ##0.00 000 000}", amount).Trim();
	}

	public static string FormattedBtcExactFractional(this decimal amount, int fractionalDigits)
	{
		fractionalDigits = Math.Min(fractionalDigits, 8);
		var fractionalFormat = new string('0', fractionalDigits);
		if (fractionalFormat.Length > 4)
		{
			fractionalFormat = fractionalFormat.Insert(4, " ");
		}

		var fullFormat = $"{{0:### ### ### ##0.{fractionalFormat}}}";

		return string.Format(FormatInfo, fullFormat, amount).Trim();
	}

	public static string FormattedBtcExactFractional(this decimal amount, string originalText)
	{
		var fractionalCount =
			originalText.Contains('.')
			? originalText.Skip(originalText.LastIndexOf('.')).Count(char.IsDigit)
			: 0;

		return FormattedBtcExactFractional(amount, fractionalCount);
	}

	public static string ToFeeDisplayUnitRawString(this Money? fee) =>
		fee is null ? "Unknown" : fee.ToString();
}
