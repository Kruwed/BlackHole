namespace BlackHole.Wallets;

/// <summary>
/// Height of the best block of the Bitcoin full node the wallet is connected to.
/// </summary>
/// <remarks>Class is thread-safe.</remarks>
public class ChainTip
{
	private long _height;

	/// <summary>Zero if the full node was not reached yet.</summary>
	public uint Height => (uint)Interlocked.Read(ref _height);

	public bool IsKnown => Height > 0;

	public void Set(uint height) => Interlocked.Exchange(ref _height, height);
}
