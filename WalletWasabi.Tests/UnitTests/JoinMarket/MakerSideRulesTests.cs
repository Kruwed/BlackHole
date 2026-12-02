using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using WalletWasabi.JoinMarket.OrderBook;
using WalletWasabi.JoinMarket.Sample;
using Xunit;

namespace WalletWasabi.Tests.UnitTests.JoinMarket;

/// <summary>
/// The maker's side of the market on the sample book and the sample wallet: which coins are picked, what a selection
/// is worth as an offer and what is told about a fidelity bond. The expected results were read off the prototype of
/// the design.
/// </summary>
public class MakerSideRulesTests
{
	public static TheoryData<int> OfferFigureCases => MarketVectors.CaseIndexes("maker", "offer-figures.json");

	private static MarketCoin[] SampleCoins => [.. SampleMarket.Coins.Select(coin => coin.ToMarketCoin())];

	/// <summary>What a hand-made selection of coins is worth as an offer: its points, its amount, and which rows are marked.</summary>
	[Theory]
	[MemberData(nameof(OfferFigureCases))]
	public void SelectionIsWorthTheOfferOfTheDesign(int index)
	{
		using var document = MarketVectors.Open("maker", "offer-figures.json");
		var testCase = document.RootElement.GetProperty("cases")[index];
		var (sortKey, ascending) = ReadSort(testCase.GetProperty("coinSort"));

		var figures = MakerCoins.GetOfferFigures(SampleCoins, ReadIds(testCase.GetProperty("selectedCoinIds")).ToHashSet(), sortKey, ascending);

		Assert.Equal(testCase.GetProperty("offerPointsShown").GetString(), figures.PointsText);
		Assert.Equal(testCase.GetProperty("offerAmountBtc").GetString(), figures.Amount > 0 ? MarketFormat.Btc(figures.Amount) : "");

		// A row takes the first mark that applies: no points, then a shared origin, then beyond the first three.
		var withoutPoints = figures.WithoutPoints;
		var sharedOrigin = figures.SharedOrigin.Except(withoutPoints).ToArray();
		var extra = figures.Extra.Except(withoutPoints).Except(sharedOrigin).ToArray();

		Assert.Equal(ReadIds(testCase.GetProperty("rowsYellowNoPoints")), withoutPoints.Order(StringComparer.Ordinal));
		Assert.Equal(ReadIds(testCase.GetProperty("rowsRedSharedOrigin")), sharedOrigin.Order(StringComparer.Ordinal));
		Assert.Equal(ReadIds(testCase.GetProperty("rowsOrangeBeyondThree")), extra.Order(StringComparer.Ordinal));
	}

	/// <summary>The size and the fee of the transaction that locks a bond, where a bond stands among the bonds of the sample book, and how a lock time is worded.</summary>
	[Fact]
	public void BondFiguresAreThoseOfTheDesign()
	{
		using var document = MarketVectors.Open("maker", "bond.json");

		var transactions = document.RootElement.GetProperty("bondTransaction").EnumerateArray().ToArray();
		Assert.Equal(5, transactions.Length);

		foreach (var testCase in transactions)
		{
			var estimate = BondFigures.EstimateTransaction(
				SampleMarket.ToSats(testCase.GetProperty("selectedTotalBtc").GetDecimal()),
				SampleMarket.ToSats(testCase.GetProperty("amountBtc").GetDecimal()),
				testCase.GetProperty("inputs").GetInt32(),
				testCase.GetProperty("feeRate").GetDecimal());

			Assert.Equal(testCase.GetProperty("changeOutput").GetBoolean(), estimate.HasChange);
			Assert.Equal(testCase.GetProperty("vbytes").GetInt32(), estimate.VirtualBytes);
			MarketVectors.AssertClose(testCase.GetProperty("feeSats").GetDecimal(), estimate.Fee, "The fee of the bonding transaction");
		}

		var standings = document.RootElement.GetProperty("standing").EnumerateArray().ToArray();
		Assert.Equal(6, standings.Length);

		foreach (var testCase in standings)
		{
			var standing = BondFigures.GetStanding(SampleMarket.ToSats(testCase.GetProperty("bondBtc").GetDecimal()), SampleMarket.Makers);

			Assert.Equal(testCase.GetProperty("rank").GetInt32(), standing.Rank);
			Assert.Equal(testCase.GetProperty("ranked").GetInt32(), standing.Ranked);
			Assert.Equal(testCase.GetProperty("top").GetInt32(), standing.TopPercent);
		}

		var durations = document.RootElement.GetProperty("durations").EnumerateArray().ToArray();
		Assert.Equal(11, durations.Length);

		foreach (var testCase in durations)
		{
			Assert.Equal(testCase.GetProperty("shown").GetString(), BondFigures.DescribeDuration(testCase.GetProperty("blocks").GetInt64()));
		}
	}

	/// <summary>An offer starts with the three largest private coins of different transactions. Coins that are in an offer already are passed over.</summary>
	[Fact]
	public void OfferStartsWithTheThreeLargestPrivateCoinsOfDifferentTransactions()
	{
		var coins = SampleCoins;

		// The two largest coins of the sample wallet come from the same transaction: only the larger one is taken.
		Assert.Equal(["13", "10", "2"], MakerCoins.GetDefaultOfferCoins(coins, new HashSet<string>(), CoinSortKey.Amount, ascending: false));

		// With those in an offer, the next three follow. Coin 9 shares its transaction with coin 2 and is free now.
		Assert.Equal(["1", "9", "3"], MakerCoins.GetDefaultOfferCoins(coins, new HashSet<string> { "13", "10", "2" }, CoinSortKey.Amount, ascending: false));

		// Sorted by points, the coins of the most points go first, the larger one of two with the same points.
		Assert.Equal(["10", "14", "8"], MakerCoins.GetDefaultOfferCoins(coins, new HashSet<string>(), CoinSortKey.Points, ascending: false));
	}

	/// <summary>
	/// A coin without anonymity points counts in an offer like any other: it is picked, it makes the amount, and it
	/// counts in the points of the offer with none. A bond takes private coins only.
	/// </summary>
	[Fact]
	public void CoinsWithoutPointsCountInAnOfferAndNotInABond()
	{
		MarketCoin[] coins =
		[
			new("none", "a", 500_000_000, 0),
			new("half", "b", 400_000_000, 0.5m),
			new("unknown", "c", 300_000_000, null),
			new("one", "d", 100_000_000, 1),
			new("many", "e", 50_000_000, 7.5m)
		];

		// The first three of the list, by amount or by points.
		Assert.Equal(["none", "half", "unknown"], MakerCoins.GetDefaultOfferCoins(coins, new HashSet<string>(), CoinSortKey.Amount, ascending: false));
		Assert.Equal(["many", "one", "half"], MakerCoins.GetDefaultOfferCoins(coins, new HashSet<string>(), CoinSortKey.Points, ascending: false));

		var figures = MakerCoins.GetOfferFigures(coins, coins.Select(coin => coin.Id).ToHashSet(), CoinSortKey.Amount, ascending: false);

		// The three largest make the amount: 5 + 4 + 3 BTC.
		Assert.Equal(1_200_000_000, figures.Amount);

		// A coin whose points are not known yet is taken as one without. Half a point is points.
		Assert.Equal(["none", "unknown"], figures.WithoutPoints);
		Assert.Equal(["one", "many"], figures.Extra);

		// No point on 5 BTC, half a point on 4 BTC, none on 3 BTC: 2 / 12.
		Assert.Equal("0.2", figures.PointsText);
		Assert.True(figures.HasPoints);

		// An offer of coins without points has none.
		var pointless = MakerCoins.GetOfferFigures(coins, new HashSet<string> { "none", "unknown" }, CoinSortKey.Amount, ascending: false);
		Assert.Equal(0m, pointless.Points);
		Assert.False(pointless.HasPoints);
		Assert.Equal("0.0", pointless.PointsText);
		Assert.Equal(800_000_000, pointless.Amount);

		// One coin with points among them is enough: (0 × 5 + 7.5 × 0.5) / 5.5.
		var mixed = MakerCoins.GetOfferFigures(coins, new HashSet<string> { "none", "many" }, CoinSortKey.Amount, ascending: false);
		Assert.Equal("0.7", mixed.PointsText);
		Assert.True(mixed.HasPoints);

		// A bond starts with the first private coin of the list: the largest one, or the one of the most points.
		Assert.Equal(["one"], MakerCoins.GetDefaultBondCoins(coins, new HashSet<string>(), CoinSortKey.Amount, ascending: false));
		Assert.Equal(["many"], MakerCoins.GetDefaultBondCoins(coins, new HashSet<string>(), CoinSortKey.Points, ascending: false));
		Assert.Equal(["many"], MakerCoins.GetDefaultBondCoins(coins, new HashSet<string>(), CoinSortKey.Amount, ascending: true));
	}

	/// <summary>A coin that an offer holds, or that is locked already, is not what a bond starts with. Without a private coin there is none.</summary>
	[Fact]
	public void BondStartsWithAPrivateCoinThatIsFree()
	{
		MarketCoin[] coins =
		[
			new("bond", "a", 300_000_000, 0, IsBond: true),
			new("x", "b", 500_000_000, 4),
			new("y", "c", 200_000_000, 2),
			new("z", "d", 900_000_000, 0.5m)
		];

		Assert.Equal(["x"], MakerCoins.GetDefaultBondCoins(coins, new HashSet<string>(), CoinSortKey.Amount, ascending: false));
		Assert.Equal(["y"], MakerCoins.GetDefaultBondCoins(coins, new HashSet<string> { "x" }, CoinSortKey.Amount, ascending: false));
		Assert.Empty(MakerCoins.GetDefaultBondCoins(coins, new HashSet<string> { "x", "y" }, CoinSortKey.Amount, ascending: false));
	}

	/// <summary>The sample data is the one of the design: the cases of the design are read off it, so not a byte of it may change.</summary>
	[Fact]
	public void SampleDataIsTheOneOfTheDesign()
	{
		Assert.Equal("49b6e332d0705e8b2ac26ee429fe0a36ba91104ca18ce4cd31ebc67fc6b67dfe", Hash("makers.json"));
		Assert.Equal("49b1a03c761295d188102e46bb1de3e4752c9300c7ddd277ca13b8855e52d1c3", Hash("utxos.json"));

		var makers = SampleMarket.Makers;
		Assert.Equal(250, makers.Count);
		Assert.Equal(216, makers.Count(maker => maker.IsBonded));
		Assert.Equal(28, makers.Count(maker => maker.Payments.Count > 0));
		Assert.Equal(39, makers.Count(maker => maker.ExtraInputs > 0));
		Assert.Equal(Enumerable.Range(1, 250).Select(id => (long)id), makers.Select(maker => maker.Id));
		Assert.All(makers, maker => Assert.InRange(maker.MatchedInputs, 1, 3));

		var coins = SampleMarket.Coins;
		Assert.Equal(16, coins.Count);
		Assert.Equal(582_541_186, coins.Sum(coin => coin.Amount));
		Assert.Equal(2, coins.GroupBy(coin => coin.TransactionId).Count(sameOrigin => sameOrigin.Count() == 2));
		Assert.Equal(14, coins.Select(coin => coin.TransactionId).Distinct().Count());

		Assert.Equal(2, SampleMarket.Taker.InputCount);
		Assert.Equal(10_000_000, SampleMarket.Taker.Amount);

		static string Hash(string name)
		{
			using var stream = SampleMarket.OpenResource(name);
			return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
		}
	}

	private static (CoinSortKey SortKey, bool Ascending) ReadSort(JsonElement sort) =>
		(sort[0].GetString() == "ap" ? CoinSortKey.Points : CoinSortKey.Amount, sort[1].GetString() == "asc");

	/// <summary>The numbers of coins, as the names that the coins of the sample wallet have here, in the order of their names.</summary>
	private static string[] ReadIds(JsonElement ids) =>
		[.. ids.EnumerateArray().Select(id => id.GetInt32().ToString(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal)];
}
