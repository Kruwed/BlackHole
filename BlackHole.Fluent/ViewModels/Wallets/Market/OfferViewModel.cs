using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.JoinMarket;

namespace BlackHole.Fluent.ViewModels.Wallets.Market;

/// <summary>One line of the order book.</summary>
public class OfferViewModel
{
	public OfferViewModel(MakerOffer offer, bool isOwn, DateTimeOffset now)
	{
		Offer = offer;
		IsOwn = isOwn;
		Maker = isOwn ? "This wallet" : $"{offer.MakerId[..8]}…";
		MaxAmount = new Amount(offer.MaxAmount);
		BuyRate = $"{offer.BuyRate.Satoshi:N0} sats";
		SellRate = $"{offer.SellRate.Satoshi:N0} sats";
		MinFeeRate = $"{offer.MinFeeRate.ToString(System.Globalization.CultureInfo.InvariantCulture)} sat/vB";

		var age = now - offer.CreatedAt;
		Age = age < TimeSpan.FromMinutes(1) ? "just now" : $"{TextHelpers.TimeSpanToFriendlyString(TimeSpan.FromMinutes(Math.Floor(age.TotalMinutes)))} ago";
	}

	public MakerOffer Offer { get; }

	/// <summary>The offer was listed by this wallet.</summary>
	public bool IsOwn { get; }

	public string Maker { get; }

	/// <summary>The most the maker can bring into a coinjoin.</summary>
	public Amount MaxAmount { get; }

	/// <summary>What the maker pays for a point it gains.</summary>
	public string BuyRate { get; }

	/// <summary>What the maker asks for a point it loses.</summary>
	public string SellRate { get; }

	/// <summary>The lowest mining fee rate of a coinjoin the maker joins.</summary>
	public string MinFeeRate { get; }

	public string Age { get; }
}
