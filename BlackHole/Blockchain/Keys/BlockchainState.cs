using NBitcoin;

namespace BlackHole.Blockchain.Keys;

public class BlockchainState
{
	public BlockchainState(Network? network = null, ChainHeight? height = null, ChainHeight? birthHeight = null)
	{
		Network = network ?? Network.Main;
		Height = height ?? ChainHeight.Genesis;
		BirthHeight = birthHeight;
	}

	public Network Network { get; }

	private ChainHeight _height = ChainHeight.Genesis;

	/// <summary>Height of the last processed block.</summary>
	/// <remarks>Never precedes the first block that can contain a transaction of the wallet.</remarks>
	public ChainHeight Height
	{
		get => _height;
		set => _height = ChainHeight.Max(value, KeyManager.GetEarliestHeight(Network));
	}

	/// <summary>Height of the blockchain when the wallet was created, <c>null</c> if it is not known yet.</summary>
	public ChainHeight? BirthHeight { get; set; }
}
