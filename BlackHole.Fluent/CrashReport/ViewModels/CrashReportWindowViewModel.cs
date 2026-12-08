using ReactiveUI;
using System.Windows.Input;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.ViewModels;
using BlackHole.Models;
using BlackHole.Helpers;

namespace BlackHole.Fluent.CrashReport.ViewModels;

public class CrashReportWindowViewModel : ViewModelBase
{
	public CrashReportWindowViewModel(UiContext uiContext, SerializableException serializedException) : base(uiContext)
	{
		SerializedException = serializedException;
		CancelCommand = ReactiveCommand.Create(() => AppLifetimeHelper.Shutdown(withShutdownPrevention: false, restart: true));
		NextCommand = ReactiveCommand.Create(() => AppLifetimeHelper.Shutdown(withShutdownPrevention: false, restart: false));

		CopyTraceCommand = ReactiveCommand.CreateFromTask(async () => await ApplicationHelper.SetTextAsync(Trace));
	}

	public SerializableException SerializedException { get; }

	public ICommand NextCommand { get; }

	public ICommand CancelCommand { get; }

	public ICommand CopyTraceCommand { get; }

	public string Caption => $"A problem has occurred and Black Hole is unable to continue.";

	public string Trace => SerializedException.ToString();

	public string Title => "Black Hole has crashed";
}
