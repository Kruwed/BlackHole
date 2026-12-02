using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WalletWasabi.Fluent.Models.Wallets.Market;
using WalletWasabi.JoinMarket.OrderBook;
using WalletWasabi.Logging;

namespace WalletWasabi.Fluent.ViewModels.Wallets.Market;

/// <summary>
/// The maker's side of the market, which is the main screen of the Maker tab of the Coinjoin dialog: the coins of the
/// wallet on the left, and on the right the form that offers the picked ones to takers, with a card for every offer
/// that is posted.
/// </summary>
/// <remarks>
/// Above the form there are two buttons, "Generate AP" and "Generate sats". They hold their place: what they do is
/// still to be designed, and until then they cannot be pressed. A fidelity bond is not locked here: that is done on the
/// page that "Create a Bond" of the settings opens, see <see cref="BondScreenViewModel"/>.
/// </remarks>
public partial class MakerScreenViewModel : MakerCoinListViewModel
{
	public const string GenerateApLabel = "Generate AP";
	public const string GenerateSatsLabel = "Generate sats";

	/// <summary>What the two buttons above the form say while they cannot be pressed.</summary>
	public const string GenerateHint = "Not available yet.";

	private static readonly string[] OfferProperties =
	[
		nameof(OfferButtonText), nameof(OfferError), nameof(HasOfferError),
		nameof(OfferAmount), nameof(OfferFeeRate), nameof(OfferSellRate), nameof(OfferBuyRate), nameof(IsSellRateEnabled), nameof(SellRateNote)
	];

	[AutoNotify(SetterModifier = AccessModifier.Private)] private IReadOnlyList<OfferCardViewModel> _offers = [];

	public MakerScreenViewModel(IMarket market) : base(market, MakerForm.Offers)
	{
		var notBusy = this.WhenAnyValue(x => x.IsBusy).Select(isBusy => !isBusy);

		PostOfferCommand = ReactiveCommand.CreateFromTask(PostOfferAsync, notBusy);
		CancelOfferCommand = ReactiveCommand.CreateFromTask<int>(CancelOfferAsync, notBusy);

		Refresh();
	}

	public ICommand PostOfferCommand { get; }

	/// <summary>Takes an offer back, by its number.</summary>
	public ICommand CancelOfferCommand { get; }

	/// <summary>Whether the two buttons above the form can be pressed. They cannot: what they do is not designed yet.</summary>
	public bool CanGenerate => false;

	/// <summary>"Offer 4.3 AP".</summary>
	public string OfferButtonText => $"Offer {View.OfferPoints} AP";

	public string? OfferError => State.OfferError;

	public bool HasOfferError => State.OfferError is not null;

	public string OfferAmount
	{
		get => View.OfferAmount;
		set => Type(State with { OfferAmount = MakerDesk.CleanNumber(value, 8), OfferError = null }, View.OfferAmount, value);
	}

	public string OfferFeeRate
	{
		get => State.OfferFeeRate;
		set => Type(State with { OfferFeeRate = MakerDesk.CleanNumber(value), OfferError = null }, State.OfferFeeRate, value);
	}

	/// <summary>
	/// The sell rate of the offer. An offer of coins without anonymity points has none to sell: it lists 0, and the box
	/// cannot be typed into until a coin with points is picked.
	/// </summary>
	public string OfferSellRate
	{
		get => View.OfferSellRate;
		set
		{
			if (!View.IsSellRateFixed)
			{
				Type(State with { OfferSellRate = MakerDesk.CleanNumber(value, 1), OfferError = null }, State.OfferSellRate, value);
			}
		}
	}

	/// <summary>Whether the sell rate is the maker's to set: the picked coins have anonymity points to sell.</summary>
	public bool IsSellRateEnabled => !View.IsSellRateFixed;

	/// <summary>Why the sell rate cannot be set, while it cannot.</summary>
	public string? SellRateNote => View.IsSellRateFixed ? "The picked coins have no anonymity points to sell, so the offer lists a sell rate of 0." : null;

	public string OfferBuyRate
	{
		get => State.OfferBuyRate;
		set => Type(State with { OfferBuyRate = MakerDesk.CleanNumber(value, 1), OfferError = null }, State.OfferBuyRate, value);
	}

	protected override IReadOnlyList<string> FormProperties => OfferProperties;

	/// <summary>Posts the offer of the form, if the form is complete. Otherwise the form says what is missing.</summary>
	public async Task PostOfferAsync()
	{
		var (draft, state) = Desk.ValidateOffer(State);
		Apply(state);

		if (draft is null)
		{
			return;
		}

		IsBusy = true;

		try
		{
			// The offer is not called back when the screen is left meanwhile: what reached a relay is on the market.
			if (await Market.PostOfferAsync(draft, CancellationToken.None) is { } error)
			{
				Apply(State with { OfferError = error });
				return;
			}

			RenewDesk();
			Apply(Desk.AfterOfferPosted(State));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
			Apply(State with { OfferError = ex.Message });
		}
		finally
		{
			IsBusy = false;
		}
	}

	public async Task CancelOfferAsync(int id)
	{
		IsBusy = true;

		try
		{
			await Market.CancelOfferAsync(id, CancellationToken.None);

			RenewDesk();
			Apply(Desk.AfterOfferCancelled(State));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
			Apply(State with { OfferError = ex.Message });
		}
		finally
		{
			IsBusy = false;
		}
	}

	protected override void RefreshForm()
	{
		Offers = [.. Market.Offers.Select(offer => new OfferCardViewModel(offer, CancelOfferCommand))];
	}
}
