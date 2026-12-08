using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Login;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Wallets;

namespace BlackHole.Fluent.ViewModels.Wallets;

[AppLifetime]
public partial class WalletPageViewModel : ViewModelBase, IDisposable
{
	private readonly CompositeDisposable _disposables = new();

	[AutoNotify] private bool _isLoggedIn;
	[AutoNotify] private bool _isSelected;
	[AutoNotify] private bool _isLoading;
	[AutoNotify] private string? _iconName;
	[AutoNotify] private string? _iconNameFocused;
	[AutoNotify] private WalletViewModel? _walletViewModel;
	[AutoNotify] private RoutableViewModel? _currentPage;
	[AutoNotify] private string? _title;

	public WalletPageViewModel(UiContext uiContext, IWalletModel walletModel) : base(uiContext)
	{
		WalletModel = walletModel;

		// TODO: Finish partial refactor
		// Wallet property must be removed
		Wallet = UiContext.Services.GetWalletByName(walletModel.Name);

		// Show Login Page when wallet is not logged in
		this.WhenAnyValue(x => x.IsLoggedIn)
			.Where(x => !x)
			.Do(_ => ShowLogin())
			.Subscribe()
			.DisposeWith(_disposables);

		// Show Loading page when wallet is logged in
		this.WhenAnyValue(x => x.IsLoggedIn)
			.Where(x => x)
			.Do(_ => ShowWalletLoading())
			.Subscribe()
			.DisposeWith(_disposables);

		// Show main Wallet UI when wallet load is completed
		this.WhenAnyObservable(x => x.WalletModel.Loader.LoadCompleted)
			.Do(_ => ShowWallet())
			.Subscribe()
			.DisposeWith(_disposables);

		this.WhenAnyValue(x => x.WalletModel.Auth.IsLoggedIn)
			.BindTo(this, x => x.IsLoggedIn)
			.DisposeWith(_disposables);

		// Navigate to current page when IsSelected and CurrentPage change
		this.WhenAnyValue(x => x.IsSelected, x => x.CurrentPage)
			.Where(t => t.Item1)
			.Select(t => t.Item2)
			.WhereNotNull()
			.Do(x => UiContext.Navigate().To(x, NavigationTarget.HomeScreen, NavigationMode.Clear))
			.Subscribe()
			.DisposeWith(_disposables);

		this.WhenAnyValue(x => x.WalletModel.Name)
			.BindTo(this, x => x.Title)
			.DisposeWith(_disposables);

		this.WhenAnyValue(x => x.IsSelected)
			.Do(value => WalletModel.IsSelected = value)
			.Subscribe();

		SetIcon();
	}

	public IWalletModel WalletModel { get; }

	public Wallet Wallet { get; }

	private void ShowLogin()
	{
		CurrentPage = new LoginViewModel(UiContext, WalletModel);
	}

	private void ShowWalletLoading()
	{
		CurrentPage = new LoadingViewModel(UiContext, WalletModel);
		IsLoading = true;
	}

	private void ShowWallet()
	{
		WalletViewModel = new WalletViewModel(UiContext, WalletModel, Wallet);

		// Pass IsSelected down to WalletViewModel.IsSelected
		this.WhenAnyValue(x => x.IsSelected)
			.BindTo(WalletViewModel, x => x.IsSelected)
			.DisposeWith(_disposables);

		CurrentPage = WalletViewModel;
		IsLoading = false;
	}

	public void Dispose() => _disposables.Dispose();

	private void SetIcon()
	{
		const string baseResourceName = "wallet_24";

		IconName = $"nav_{baseResourceName}_regular";
		IconNameFocused = $"nav_{baseResourceName}_filled";
	}
}
