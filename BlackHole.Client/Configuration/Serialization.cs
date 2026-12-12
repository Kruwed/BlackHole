using System;
using System.Linq;
using System.Text.Json.Nodes;
using BlackHole.Helpers;
using BlackHole.Serialization;
using static BlackHole.Serialization.Encode;
using static BlackHole.Serialization.Decode;
using Network = NBitcoin.Network;

namespace BlackHole.Client.Configuration;

public static class PersistentConfigEncode
{
	public static JsonNode UseTor(string useTor) =>
		bool.TryParse(useTor, out var b)
			? Bool(b)
			: String(useTor);

	public static JsonNode PersistentConfig(PersistentConfig cfg) =>
		Object([
			("CoordinatorUri", String(cfg.CoordinatorUri)),
			("UseTor", UseTor(cfg.UseTor)),
			("TerminateTorOnExit", Bool(cfg.TerminateTorOnExit)),
			("TorBridges", Array(cfg.TorBridges.Select(String))),
			("BitcoinRpcCredentialString", String(cfg.BitcoinRpcCredentialString)),
			("BitcoinRpcEndPoint", String(cfg.BitcoinRpcUri)),
			("RunBitcoinNode", Bool(cfg.RunBitcoinNode)),
			("BitcoinNodeDataDir", String(cfg.BitcoinNodeDataDir)),
			("JsonRpcServerEnabled", Bool(cfg.JsonRpcServerEnabled)),
			("JsonRpcUser", String(cfg.JsonRpcUser)),
			("JsonRpcPassword", String(cfg.JsonRpcPassword)),
			("JsonRpcServerPrefixes", Array(cfg.JsonRpcServerPrefixes.Select(String))),
			("CoordinatorIdentifier", String(cfg.CoordinatorIdentifier)),
			("MaxCoinJoinMiningFeeRate", Decimal(cfg.MaxCoinJoinMiningFeeRate)),
			("DustForfeitLimit", Decimal(cfg.DustForfeitLimit)),
			("AbsoluteMinInputCount", Int(cfg.AbsoluteMinInputCount)),
			("MaxDaysInMempool", Int(cfg.MaxDaysInMempool)),
			("ConfigVersion", Int(PersistentConfigManager.CurrentConfigVersion))
		]);
}

public static class PersistentConfigDecode
{
	public static readonly Decoder<string> UseTor =
		OneOf([
			Decode.Bool.Map(x => x? "Enabled" : "Disabled"),
			Decode.String
		]);

	public static Decoder<ValueList<T>> ValueList<T>(Decoder<T> decoder) where T : IEquatable<T> =>
		Array(decoder).Map(x => new ValueList<T>(x));

	public static readonly Decoder<PersistentConfig> PersistentConfig =
		Object(get => new PersistentConfig(
			Network: Network.Main, // Network is not part of the config
			CoordinatorUri: get.Required("CoordinatorUri", Decode.String),
			UseTor: get.Required("UseTor", UseTor),
			TerminateTorOnExit: get.Required("TerminateTorOnExit", Decode.Bool),
			TorBridges: get.Required("TorBridges", ValueList(Decode.String)),
			BitcoinRpcCredentialString: get.Optional("BitcoinRpcCredentialString", Decode.String) ?? "",
			BitcoinRpcUri: get.Optional("BitcoinRpcEndPoint", Decode.String) ?? "",
			RunBitcoinNode: get.Optional("RunBitcoinNode", Decode.Bool, false),
			BitcoinNodeDataDir: get.Optional("BitcoinNodeDataDir", Decode.String) ?? "",
			JsonRpcServerEnabled: get.Required("JsonRpcServerEnabled", Decode.Bool),
			JsonRpcUser: get.Required("JsonRpcUser", Decode.String),
			JsonRpcPassword: get.Required("JsonRpcPassword", Decode.String),
			JsonRpcServerPrefixes: get.Required("JsonRpcServerPrefixes", ValueList(Decode.String)),
			CoordinatorIdentifier: get.Required("CoordinatorIdentifier", Decode.String),
			MaxCoinJoinMiningFeeRate: get.Required("MaxCoinJoinMiningFeeRate", Decode.Decimal),
			DustForfeitLimit: get.Optional("DustForfeitLimit", Decode.Decimal, Constants.DefaultDustForfeitLimit),
			AbsoluteMinInputCount: get.Required("AbsoluteMinInputCount", Decode.Int),
			MaxDaysInMempool: get.Optional("MaxDaysInMempool", Decode.Int, Constants.DefaultMaxDaysInMempool),
			ConfigVersion: get.Required("ConfigVersion", Decode.Int)
		));
}
