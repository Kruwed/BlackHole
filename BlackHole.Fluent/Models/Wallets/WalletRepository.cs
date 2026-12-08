using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading.Tasks;
using BlackHole.Blockchain.Keys;
using BlackHole.Fluent.Extensions;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

/// <summary>
/// Gives access to the wallet of the application. Only a single wallet is supported.
/// </summary>
public partial class WalletRepository : ReactiveObject
{
	private readonly IServices _services;
	private readonly Dictionary<WalletId, WalletModel> _walletDictionary = new();
	private readonly CompositeDisposable _disposable = new();

	public WalletRepository(IServices services)
	{
		_services = services;

		var signals =
			Observable.FromEventPattern<Wallet>(services.WalletManager, nameof(WalletManager.WalletAdded))
					  .Select(_ => System.Reactive.Unit.Default)
					  .StartWith(System.Reactive.Unit.Default);

		Wallets =
			signals.Fetch(() => services.GetWallets(), x => x.WalletId)
				   .DisposeWith(_disposable)
				   .Connect()
				   .TransformWithInlineUpdate(CreateWalletModel, (_, _) => { })
				   .Cast(x => (IWalletModel)x)
				   .AsObservableCache()
				   .DisposeWith(_disposable);
	}

	/// <summary>Contains the wallet of the application once it is created.</summary>
	public IObservableCache<IWalletModel, WalletId> Wallets { get; }

	public bool HasWallet => _services.HasWallet();

	public async Task<WalletSettingsModel> NewWalletAsync(WalletCreationOptions options)
	{
		if (HasWallet)
		{
			throw new InvalidOperationException("A wallet already exists. Only one wallet is supported.");
		}

		return options switch
		{
			WalletCreationOptions.AddNewWallet add => await CreateNewWalletAsync(add),
			WalletCreationOptions.RecoverWallet recover => await RecoverWalletAsync(recover),
			_ => throw new InvalidOperationException($"{nameof(WalletCreationOptions)} not supported: {options?.GetType().Name}")
		};
	}

	public IWalletModel SaveWallet(WalletSettingsModel walletSettings)
	{
		var id = walletSettings.Save();
		return GetById(id);
	}

	private async Task<WalletSettingsModel> CreateNewWalletAsync(WalletCreationOptions.AddNewWallet options)
	{
		var walletBackup = options.SelectedWalletBackup;

		ArgumentNullException.ThrowIfNull(walletBackup);
		ArgumentNullException.ThrowIfNull(walletBackup.Password);

		var keyManager = await Task.Run(
				() =>
				{
					var walletGenerator = new WalletGenerator(
						_services.GetWalletsDir(),
						_services.GetNetwork())
					{
						TipHeight = _services.GetTipHeight()
					};

					return walletGenerator.GenerateWallet(
						options.WalletName,
						walletBackup.Password,
						walletBackup.Shares).KeyManager;
				});

		return new WalletSettingsModel(_services, keyManager, true);
	}

	private async Task<WalletSettingsModel> RecoverWalletAsync(WalletCreationOptions.RecoverWallet options)
	{
		var (walletBackup, minGapLimit, birthHeight) = options;

		ArgumentNullException.ThrowIfNull(minGapLimit);
		ArgumentNullException.ThrowIfNull(walletBackup);

		var keyManager = await Task.Run(() =>
		{
			var walletGenerator = new WalletGenerator(_services.GetWalletsDir(), _services.GetNetwork());

			return walletGenerator.RecoverWallet(
				options.WalletName,
				walletBackup.Password,
				walletBackup.Shares,
				minGapLimit.Value,
				birthHeight: birthHeight);
		});

		return new WalletSettingsModel(_services, keyManager, true);
	}

	private IWalletModel GetById(WalletId id)
	{
		return
			_walletDictionary.TryGetValue(id, out var wallet)
			? wallet
			: throw new InvalidOperationException($"Wallet not found: {id}");
	}

	private WalletModel CreateWalletModel(Wallet wallet)
	{
		if (_walletDictionary.TryGetValue(wallet.WalletId, out var existing))
		{
			if (!ReferenceEquals(existing.Wallet, wallet))
			{
				throw new InvalidOperationException($"Different instance of: {wallet.WalletName}");
			}
			return existing;
		}

		var result = new WalletModel(_services, wallet);

		_walletDictionary[wallet.WalletId] = result;

		return result;
	}
}
