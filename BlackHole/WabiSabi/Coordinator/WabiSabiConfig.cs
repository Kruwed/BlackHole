using System.IO;
using System.Text;
using BlackHole.Discoverability;
using BlackHole.Serialization;
using BlackHole.WabiSabi.Coordinator.DoSPrevention;

namespace BlackHole.WabiSabi.Coordinator;

public record WabiSabiConfig
{
	public WabiSabiConfig()
	{
	}

	public WabiSabiConfig(string filePath)
	{
		FilePath = filePath;
	}

	public string? FilePath { get; }

	public Network Network { get; init; } = Network.Main;

	public string MainNetBitcoinRpcUri { get; init; } = $"http://localhost:{Constants.DefaultMainNetBitcoinRpcPort}";

	public string SignetBitcoinRpcUri { get; init; } = Constants.DefaultSignetBitcoinRpcUri;

	public string RegTestBitcoinRpcUri { get; init; } = Constants.DefaultRegTestBitcoinRpcUri;

	public string BitcoinRpcConnectionString { get; init; } = "user:password";

	public uint ConfirmationTarget { get; init; } = 108;

	public Money DoSSeverity { get; init; } = Money.Coins(0.1m);

	public TimeSpan DoSMinTimeForFailedToVerify { get; init; } = TimeSpan.FromDays(31);

	public TimeSpan DoSMinTimeForCheating { get; init; } = TimeSpan.FromDays(1);

	public double DoSPenaltyFactorForDisruptingConfirmation { get; init; } = 0.2;


	public double DoSPenaltyFactorForDisruptingSigning { get; init; } = 1.0;

	public double DoSPenaltyFactorForDisruptingByDoubleSpending { get; init; } = 3.0;

	public TimeSpan DoSMinTimeInPrison { get; init; } = TimeSpan.FromMinutes(20);

	public Money MinRegistrableAmount { get; init; } = Money.Coins(0.00005m);

	public Money MaxRegistrableAmount { get; init; } = Money.Coins(43_000m);

	public bool AllowNotedInputRegistration { get; init; } = true;

	public TimeSpan StandardInputRegistrationTimeout { get; init; } = TimeSpan.FromHours(1);

	public TimeSpan BlameInputRegistrationTimeout { get; init; } = TimeSpan.FromMinutes(3);

	public TimeSpan ConnectionConfirmationTimeout { get; init; } = TimeSpan.FromMinutes(1);

	public TimeSpan OutputRegistrationTimeout { get; init; } = TimeSpan.FromMinutes(1);

	public TimeSpan TransactionSigningTimeout { get; init; } = TimeSpan.FromMinutes(1);

	public TimeSpan FailFastOutputRegistrationTimeout { get; init; } = TimeSpan.FromMinutes(3);


	public TimeSpan RoundExpiryTimeout { get; init; } = TimeSpan.FromMinutes(5);

	public int MaxInputCountByRound { get; init; } = 100;

	public double MinInputCountByRoundMultiplier { get; init; } = 0.5;

	public int MinInputCountByRound => Math.Max(1, (int)(MaxInputCountByRound * MinInputCountByRoundMultiplier));

	public double MinInputCountByBlameRoundMultiplier { get; init; } = 0.4;

	public int MinInputCountByBlameRound => Math.Max(1, (int)(MaxInputCountByRound * MinInputCountByBlameRoundMultiplier));

	public int RoundDestroyerThreshold { get; init; } = 375;

	/// <summary>
	/// The key that the output of the coordinator is paid to. There is none by default: the coordinator then adds no output of its own
	/// and what the participants could not put into their outputs stays in the coinjoin as mining fee.
	/// </summary>
	public ExtPubKey? CoordinatorExtPubKey { get; init; }

	public int CoordinatorExtPubKeyCurrentDepth { get; set; } = 1;

	public int RoundParallelization { get; init; } = 1;

	public string CoordinatorIdentifier { get; init; } = "CoinJoinCoordinatorIdentifier";

	// Inputs are Taproot only. P2WPKH, P2PKH, P2SH and P2WSH outputs are always accepted,
	// so that payments made in a coinjoin can go to any address.
	public bool AllowP2trInputs { get; init; } = true;

	public bool AllowP2trOutputs { get; init; } = true;

	public bool DelayTransactionSigning { get; init; } = false;

	public bool TrimCoordinatorOutput { get; init; } = false;

	public AnnouncerConfig AnnouncerConfig { get; init; } = new();

	public ImmutableSortedSet<ScriptType> AllowedInputTypes => GetScriptTypes(AllowP2trInputs, false, false, false, false);

	public ImmutableSortedSet<ScriptType> AllowedOutputTypes => GetScriptTypes(AllowP2trOutputs, true, true, true, true);

	public bool PublishAsOnionService { get; init; }
	public string? OnionServicePrivateKey { get; set; }

	/// <returns>The script the next output of the coordinator is paid to, or <c>null</c> when the coordinator has no key.</returns>
	public Script? GetNextCleanCoordinatorScript() => DeriveCoordinatorScript(CoordinatorExtPubKeyCurrentDepth);

	public Script? DeriveCoordinatorScript(int index) => CoordinatorExtPubKey?.Derive(0, false).Derive(index, false).PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86);

	public void MakeNextCoordinatorScriptDirty()
	{
		CoordinatorExtPubKeyCurrentDepth++;
		if (!string.IsNullOrWhiteSpace(FilePath))
		{
			ToFile();
		}
	}

	public DoSConfiguration GetDoSConfiguration() =>
		new(
			SeverityInBitcoinsPerHour: DoSSeverity.ToDecimal(MoneyUnit.BTC),
			MinTimeForFailedToVerify: DoSMinTimeForFailedToVerify,
			MinTimeForCheating: DoSMinTimeForCheating,
			PenaltyFactorForDisruptingConfirmation: (decimal) DoSPenaltyFactorForDisruptingConfirmation,
			PenaltyFactorForDisruptingSigning: (decimal) DoSPenaltyFactorForDisruptingSigning,
			PenaltyFactorForDisruptingByDoubleSpending: (decimal) DoSPenaltyFactorForDisruptingByDoubleSpending,
			MinTimeInPrison: DoSMinTimeInPrison);

	private static ImmutableSortedSet<ScriptType> GetScriptTypes(bool p2tr, bool p2wpkh, bool p2pkh, bool p2sh, bool p2wsh)
	{
		var scriptTypes = new List<ScriptType>();
		if (p2tr)
		{
			scriptTypes.Add(ScriptType.Taproot);
		}
		if (p2wpkh)
		{
			scriptTypes.Add(ScriptType.P2WPKH);
		}
		if (p2pkh)
		{
			scriptTypes.Add(ScriptType.P2PKH);
		}
		if (p2sh)
		{
			scriptTypes.Add(ScriptType.P2SH);
		}
		if (p2wsh)
		{
			scriptTypes.Add(ScriptType.P2WSH);
		}

		// When adding new script types, please see
		// https://github.com/WalletWasabi/WalletWasabi/issues/5440

		return scriptTypes.ToImmutableSortedSet();
	}

	public static WabiSabiConfig? TryLoadFile(string filePath)
	{
		try
		{
			using var cfgFile = File.Open(filePath, FileMode.Open, FileAccess.Read);
			var decoder = JsonDecoder.FromStream(Decode.WabiSabiConfig(filePath));
			var decodingResult = decoder(cfgFile);
			var config = decodingResult.Match(cfg => cfg, error => throw new InvalidOperationException(error));

			if (config.CoordinatorExtPubKey is { } key && IsKeyOfWasabiWalletSource(key))
			{
				Logger.LogWarning($"The {nameof(CoordinatorExtPubKey)} in '{filePath}' is the key that comes with the source code of Wasabi Wallet, not a key of this coordinator. It is ignored: no coordinator output is added to the coinjoins and what is left over goes to the miners. Set a key of your own to collect it.");
				config = config with { CoordinatorExtPubKey = null };
			}

			return config;
		}
		catch (Exception ex)
		{
			Logger.LogInfo($"Failed to load '{filePath}'. The config file is corrupted.");
			Logger.LogWarning(ex);

			var defaultFilePath = Path.ChangeExtension(filePath, ".Default.json");
			var defaultConfig = new WabiSabiConfig(defaultFilePath);
			defaultConfig.ToFile();

			Logger.LogInfo($"Default config was stored to '{defaultFilePath}'. Use the config to start fresh.");

			return null;
		}
	}

	/// <summary>
	/// The config files that the first versions wrote contain the key of Wasabi Wallet's source code, because it was the default.
	/// Whoever runs this coordinator does not hold that key, so an output paid to it would be given away.
	/// </summary>
	public static bool IsKeyOfWasabiWalletSource(ExtPubKey key) =>
		key.GetWif(Network.Main).ToWif() == KeyOfWasabiWalletSource;

	private const string KeyOfWasabiWalletSource = "xpub6C13JhXzjAhVRgeTcRSWqKEPe1vHi3Tmh2K9PN1cZaZFVjjSaj76y5NNyqYjc2bugj64LVDFYu8NZWtJsXNYKFb9J94nehLAPAKqKiXcebC";

	protected string EncodeAsJson() =>
		JsonEncoder.ToReadableString(this, Encode.WabiSabiConfig);

	public void ToFile()
	{
		if (FilePath is not null)
		{
			File.WriteAllText(FilePath, EncodeAsJson(), Encoding.UTF8);
		}
	}
}
