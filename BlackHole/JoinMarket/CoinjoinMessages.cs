using System.Globalization;
using System.Text.Json.Nodes;

namespace BlackHole.JoinMarket;

/// <summary>Reading what the other side sent. Everything that is not as expected is a <see cref="FormatException"/>.</summary>
public static class CoinjoinMessages
{
	/// <summary>A participant gets at most one output in every layer and one more for what is left.</summary>
	public const int MaxOutputsPerParticipant = 32;

	public static string GetString(JsonObject message, string name) =>
		message[name] is JsonValue value && value.TryGetValue<string>(out var text)
			? text
			: throw new FormatException($"'{name}' is missing.");

	public static long GetLong(JsonObject message, string name) =>
		message[name] is JsonValue value && value.TryGetValue<long>(out var number) && number >= 0
			? number
			: throw new FormatException($"'{name}' is missing.");

	/// <summary>The fee rate in sats for a virtual byte, written as a decimal number.</summary>
	public static FeeRate GetFeeRate(JsonObject message) =>
		decimal.TryParse(GetString(message, "feeRate"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate) && rate is >= 1 and <= 10_000
			? new FeeRate(rate)
			: throw new FormatException("The fee rate is not accepted.");

	public static string FeeRateToString(FeeRate feeRate) =>
		feeRate.SatoshiPerByte.ToString(CultureInfo.InvariantCulture);

	public static JsonArray GetArray(JsonObject message, string name) =>
		message[name] as JsonArray ?? throw new FormatException($"'{name}' is missing.");

	public static Transaction[] GetTransactions(JsonObject message, string name, Network network) =>
		[.. GetArray(message, name).Select(x => x is JsonValue value && value.TryGetValue<string>(out var hex)
			? Transaction.Parse(hex, network)
			: throw new FormatException($"'{name}' is not a list of transactions."))];
}
