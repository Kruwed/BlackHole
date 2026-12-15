using NBitcoin;
using System;
using System.IO;
using System.Text;
using BlackHole.Crypto.Randomness;
using BlackHole.Helpers;
using BlackHole.Logging;
using BlackHole.Serialization;

namespace BlackHole.Client.Configuration;

public static class PersistentConfigManager
{
	private static readonly RandomStringGenerator GenerateRandomString = RandomnessProviders.Secure.CreateRandomStringGenerator();

	public const int CurrentConfigVersion = 4;

	public static readonly PersistentConfig DefaultMainNetConfig = new (
		Network : Network.Main,
		CoordinatorUri : Constants.CoordinatorUri,
		UseTor : GetDefaultTorMode(),
		TerminateTorOnExit : false,
		TorBridges : [],
		BitcoinRpcCredentialString : string.Empty,
		BitcoinRpcUri : Constants.DefaultMainNetBitcoinRpcUri,
		JsonRpcServerEnabled : false,
		JsonRpcUser : GenerateRandomString(12),
		JsonRpcPassword : GenerateRandomString(12),
		JsonRpcServerPrefixes : new (["http://127.0.0.1:37128/", "http://localhost:37128/"]),
		CoordinatorIdentifier : "CoinJoinCoordinatorIdentifier",
		MaxCoinJoinMiningFeeRate : Constants.DefaultMaxCoinJoinMiningFeeRate,
		DustForfeitLimit : Constants.DefaultDustForfeitLimit,
		AbsoluteMinInputCount : Constants.DefaultAbsoluteMinInputCount,
		MaxDaysInMempool : Constants.DefaultMaxDaysInMempool,
		MarketRelayUris : new (Constants.DefaultMarketRelayUris),
		ConfigVersion : CurrentConfigVersion);

	public static readonly PersistentConfig DefaultRegTestConfig = DefaultMainNetConfig with
	{
		Network = Network.RegTest,
		CoordinatorUri = Constants.RegTestCoordinatorUri,
		BitcoinRpcCredentialString = string.Empty,
		BitcoinRpcUri = Constants.DefaultRegTestBitcoinRpcUri,
		JsonRpcServerEnabled = true,
		AbsoluteMinInputCount = Constants.AbsoluteMinInputCount,
		MarketRelayUris = [], // The offers of a test network are not sent to public relays.
	};

	public static readonly PersistentConfig DefaultSignetConfig = DefaultRegTestConfig with
	{
		Network = Bitcoin.Instance.Signet,
		CoordinatorUri = Constants.SignetCoordinatorUri,
		BitcoinRpcUri = Constants.DefaultSignetBitcoinRpcUri,
	};

	public static string ToFile(string filePath, PersistentConfig obj)
	{
		string jsonString = JsonEncoder.ToReadableString(obj, PersistentConfigEncode.PersistentConfig);
		File.WriteAllText(filePath, jsonString, Encoding.UTF8);

		return jsonString;
	}

	public static void UpdateNetwork(string filePath, Network network)
	{
		var networkFilePath = Path.Combine(Path.GetDirectoryName(filePath) ?? string.Empty, "network");
		File.WriteAllText(networkFilePath, network.ToString());
	}

	public static PersistentConfig LoadFile(string filePath)
	{
		try
		{
			using var cfgFile = File.Open(filePath, FileMode.Open, FileAccess.Read);
			var decoder = JsonDecoder.FromStream(PersistentConfigDecode.PersistentConfig);
			var decodingResult = decoder(cfgFile);
			return decodingResult.Match(cfg => cfg, error => throw new InvalidOperationException(error));
		}
		catch (FileNotFoundException)
		{
			var defaultConfig = GetDefaultPersistentConfigByFileName(filePath);

			ToFile(filePath, defaultConfig);
			UpdateNetwork(filePath, defaultConfig.Network);

			Logger.LogInfo($"File did not exist. Created at path: '{filePath}'.");
			return defaultConfig;
		}
		catch (Exception ex)
		{
			Logger.LogInfo($"Failed to load '{filePath}'. The config file is corrupted.");
			Logger.LogWarning(ex);

			var defaultFilePath = Path.ChangeExtension(filePath, ".Default.json");
			var defaultConfig = GetDefaultPersistentConfigByFileName(filePath);
			ToFile(defaultFilePath, defaultConfig);
			Logger.LogInfo($"Default config was stored to '{defaultFilePath}'. Use the config to start fresh.");

			string msg = $"Failed to load '{filePath}' config.\n\nDefault config was stored to '{defaultFilePath}'. Use the config to start fresh.";
			throw new InvalidDataException(msg, ex);
		}

		static PersistentConfig GetDefaultPersistentConfigByFileName(string configFilePath) =>
			Path.GetFileName(configFilePath) switch
			{
				"Config.json" => DefaultMainNetConfig,
				"Config.RegTest.json" => DefaultRegTestConfig,
				"Config.Signet.json" => DefaultSignetConfig,
				_ => throw new ArgumentException($"The file '{configFilePath}' is not a valid config file name.")
			};
	}

	private static string GetDefaultTorMode()
	{
		// On Tails and Whonix, Tor is already running system-wide
		// We should only connect to it, not start our own instance
		if (PlatformInformation.IsTailsOS())
		{
			Logger.LogInfo("Detected Tails operating system. Setting Tor mode to 'Connect Only' by default.");
			return "EnabledOnlyRunning";
		}
		else if (PlatformInformation.IsWhonix())
		{
			Logger.LogInfo("Detected Whonix operating system. Setting Tor mode to 'Connect Only' by default.");
			return "EnabledOnlyRunning";
		}

		return "Enabled";
	}
}
