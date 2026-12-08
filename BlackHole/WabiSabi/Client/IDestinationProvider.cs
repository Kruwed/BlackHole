namespace BlackHole.WabiSabi.Client;

public interface IDestinationProvider
{
	ImmutableHashSet<ScriptType> SupportedScriptTypes { get; }

	/// <summary>Returns destinations that were never returned before.</summary>
	IEnumerable<IDestination> GetNextDestinations(int count);

	public void TrySetScriptStates(KeyState state, IEnumerable<Script> scripts);
}
