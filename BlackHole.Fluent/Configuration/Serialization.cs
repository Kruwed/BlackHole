using System.Collections.Generic;
using System.Text.Json.Nodes;
using BlackHole.Serialization;
using static BlackHole.Serialization.Encode;
using static BlackHole.Serialization.Decode;

namespace BlackHole.Fluent.Configuration;

public static class UiConfigEncode
{
	public static JsonNode UiConfig(UiConfig cfg)
	{
		IEnumerable<(string, JsonNode?)> Properties()
		{
			yield return ("Oobe", Bool(cfg.Oobe));
			yield return ("WindowState", String(cfg.WindowState));
			yield return ("FeeTarget", Int(cfg.FeeTarget));
			if (cfg is {WindowWidth: {} width, WindowHeight: {} height})
			{
				yield return ("WindowWidth", Double(width));
				yield return ("WindowHeight", Double(height));
			}
		}
		return Object(Properties());
	}
}

public static class UiConfigDecode
{
    public static Decoder<UiConfig> UiConfig(string filePath) =>
		Object(get =>
		{
			var oobe = get.Required("Oobe", Decode.Bool);
			var windowState = get.Required("WindowState", Decode.String);
			var feeTarget = get.Required("FeeTarget", Decode.Int);
			var windowWidth = get.Optional("WindowWidth", Decode.Double, 0);
			var windowHeight = get.Optional("WindowHeight", Decode.Double, 0);

			return new UiConfig(filePath, windowState, oobe,
				feeTarget, windowWidth > 0 ? windowWidth : null, windowHeight > 0 ? windowHeight : null);
		});
}
