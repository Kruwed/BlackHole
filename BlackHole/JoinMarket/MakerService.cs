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

	/// <summary>The wallet has no matched coin to offer.</summary>
	NoMatchedCoins,

	/// <summary>Takers cannot reach this computer: an onion service needs Tor.</summary>
	NotReachable,

	/// <summary>The offer is listed.</summary>
	Listed,

	/// <summary>The offer could not be listed. It is tried again.</summary>
	Failed
}

public record MakerStatus(MakerState State, MakerOffer? Offer = null, string? Error = null);

/// <summary>
/// The maker side of a wallet: keeps the offer of the wallet listed while its owner wants that, and answers the takers.
/// </summary>
/// <remarks>
/// The name of the maker and its onion service are new every time the application starts, so that the offers of two days
/// cannot be linked by them. A fidelity bond, which makes a name costly and lasting, will be added later, and so will
/// the proof of a taker that it owns coins (PoDLE): the place for both is the answer to a request.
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

		var maxAmount = MakerLiquidity.MaxAmount(coins);
		if (maxAmount == Money.Zero)
		{
			await RemoveListingAsync(cancellationToken).ConfigureAwait(false);
			return new MakerStatus(MakerState.NoMatchedCoins);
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

		// An offer that says the same as the listed one stays until it is time to list it again.
		if (Status is { State: MakerState.Listed, Offer: { } listed }
			&& _listedEvent is not null
			&& listed.Endpoint == _endpoint && listed.BuyRate == settings.BuyRate && listed.SellRate == settings.SellRate && listed.MaxAmount == maxAmount
			&& listed.MinFeeRate == settings.MinFeeRate
			&& DateTimeOffset.UtcNow - listed.CreatedAt < DefaultPeriod)
		{
			return Status;
		}

		var offer = new MakerOffer(MakerId, _network, _endpoint, settings.BuyRate, settings.SellRate, maxAmount, Truncate(DateTimeOffset.UtcNow))
		{
			MinFeeRate = settings.MinFeeRate
		};
		var signedEvent = await offer.ToNostrEvent().ComputeIdAndSignAsync(_key).ConfigureAwait(false);
		await _board.PublishAsync(signedEvent, cancellationToken).ConfigureAwait(false);
		_listedEvent = signedEvent;

		return new MakerStatus(MakerState.Listed, offer);
	}

	/// <summary>Asks the board to forget the offer. An offer that stays listed anyway expires by itself.</summary>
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
			Logger.LogDebug($"The offer could not be removed from the board: {ex.Message}");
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
			_ => throw new NotSupportedException($"The method '{method}' is not known.")
		});

	/// <summary>A taker has this long to come back with the transaction.</summary>
	private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(3);

	/// <summary>After the maker signed, its coins wait this long for the transaction to arrive before they are offered again.</summary>
	private static readonly TimeSpan SignedSessionLifetime = TimeSpan.FromMinutes(10);

	private readonly Lock _sessionLock = new();
	private Session? _session;

	/// <summary>The coinjoin of one taker that the maker takes part in. A maker serves one taker at a time.</summary>
	private sealed record Session(
		string Id,
		SmartCoin[] Coins,
		CoinjoinInput[] Inputs,
		HashSet<Script> Scripts,
		Money ValueTarget,
		MakerSettings Rates,
		FeeRate FeeRate)
	{
		public DateTimeOffset Expiry { get; set; }
	}

	/// <summary>
	/// A taker asks the maker to join its coinjoin with a value target. The maker answers with the coins it brings,
	/// the transactions that created them and addresses for its outputs, and keeps the coins for this taker for a while.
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

		var amount = Money.Satoshis(CoinjoinMessages.GetLong(request, "amount"));
		var feeRate = CoinjoinMessages.GetFeeRate(request);
		var outputCount = (int)CoinjoinMessages.GetLong(request, "outputs");
		if (amount < Settlement.MinOutput || outputCount is < 1 or > CoinjoinMessages.MaxOutputsPerParticipant)
		{
			throw new InvalidOperationException("The request is out of range.");
		}

		// The coins of the maker wait with the coinjoin until it confirms: it joins none that pays the miners too little.
		if (feeRate.SatoshiPerByte < settings.MinFeeRate)
		{
			throw new InvalidOperationException($"The maker joins no coinjoin below {settings.MinFeeRate.ToString(System.Globalization.CultureInfo.InvariantCulture)} sat/vB.");
		}

		lock (_sessionLock)
		{
			ReleaseExpiredSession();
			if (_session is not null)
			{
				throw new InvalidOperationException("The maker is busy with another taker.");
			}

			var coins = SelectCoins(MakerLiquidity.SelectCoins(wallet.Coins).Where(x => x.AnonymityPoints is not null).ToArray(), amount)
				?? throw new InvalidOperationException("The maker cannot bring that much.");

			var session = new Session(
				Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
				coins,
				[.. coins.Select(x => new CoinjoinInput(x.Outpoint, x.Amount, AnonymityPoints.InputScore(x.Transaction.Transaction, x.Index), x.AnonymityPoints!.Value))],
				[.. wallet.GetOutputScripts(outputCount)],
				amount,
				settings,
				feeRate)
			{
				Expiry = DateTimeOffset.UtcNow + SessionLifetime
			};

			foreach (var coin in coins)
			{
				coin.CoinJoinInProgress = true;
			}

			_session = session;
			_ = ReleaseLaterAsync(session);

			return new JsonObject
			{
				["session"] = session.Id,
				["makerId"] = MakerId,
				["buyRate"] = settings.BuyRate.Satoshi,
				["sellRate"] = settings.SellRate.Satoshi,
				["inputs"] = new JsonArray([.. coins.Select(x => new JsonObject
				{
					["txid"] = x.TransactionId.ToString(),
					["index"] = x.Index,
					["origin"] = x.Transaction.Transaction.ToHex()
				})]),
				["scripts"] = new JsonArray([.. session.Scripts.Select(x => (JsonNode)x.ToHex())]),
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
			if (_session is not { } session || session.Id != CoinjoinMessages.GetString(request, "session"))
			{
				throw new InvalidOperationException("The session is not known or it is over.");
			}

			var transaction = Transaction.Parse(CoinjoinMessages.GetString(request, "transaction"), _network);
			var origins = CoinjoinTransaction.IndexOrigins(CoinjoinMessages.GetTransactions(request, "origins", _network));
			var walletScripts = wallet.Coins.Select(x => x.ScriptPubKey).ToHashSet();

			var entitlement = CoinjoinTransaction.VerifyAsMaker(
				transaction, origins, session.Inputs, session.Scripts, walletScripts.Contains,
				session.ValueTarget, session.Rates.BuyRate, session.Rates.SellRate, session.FeeRate);

			var spentOutputs = CoinjoinTransaction.GetSpentOutputs(transaction, origins);
			var ownOutpoints = session.Inputs.Select(x => x.Outpoint).ToHashSet();
			var witnesses = wallet.Sign(transaction, spentOutputs)
				.Where(x => ownOutpoints.Contains(transaction.Inputs[x.Key].PrevOut))
				.ToArray();
			if (witnesses.Length != ownOutpoints.Count)
			{
				throw new InvalidOperationException("The maker could not sign its inputs.");
			}

			session.Expiry = DateTimeOffset.UtcNow + SignedSessionLifetime;
			_ = ReleaseLaterAsync(session);
			Logger.LogInfo($"Signed {witnesses.Length} input(s) of the coinjoin {transaction.GetHash()} of a taker. The outputs of this wallet are owed {entitlement.Satoshi} sats.");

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

	/// <summary>The fewest sats of the offered coins that reach the amount, so that as little as possible is left without a match.</summary>
	private static SmartCoin[]? SelectCoins(SmartCoin[] offered, Money amount)
	{
		SmartCoin[]? best = null;
		for (var mask = 1; mask < 1 << offered.Length; mask++)
		{
			var subset = offered.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
			Money sum = subset.Sum(x => x.Amount);
			if (sum >= amount && (best is null || sum < (Money)best.Sum(x => x.Amount)))
			{
				best = subset;
			}
		}

		return best;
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
