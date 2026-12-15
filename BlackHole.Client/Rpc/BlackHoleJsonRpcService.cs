using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Extensions;
using BlackHole.Helpers;
using BlackHole.JoinMarket;
using BlackHole.Models;
using BlackHole.Rpc;
using BlackHole.WabiSabi.Client.Batching;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Client.CoinJoin.Manager;
using BlackHole.Wallets;
using BlackHole.Wallets.Slip39;
using JsonRpcResult = System.Collections.Generic.Dictionary<string, object?>;
using JsonRpcResultList = System.Collections.Immutable.ImmutableArray<System.Collections.Generic.Dictionary<string, object?>>;

namespace BlackHole.Client.Rpc;

public class BlackHoleJsonRpcService : IJsonRpcService
{
	public BlackHoleJsonRpcService(Global global)
	{
		Global = global;
	}

	private Global Global { get; }
	private Wallet? ActiveWallet { get; set; }

	[JsonRpcMethod("listunspentcoins")]
	public JsonRpcResultList GetUnspentCoinList()
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		AssertWalletIsLoaded();
		var serverTipHeight = new Height.ChainHeight(Global.ChainTip.Height);
		return activeWallet.Coins.Where(x => !x.IsSpent()).Select(
			x => new JsonRpcResult
			{
				["txid"] = x.TransactionId.ToString(),
				["index"] = x.Index,
				["amount"] = x.Amount.Satoshi,
				["confirmed"] = x.Confirmed,
				["confirmations"] = x.Transaction.GetConfirmations(serverTipHeight),
				["keyPath"] = x.HdPubKey.FullKeyPath.ToString(),
				["address"] = x.HdPubKey.GetAddress(Global.Network).ToString(),
				["anonymityPoints"] = x.AnonymityPoints
			}).ToImmutableArray();
	}

	[JsonRpcMethod("listcoins")]
	public JsonRpcResultList GetCoinList()
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		AssertWalletIsLoaded();
		var serverTipHeight = new Height.ChainHeight(Global.ChainTip.Height);
		if (activeWallet.Coins is not { } coinRegistry)
		{
			throw new ArgumentException($"{nameof(activeWallet.Coins)} was not {typeof(CoinsRegistry)}.");
		}
		return coinRegistry.AsAllCoinsView().Select(
			x => new JsonRpcResult
			{
				["txid"] = x.TransactionId.ToString(),
				["index"] = x.Index,
				["amount"] = x.Amount.Satoshi,
				["confirmed"] = x.Confirmed,
				["confirmations"] = x.Transaction.GetConfirmations(serverTipHeight),
				["keyPath"] = x.HdPubKey.FullKeyPath.ToString(),
				["address"] = x.HdPubKey.GetAddress(Global.Network).ToString(),
				["spentBy"] = x.SpenderTransaction?.GetHash().ToString()
			}).ToImmutableArray();
	}

	/// <summary>
	/// Creates the wallet. The wallet is backed up by SLIP39 shares that are returned by this method.
	/// </summary>
	/// <param name="password">Encrypts the wallet file. It is not part of the backup.</param>
	[JsonRpcMethod("createwallet", initializable: false)]
	public object CreateWallet(string password, byte threshold = WalletGenerator.DefaultShamirThreshold, byte shares = WalletGenerator.DefaultShamirShares)
	{
		AssertNoWalletExists();

		var walletGenerator = new WalletGenerator(Global.WalletManager.WalletDirectories.WalletsDir, Global.Network);
		walletGenerator.TipHeight = Global.ChainTip.Height;
		var (keyManager, generatedShares) = walletGenerator.GenerateWallet(WalletManager.DefaultWalletName, password, shares: null, threshold, shares);
		ActiveWallet = Global.WalletManager.AddWallet(keyManager);
		return generatedShares.Select(share => share.ToMnemonic(WordList.Wordlist)).ToArray();
	}

	/// <summary>
	/// Recovers the wallet from its SLIP39 shares.
	/// </summary>
	/// <param name="password">Encrypts the wallet file. It is not part of the backup.</param>
	[JsonRpcMethod("recoverwallet", initializable: false)]
	public void RecoverWallet(string[] shares, string password = "")
	{
		AssertNoWalletExists();

		Share[] parsedShares;
		try
		{
			parsedShares = shares.Select(Share.FromMnemonic).ToArray();
		}
		catch (Exception ex)
		{
			throw new ArgumentException($"Invalid SLIP39 share: {ex.Message}");
		}

		var walletGenerator = new WalletGenerator(Global.WalletManager.WalletDirectories.WalletsDir, Global.Network);
		var keyManager = walletGenerator.RecoverWallet(WalletManager.DefaultWalletName, password, parsedShares);
		ActiveWallet = Global.WalletManager.AddWallet(keyManager);
	}

	[JsonRpcMethod("loadwallet", initializable: false)]
	public void LoadWallet()
	{
		SelectWallet(ensureLoaded: true);
	}

	[JsonRpcMethod("getwalletinfo")]
	public JsonRpcResult WalletInfo()
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		var km = activeWallet.KeyManager;
		var info = new JsonRpcResult
		{
			["walletFile"] = km.FilePath,
			["loaded"] = activeWallet.Loaded,
			["masterKeyFingerprint"] = km.MasterFingerprint?.ToString() ?? "",
			["isWatchOnly"] = activeWallet.KeyManager.IsWatchOnly,
			["accounts"] = new[]
			{
				new JsonRpcResult
				{
					["name"] = "taproot",
					["publicKey"] = km.ExtPubKey.ToString(Global.Network),
					["keyPath"] = $"m/{km.AccountKeyPath}"
				}
			}
		};

		if (activeWallet.Loaded)
		{
			// The following elements are valid only after the wallet is fully synchronized
			info["balance"] = activeWallet.Coins
				.Where(c => !c.IsSpent())
				.Sum(c => c.Amount.Satoshi);
			info["coinjoinStatus"] = GetCoinjoinStatus(activeWallet);
		}

		return info;
	}

	/// <summary>
	/// Generates a new receive address. An address is never returned twice.
	/// </summary>
	[JsonRpcMethod("getnewaddress")]
	public JsonRpcResult GenerateReceiveAddress()
	{
		AssertWalletIsLoaded();
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		var hdKey = activeWallet.GetNextReceiveAddress();

		return new JsonRpcResult
		{
			["address"] = hdKey.GetAddress(Global.Network).ToString(),
			["keyPath"] = hdKey.FullKeyPath.ToString(),
			["publicKey"] = hdKey.PubKey.ToHex(),
			["scriptPubKey"] = hdKey.GetAssumedScriptPubKey().ToHex()
		};
	}

	[JsonRpcMethod("getstatus", initializable: false)]
	public JsonRpcResult GetStatus()
	{
		var wallet = Global.WalletManager.GetWallet();

		return new JsonRpcResult
		{
			["torStatus"] = (Global.Config.UseTor, Global.Status.IsTorRunning) switch
			{
				(TorMode.Disabled, _) => "Turned off",
				(_, true) => "Running",
				(_, false) => "Not running"
			},
			["onionService"] = Global.OnionServiceUri?.ToString() ?? "Unavailable",
			["bestBlockchainHeight"] = Global.ChainTip.Height.ToString(),
			["walletHeight"] = wallet?.KeyManager.GetBestHeight().ToString() ?? "",
			["network"] = Global.Network.Name,
		};
	}

	[JsonRpcMethod("build")]
	public string BuildTransaction(PaymentInfo[] payments, OutPoint[] coins, int? feeTarget = null, decimal? feeRate = null, string? password = null)
	{
		Guard.NotNull(nameof(payments), payments);
		Guard.NotNull(nameof(coins), coins);
		password ??= "";

		var feeStrategy = GetFeeStrategy(feeTarget, feeRate);

		AssertWalletIsLoaded();
		AssertWalletIsLoggedIn(ActiveWallet!, password);

		var payment = new PaymentIntent(
			payments.Select(
				p =>
				new DestinationRequest(p.Sendto, MoneyRequest.Create(p.Amount, p.SubtractFee))));
		var result = ActiveWallet!.BuildTransaction(
			payment,
			feeStrategy,
			allowUnconfirmed: true,
			allowedInputs: coins);

		// Sign the transaction if wallet is not watch-only
		if (ActiveWallet!.KeyChain is {} signer)
		{
			var signedResult = result.Sign(signer);
			return signedResult.Transaction.Transaction.ToHex();
		}

		return result.Transaction.Transaction.ToHex();
	}

	/// <summary>
	/// Unsafe, because no matter how big fee the user chooses, Black Hole will build the transaction.
	/// Potentially, the user can burn his money using this method, so be careful!
	/// </summary>
	[JsonRpcMethod("buildunsafetransaction")]
	public string BuildUnsafeTransaction(PaymentInfo[] payments, OutPoint[] coins, int? feeTarget = null, decimal? feeRate = null, string? password = null)
	{
		Guard.NotNull(nameof(payments), payments);
		Guard.NotNull(nameof(coins), coins);
		password ??= "";

		var feeStrategy = GetFeeStrategy(feeTarget, feeRate);

		AssertWalletIsLoaded();
		AssertWalletIsLoggedIn(ActiveWallet!, password);

		var payment = new PaymentIntent(
			payments.Select(
				p =>
				new DestinationRequest(p.Sendto, MoneyRequest.Create(p.Amount, p.SubtractFee))));
		var result = ActiveWallet!.BuildTransactionWithoutOverpaymentProtection(
			payment,
			feeStrategy,
			allowUnconfirmed: true,
			allowedInputs: coins);

		// Sign the transaction if wallet is not watch-only
		if (ActiveWallet!.KeyChain is {} signer)
		{
			var signedResult = result.Sign(signer);
			return signedResult.Transaction.Transaction.ToHex();
		}

		return result.Transaction.Transaction.ToHex();
	}

	[JsonRpcMethod("payincoinjoin")]
	public string PayInCoinJoin(BitcoinAddress address, Money amount, string? password = null)
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();
		AssertWalletIsLoggedIn(activeWallet, password ?? "");
		return activeWallet.AddCoinJoinPayment(address, amount);
	}

	[JsonRpcMethod("listpaymentsincoinjoin")]
	public JsonRpcResultList ListPaymentsInCoinJoin()
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();
		var payments = activeWallet.BatchedPayments.GetPayments();
		return payments.Select(x =>
		{
			var paymentResult = new JsonRpcResult
			{
				["id"] = x.Id,
				["amount"] = x.Amount.Satoshi,
				["destination"] = x.Destination.ScriptPubKey.ToHex()
			};

			var state = x.State;
			var stateHistory = new List<JsonRpcResult>();
			while (state != null)
			{
				switch (state)
				{
					case PendingPayment pending:
						stateHistory.Add(new JsonRpcResult
						{
							["status"] = "Pending"
						});
						break;

					case InProgressPayment inProgress:
						stateHistory.Add(new JsonRpcResult
						{
							["status"] = "In progress",
							["round"] = inProgress.RoundId.ToString()
						});
						break;

					case SignedUnknownPayment signed:
						stateHistory.Add(new JsonRpcResult
						{
							["status"] = "Signed",
							["txid"] = signed.TransactionId.ToString()
						});
						break;

					case FinishedPayment finished:
						stateHistory.Add(new JsonRpcResult
						{
							["status"] = "Finished",
							["txid"] = finished.TransactionId.ToString()
						});
						break;

					default:
						throw new NotSupportedException($"Unrecognized state: {state.GetType().Name}.");
				}

				state = state.PreviousState;
			}

			paymentResult["state"] = stateHistory;

			if (x.Destination.ScriptPubKey.GetDestinationAddress(activeWallet.Network) is { } address)
			{
				paymentResult["address"] = address;
			}
			return paymentResult;
		}).ToImmutableArray();
	}

	[JsonRpcMethod("cancelpaymentincoinjoin")]
	public void CancelPayment(Guid paymentId)
	{
		AssertWalletIsLoaded();
		ActiveWallet!.CancelCoinJoinPayment(paymentId);
	}

	[JsonRpcMethod("send")]
	public async Task<JsonRpcResult> SendTransactionAsync(PaymentInfo[] payments, OutPoint[] coins, int? feeTarget = null, decimal? feeRate = null, string? password = null)
	{
		password ??= "";
		var txHex = BuildTransaction(payments, coins, feeTarget, feeRate, password);
		var smartTx = new SmartTransaction(Transaction.Parse(txHex, Global.Network), Height.Mempool);

		await Global.TransactionBroadcaster.SendTransactionAsync(smartTx).ConfigureAwait(false);
		return new JsonRpcResult
		{
			["txid"] = smartTx.Transaction.GetHash(),
			["tx"] = txHex
		};
	}

	[JsonRpcMethod("canceltransaction")]
	public string BuildCancelTransaction(uint256 txId, string password = "")
	{
		Guard.NotNull(nameof(txId), txId);
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();
		AssertWalletIsLoggedIn(activeWallet, password);
		var mempoolStore = Global.TransactionStore.MempoolStore;
		if (!mempoolStore.TryGetTransaction(txId, out var smartTransactionToCancel))
		{
			throw new NotSupportedException($"Unknown transaction {txId}");
		}

		var cancellationResult = activeWallet.CancelTransaction(smartTransactionToCancel);
		var cancellationSmartTransaction = cancellationResult.Transaction;
		return cancellationSmartTransaction.Transaction.ToHex();
	}

	[JsonRpcMethod("speeduptransaction")]
	public async Task<string> SpeedUpTransactionAsync(uint256 txId, string password = "")
	{
		Guard.NotNull(nameof(txId), txId);
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();
		AssertWalletIsLoggedIn(activeWallet, password);
		var mempoolStore = Global.TransactionStore.MempoolStore;
		if (!mempoolStore.TryGetTransaction(txId, out var transactionToSpeedUp))
		{
			throw new NotSupportedException($"Unknown transaction {txId}");
		}

		var speedUpResult = await activeWallet.SpeedUpTransactionAsync(transactionToSpeedUp, null, CancellationToken.None).ConfigureAwait(false);
		return speedUpResult.BoostingTransaction.Transaction.Transaction.ToHex();
	}

	[JsonRpcMethod("broadcast", initializable: false)]
	public async Task<JsonRpcResult> SendRawTransactionAsync(string txHex)
	{
		txHex = Guard.Correct(txHex);
		var smartTx = new SmartTransaction(Transaction.Parse(txHex, Global.Network), Height.Mempool);

		await Global.TransactionBroadcaster.SendTransactionAsync(smartTx).ConfigureAwait(false);
		return new JsonRpcResult
		{
			["txid"] = smartTx.Transaction.GetHash()
		};
	}

	[JsonRpcMethod("gethistory")]
	public JsonRpcResultList GetHistory()
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		AssertWalletIsLoaded();
		var summary = activeWallet.BuildHistorySummary();
		return summary.Select(
			x => new JsonRpcResult
			{
				["datetime"] = x.FirstSeen,
				["height"] =  x.Height.ToString(),
				["amount"] = x.Amount.Satoshi,
				["tx"] = x.GetHash(),
				["islikelycoinjoin"] = x.IsOwnCoinjoin()
			}).ToImmutableArray();
	}

	[JsonRpcMethod("listkeys")]
	public JsonRpcResultList GetAllKeys()
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		AssertWalletIsLoaded();
		var keys = activeWallet.KeyManager.GetKeys();
		return keys.Select(
			x => new JsonRpcResult
			{
				["fullKeyPath"] = x.FullKeyPath.ToString(),
				["internal"] = x.IsInternal,
				["keyState"] = x.KeyState,
				["scriptPubKey"] = x.GetAssumedScriptPubKey().ToString(),
				["pubkey"] = x.PubKey.ToString(),
				["address"] = x.GetAddress(Global.Network).ToString()
			}).ToImmutableArray();
	}

	/// <summary>
	/// Starts a single round coinjoin with the given coins. The coinjoin stops after one coinjoin transaction is broadcast.
	/// </summary>
	/// <param name="coins">The coins to register in the coinjoin. Coins are never selected automatically.</param>
	[JsonRpcMethod("startcoinjoin")]
	public void StartCoinJoining(OutPoint[] coins, string? password = null)
	{
		Guard.NotNull(nameof(coins), coins);
		var coinJoinManager = GetCoinJoinManager();
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		AssertWalletIsLoaded();
		AssertWalletIsLoggedIn(activeWallet, password ?? "");

		var selectableCoins = coinJoinManager.GetSelectableCoins(activeWallet).Select(x => x.Outpoint).ToHashSet();
		if (coins.FirstOrDefault(coin => !selectableCoins.Contains(coin)) is { } invalidCoin)
		{
			throw new ArgumentException($"Coin '{invalidCoin}' cannot be registered in a coinjoin. It must be an unspent, confirmed coin of the wallet that is not banned.");
		}

		coinJoinManager.RequestCoinJoinStart(activeWallet, coins);
	}

	[JsonRpcMethod("stopcoinjoin")]
	public void StopCoinJoining()
	{
		var coinJoinManager = GetCoinJoinManager();
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);

		AssertWalletIsLoaded();

		coinJoinManager.RequestCoinJoinStop(activeWallet);
	}

	/// <summary>The offers of the makers as they were last read from the relays.</summary>
	[JsonRpcMethod("listoffers", initializable: false)]
	public JsonRpcResultList ListOffers()
	{
		var offerBook = Global.HostedServices.GetOrDefault<OfferBook>()
			?? throw new InvalidOperationException("The market is turned off.");
		var ownId = Global.HostedServices.GetOrDefault<MakerService>()?.MakerId;

		return offerBook.Offers.Select(OfferToJson).Select(x =>
		{
			x["own"] = Equals(x["makerId"], ownId);
			return x;
		}).ToImmutableArray();
	}

	/// <summary>Reads the offers from the relays now instead of waiting for the next turn.</summary>
	[JsonRpcMethod("refreshoffers", initializable: false)]
	public async Task<JsonRpcResultList> RefreshOffersAsync()
	{
		var offerBook = Global.HostedServices.GetOrDefault<OfferBook>()
			?? throw new InvalidOperationException("The market is turned off.");
		await offerBook.TriggerAndWaitRoundAsync(TimeSpan.FromSeconds(90)).ConfigureAwait(false);
		return ListOffers();
	}

	/// <summary>What the wallet offers as a maker, and whether its offers are listed.</summary>
	[JsonRpcMethod("getmakerstatus")]
	public JsonRpcResult GetMakerStatus()
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();

		var makerService = GetMakerService();
		var settings = activeWallet.KeyManager.GetMakerSettings();
		var status = makerService.Status;

		return new JsonRpcResult
		{
			["enabled"] = settings.Enabled,
			["buyRate"] = settings.BuyRate,
			["sellRate"] = settings.SellRate,
			["feeRate"] = settings.FeeRate,
			["offerEntry"] = settings.OfferEntry,
			["offerSplit"] = settings.OfferSplit,
			["offerMerge"] = settings.OfferMerge,
			["offerClone"] = settings.OfferClone,
			["payment"] = settings.Payment is { } payment
				? new JsonRpcResult { ["address"] = payment.Address, ["amount"] = payment.Amount.Satoshi, ["signedWithCoin"] = payment.Coin?.ToString() }
				: null,
			["state"] = status.State.ToString(),
			["error"] = status.Error,
			["makerId"] = makerService.MakerId,
			["listed"] = (status.Offers ?? []).Select(OfferToJson).ToImmutableArray(),
			["offers"] = MakerLiquidity.SelectOffers(activeWallet.Coins, settings, Global.Network).Select(x => new JsonRpcResult
			{
				["id"] = x.Id,
				["kind"] = MakerOffer.KindName(x.Kind),
				["value"] = x.Value.Satoshi,
				["coins"] = x.Coins.Select(coin => new JsonRpcResult
				{
					["txid"] = coin.TransactionId.ToString(),
					["index"] = coin.Index,
					["amount"] = coin.Amount.Satoshi,
					["anonymityPoints"] = coin.AnonymityPoints
				}).ToImmutableArray()
			}).ToImmutableArray()
		};
	}

	/// <summary>
	/// Turns the offers of the wallet on or off and sets its two prices, in virtual bytes of mining fee for the first
	/// anonymity point of a coin, and the mining fee rate it posts with every offer, in sats for a virtual byte. The wallet
	/// joins no coinjoin that pays the miners less. In a coinjoin that pays more it still pays this rate for its own part
	/// of the mining fee (Entry and Exit offers), and the taker pays the difference. The two prices are counted at this
	/// rate as well: a buying rate of 7 at a fee rate of 2 is 14 sats for the first point a coin gains. Each further point
	/// of the coin costs less: the k-th a k-th of that.
	/// </summary>
	[JsonRpcMethod("setmakersettings")]
	public async Task<JsonRpcResult> SetMakerSettingsAsync(
		bool enabled,
		decimal buyRate,
		decimal sellRate,
		decimal feeRate = MakerSettings.DefaultFeeRate,
		string password = "")
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();

		// A maker signs the coinjoins of takers, so its wallet must be unlocked.
		if (enabled)
		{
			AssertWalletIsLoggedIn(activeWallet, password);
		}

		if (!MakerSettings.IsValidRate(buyRate) || !MakerSettings.IsValidRate(sellRate))
		{
			throw new ArgumentException($"A price for points is between 0 and {MakerSettings.HighestRate} vB for a point, with up to 3 decimals.");
		}

		if (!MakerSettings.IsValidFeeRate(feeRate))
		{
			throw new ArgumentException($"The mining fee rate is between {MakerSettings.LowestFeeRate} and {MakerSettings.HighestFeeRate} sat/vB, with up to 3 decimals.");
		}

		var settings = activeWallet.KeyManager.GetMakerSettings() with
		{
			Enabled = enabled,
			BuyRate = buyRate,
			SellRate = sellRate,
			FeeRate = feeRate
		};
		return await ApplyMakerSettingsAsync(activeWallet, settings).ConfigureAwait(false);
	}

	/// <summary>
	/// Which kinds of offers the wallet lists by itself: Entry (its largest coin without a match), Split (its largest
	/// matched coin), Merge (its two smallest matched coins, listed for the larger of the two) and Clone (of the matched
	/// coins that are left, the one with the fewest points, which comes back as one output).
	/// </summary>
	[JsonRpcMethod("setmakeroffers")]
	public async Task<JsonRpcResult> SetMakerOffersAsync(bool entry, bool split, bool merge, bool clone = false)
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();

		var settings = activeWallet.KeyManager.GetMakerSettings() with { OfferEntry = entry, OfferSplit = split, OfferMerge = merge, OfferClone = clone };
		return await ApplyMakerSettingsAsync(activeWallet, settings).ConfigureAwait(false);
	}

	/// <summary>
	/// The payment of an Exit offer: the wallet lists a matched coin that pays the amount to the address inside the coinjoin
	/// of a taker. An empty address or an amount of 0 takes the payment back.
	/// </summary>
	/// <param name="amount">In sats.</param>
	[JsonRpcMethod("setmakerpayment")]
	public async Task<JsonRpcResult> SetMakerPaymentAsync(string address = "", long amount = 0)
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();

		ExitPayment? payment = null;
		if (!string.IsNullOrWhiteSpace(address) && amount > 0)
		{
			payment = new ExitPayment(address.Trim(), Money.Satoshis(amount));
			if (MakerLiquidity.TryGetPaymentScript(payment, Global.Network) is null)
			{
				throw new ArgumentException("The payment of an Exit offer goes to a Taproot address of this network.");
			}

			if (payment.Amount < Settlement.MinOutput)
			{
				throw new ArgumentException($"The smallest payment is {Settlement.MinOutput.Satoshi} sats.");
			}
		}

		return await ApplyMakerSettingsAsync(activeWallet, activeWallet.KeyManager.GetMakerSettings() with { Payment = payment }).ConfigureAwait(false);
	}

	private async Task<JsonRpcResult> ApplyMakerSettingsAsync(Wallet wallet, MakerSettings settings)
	{
		var makerService = GetMakerService();
		wallet.KeyManager.SetMakerSettings(settings);
		try
		{
			await makerService.TriggerAndWaitRoundAsync(TimeSpan.FromSeconds(90)).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			// The relays did not answer in time. The status tells what happened so far.
		}

		return GetMakerStatus();
	}

	/// <summary>
	/// Makes a coinjoin as a taker with offers of the order book and broadcasts it.
	/// </summary>
	/// <param name="coins">The coins of the wallet that go into the coinjoin.</param>
	/// <param name="offers">
	/// The offers to take, each named by "makerId:offerId" as listoffers tells it. All of them are in the coinjoin
	/// unless a maker cannot be served. Empty: the wallet chooses among all the listed offers, and leaves out those
	/// without which the coinjoin is worth more to it.
	/// </param>
	/// <param name="feeRate">
	/// The mining fee rate of the coinjoin, in sats for a virtual byte. An offer that names a higher rate is left out.
	/// An offer that names a lower rate is taken, and its maker pays its own rate for its part of the mining fee.
	/// 0: what the node estimates for a confirmation within about an hour.
	/// </param>
	[JsonRpcMethod("takeoffers")]
	public async Task<JsonRpcResult> TakeOffersAsync(OutPoint[] coins, string[] offers, decimal feeRate = 0, string password = "")
	{
		var activeWallet = Guard.NotNull(nameof(ActiveWallet), ActiveWallet);
		AssertWalletIsLoaded();
		AssertWalletIsLoggedIn(activeWallet, password);

		var takerService = Global.HostedServices.GetOrDefault<TakerService>()
			?? throw new InvalidOperationException("The market is turned off.");
		var offerBook = Global.HostedServices.GetOrDefault<OfferBook>()
			?? throw new InvalidOperationException("The market is turned off.");
		var ownId = Global.HostedServices.GetOrDefault<MakerService>()?.MakerId;

		var selectedCoins = activeWallet.Coins.Where(x => coins.Contains(x.Outpoint)).ToArray();
		if (selectedCoins.Length != coins.Length)
		{
			throw new ArgumentException("A coin is not an unspent coin of the wallet.");
		}

		// Makers come and go: the offers are read again right before they are taken.
		try
		{
			await offerBook.TriggerAndWaitRoundAsync(TimeSpan.FromSeconds(90)).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			// The relays did not answer in time. The offers that are known are tried.
		}

		var listed = offerBook.Offers.Where(x => x.MakerId != ownId).ToArray();
		var chosen = offers.Length == 0 ? listed : listed.Where(x => offers.Contains(x.Key)).ToArray();
		if (offers.Length > 0 && chosen.Length != offers.Distinct().Count())
		{
			throw new ArgumentException("An offer is not listed (any more).");
		}

		if (feeRate != 0 && !MakerSettings.IsValidFeeRate(feeRate))
		{
			throw new ArgumentException($"The mining fee rate is between {MakerSettings.LowestFeeRate} and {MakerSettings.HighestFeeRate} sat/vB, with up to 3 decimals, or 0 for what the node estimates.");
		}

		var effectiveFeeRate = feeRate > 0
			? new FeeRate(feeRate)
			: TakerService.GetDefaultFeeRate(activeWallet.FeeRateEstimations)
				?? throw new InvalidOperationException("The fee rate is not known yet.");

		var result = await takerService.TakeAsync(activeWallet, selectedCoins, chosen, effectiveFeeRate, dropCostly: offers.Length == 0, CancellationToken.None).ConfigureAwait(false);

		return new JsonRpcResult
		{
			["txid"] = result.Transaction.GetHash().ToString(),
			["makers"] = result.Plan.Participants.Count - 1,
			["matchingInputs"] = result.Plan.Participants.Sum(x => x.Participant.Inputs.Count(input => input.IsMatched)),
			["matchingInputsWeight"] = result.Plan.MaximumScore,
			["feeRate"] = effectiveFeeRate.SatoshiPerByte,
			["miningFee"] = result.Plan.MiningFee.Satoshi,
			["balance"] = result.Plan.TakerBalance.Satoshi,
			["anonymityPoints"] = result.Plan.Taker.ReceivedPoints,
			["outputs"] = OutputsToJson(result.Plan.Taker),
			["offers"] = result.Plan.Makers.Select(x => new JsonRpcResult
			{
				["offer"] = x.Participant.Id,
				["kind"] = MakerOffer.KindName(x.Participant.Kind!.Value),
				["pointsBefore"] = x.ContributedPoints,
				["pointsAfter"] = x.ReceivedPoints,
				["pointsPayment"] = x.PointsPayment.Satoshi,
				["feeRate"] = x.Participant.OfferFeeRate!.SatoshiPerByte,
				["miningFeePaidByMaker"] = CoinjoinPlanner.MakerFee(x).Satoshi,
				["miningFeePaidByTaker"] = (CoinjoinPlanner.TakerFee(x, effectiveFeeRate) - CoinjoinPlanner.Penalty(x)).Satoshi,
				["penaltyPaidByTaker"] = CoinjoinPlanner.Penalty(x).Satoshi,
				["outputs"] = OutputsToJson(x)
			}).ToImmutableArray(),
			["leftOut"] = result.LeftOut
		};
	}

	private static ImmutableArray<JsonRpcResult> OutputsToJson(ParticipantPlan participant) =>
		participant.Outputs.Select(x => new JsonRpcResult
		{
			["amount"] = x.Amount.Satoshi,
			["anonymityPoints"] = x.Points,
			["private"] = x.IsPrivate
		}).ToImmutableArray();

	private MakerService GetMakerService() =>
		Global.HostedServices.GetOrDefault<MakerService>()
			?? throw new InvalidOperationException("The market is turned off.");

	private static JsonRpcResult OfferToJson(MakerOffer offer) =>
		new()
		{
			["offer"] = offer.Key,
			["makerId"] = offer.MakerId,
			["kind"] = MakerOffer.KindName(offer.Kind),
			["value"] = offer.Value.Satoshi,
			["buyRate"] = offer.BuyRate,
			["sellRate"] = Settlement.HasSellRate(offer.Kind) ? offer.SellRate : null,
			["feeRate"] = offer.FeeRate.SatoshiPerByte,
			["endpoint"] = offer.Endpoint,
			["createdAt"] = offer.CreatedAt.ToUnixTimeSeconds()
		};

	[JsonRpcMethod("getfeerates", initializable: false)]
	public object GetFeeRate()
	{
		if (Global.Status.FeeRates is { } nonNullFeeRates)
		{
			return nonNullFeeRates.Estimations;
		}

		return new Dictionary<int, int>();
	}

	[JsonRpcMethod(IJsonRpcService.StopRpcCommand, initializable: false)]
	public Task StopAsync()
	{
		throw new InvalidOperationException("This RPC method is special and the handling method should not be called.");
	}

	private CoinJoinManager GetCoinJoinManager()
	{
		var coinJoinManager = Global.HostedServices.GetOrDefault<CoinJoinManager>()
			?? throw new InvalidOperationException("No coordinator configured.");

		return coinJoinManager;
	}

	private string GetCoinjoinStatus(Wallet wallet)
	{
		var coinJoinManager = GetCoinJoinManager();
		var walletCoinjoinClientState = coinJoinManager.GetCoinjoinClientState(wallet.WalletId);
		return walletCoinjoinClientState switch
		{
			CoinJoinClientState.Idle => "Idle",
			CoinJoinClientState.InProgress => "In progress",
			CoinJoinClientState.InCriticalPhase => "In critical phase",
			_ => throw new Exception($"The state {walletCoinjoinClientState.FriendlyName()} is unknown.")
		};
	}

	private void SelectWallet(bool ensureLoaded = false)
	{
		var wallet = Global.WalletManager.GetWallet()
			?? throw new InvalidOperationException("There is no wallet. Create or recover one first.");

		ActiveWallet = wallet;
		if (ensureLoaded && !wallet.Loaded)
		{
			Global.WalletManager.StartWalletAsync(wallet).ConfigureAwait(false);
		}
	}

	private void AssertNoWalletExists()
	{
		if (Global.WalletManager.HasWallet())
		{
			throw new InvalidOperationException("A wallet already exists. Only one wallet is supported.");
		}
	}

	private void AssertWalletIsLoaded()
	{
		if (ActiveWallet is not {Loaded: true})
		{
			throw new InvalidOperationException("There is no wallet loaded.");
		}
	}

	private void AssertWalletIsLoggedIn(Wallet activeWallet, string password)
	{
		if (!activeWallet.IsLoggedIn && !activeWallet.TryLogin(password))
		{
			throw new Exception("The wallet requires the password.");
		}
	}

	/// <remarks>There is a single wallet, so the path of the request does not select anything.</remarks>
	[JsonRpcInitialization]
	public void Initialize(string path, bool needsWallet)
	{
		if (needsWallet)
		{
			SelectWallet();
		}
	}

	private FeeStrategy GetFeeStrategy(int? feeTarget = null, decimal? feeRate = null)
	{
		static bool InRange<T>(IComparable<T> val, T min, T max) =>
			val.CompareTo(min) >= 0 && val.CompareTo(max) <= 0;

		var satsPerByte = feeRate is { } nonNullSatsPerByte ? new FeeRate(nonNullSatsPerByte) : FeeRate.Zero;

		return (feeRate, feeTarget) switch
		{
			(not null, null) when InRange(satsPerByte, Constants.MinRelayFeeRate, Constants.AbsurdlyHighFeeRate) =>
				FeeStrategy.CreateFromFeeRate(satsPerByte),
			(null, { } argFeeTarget) when InRange(argFeeTarget, Constants.TwentyMinutesConfirmationTarget, Constants.SevenDaysConfirmationTarget) =>
				FeeStrategy.CreateFromConfirmationTarget(argFeeTarget),
			_ => throw new ArgumentException("Fee parameters are missing, inconsistent or out of range.")
		};
	}
}
