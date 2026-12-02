using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using WalletWasabi.Fluent.Models.Wallets.Market;
using WalletWasabi.JoinMarket.OrderBook;
using WalletWasabi.JoinMarket.Planning;

namespace WalletWasabi.Tests.UnitTests.ViewModels.TestDoubles;

/// <summary>The sample book, and a wallet of three coins of which the two largest have no anonymity points. It keeps what is posted.</summary>
internal sealed class PlainWalletMarket : IMarket
{
	private readonly SampleMarketModel _sample = new();

	public List<OfferDraft> Posted { get; } = [];

	public bool IsSample => true;
	public IObservable<Unit> Changed => Observable.Never<Unit>();
	public IReadOnlyList<BookMaker> Book => _sample.Book;
	public string? BookNotice => null;

	public IReadOnlyList<MarketCoinInfo> Coins { get; } =
	[
		new(new MarketCoin("x", "first", 50_000_000, 0m), new string('1', 64), 0, "bc1qfirst"),
		new(new MarketCoin("y", "second", 30_000_000, 0m), new string('2', 64), 1, "bc1qsecond"),
		new(new MarketCoin("z", "third", 10_000_000, 2m), new string('3', 64), 0, "bc1qthird")
	];

	public IReadOnlyList<MarketBondInfo> Bonds => [];
	public IReadOnlyList<MarketOfferInfo> Offers => [];
	public long OwnBond => 0;
	public PlannedTaker? Taker => null;
	public string TakerNotice => "";
	public string SignNotice => "";
	public Task RefreshBookAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task<string?> PostOfferAsync(OfferDraft draft, CancellationToken cancellationToken)
	{
		Posted.Add(draft);
		return Task.FromResult<string?>(null);
	}

	public Task CancelOfferAsync(int id, CancellationToken cancellationToken) => Task.CompletedTask;

	public Task<(BondQuote? Quote, string? Error)> QuoteBondAsync(BondDraft draft, CancellationToken cancellationToken) =>
		_sample.QuoteBondAsync(draft, cancellationToken);

	public Task<string?> LockBondAsync(BondQuote quote, Func<Task<bool>> authorize, CancellationToken cancellationToken) =>
		Task.FromResult<string?>("no");

	public void RedeemBond(MarketBondInfo bond)
	{
	}
}

/// <summary>
/// A wallet as the application has it right after it was opened: no coin and no book yet. Both are told later.
/// </summary>
internal sealed class LateWalletMarket : IMarket
{
	private readonly SampleMarketModel _sample = new();
	private readonly Subject<Unit> _changed = new();
	private bool _hasBook;

	public bool IsSample => false;
	public IObservable<Unit> Changed => _changed;
	public IReadOnlyList<BookMaker> Book => _hasBook ? _sample.Book : [];
	public string? BookNotice => null;
	public IReadOnlyList<MarketCoinInfo> Coins { get; private set; } = [];
	public IReadOnlyList<MarketBondInfo> Bonds => [];
	public IReadOnlyList<MarketOfferInfo> Offers => [];
	public long OwnBond => 0;
	public PlannedTaker? Taker => null;
	public string TakerNotice => "";
	public string SignNotice => "";

	/// <summary>The wallet tells its coins, and the relays their offers or none.</summary>
	public void Tell(bool book, params MarketCoin[] coins)
	{
		_hasBook = book;
		Coins = [.. coins.Select((coin, index) => new MarketCoinInfo(coin, new string((char)('1' + index), 64), 0, $"bc1q{coin.Id}"))];
		_changed.OnNext(Unit.Default);
	}

	public Task RefreshBookAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task<string?> PostOfferAsync(OfferDraft draft, CancellationToken cancellationToken) => Task.FromResult<string?>("no");

	public Task CancelOfferAsync(int id, CancellationToken cancellationToken) => Task.CompletedTask;

	public Task<(BondQuote? Quote, string? Error)> QuoteBondAsync(BondDraft draft, CancellationToken cancellationToken) =>
		_sample.QuoteBondAsync(draft, cancellationToken);

	public Task<string?> LockBondAsync(BondQuote quote, Func<Task<bool>> authorize, CancellationToken cancellationToken) =>
		Task.FromResult<string?>("no");

	public void RedeemBond(MarketBondInfo bond)
	{
	}
}

/// <summary>The sample market, where the relays take no offer and the wallet cannot lock. It keeps the bonds that it is asked to pay back.</summary>
internal sealed class RefusingMarket : IMarket
{
	private readonly SampleMarketModel _sample = new();

	public string? LockAnswer { get; set; } = "The bond was not locked. Not enough coins.";

	public string? QuoteError { get; set; }

	public List<MarketBondInfo> Redeemed { get; } = [];

	public bool IsSample => true;
	public IObservable<Unit> Changed => _sample.Changed;
	public IReadOnlyList<BookMaker> Book => _sample.Book;
	public string? BookNotice => null;
	public IReadOnlyList<MarketCoinInfo> Coins => _sample.Coins;
	public IReadOnlyList<MarketBondInfo> Bonds => _sample.Bonds;
	public IReadOnlyList<MarketOfferInfo> Offers => _sample.Offers;
	public long OwnBond => 0;
	public PlannedTaker? Taker => _sample.Taker;
	public string TakerNotice => _sample.TakerNotice;
	public string SignNotice => _sample.SignNotice;
	public Task RefreshBookAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task<string?> PostOfferAsync(OfferDraft draft, CancellationToken cancellationToken) =>
		Task.FromResult<string?>("The offer was not posted. No Nostr relay took it: relay.example: refused");

	public Task CancelOfferAsync(int id, CancellationToken cancellationToken) => Task.CompletedTask;

	public Task<(BondQuote? Quote, string? Error)> QuoteBondAsync(BondDraft draft, CancellationToken cancellationToken) =>
		QuoteError is null ? _sample.QuoteBondAsync(draft, cancellationToken) : Task.FromResult<(BondQuote?, string?)>((null, QuoteError));

	public Task<string?> LockBondAsync(BondQuote quote, Func<Task<bool>> authorize, CancellationToken cancellationToken) =>
		Task.FromResult(LockAnswer);

	public void RedeemBond(MarketBondInfo bond) => Redeemed.Add(bond);
}
