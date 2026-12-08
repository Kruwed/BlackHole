using System.Windows.Input;
using BlackHole.Fluent.ViewModels.Navigation;

namespace BlackHole.Fluent.ViewModels;

public abstract class TriggerCommandViewModel(UiContext uiContext) : RoutableViewModel(uiContext)
{
	public abstract ICommand TargetCommand { get; }
}
