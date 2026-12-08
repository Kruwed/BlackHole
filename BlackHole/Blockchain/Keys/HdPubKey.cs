using BlackHole.Bases;

namespace BlackHole.Blockchain.Keys;

public class HdPubKey : NotifyPropertyChangedBase, IEquatable<HdPubKey>
{
	private readonly Lazy<Script> _p2Taproot;

	public HdPubKey(PubKey pubKey, KeyPath fullKeyPath, KeyState keyState)
	{
		PubKey = pubKey;
		FullKeyPath = fullKeyPath;
		KeyState = keyState;

		_p2Taproot = new Lazy<Script>(() => PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86), isThreadSafe: true);

		Index = (int)FullKeyPath.Indexes[4];
		IsInternal = (int)FullKeyPath.Indexes[3] == 1;
	}

	public PubKey PubKey { get; }

	public KeyPath FullKeyPath { get; }

	public KeyState KeyState { get; private set; }

	public Script P2Taproot => _p2Taproot.Value;

	public int Index { get; }
	public bool IsInternal { get; }

	public void SetKeyState(KeyState state, KeyManager? kmToFile = null)
	{
		if (KeyState == state)
		{
			return;
		}

		KeyState = state;

		kmToFile?.ToFile();
	}

	public bool ContainsScript(Script scriptPubKey) => P2Taproot == scriptPubKey;

	#region Equality

	public override bool Equals(object? obj) => Equals(obj as HdPubKey);

	public bool Equals(HdPubKey? other) => this == other;

	public override int GetHashCode() => PubKey.GetHashCode();

	public static bool operator ==(HdPubKey? x, HdPubKey? y) => x?.PubKey == y?.PubKey;

	public static bool operator !=(HdPubKey? x, HdPubKey? y) => !(x == y);

	#endregion Equality
}
