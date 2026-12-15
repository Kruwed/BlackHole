using System.Globalization;
using ReactiveUI;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.JoinMarket;

namespace BlackHole.Fluent.ViewModels.Wallets.Market;

/// <summary>One line of the order book: an offer of a maker.</summary>
public partial class OfferViewModel : ReactiveObject
{
	/// <summary>The owner of the wallet wants this offer in the coinjoin it makes as a taker.</summary>
	[AutoNotify] private bool _isChecked;

	public OfferViewModel(MakerOffer offer, bool isOwn, DateTimeOffset now)
	{
		Offer = offer;
		IsOwn = isOwn;
		Kind = offer.Kind.ToString();
		KindToolTip = offer.Kind switch
		{
			OfferKind.Entry => "Entry: a coin without a match. The maker pays the mining fee of its input and takes up to 2 outputs that the taker makes.",
			OfferKind.Exit => "Exit: a matched coin that leaves as a payment and its change. The value is the larger of the two. The maker pays the mining fee of one output.",
			OfferKind.Merge => "Merge: two matched coins that become one output of this value. The taker pays the mining fees.",
			_ => "Split: a matched coin. The maker takes up to 2 outputs that the taker makes. The taker pays the mining fees."
		};
		Maker = isOwn ? "This wallet" : $"{offer.MakerId[..8]}…";
		Value = new Amount(offer.Value);
		BuyRate = $"{offer.BuyRate.Satoshi:N0} sats";
		SellRate = Settlement.HasSellRate(offer.Kind) ? $"{offer.SellRate.Satoshi:N0} sats" : "–";
		FeeRate = offer.MaxFeeRate is { } max
			? $"{Text(offer.MinFeeRate)}–{Text(max)} sat/vB"
			: $"from {Text(offer.MinFeeRate)} sat/vB";

		var age = now - offer.CreatedAt;
		Age = age < TimeSpan.FromMinutes(1) ? "just now" : $"{TextHelpers.TimeSpanToFriendlyString(TimeSpan.FromMinutes(Math.Floor(age.TotalMinutes)))} ago";
	}

	public MakerOffer Offer { get; }

	/// <summary>The offer was listed by this wallet.</summary>
	public bool IsOwn { get; }

	/// <summary>An offer of another maker can be taken.</summary>
	public bool CanBeTaken => !IsOwn;

	public string Kind { get; }

	public string KindToolTip { get; }

	public string Maker { get; }

	/// <summary>What the offer is for: the coin of the maker, or the output it wants.</summary>
	public Amount Value { get; }

	/// <summary>What the maker pays for a point it gains.</summary>
	public string BuyRate { get; }

	/// <summary>What the maker asks for a point it loses.</summary>
	public string SellRate { get; }

	/// <summary>The mining fee rates of the coinjoins the maker joins with the offer.</summary>
	public string FeeRate { get; }

	public string Age { get; }

	private static string Text(decimal feeRate) => feeRate.ToString(CultureInfo.InvariantCulture);
}
