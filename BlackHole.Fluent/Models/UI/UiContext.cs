using System.Threading.Tasks;
using BlackHole.Fluent.Models.ClientConfig;
using BlackHole.Fluent.Models.FileSystem;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Helpers;

namespace BlackHole.Fluent.Models.UI;

public class UiContext
{
	private INavigate? _navigate;

	public UiContext(
		IServices services,
		QrCodeGenerator qrCodeGenerator,
		QrCodeReader qrCodeReader,
		UiClipboard clipboard,
		WalletRepository walletRepository,
		CoinjoinModel coinJoinModel,
		FileSystemModel fileSystem,
		ClientConfigModel config,
		ApplicationSettings applicationSettings,
		HealthMonitor healthMonitor)
	{
		Services = services ?? throw new ArgumentNullException(nameof(services));
		QrCodeGenerator = qrCodeGenerator ?? throw new ArgumentNullException(nameof(qrCodeGenerator));
		QrCodeReader = qrCodeReader ?? throw new ArgumentNullException(nameof(qrCodeReader));
		Clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
		WalletRepository = walletRepository ?? throw new ArgumentNullException(nameof(walletRepository));
		CoinjoinModel = coinJoinModel ?? throw new ArgumentNullException(nameof(coinJoinModel));
		FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
		Config = config ?? throw new ArgumentNullException(nameof(config));
		ApplicationSettings = applicationSettings ?? throw new ArgumentNullException(nameof(applicationSettings));
		HealthMonitor = healthMonitor ?? throw new ArgumentNullException(nameof(healthMonitor));
	}

	public IServices Services { get; }
	public UiClipboard Clipboard { get; }
	public QrCodeGenerator QrCodeGenerator { get; }
	public WalletRepository WalletRepository { get; }
	public CoinjoinModel CoinjoinModel { get; }
	public QrCodeReader QrCodeReader { get; }
	public FileSystemModel FileSystem { get; }
	public ClientConfigModel Config { get; }
	public ApplicationSettings ApplicationSettings { get; }
	public HealthMonitor HealthMonitor { get; }
	public MainViewModel? MainViewModel { get; private set; }

	public void RegisterNavigation(INavigate navigate)
	{
		_navigate ??= navigate;
	}

	public INavigate Navigate()
	{
		return _navigate ?? throw new InvalidOperationException($"{GetType().Name} {nameof(Navigate)} hasn't been initialized.");
	}

	public INavigationStack<RoutableViewModel> Navigate(NavigationTarget target)
	{
		return _navigate?.Navigate(target)
			?? throw new InvalidOperationException($"{GetType().Name} {nameof(Navigate)} hasn't been initialized.");
	}

	public void SetMainViewModel(MainViewModel viewModel)
	{
		MainViewModel ??= viewModel;
	}
}
