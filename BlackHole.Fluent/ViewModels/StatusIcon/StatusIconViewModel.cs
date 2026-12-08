using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Wallets;

namespace BlackHole.Fluent.ViewModels.StatusIcon;

[AppLifetime]
public partial class StatusIconViewModel : ViewModelBase
{
	public StatusIconViewModel(UiContext uiContext) : base(uiContext)
	{
		HealthMonitor = uiContext.HealthMonitor;
	}

	public HealthMonitor HealthMonitor { get; }

	public string BitcoinCoreName => "Bitcoin Node";

	public bool IsTorDisabled => HealthMonitor.TorStatus == BlackHole.Models.TorStatus.TurnedOff;
}
