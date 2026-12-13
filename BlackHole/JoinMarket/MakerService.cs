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
	private readonly Func<(MakerSettings Settings, IEnumerable<SmartCoin> Coins)?> _getWallet;
	private readonly Func<int, CancellationToken, Task<string?>> _publishEndpoint;
	private readonly EventBus _eventBus;
	private readonly ECPrivKey _key;

	private MakerServer? _server;
	private string? _endpoint;
	private NostrEvent? _listedEvent;

	/// <param name="getWallet">What the open wallet decided about offers and its coins, <c>null</c> if no wallet is open.</param>
	/// <param name="publishEndpoint">Makes a port of this computer reachable for takers and tells where, <c>null</c> if that is not possible.</param>
	public MakerService(
		IOfferBoard board,
		Network network,
		Func<(MakerSettings Settings, IEnumerable<SmartCoin> Coins)?> getWallet,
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
		if (_getWallet() is not { Settings: { Enabled: true } settings, Coins: var coins })
		{
			await RemoveListingAsync(cancellationToken).ConfigureAwait(false);
			return new MakerStatus(MakerState.Off);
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

		var offer = new MakerOffer(MakerId, _network, _endpoint, settings.BuyRate, settings.SellRate, maxAmount, Truncate(DateTimeOffset.UtcNow));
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
		method switch
		{
			// A taker checks that the address in an offer leads to the maker that signed the offer.
			"hello" => Task.FromResult(new JsonObject
			{
				["protocol"] = MakerOffer.OfferType,
				["version"] = MakerServer.ProtocolVersion,
				["makerId"] = MakerId
			}),
			_ => throw new NotSupportedException($"The method '{method}' is not known.")
		};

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
