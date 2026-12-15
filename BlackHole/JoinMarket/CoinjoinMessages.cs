using System.Globalization;
using System.Text.Json.Nodes;

namespace BlackHole.JoinMarket;

/// <summary>Reading what the other side sent. Everything that is not as expected is a <see cref="FormatException"/>.</summary>
public static class CoinjoinMessages
{
	public static string GetString(JsonObject message, string name) =>
		message[name] is JsonValue value && value.TryGetValue<string>(out var text)
			? text
			: throw new FormatException($"'{name}' is missing.");

	public static long GetLong(JsonObject message, string name) =>
		message[name] is JsonValue value && value.TryGetValue<long>(out var number) && number >= 0
			? number
			: throw new FormatException($"'{name}' is missing.");

	/// <summary>
	/// The fee rate of a message. In a request to take an offer it is the fee rate of the coinjoin, in the answer
	/// it is the fee rate of the offer.
	/// </summary>
	public static FeeRate GetFeeRate(JsonObject message) =>
		TryParseFeeRate(GetString(message, "feeRate")) ?? throw new FormatException("The fee rate is not accepted.");

	/// <summary>A fee rate as it is written everywhere in this protocol: in sats for a virtual byte, as a decimal number.</summary>
	/// <returns><c>null</c> if the text is no fee rate that an offer can name and a coinjoin can pay.</returns>
	public static FeeRate? TryParseFeeRate(string text) =>
		decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate) && MakerSettings.IsValidFeeRate(rate)
			? new FeeRate(rate)
			: null;

	public static string FeeRateToString(FeeRate feeRate) =>
		feeRate.SatoshiPerByte.ToString(CultureInfo.InvariantCulture);

	/// <summary>A price for points in a message, see <see cref="TryParseRate"/>.</summary>
	public static decimal GetRate(JsonObject message, string name) =>
		TryParseRate(GetString(message, name)) ?? throw new FormatException($"'{name}' is no price for points.");

	/// <summary>
	/// A price for points as it is written everywhere in this protocol: in virtual bytes of mining fee for a point,
	/// as a decimal number.
	/// </summary>
	/// <returns><c>null</c> if the text is no price that an offer can name.</returns>
	public static decimal? TryParseRate(string text) =>
		decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate) && MakerSettings.IsValidRate(rate)
			? rate
			: null;

	/// <summary>The price as it is, without zeros that say nothing. Nothing is rounded: a price that no offer can name stays one.</summary>
	public static string RateToString(decimal rate) =>
		rate.ToString("0.############################", CultureInfo.InvariantCulture);

	public static JsonArray GetArray(JsonObject message, string name) =>
		message[name] as JsonArray ?? throw new FormatException($"'{name}' is missing.");

	public static OfferKind GetKind(JsonObject message) =>
		MakerOffer.TryGetKind(GetString(message, "kind"), out var kind)
			? kind
			: throw new FormatException("The kind of offer is not known.");

	public static Script GetScript(JsonObject message, string name)
	{
		try
		{
			return Script.FromHex(GetString(message, name));
		}
		catch (Exception ex) when (ex is not FormatException)
		{
			throw new FormatException($"'{name}' is not a script.");
		}
	}

	public static Transaction[] GetTransactions(JsonObject message, string name, Network network) =>
		[.. GetArray(message, name).Select(x => x is JsonValue value && value.TryGetValue<string>(out var hex)
			? Transaction.Parse(hex, network)
			: throw new FormatException($"'{name}' is not a list of transactions."))];
}
