using System;
using NBitcoin;
using BlackHole.Helpers;

namespace BlackHole.Client.Configuration;

public record PersistentConfig(
	Network Network,
	string CoordinatorUri,
	string UseTor,
	bool TerminateTorOnExit,
	ValueList<string> TorBridges,
	string BitcoinRpcCredentialString,
	string BitcoinRpcUri,
	bool RunBitcoinNode,
	string BitcoinNodeDataDir,
	bool JsonRpcServerEnabled,
	string JsonRpcUser,
	string JsonRpcPassword,
	ValueList<string> JsonRpcServerPrefixes,
	string CoordinatorIdentifier,
	decimal MaxCoinJoinMiningFeeRate,
	decimal DustForfeitLimit,
	int AbsoluteMinInputCount,
	int MaxDaysInMempool,
	int ConfigVersion
	)
{
	public string GetConfigFileName() =>
		Network switch
		{
			_ when Network == Network.Main => "Config.json",
			_ when Network == Network.RegTest => "Config.RegTest.json",
			_ when Network == Bitcoin.Instance.Signet => "Config.Signet.json",
			_ => throw new NotSupportedException("Unsupported network")
		};
}
