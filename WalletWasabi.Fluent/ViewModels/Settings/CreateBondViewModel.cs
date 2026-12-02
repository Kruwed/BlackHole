using System.Reactive.Disposables;
using WalletWasabi.Fluent.ViewModels.Navigation;
using WalletWasabi.Fluent.ViewModels.Wallets.Market;

namespace WalletWasabi.Fluent.ViewModels.Settings;

/// <summary>
/// The page that "Create a Bond" of the settings opens: coins of the wallet are locked in a fidelity bond here, and
/// nowhere else. While the wallet has a bond, the page tells about it, and pays it back once it has unlocked.
/// </summary>
/// <remarks>
/// What the page shows belongs to the wallet and lasts as long as the wallet is open, see <see cref="BondScreenViewModel"/>:
/// what was ticked and typed is still there when the page is opened again.
/// </remarks>
[NavigationMetaData(Title = PageTitle)]
public partial class CreateBondViewModel : RoutableViewModel
{
	public const string PageTitle = MarketViewModel.BondTitle;

	public const string PageCaption = "Tick the coins to lock in the list. Only coins with at least one anonymity point can be locked.";

	/// <summary>How wide and how high the dialog may get while it shows this page: the list of the coins and the form beside it.</summary>
	public const double PageMaxWidth = 1300;

	public const double PageMaxHeight = 900;

	private readonly MarketViewModel _market;

	public CreateBondViewModel(UiContext uiContext, MarketViewModel market) : base(uiContext)
	{
		_market = market;

		EnableBack = true;
		SetupCancel(enableCancel: false, enableCancelOnEscape: false, enableCancelOnPressed: false);
	}

	/// <summary>The list of the coins, and the form of the bond or the bond itself.</summary>
	public BondScreenViewModel Bond => _market.Bond;

	public string Caption => PageCaption;

	public override double DialogMaxWidth => PageMaxWidth;

	public override double DialogMaxHeight => PageMaxHeight;

	protected override void OnNavigatedTo(bool isInHistory, CompositeDisposable disposables)
	{
		base.OnNavigatedTo(isInHistory, disposables);

		// The screen follows the wallet, and the book is read, while the page is in sight.
		_market.ActivateBond(disposables);
	}
}
