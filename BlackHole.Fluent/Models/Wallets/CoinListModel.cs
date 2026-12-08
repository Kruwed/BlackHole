using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Fluent.Extensions;
using BlackHole.Logging;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

public interface ICoinListModel
{
	IObservableCache<CoinModel, int> List { get; }

	CoinModel GetCoinModel(SmartCoin smartCoin);
}

public abstract partial class CoinListModel : ICoinListModel, IDisposable
{
	private readonly IServices _services;
	private readonly CompositeDisposable _disposables = new();

	public CoinListModel(Wallet wallet, IWalletModel walletModel, IServices services)
	{
		_services = services;
		Wallet = wallet;
		WalletModel = walletModel;
		var transactionProcessed = walletModel.Transactions.TransactionProcessed;
		var isCoinjoinRunningChanged = walletModel.IsCoinjoinRunning.ToSignal();
		var isSelected = this.WhenAnyValue(x => x.WalletModel.IsSelected).Skip(1).ToSignal();

		var signals =
			transactionProcessed
				.Merge(isCoinjoinRunningChanged)
				.Merge(isSelected)
				.Publish();

		List = signals.Fetch(CreateCoinModels, x => x.Key).DisposeWith(_disposables);

		signals
			.Do(_ => Logger.LogDebug($"Refresh signal emitted in {walletModel.Name}"))
			.Subscribe()
			.DisposeWith(_disposables);

		signals.Connect()
			.DisposeWith(_disposables);
	}

	protected Wallet Wallet { get; }
	protected IWalletModel WalletModel { get; }

	public IObservableCache<CoinModel, int> List { get; }

	public CoinModel GetCoinModel(SmartCoin smartCoin)
	{
		return List.Items.First(coinModel => coinModel.Key == smartCoin.Outpoint.GetHashCode());
	}

	protected CoinModel CreateCoinModel(SmartCoin smartCoin)
	{
		return new CoinModel(smartCoin, WalletModel.Network, _services);
	}

	protected abstract CoinModel[] CreateCoinModels();

	public void Dispose() => _disposables.Dispose();
}
