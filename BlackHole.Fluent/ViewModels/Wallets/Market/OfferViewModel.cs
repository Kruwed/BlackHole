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
			OfferKind.Entry => "Entry: a coin without a match. The maker pays the mining fee of its input at its own fee rate and takes up to 2 outputs that the taker makes.",
			OfferKind.Exit => "Exit: a matched coin that leaves as a payment and its change. The value is the larger of the two. Both need a match. The maker pays the mining fee of the two outputs at its own fee rate.",
			OfferKind.Clone => "Clone: a matched coin that comes back as one output of its amount, which needs a match. The taker pays the mining fees.",
			OfferKind.Merge => "Merge: two matched coins that become one output. The value is the larger of the two coins. The taker pays the mining fees.",
			_ => "Split: a matched coin. The maker takes up to 2 outputs that the taker makes. The taker pays the mining fees, and 57.5 vB at the maker's fee rate if one of two outputs has no match."
		};
		Maker = isOwn ? "This wallet" : $"{offer.MakerId[..8]}…";
		Value = new Amount(offer.Value);
		BuyRate = $"{CoinjoinMessages.RateToString(offer.BuyRate)} vB";
		SellRate = Settlement.HasSellRate(offer.Kind) ? $"{CoinjoinMessages.RateToString(offer.SellRate)} vB" : "–";
		FeeRate = $"{offer.FeeRate.SatoshiPerByte.ToString(CultureInfo.InvariantCulture)} sat/vB";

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

	/// <summary>What the maker pays for the first point a coin gains, in virtual bytes of mining fee at the fee rate of the offer.</summary>
	public string BuyRate { get; }

	/// <summary>What the maker asks for the first point of a coin that loses points, in virtual bytes of mining fee at the fee rate of the offer.</summary>
	public string SellRate { get; }

	/// <summary>The mining fee rate of the offer: the lowest that a coinjoin with this maker pays.</summary>
	public string FeeRate { get; }

	public string Age { get; }
}
