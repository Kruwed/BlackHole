using System.Collections.Generic;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.ViewModels.Navigation;

namespace BlackHole.Fluent.ViewModels.Settings;

[AppLifetime]
[NavigationMetaData(Title = "Connections")]
public partial class ConnectionsSettingsTabViewModel : RoutableViewModel
{
	public ConnectionsSettingsTabViewModel(UiContext uiContext, ApplicationSettings settings) : base(uiContext)
	{
		Settings = settings;	}

	public bool IsReadOnly => Settings.IsOverridden;

	public ApplicationSettings Settings { get; }

	public IReadOnlyList<TorMode> TorModes =>
		Enum.GetValues<TorMode>();
}
