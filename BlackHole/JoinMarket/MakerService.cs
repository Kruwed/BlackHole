using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NBitcoin.Secp256k1;
using NNostr.Client;
using BlackHole.Bases;
using BlackHole.Services;
using BlackHole.Blockchain.TransactionOutputs;

namespace BlackHole.JoinMarket;

public enum MakerState
{
	/// <summary>The owner of the wallet makes no offers, or no wallet is open.</summary>
	Off,

	/// <summary>The wallet is locked. A maker signs the coinjoins of takers, so it lists nothing until it can.</summary>
	Locked,

	/// <summary>The wallet has no coin for any of the kinds of offers its owner turned on.</summary>
	NothingToOffer,

	/// <summary>Takers cannot reach this computer: an onion service needs Tor.</summary>
	NotReachable,

	/// <summary>The offers are listed.</summary>
	Listed,

	/// <summary>The offers could not be listed. It is tried again.</summary>
	Failed
}

/// <param name="Offers">What is listed, when the state says so.</param>
public record MakerStatus(MakerState State, IReadOnlyList<MakerOffer>? Offers = null, string? Error = null)
{
	/// <summary>Two listings say the same, whenever they were made.</summary>
	public static bool SameOffers(IReadOnlyList<MakerOffer>? one, IReadOnlyList<MakerOffer>? other) =>
		(one ?? []).Select(x => x with { CreatedAt = default }).SequenceEqual((other ?? []).Select(x => x with { CreatedAt = default }));
}

/// <summary>
/// The maker side of a wallet: keeps the offers of the wallet listed while its owner wants that, and answers the takers.
/// </summary>
/// <remarks>
/// The name of the maker and its onion service are new every time the application starts, so that the offers of two days
/// cannot be linked by them. The offers of one listing are linked to each other, which is why a wallet lists at most one
/// of every kind. A fidelity bond, which makes a name costly and lasting, will be added later, and so will the proof
/// of a taker that it owns coins (PoDLE): the place for both is the answer to a request.
/// </remarks>
public class MakerService : PeriodicRunner
{
	/// <summary>An offer is listed again well before it expires.</summary>
	private static readonly TimeSpan DefaultPeriod = MakerOffer.Lifetime / 3;

	private readonly IOfferBoard _board;
	private readonly Network _network;
	private readonly Func<IMarketWallet?> _getWallet;
	private readonly Func<int, CancellationToken, Task<string?>> _publishEndpoint;
	private readonly EventBus _eventBus;
	private readonly ECPrivKey _key;

	private MakerServer? _server;
	private string? _endpoint;
	private NostrEvent? _listedEvent;

	/// <param name="getWallet">The open wallet, <c>null</c> if there is none.</param>
	/// <param name="publishEndpoint">Makes a port of this computer reachable for takers and tells where, <c>null</c> if that is not possible.</param>
	public MakerService(
		IOfferBoard board,
		Network network,
		Func<IMarketWallet?> getWallet,
		Func<int, CancellationToken, Task<string?>> publishEndpoint,
		EventBus eventBus,
		TimeSpan? period = null)
		: base(period ?? DefaultPeriod)
	{
		_board = board;
		_network = network;
		_getWallet = getWallet;
		_publishEndpoint = publishEndpoint;
		_eventBus = eventBus;
		_key = ECPrivKey.Create(RandomNumberGenerator.GetBytes(32));
		MakerId = _key.CreateXOnlyPubKey().ToHex();
	}

	/// <summary>The name of this maker in the order book.</summary>
	public string MakerId { get; }

	public MakerStatus Status { get; private set; } = new(MakerState.Off);

	protected override async Task ActionAsync(CancellationToken cancellationToken)
	{
		try
		{
			SetStatus(await UpdateListingAsync(cancellationToken).ConfigureAwait(false));
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			SetStatus(new MakerStatus(MakerState.Failed, Error: ex.Message));
			throw;
		}
	}

	private async Task<MakerStatus> UpdateListingAsync(CancellationToken cancellationToken)
	{
		lock (_sessionLock)
		{
			ReleaseExpiredSession();
		}

		if (_getWallet() is { } openWallet)
		{
			SettlePayment(openWallet);
		}

		if (_getWallet() is not { MakerSettings: { Enabled: true } settings, Coins: var coins, CanSign: var canSign })
		{
			await RemoveListingAsync(cancellationToken).ConfigureAwait(false);
			return new MakerStatus(MakerState.Off);
		}

		if (!canSign)
		{
			await RemoveListingAsync(cancellationToken).ConfigureAwait(false);
			return new MakerStatus(MakerState.Locked);
		}

		var ownOffers = MakerLiquidity.SelectOffers(coins, settings, _network);
		if (ownOffers.Count == 0)
		{
			await RemoveListingAsync(cancellationToken).ConfigureAwait(false);
			return new MakerStatus(MakerState.NothingToOffer);
		}

		if (_endpoint is null)
		{
			if (_server is null)
			{
				_server = new MakerServer(HandleRequestAsync);
				await _server.StartAsync(cancellationToken).ConfigureAwait(false);
			}

			_endpoint = await _publishEndpoint(_server.Port, cancellationToken).ConfigureAwait(false);
			if (_endpoint is null)
			{
				return new MakerStatus(MakerState.NotReachable);
			}
		}

		var now = Truncate(DateTimeOffset.UtcNow);
		var offers = ownOffers.Select(x => ToListedOffer(x, settings, _endpoint, now)).ToArray();

		// A listing that says the same as the listed one stays until it is time to list it again.
		if (Status is { State: MakerState.Listed, Offers: { Count: > 0 } listed }
			&& _listedEvent is not null
			&& MakerStatus.SameOffers(listed, offers)
			&& now - listed[0].CreatedAt < DefaultPeriod)
		{
			return Status;
		}

		var signedEvent = await MakerOffer.ToNostrEvent(offers).ComputeIdAndSignAsync(_key).ConfigureAwait(false);
		await _board.PublishAsync(signedEvent, cancellationToken).ConfigureAwait(false);
		_listedEvent = signedEvent;

		return new MakerStatus(MakerState.Listed, offers);
	}

	/// <summary>
	/// A payment that was signed into a coinjoin is tied to the coin of that coinjoin. When the coin is spent, the payment
	/// is either made, and the owner does not ask for it any more, or the coin went elsewhere and no coinjoin that was
	/// signed can make the payment any more: then any coin can make it again.
	/// </summary>
	private void SettlePayment(IMarketWallet wallet)
	{
		if (wallet.MakerSettings.Payment is not { Coin: { } coin } payment || wallet.GetSpendingTransaction(coin) is not { } spender)
		{
			return;
		}

		// A payment that takes the whole coin has no exact amount: what the wallet owed was taken from it.
		var script = MakerLiquidity.TryGetPaymentScript(payment, _network);
		var paid = spender.Outputs.FirstOrDefault(x => x.ScriptPubKey == script && (payment.IsWholeCoin || x.Value == payment.Amount));
		wallet.ReplacePayment(payment, paid is null ? payment with { Coin = null, IsWholeCoin = false } : null);

		if (paid is not null)
		{
			Logger.LogInfo($"The payment of {paid.Value.Satoshi} sats of the Exit offer was made in the transaction {spender.GetHash()}.");
		}
	}

	/// <summary>An offer of the wallet as it is listed: with the prices and the fee rate of the wallet.</summary>
	private MakerOffer ToListedOffer(OwnOffer offer, MakerSettings settings, string endpoint, DateTimeOffset createdAt) =>
		new(
			MakerId,
			_network,
			endpoint,
			offer.Id,
			offer.Kind,
			offer.Value,
			settings.BuyRate,
			Settlement.HasSellRate(offer.Kind) ? settings.SellRate : 0,
			new FeeRate(settings.FeeRate),
			createdAt);

	/// <summary>Asks the board to forget the offers. A listing that stays anyway expires by itself.</summary>
	private async Task RemoveListingAsync(CancellationToken cancellationToken)
	{
		if (_listedEvent is not { } listed)
		{
			return;
		}

		_listedEvent = null;

		var deletion = new NostrEvent
		{
			Kind = 5,
			Content = "",
			CreatedAt = Truncate(DateTimeOffset.UtcNow),
			Tags =
			[
				new NostrEventTag { TagIdentifier = "e", Data = [listed.Id] },
				new NostrEventTag { TagIdentifier = "a", Data = [$"{MakerOffer.NostrKind}:{MakerId}:"] },
				new NostrEventTag { TagIdentifier = "k", Data = [MakerOffer.NostrKind.ToString(System.Globalization.CultureInfo.InvariantCulture)] }
			]
		};

		try
		{
			var signedDeletion = await deletion.ComputeIdAndSignAsync(_key).ConfigureAwait(false);
			await _board.PublishAsync(signedDeletion, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			Logger.LogDebug($"The offers could not be removed from the board: {ex.Message}");
		}
	}

	private Task<JsonObject> HandleRequestAsync(string method, JsonObject request, CancellationToken cancellationToken) =>
		Task.FromResult(method switch
		{
			// A taker checks that the address in an offer leads to the maker that signed the offer.
			"hello" => new JsonObject
			{
				["protocol"] = MakerOffer.OfferType,
				["version"] = MakerServer.ProtocolVersion,
				["makerId"] = MakerId
			},
			"fill" => Fill(request),
			"sign" => Sign(request),
			"cancel" => Cancel(request),
			_ => throw new NotSupportedException($"The method '{method}' is not known.")
		});

	/// <summary>A taker has this long to come back with the transaction.</summary>
	private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(3);

	/// <summary>After the maker signed, its coins wait this long for the transaction to arrive before they are offered again.</summary>
	private static readonly TimeSpan SignedSessionLifetime = TimeSpan.FromMinutes(10);

	private readonly Lock _sessionLock = new();
	private Session? _session;

	/// <summary>
	/// The coinjoin of one taker that the maker takes part in, with one of its offers. A maker serves one taker at a time,
	/// so two of its offers never meet in one coinjoin, where they would pass for a match of each other.
	/// </summary>
	/// <param name="Rates">The prices of the wallet when the taker took the offer.</param>
	/// <param name="OfferFeeRate">The mining fee rate of the offer when the taker took it.</param>
	/// <param name="FeeRate">The mining fee rate of the coinjoin, as the taker named it.</param>
	private sealed record Session(
		string Id,
		OfferKind Kind,
		SmartCoin[] Coins,
		CoinjoinInput[] Inputs,
		HashSet<Script> Scripts,
		ExitPayment? PaymentRequest,
		TxOut? Payment,
		MakerSettings Rates,
		FeeRate OfferFeeRate,
		FeeRate FeeRate)
	{
		public DateTimeOffset Expiry { get; set; }

		/// <summary>The maker signed a coinjoin for this session. It signs only one.</summary>
		public bool IsSigned { get; set; }
	}

	/// <summary>
	/// A taker takes an offer. The maker answers with the coins of the offer, the transactions that created them and
	/// addresses for its outputs, and keeps the coins for this taker for a while.
	/// </summary>
	/// <remarks>
	/// A taker learns the coins of the maker here without paying anything. In JoinMarket a taker must first commit to a coin
	/// of its own (PoDLE) so that it cannot ask again and again: the "commitment" of the request is the place for it.
	/// </remarks>
	private JsonObject Fill(JsonObject request)
	{
		var wallet = _getWallet();
		if (wallet is not { MakerSettings: { Enabled: true } settings, CanSign: true })
		{
			throw new InvalidOperationException("The maker takes no requests now.");
		}

		var offerId = CoinjoinMessages.GetString(request, "offer");
		var kind = CoinjoinMessages.GetKind(request);
		var value = CoinjoinMessages.GetLong(request, "value");
		var feeRate = CoinjoinMessages.GetFeeRate(request);

		// The coins of the maker wait with the coinjoin until it confirms: it joins none that pays the miners less than
		// the offer says. A coinjoin may pay more. That costs the maker nothing: for its own part of the mining fee
		// it pays the rate of the offer.
		var offerFeeRate = new FeeRate(settings.FeeRate);
		if (feeRate < offerFeeRate)
		{
			throw new InvalidOperationException($"The maker joins no coinjoin below {CoinjoinMessages.FeeRateToString(offerFeeRate)} sat/vB.");
		}

		lock (_sessionLock)
		{
			ReleaseExpiredSession();
			if (_session is not null)
			{
				throw new InvalidOperationException("The maker is busy with another taker.");
			}

			// The offer as the taker read it must be what the wallet offers now.
			var offer = MakerLiquidity.SelectOffers(wallet.Coins, settings, _network)
				.FirstOrDefault(x => x.Id == offerId && x.Kind == kind && x.Value.Satoshi == value)
				?? throw new InvalidOperationException("The offer is not listed any more.");

			TxOut? payment = null;
			if (offer.Payment is { } paymentRequest)
			{
				var paymentScript = MakerLiquidity.TryGetPaymentScript(paymentRequest, _network)
					?? throw new InvalidOperationException("The payment cannot be made.");
				payment = new TxOut(paymentRequest.Amount, paymentScript);
			}

			// The taker makes up to 2 outputs of an Entry or Split offer. The others have one output for the wallet,
			// but for an Exit offer that pays out its whole coin: that one has the payment and nothing else.
			var isWholeCoin = payment is not null && Settlement.ExitOutputCount(offer.Coins.Sum(x => x.Amount), payment.Value) == 1;
			var scripts = isWholeCoin ? [] : wallet.GetOutputScripts(Settlement.IsFlexible(kind) ? 2 : 1);

			var session = new Session(
				Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
				kind,
				offer.Coins,
				[.. offer.Coins.Select(x => new CoinjoinInput(x.Outpoint, x.Amount, AnonymityPoints.InputScore(x.Transaction.Transaction, x.Index), x.AnonymityPoints!.Value))],
				[.. scripts],
				offer.Payment,
				payment,
				settings,
				offerFeeRate,
				feeRate)
			{
				Expiry = DateTimeOffset.UtcNow + SessionLifetime
			};

			foreach (var coin in session.Coins)
			{
				coin.CoinJoinInProgress = true;
			}

			_session = session;
			_ = ReleaseLaterAsync(session);

			return new JsonObject
			{
				["session"] = session.Id,
				["makerId"] = MakerId,
				["offer"] = offer.Id,
				["kind"] = MakerOffer.KindName(kind),
				["buyRate"] = CoinjoinMessages.RateToString(settings.BuyRate),
				["sellRate"] = CoinjoinMessages.RateToString(Settlement.HasSellRate(kind) ? settings.SellRate : 0),
				["feeRate"] = CoinjoinMessages.FeeRateToString(offerFeeRate),
				["inputs"] = new JsonArray([.. session.Coins.Select(x => new JsonObject
				{
					["txid"] = x.TransactionId.ToString(),
					["index"] = x.Index,
					["origin"] = x.Transaction.Transaction.ToHex()
				})]),
				["scripts"] = new JsonArray([.. scripts.Select(x => (JsonNode)x.ToHex())]),
				["payment"] = payment is null
					? null
					: new JsonObject
					{
						["script"] = payment.ScriptPubKey.ToHex(),
						["amount"] = payment.Value.Satoshi
					},
				["bond"] = null // Reserved for the proof of a fidelity bond.
			};
		}
	}

	/// <summary>The taker comes back with the transaction. The maker checks what it gets and signs its inputs.</summary>
	private JsonObject Sign(JsonObject request)
	{
		var wallet = _getWallet() ?? throw new InvalidOperationException("The maker takes no requests now.");

		lock (_sessionLock)
		{
			ReleaseExpiredSession();
			if (_session is not { IsSigned: false } session || session.Id != CoinjoinMessages.GetString(request, "session"))
			{
				throw new InvalidOperationException("The session is not known or it is over.");
			}

			var transaction = Transaction.Parse(CoinjoinMessages.GetString(request, "transaction"), _network);
			var origins = CoinjoinTransaction.IndexOrigins(CoinjoinMessages.GetTransactions(request, "origins", _network));
			var walletScripts = wallet.Coins.Select(x => x.ScriptPubKey).ToHashSet();

			var entitlement = CoinjoinTransaction.VerifyAsMaker(
				transaction, origins, session.Kind, session.Inputs, session.Scripts, session.Payment, walletScripts.Contains,
				Settlement.PointPrice(session.Rates.BuyRate, session.OfferFeeRate),
				Settlement.PointPrice(session.Rates.SellRate, session.OfferFeeRate),
				session.OfferFeeRate,
				session.FeeRate);

			var spentOutputs = CoinjoinTransaction.GetSpentOutputs(transaction, origins);
			var ownOutpoints = session.Inputs.Select(x => x.Outpoint).ToHashSet();
			var witnesses = wallet.Sign(transaction, spentOutputs)
				.Where(x => ownOutpoints.Contains(transaction.Inputs[x.Key].PrevOut))
				.ToArray();
			if (witnesses.Length != ownOutpoints.Count)
			{
				throw new InvalidOperationException("The maker could not sign its inputs.");
			}

			session.IsSigned = true;
			session.Expiry = DateTimeOffset.UtcNow + SignedSessionLifetime;
			_ = ReleaseLaterAsync(session);

			// The taker can broadcast the coinjoin at any time, or never. From now on the payment is offered only
			// with this coin, so that whatever else is signed for it cannot be valid together with this coinjoin.
			if (session.PaymentRequest is { } paid)
			{
				var isWholeCoin = session.Payment is { } payment && Settlement.ExitOutputCount(session.Coins.Sum(x => x.Amount), payment.Value) == 1;
				wallet.ReplacePayment(paid, paid with { Coin = session.Coins[0].Outpoint, IsWholeCoin = isWholeCoin });
			}

			// What was signed away is not offered any more.
			TriggerRound();

			Logger.LogInfo($"Signed {witnesses.Length} input(s) of the coinjoin {transaction.GetHash()} of a taker for the {session.Kind} offer. The outputs of this wallet are owed {entitlement.Satoshi} sats.");

			return new JsonObject
			{
				["witnesses"] = new JsonArray([.. witnesses.Select(x => new JsonObject
				{
					["index"] = x.Key,
					["witness"] = Convert.ToHexString(x.Value.ToBytes()).ToLowerInvariant()
				})])
			};
		}
	}

	/// <summary>The taker does not need the maker after all: the coins are free again at once.</summary>
	private JsonObject Cancel(JsonObject request)
	{
		lock (_sessionLock)
		{
			if (_session is { IsSigned: false } session && session.Id == CoinjoinMessages.GetString(request, "session"))
			{
				session.Expiry = DateTimeOffset.MinValue;
				ReleaseExpiredSession();
				TriggerRound();
			}
		}

		return [];
	}

	private async Task ReleaseLaterAsync(Session session)
	{
		try
		{
			await Task.Delay(session.Expiry - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1)).ConfigureAwait(false);

			// The coins are offered again.
			TriggerRound();
		}
		catch (Exception ex)
		{
			Logger.LogDebug(ex);
		}
	}

	/// <summary>Gives the coins of a session back when its time is up. A coin that was spent meanwhile needs nothing.</summary>
	/// <remarks>Call it with <see cref="_sessionLock"/> held.</remarks>
	private void ReleaseExpiredSession()
	{
		if (_session is { } session && (session.Expiry <= DateTimeOffset.UtcNow || session.Coins.All(x => x.IsSpent())))
		{
			foreach (var coin in session.Coins)
			{
				coin.CoinJoinInProgress = false;
			}

			_session = null;
		}
	}

	private void SetStatus(MakerStatus status)
	{
		Status = status;
		_eventBus.Publish(new MakerStatusChanged(status));
	}

	/// <summary>A Nostr event tells its time in whole seconds.</summary>
	private static DateTimeOffset Truncate(DateTimeOffset time) =>
		DateTimeOffset.FromUnixTimeSeconds(time.ToUnixTimeSeconds());

	public override async Task StopAsync(CancellationToken cancellationToken)
	{
		await base.StopAsync(cancellationToken).ConfigureAwait(false);

		using var removalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		removalCts.CancelAfter(TimeSpan.FromSeconds(10));
		try
		{
			await RemoveListingAsync(removalCts.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			// The offer expires by itself.
		}

		if (_server is not null)
		{
			await _server.StopAsync(cancellationToken).ConfigureAwait(false);
			_server.Dispose();
		}
	}

	public override void Dispose()
	{
		_key.Dispose();
		base.Dispose();
		GC.SuppressFinalize(this);
	}
}
