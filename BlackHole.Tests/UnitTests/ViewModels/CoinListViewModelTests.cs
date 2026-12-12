using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net.Http;
using System.Reactive.Subjects;
using System.Threading.Tasks;
using DynamicData;
using Microsoft.Extensions.Hosting;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Client.Configuration;
using BlackHole.Fluent;
using BlackHole.Fluent.Configuration;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Models;
using BlackHole.Fluent.ViewModels.Wallets.Coins;
using BlackHole.Services;
using BlackHole.Tests.Helpers;
using BlackHole.Wallets;
using Xunit;

namespace BlackHole.Tests.UnitTests.ViewModels;

/// <summary>
/// The coins the user selected for the coinjoin that is started belong to that coinjoin: they cannot be checked or unchecked
/// until the coinjoin is stopped or it is done, also while they wait to be registered in a round.
/// </summary>
public class CoinListViewModelTests
{
	private static readonly IReadOnlySet<OutPoint> NoCoins = ImmutableHashSet<OutPoint>.Empty;

	[Fact]
	public void CoinsOfTheStartedCoinjoinCannotBeSelected()
	{
		using var coinList = new TestCoinList(coinCount: 2);
		var (coinjoinCoin, otherCoin) = (coinList.Items[0], coinList.Items[1]);

		coinList.ReservedCoins.OnNext(Reserve(coinjoinCoin));

		Assert.False(coinjoinCoin.CanBeSelected);
		Assert.True(otherCoin.CanBeSelected);
	}

	[Fact]
	public void CoinsAreUncheckedWhenTheirCoinjoinStarts()
	{
		using var coinList = new TestCoinList(coinCount: 2);
		var (coinjoinCoin, otherCoin) = (coinList.Items[0], coinList.Items[1]);
		coinjoinCoin.IsSelected = true;
		otherCoin.IsSelected = true;

		coinList.ReservedCoins.OnNext(Reserve(coinjoinCoin));

		Assert.False(coinjoinCoin.IsSelected);
		Assert.True(otherCoin.IsSelected);

		// The checked coins are the ones that are spent, so the coins of the coinjoin are not offered for anything else.
		Assert.Equal([otherCoin.Coin.Outpoint], coinList.ViewModel.Selection.Select(coin => coin.Outpoint));
	}

	[Fact]
	public void CoinsCanBeSelectedAgainOnceTheirCoinjoinIsOver()
	{
		using var coinList = new TestCoinList(coinCount: 1);
		var coinjoinCoin = coinList.Items[0];
		coinList.ReservedCoins.OnNext(Reserve(coinjoinCoin));

		coinList.ReservedCoins.OnNext(NoCoins);

		Assert.True(coinjoinCoin.CanBeSelected);

		// The coinjoin took the coin out of the selection. The user decides what happens to the coin next.
		Assert.False(coinjoinCoin.IsSelected);
	}

	[Fact]
	public void CoinThatLeavesItsRoundStaysWithTheCoinjoin()
	{
		using var coinList = new TestCoinList(coinCount: 1);
		var coinjoinCoin = coinList.Items[0];
		var smartCoin = coinjoinCoin.Coin.GetSmartCoin();
		coinList.ReservedCoins.OnNext(Reserve(coinjoinCoin));

		// The coin is registered in a round, then the round fails and the coinjoin waits for the next one.
		smartCoin.CoinJoinInProgress = true;
		Assert.False(coinjoinCoin.CanBeSelected);

		smartCoin.CoinJoinInProgress = false;
		Assert.False(coinjoinCoin.CanBeSelected);

		coinList.ReservedCoins.OnNext(NoCoins);
		Assert.True(coinjoinCoin.CanBeSelected);
	}

	[Fact]
	public void CoinThatSignedStaysLockedAfterItsCoinjoinIsDone()
	{
		using var coinList = new TestCoinList(coinCount: 1);
		var coinjoinCoin = coinList.Items[0];
		var smartCoin = coinjoinCoin.Coin.GetSmartCoin();
		coinList.ReservedCoins.OnNext(Reserve(coinjoinCoin));
		smartCoin.CoinJoinInProgress = true;

		// The coinjoin transaction is broadcast, so the coinjoin is done. The coins that signed stay in progress until the wallet sees them spent.
		coinList.ReservedCoins.OnNext(NoCoins);
		Assert.False(coinjoinCoin.CanBeSelected);

		smartCoin.CoinJoinInProgress = false;
		Assert.True(coinjoinCoin.CanBeSelected);
	}

	[Fact]
	public void SelectingAllTheCoinsLeavesOutTheCoinsOfTheCoinjoin()
	{
		using var coinList = new TestCoinList(coinCount: 3);
		var coinjoinCoin = coinList.Items[0];
		coinList.ReservedCoins.OnNext(Reserve(coinjoinCoin));

		coinList.ViewModel.AreAllSelected = true;

		Assert.False(coinjoinCoin.IsSelected);
		Assert.All(coinList.Items.Skip(1), coin => Assert.True(coin.IsSelected));
		Assert.True(coinList.ViewModel.AreAllSelected);
	}

	[Fact]
	public void CoinsListedWhileTheirCoinjoinRunsCannotBeSelected()
	{
		using var coinList = new TestCoinList(coinCount: 1);
		var newCoin = coinList.CreateCoin();
		coinList.ReservedCoins.OnNext(ImmutableHashSet.Create(newCoin.Outpoint));

		coinList.Source.AddOrUpdate(newCoin);

		var newItem = Assert.Single(coinList.Items, coin => coin.Coin.Outpoint == newCoin.Outpoint);
		Assert.False(newItem.CanBeSelected);
	}

	[Fact]
	public void RefreshingTheListKeepsTheCoinsOfTheCoinjoinLocked()
	{
		using var coinList = new TestCoinList(coinCount: 2);
		var (coinjoinCoin, otherCoin) = (coinList.Items[0], coinList.Items[1]);
		otherCoin.IsSelected = true;
		coinList.ReservedCoins.OnNext(Reserve(coinjoinCoin));

		// The wallet lists its coins again whenever it processes a transaction.
		coinList.Refresh();

		var refreshedCoinjoinCoin = Assert.Single(coinList.Items, coin => coin.Coin.Outpoint == coinjoinCoin.Coin.Outpoint);
		var refreshedOtherCoin = Assert.Single(coinList.Items, coin => coin.Coin.Outpoint == otherCoin.Coin.Outpoint);
		Assert.False(refreshedCoinjoinCoin.CanBeSelected);
		Assert.False(refreshedCoinjoinCoin.IsSelected);
		Assert.True(refreshedOtherCoin.CanBeSelected);
		Assert.True(refreshedOtherCoin.IsSelected);
	}

	private static IReadOnlySet<OutPoint> Reserve(params CoinViewModel[] coins) =>
		coins.Select(coin => coin.Coin.Outpoint).ToImmutableHashSet();

	/// <summary>The coin list of a wallet, with the coins of the started coinjoin reported the way the wallet screen reports them.</summary>
	private sealed class TestCoinList : ICoinListModel, IDisposable
	{
		private readonly KeyManager _keyManager = ServiceFactory.CreateKeyManager();
		private readonly IServices _services = new TestServices();

		public TestCoinList(int coinCount)
		{
			Source.AddOrUpdate(Enumerable.Range(0, coinCount).Select(_ => CreateCoin()));

			ViewModel = new CoinListViewModel(
				uiContext: null!,
				availableCoins: this,
				initialCoinSelection: [],
				allowCoinjoiningCoinSelection: false,
				reservedCoins: ReservedCoins);
		}

		public SourceCache<CoinModel, int> Source { get; } = new(coin => coin.Key);

		public BehaviorSubject<IReadOnlySet<OutPoint>> ReservedCoins { get; } = new(NoCoins);

		public CoinListViewModel ViewModel { get; }

		public IObservableCache<CoinModel, int> List => Source;

		public IReadOnlyList<CoinViewModel> Items => ViewModel.CoinItems;

		public CoinModel CreateCoin() =>
			new(BitcoinFactory.CreateSmartCoin(BitcoinFactory.CreateHdPubKey(_keyManager), Money.Coins(1m)), Network.Main, _services);

		/// <summary>Lists the same coins again with new models, as the wallet does.</summary>
		public void Refresh() =>
			Source.Edit(cache => cache.AddOrUpdate(cache.Items.Select(coin => new CoinModel(coin.GetSmartCoin(), Network.Main, _services)).ToArray()));

		public void Dispose()
		{
			ViewModel.Dispose();
			ReservedCoins.Dispose();
			Source.Dispose();
		}
	}

	/// <summary>The coin list only asks for the height of the chain and for the events of the application.</summary>
	private sealed class TestServices : IServices
	{
		public EventBus EventBus { get; } = new();

		public uint GetTipHeight() => 1_000;

		public string DataDir => throw new NotSupportedException();
		public string PersistentConfigFilePath => throw new NotSupportedException();
		public PersistentConfig PersistentConfig => throw new NotSupportedException();
		public WalletManager WalletManager => throw new NotSupportedException();
		public UiConfig UiConfig => throw new NotSupportedException();
		public Config Config => throw new NotSupportedException();

		public bool TryGetTransaction(uint256 hash, [NotNullWhen(true)] out SmartTransaction? tx) => throw new NotSupportedException();
		public Network GetNetwork() => throw new NotSupportedException();
		public IEnumerable<BlackHole.Wallets.Wallet> GetWallets() => throw new NotSupportedException();
		public BlackHole.Wallets.Wallet? GetWallet() => throw new NotSupportedException();
		public bool HasWallet() => throw new NotSupportedException();
		public BlackHole.Wallets.Wallet GetWalletByName(string walletName) => throw new NotSupportedException();
		public string GetWalletsDir() => throw new NotSupportedException();
		public string GetWalletFilePath(string walletName) => throw new NotSupportedException();
		public Task StartWalletAsync(BlackHole.Wallets.Wallet wallet) => throw new NotSupportedException();
		public void AddWallet(KeyManager keyManager) => throw new NotSupportedException();
		public string GetTorLogFilePath() => throw new NotSupportedException();
		public TorMode GetUseTor() => throw new NotSupportedException();
		public double? GetWindowWidth() => throw new NotSupportedException();
		public double? GetWindowHeight() => throw new NotSupportedException();
		public void SetWindowWidth(double? width) => throw new NotSupportedException();
		public void SetWindowHeight(double? height) => throw new NotSupportedException();
		public int GetFeeTarget() => throw new NotSupportedException();
		public void SetFeeTarget(int value) => throw new NotSupportedException();
		public T? GetHostedService<T>() where T : class, IHostedService => throw new NotSupportedException();
		public Task SendTransactionAsync(SmartTransaction transaction) => throw new NotSupportedException();
		public HttpClient CreateHttpClient(string name) => throw new NotSupportedException();
		public bool IsForcefulTerminationRequested() => throw new NotSupportedException();
	}
}
