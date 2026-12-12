using System.Linq;
using System.Net;
using NBitcoin;
using BlackHole.BitcoinNode;
using Xunit;

namespace BlackHole.Tests.UnitTests.BitcoinNode;

public class BitcoinNodeSettingsTests
{
	private static BitcoinNodeSettings CreateSettings(Network network) =>
		new(network, "/data/BitcoinNode", new IPEndPoint(IPAddress.Loopback, 37150), new IPEndPoint(IPAddress.Loopback, 37151));

	[Fact]
	public void NodeIsReachableThroughTorOnly()
	{
		var arguments = CreateSettings(Network.Main).GetArguments();

		// Outbound connections go to onion peers through the Tor proxy.
		Assert.Contains("-onlynet=onion", arguments);
		Assert.Contains("-proxy=127.0.0.1:37150", arguments);
		Assert.DoesNotContain(arguments, x => x.StartsWith("-onlynet=") && x != "-onlynet=onion");

		// Inbound connections are accepted on the onion service only: the single bind is a local one that is tagged as onion.
		Assert.Contains("-listenonion=1", arguments);
		Assert.Contains("-torcontrol=127.0.0.1:37151", arguments);
		Assert.Equal("-bind=127.0.0.1:37133=onion", Assert.Single(arguments, x => x.StartsWith("-bind=")));
		Assert.DoesNotContain(arguments, x => x.StartsWith("-whitebind=") || x.StartsWith("-externalip="));

		// Nothing reveals or looks up clearnet addresses.
		Assert.Contains("-discover=0", arguments);
		Assert.Contains("-dnsseed=0", arguments);
		Assert.Contains("-dns=0", arguments);
		Assert.Contains("-natpmp=0", arguments);
	}

	[Fact]
	public void NodeIsArchivalAndFullyIndexed()
	{
		var arguments = CreateSettings(Network.Main).GetArguments();

		Assert.Contains("-prune=0", arguments);
		Assert.Contains("-blockfilterindex=basic", arguments);
		Assert.Contains("-txindex=1", arguments);
		Assert.Contains("-coinstatsindex=1", arguments);
		Assert.Contains("-txospenderindex=1", arguments);

		// Compact block filters are not bloom filters: those are never served.
		Assert.Contains("-peerbloomfilters=0", arguments);
	}

	[Fact]
	public void NodeAlwaysBroadcastsPrivately()
	{
		foreach (var network in new[] { Network.Main, Bitcoin.Instance.Signet, Network.RegTest })
		{
			Assert.Contains("-privatebroadcast=1", CreateSettings(network).GetArguments());
		}
	}

	[Fact]
	public void RpcInterfaceIsLocalAndUsesCookieFile()
	{
		var settings = CreateSettings(Network.Main);
		var arguments = settings.GetArguments();

		Assert.Contains("-rpcbind=127.0.0.1", arguments);
		Assert.Contains("-rpcallowip=127.0.0.1", arguments);
		Assert.Contains("-rpcport=37132", arguments);
		Assert.Contains("-rpccookiefile=/data/BitcoinNode/rpc.cookie", arguments);
		Assert.Equal("/data/BitcoinNode/rpc.cookie", settings.RpcCredentials.CookieFile);
		Assert.DoesNotContain(arguments, x => x.StartsWith("-rpcuser=") || x.StartsWith("-rpcpassword="));
	}

	[Fact]
	public void EveryNetworkHasItsOwnPortsAndChain()
	{
		var networks = new[] { Network.Main, Bitcoin.Instance.Signet, Network.RegTest };
		var settings = networks.Select(CreateSettings).ToArray();

		Assert.Equal(6, settings.SelectMany(x => new[] { x.RpcPort, x.P2pPort }).Distinct().Count());
		Assert.Contains("-chain=main", settings[0].GetArguments());
		Assert.Contains("-chain=signet", settings[1].GetArguments());
		Assert.Contains("-chain=regtest", settings[2].GetArguments());
	}
}
