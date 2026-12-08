namespace BlackHole.WabiSabi.Client;

public class InternalDestinationProvider : IDestinationProvider
{
	public InternalDestinationProvider(KeyManager keyManager)
	{
		_keyManager = keyManager;
	}

	private readonly KeyManager _keyManager;

	/// <summary>
	/// Returns addresses that were never handed out before. They are reserved before they are returned,
	/// so an address is never registered in more than one coinjoin round, no matter how the round ends.
	/// </summary>
	public IEnumerable<IDestination> GetNextDestinations(int count) =>
		_keyManager.GetNextCoinJoinKeys(count).Select(x => x.GetAddress(_keyManager.GetNetwork())).ToArray();

	public void TrySetScriptStates(KeyState state, IEnumerable<Script> scripts)
	{
		foreach (var hdPubKey in _keyManager.GetKeys(key => scripts.Any(key.ContainsScript)))
		{
			_keyManager.SetKeyState(state, hdPubKey);
		}

		_keyManager.ToFile();
	}

	public ImmutableHashSet<ScriptType> SupportedScriptTypes { get; } = [ScriptType.Taproot];
}
