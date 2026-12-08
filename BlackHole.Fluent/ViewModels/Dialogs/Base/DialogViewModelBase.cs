using BlackHole.Fluent.ViewModels.Navigation;

namespace BlackHole.Fluent.ViewModels.Dialogs.Base;

/// <summary>
/// CommonBase class.
/// </summary>
public abstract partial class DialogViewModelBase(UiContext uiContext) : RoutableViewModel(uiContext)
{
	[AutoNotify] private bool _isDialogOpen;
}
