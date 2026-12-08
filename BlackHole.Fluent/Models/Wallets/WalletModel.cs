using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using NBitcoin;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Services;
using BlackHole.WabiSabi.Client.CoinJoin.Manager;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

public partial interface IWalletModel : INotifyPropertyChanged
{
	bool IsLoggedIn { get; set; }

	bool IsLoaded { get; set; }

	bool IsSelected { get; set; }

	IObservable<bool> IsCoinjoinRunning { get; }

	IObservable<bool> IsCoinjoinStarted { get; }

	bool IsCoinJoinEnabled { get; }

	AddressesModel Addresses { get; }

	WalletId Id { get; }

	string Name { get; }

	Network Network { get; }

	WalletTransactionsModel Transactions { get; }

	IObservable<Amount> Balances { get; }

	IObservable<bool> HasBalance { get; }

	WalletCoinsModel Coins { get; }

	WalletAuthModel Auth { get; }

	WalletLoadWorkflow Loader { get; }

	WalletSettingsModel Settings { get; }

	WalletCoinjoinModel? Coinjoin { get; }

	IObservable<bool> Loaded { get; }

	bool IsWatchOnlyWallet { get; }

	IWalletStatsModel GetWalletStats();

	WalletInfoModel GetWalletInfo();

}

[AppLifetime]
public partial class WalletModel : ReactiveObject, IWalletModel
{
	private readonly IServices _services;
	private readonly Lazy<WalletCoinjoinModel?> _coinjoin;
	private readonly Lazy<WalletCoinsModel> _coins;

	[AutoNotify] private bool _isLoggedIn;
	[AutoNotify] private bool _isLoaded;
	[AutoNotify] private bool _isSelected;

	public WalletModel(IServices services, Wallet wallet)
	{
		_services = services;
		Wallet = wallet;

		Auth = new WalletAuthModel(Wallet);
		Loader = new WalletLoadWorkflow(services, Wallet);
		Settings = new WalletSettingsModel(services, Wallet.KeyManager);

		_coinjoin = new(() =>
		{
			var coinJoinManager = services.GetHostedService<CoinJoinManager>();
			return coinJoinManager is not null
				? new WalletCoinjoinModel(Wallet, coinJoinManager)
				: null;
		});

		_coins = new(() => new WalletCoinsModel(wallet, this, services));

		Transactions = new WalletTransactionsModel(services, this, wallet);

		Addresses = new AddressesModel(services, Wallet);

		Loaded = services.EventBus.AsObservable<WalletLoaded>()
			.ObserveOn(RxApp.MainThreadScheduler)
			.Select(_ => Wallet.Loaded);

		Balances = Transactions.TransactionProcessed
			.Select(_ => Wallet.Coins.TotalAmount())
			.Select(Amount.Create);

		HasBalance = Balances.Select(x => x.HasBalance);

		// Start the Loader after wallet is logged in
		this.WhenAnyValue(x => x.Auth.IsLoggedIn)
			.Where(x => x)
			.Take(1)
			.Do(_ => Loader.Start())
			.Subscribe();

		// Stop the loader after load is completed
		Loaded.Where(x => x)
			 .Do(_ => Loader.Stop())
			 .Subscribe();

		this.WhenAnyValue(x => x.Auth.IsLoggedIn)
			.BindTo(this, x => x.IsLoggedIn);

		this.WhenAnyObservable(x => x.Loaded)
			.BindTo(this, x => x.IsLoaded);
	}

	public IObservable<bool> IsCoinjoinRunning => _coinjoin.Value?.IsRunning ?? Observable.Return(false);

	public IObservable<bool> IsCoinjoinStarted => _coinjoin.Value?.IsStarted ?? Observable.Return(false);

	public bool IsCoinJoinEnabled => _coinjoin.Value is not null;

	public AddressesModel Addresses { get; }

	internal Wallet Wallet { get; }

	public WalletId Id => Wallet.WalletId;

	public string Name => Wallet.WalletName;

	public Network Network => Wallet.Network;

	public WalletTransactionsModel Transactions { get; }

	public IObservable<Amount> Balances { get; }

	public IObservable<bool> HasBalance { get; }

	public WalletCoinsModel Coins => _coins.Value;

	public WalletAuthModel Auth { get; }

	public WalletLoadWorkflow Loader { get; }

	public WalletSettingsModel Settings { get; }

	public WalletCoinjoinModel? Coinjoin => _coinjoin.Value;

	public IObservable<bool> Loaded { get; }

	public bool IsWatchOnlyWallet => Wallet.KeyManager.IsWatchOnly;

	public IWalletStatsModel GetWalletStats()
	{
		return new WalletStatsModel(this, Wallet);
	}

	public WalletInfoModel GetWalletInfo()
	{
		return new WalletInfoModel(Wallet);
	}
}
