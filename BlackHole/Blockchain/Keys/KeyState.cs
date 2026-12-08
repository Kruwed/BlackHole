namespace BlackHole.Blockchain.Keys;

public enum KeyState
{
	/// <summary>The key was never handed out.</summary>
	Clean,

	/// <summary>The key was handed out (receive address or coinjoin output registration) and it is never handed out again.</summary>
	Locked,

	/// <summary>The key was seen in a transaction.</summary>
	Used,

	/// <summary>The key was skipped after a wallet recovery and it is never handed out.</summary>
	Skipped
}
