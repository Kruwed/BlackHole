namespace BlackHole.Helpers;

public static class Constants
{
	public const string CoordinatorUri = "";
	public const string SignetCoordinatorUri = "";
	public const string RegTestCoordinatorUri = "http://localhost:37126/";

	/// <summary>
	/// By changing this, we can force to start over the transactions file, so old incorrect transactions would be cleared.
	/// It is also important to force the KeyManagers to be reindexed when this is changed by renaming the BlockState Height related property.
	/// </summary>
	public const string ConfirmedTransactionsVersion = "2";

	public const int ResyncHeightMargin = 101;
	public const uint ProtocolVersionWitnessVersion = 70012;

	public const int InputBaseSizeInBytes = 41;

	public const int P2wpkhInputSizeInBytes = 41;
	public const int P2wpkhInputVirtualSize = 69;
	public const int P2pkhInputSizeInBytes = 145;
	public const int P2wpkhOutputVirtualSize = 31;

	public const int P2trInputVirtualSize = 58;
	public const int P2trOutputVirtualSize = 43;

	public const int P2pkhInputVirtualSize = 148;
	public const int P2pkhOutputVirtualSize = 34;
	public const int P2wshInputVirtualSize = 105; // we assume a 2-of-n multisig
	public const int P2wshOutputVirtualSize = 32;
	public const int P2shInputVirtualSize = 297; // we assume a 2-of-n multisig
	public const int P2shOutputVirtualSize = 32;

	// https://en.bitcoin.it/wiki/Bitcoin
	// There are a maximum of 2,099,999,997,690,000 Bitcoin elements (called satoshis), which are currently most commonly measured in units of 100,000,000 known as BTC. Stated another way, no more than 21 million BTC can ever be created.
	public const long MaximumNumberOfSatoshis = 2099999997690000;

	/// <summary>The Nostr relays that hold the offers of the makers unless the user names others.</summary>
	public static readonly string[] DefaultMarketRelayUris = ["wss://relay.primal.net"];

	public const decimal MaximumNumberOfBitcoins = 20999999.9769m;


	public const int FastestConfirmationTarget = 1;
	public const int TwentyMinutesConfirmationTarget = 2;
	public const int OneDayConfirmationTarget = 144;
	public const int SevenDaysConfirmationTarget = 1008;

	public const int DefaultMainNetBitcoinRpcPort = 8332;
	public const int DefaultSignetBitcoinRpcPort = 38332;
	public const int DefaultRegTestBitcoinCorePort = 18443;

	public const decimal DefaultMaxCoinJoinMiningFeeRate = 50.0m;

	/// <summary>Most that a coinjoin may give up to the miners in order to fit the whole amount into standard denominations, in BTC.</summary>
	public const decimal DefaultDustForfeitLimit = 0.00005000m;
	public const decimal MinDustForfeitLimit = 0.00000100m;
	public const decimal MaxDustForfeitLimit = 0.001m;
	public const int DefaultAbsoluteMinInputCount = 21;
	public const int AbsoluteMinInputCount = 2;

	public const string AlphaNumericCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
	public const string CapitalAlphaNumericCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

	/// <summary>Executable file name of Black Hole Daemon application (without extension).</summary>
	public const string DaemonExecutableName = $"{ExecutableName}d";

	/// <summary>Executable file name of Black Hole UI application (without extension).</summary>
	public const string ExecutableName = "blackhole";


	public const string AppName = "Black Hole";

	public static readonly string DefaultMainNetBitcoinRpcUri = "";
	public static readonly string DefaultSignetBitcoinRpcUri = $"http://localhost:{DefaultSignetBitcoinRpcPort}";
	public static readonly string DefaultRegTestBitcoinRpcUri = $"http://localhost:{DefaultRegTestBitcoinCorePort}";


	public static readonly Money MaximumNumberOfBitcoinsMoney = Money.Coins(MaximumNumberOfBitcoins);

	public static readonly Version ClientVersion = new(0, 0, 1);
	public static readonly string VersionName = "";

	public static readonly FeeRate MinRelayFeeRate = new(0.1m);
	public static readonly FeeRate AbsurdlyHighFeeRate = new(10_000m);

	public const int DefaultMaxDaysInMempool = 30;

	// Defined in hours. Do not modify these values or the order!
	public static readonly int[] CoinJoinFeeRateMedianTimeFrames = new[] { 24, 168, 720 };

	public static readonly string[] UserAgents = new[]
	{
		"/Satoshi:30.2.0/",
		"/Satoshi:30.0.0/",
		"/Satoshi:29.3.0/",
		"/Satoshi:29.2.0/",
		"/Satoshi:29.0.0/",
		"/Satoshi:28.1.0/",
		"/Satoshi:28.0.0/",
		"/Satoshi:27.2.0/",
		"/Satoshi:27.1.0/",
		"/Satoshi:27.0.0/",
		"/Satoshi:26.2.0/",
		"/Satoshi:26.1.0/",
		"/Satoshi:26.0.0/",
	};

	public static readonly int[] ConfirmationTargets = new[]
	{
		2, // Twenty Minutes
		3, // Thirty Minutes
		6, // One Hour
		18, // Three Hours
		36, // Six Hours
		72, // Twelve Hours
		144, // One Day
		432, // Three Days
		1008, // Seven Days
	};
}
