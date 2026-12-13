using System.IO;
using System.Net;
using NBitcoin;
using NBitcoin.RPC;

namespace BlackHole.BitcoinNode;

/// <summary>
/// Settings of the Bitcoin Core node that is shipped with Black Hole.
/// </summary>
/// <remarks>
/// The settings are not configurable on purpose. The node:
/// <list type="bullet">
/// <item>connects to peers and accepts connections through Tor only,</item>
/// <item>is not pruned,</item>
/// <item>builds compact block filters and every other index,</item>
/// <item>broadcasts transactions with the private broadcast feature.</item>
/// </list>
/// </remarks>
public record BitcoinNodeSettings
{
	public BitcoinNodeSettings(Network network, string dataDir, EndPoint torSocksEndPoint, EndPoint torControlEndPoint)
	{
		Network = network;
		DataDir = dataDir;
		TorSocksEndPoint = torSocksEndPoint;
		TorControlEndPoint = torControlEndPoint;

		// Ports that do not collide with a Bitcoin node the user may already run on this computer.
		(RpcPort, P2pPort) = network switch
		{
			_ when network == Network.Main => (37132, 37133),
			_ when network == Bitcoin.Instance.Signet => (37134, 37135),
			_ when network == Network.RegTest => (37136, 37137),
			_ => throw new NotSupportedException($"Network '{network}' is not supported.")
		};
	}

	public Network Network { get; }

	/// <summary>Folder of the blocks, the chain state and the indexes.</summary>
	public string DataDir { get; }

	/// <summary>SOCKS5 endpoint of Tor. Every connection of the node goes through it.</summary>
	public EndPoint TorSocksEndPoint { get; }

	/// <summary>Control endpoint of Tor. The node uses it to publish its onion service.</summary>
	public EndPoint TorControlEndPoint { get; }

	public int RpcPort { get; }

	/// <summary>Local port that receives the connections of the onion service of the node.</summary>
	public int P2pPort { get; }

	public Uri RpcUri => new($"http://127.0.0.1:{RpcPort}");

	/// <summary>The node writes the credentials of its RPC interface into this file on every start.</summary>
	public string RpcCookieFilePath => Path.Combine(DataDir, "rpc.cookie");

	public RPCCredentialString RpcCredentials => RPCCredentialString.Parse($"cookiefile={RpcCookieFilePath}");

	private string ChainName =>
		Network == Network.Main ? "main"
		: Network == Network.RegTest ? "regtest"
		: "signet";

	public IReadOnlyList<string> GetArguments() =>
	[
		$"-chain={ChainName}",
		$"-datadir={DataDir}",
		"-printtoconsole=0",

		// Only Black Hole talks to the RPC interface.
		"-server=1",
		"-rpcbind=127.0.0.1",
		"-rpcallowip=127.0.0.1",
		$"-rpcport={RpcPort}",
		$"-rpccookiefile={RpcCookieFilePath}",
		"-disablewallet=1",

		// Full archival node with every index.
		"-prune=0",
		"-txindex=1",
		"-blockfilterindex=basic",
		"-coinstatsindex=1",
		"-txospenderindex=1",

		// Tor only: outbound connections go to onion peers through the Tor proxy,
		// and inbound connections are accepted on the onion service only.
		"-onlynet=onion",
		$"-proxy={TorSocksEndPoint}",
		"-listen=1",
		"-listenonion=1",
		$"-torcontrol={TorControlEndPoint}",
		$"-bind=127.0.0.1:{P2pPort}=onion",
		"-discover=0",
		"-dnsseed=0",
		"-dns=0",
		"-natpmp=0",

		// Compact block filters are built for the node's own use. Bloom filters (BIP37) are never served.
		"-peerbloomfilters=0",

		// Transactions are sent over short-lived Tor connections and never announced from the node itself.
		"-privatebroadcast=1",
	];
}
