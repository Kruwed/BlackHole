namespace BlackHole.Fluent.Providers;

public interface ICanShutdownProvider
{
	bool CanShutdown(bool restart, out bool isShutdownEnforced);
}
