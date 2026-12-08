using NBitcoin;

namespace BlackHole.Blockchain.Keys;

public record HdPubKeyInfo(HdPubKey HdPubKey)
{
	public Script ScriptPubKey { get; } = HdPubKey.P2Taproot;
}
