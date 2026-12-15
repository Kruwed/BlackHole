using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Crypto.Randomness;
using BlackHole.Models;

namespace BlackHole.JoinMarket;

/// <summary>How a taker talks to a maker.</summary>
public interface IMakerTransport
{
	/// <param name="endpoint">Host and port of the maker, as its offer names them.</param>
	Task<JsonObject> SendAsync(string endpoint, JsonObject request, CancellationToken cancellationToken);
}

/// <summary>Requests go over HTTP. The client that is handed in reaches onion services through Tor.</summary>
public class HttpMakerTransport(Func<HttpClient> createClient) : IMakerTransport
{
	public async Task<JsonObject> SendAsync(string endpoint, JsonObject request, CancellationToken cancellationToken)
	{
		using var client = createClient();
		using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
		using var response = await client.PostAsync(new Uri($"http://{endpoint}/"), content, cancellationToken).ConfigureAwait(false);
		var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonObject
			?? throw new FormatException("The maker did not answer with a JSON object.");

		if (!response.IsSuccessStatusCode)
		{
			throw new InvalidOperationException($"The maker refused: {answer["error"]?.ToString() ?? response.StatusCode.ToString()}");
		}

		return answer;
	}
}

/// <summary>Checks a coin that a maker offers and tells what it counts.</summary>
public interface IMakerInputVerifier
{
	/// <returns>The input, or <c>null</c> if the coin is not what the maker says.</returns>
	Task<CoinjoinInput?> VerifyAsync(OutPoint outpoint, Transaction origin, CancellationToken cancellationToken);
}

/// <summary>
/// The Bitcoin full node of the taker tells whether the coin exists and is unspent, and where the inputs of its origin
/// transaction come from, which gives the points the coin carries. A maker cannot claim points it does not have.
/// </summary>
public class RpcMakerInputVerifier(IRPCClient rpcClient, ITransactionStore transactionStore) : IMakerInputVerifier
{
	public async Task<CoinjoinInput?> VerifyAsync(OutPoint outpoint, Transaction origin, CancellationToken cancellationToken)
	{
		var utxo = await rpcClient.GetTxOutAsync(outpoint.Hash, (int)outpoint.N, includeMempool: true, cancellationToken).ConfigureAwait(false);
		var claimed = origin.Outputs[(int)outpoint.N];
		if (utxo is null || utxo.Confirmations < 1 || utxo.TxOut.Value != claimed.Value || utxo.TxOut.ScriptPubKey != claimed.ScriptPubKey)
		{
			return null;
		}

		// The block of the origin transaction, by the number of confirmations of the coin.
		var tip = await rpcClient.GetBlockCountAsync(cancellationToken).ConfigureAwait(false);
		var height = tip - utxo.Confirmations + 1;
		var blockHash = await rpcClient.GetBlockHashAsync(height, cancellationToken).ConfigureAwait(false);

		var resolver = new TransactionPointsResolver(rpcClient, transactionStore);
		var maximumScore = await resolver
			.TryGetMaximumScoreAsync(new SmartTransaction(origin, new Height.ChainHeight((uint)height), blockHash), cancellationToken)
			.ConfigureAwait(false);
		if (maximumScore is null)
		{
			return null;
		}

		return new CoinjoinInput(
			outpoint,
			claimed.Value,
			AnonymityPoints.InputScore(origin, outpoint.N),
			AnonymityPoints.CoinPoints(maximumScore.Value, origin, outpoint.N));
	}
}

/// <param name="Transaction">The signed coinjoin, ready to be broadcast.</param>
/// <param name="LeftOut">The offers that were asked for and are not in the coinjoin, by their key, with the reason.</param>
public record TakerResult(Transaction Transaction, CoinjoinPlan Plan, IReadOnlyDictionary<string, string> LeftOut);

/// <summary>
/// The taker of a coinjoin: takes offers of makers, decides the output amounts, collects the signatures.
/// The taker knows who owns every input and output, which is what lets it settle the anonymity points with every maker.
/// </summary>
public class TakerClient(IMakerTransport transport, IMakerInputVerifier inputVerifier, Network network, RandomnessProvider random)
{
	private const string TakerId = "taker";

	/// <param name="Scripts">The output scripts of the maker in the order of its outputs: the payment of an Exit offer comes first.</param>
	private sealed record MakerAnswer(MakerOffer Offer, string Session, CoinjoinInput[] Inputs, Dictionary<uint256, Transaction> Origins, Script[] Scripts, Money? Payment);

	/// <param name="coins">The coins of the taker that go into the coinjoin.</param>
	/// <param name="offers">
	/// The offers to take. A maker joins a coinjoin with one offer, so of several offers of one maker the largest is taken.
	/// An offer that names a higher fee rate than the coinjoin pays is left out: its maker would refuse.
	/// </param>
	/// <param name="feeRate">
	/// The mining fee rate of the coinjoin. A maker pays the rate of its offer for its own part of the mining fee,
	/// so where the coinjoin pays more, the taker pays the difference.
	/// </param>
	/// <param name="dropCostly">
	/// Leave out an offer when the coinjoin without it is worth more to the taker. Otherwise every offer is in the coinjoin
	/// unless its maker cannot be given what its kind of offer needs.
	/// </param>
	/// <exception cref="InvalidOperationException">The coinjoin could not be made. Nothing was signed by the taker.</exception>
	public async Task<TakerResult> CreateCoinjoinAsync(
		IMarketWallet wallet,
		IReadOnlyList<SmartCoin> coins,
		IReadOnlyList<MakerOffer> offers,
		FeeRate feeRate,
		bool dropCostly,
		CancellationToken cancellationToken)
	{
		if (coins.Count == 0 || offers.Count == 0)
		{
			throw new InvalidOperationException("A coinjoin needs coins of the taker and at least one offer of a maker.");
		}

		if (coins.Any(x => !x.ScriptPubKey.IsScriptType(ScriptType.Taproot)))
		{
			throw new InvalidOperationException("Only Taproot coins can be used.");
		}

		var leftOut = new Dictionary<string, string>();
		var asked = new List<MakerOffer>();
		foreach (var sameMaker in offers.GroupBy(x => x.MakerId))
		{
			var chosen = sameMaker.MaxBy(x => x.Value)!;
			foreach (var other in sameMaker.Where(x => x != chosen))
			{
				leftOut[other.Key] = "A maker joins a coinjoin with one offer at a time.";
			}

			if (chosen.AcceptsFeeRate(feeRate))
			{
				asked.Add(chosen);
			}
			else
			{
				leftOut[chosen.Key] = $"The maker joins no coinjoin below {CoinjoinMessages.FeeRateToString(chosen.FeeRate)} sat/vB.";
			}
		}

		var answers = new List<MakerAnswer>();
		var takerOutpoints = coins.Select(x => x.Outpoint).ToHashSet();

		var fills = asked.Select(offer => FillAsync(offer, feeRate, cancellationToken)).ToArray();
		for (var i = 0; i < fills.Length; i++)
		{
			try
			{
				var answer = await fills[i].ConfigureAwait(false);

				// No coin may come twice, from two makers or from a maker and the taker.
				if (answer.Inputs.Any(x => takerOutpoints.Contains(x.Outpoint) || answers.Any(a => a.Inputs.Any(y => y.Outpoint == x.Outpoint))))
				{
					Release(answer);
					throw new InvalidOperationException("The maker offers a coin that is in the coinjoin already.");
				}

				answers.Add(answer);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				leftOut[asked[i].Key] = ex.Message;
			}
		}

		if (answers.Count == 0)
		{
			throw new InvalidOperationException($"No maker joined: {string.Join("; ", leftOut.Values.Distinct())}");
		}

		// What a point of its own is worth to the taker is what its wallet pays and asks for a point as a maker:
		// its two rates at the fee rate it posts with its own offers.
		var takerRates = wallet.MakerSettings;
		var taker = new CoinjoinParticipant(
			TakerId,
			Kind: null,
			[.. coins.Select(x => new CoinjoinInput(x.Outpoint, x.Amount, AnonymityPoints.InputScore(x.Transaction.Transaction, x.Index), x.AnonymityPoints ?? 0))],
			takerRates.BuyPrice,
			takerRates.SellPrice);
		var makers = answers.Select(x => new CoinjoinParticipant(x.Offer.Key, x.Offer.Kind, x.Inputs, x.Offer.BuyPrice, x.Offer.SellPrice, x.Payment, x.Offer.FeeRate));

		var plan = CoinjoinPlanner.PlanBest([taker, .. makers], feeRate, dropCostly, out var notPlanned);
		foreach (var (key, isCostly) in notPlanned)
		{
			leftOut[key] = isCostly
				? "The coinjoin is worth more to this wallet without the offer."
				: "The maker could not be given the matches its offer needs with the coins of this coinjoin.";
			Release(answers.Single(x => x.Offer.Key == key));
		}

		answers.RemoveAll(x => leftOut.ContainsKey(x.Offer.Key));
		if (plan is null)
		{
			foreach (var answer in answers)
			{
				Release(answer);
			}

			throw new InvalidOperationException("The coins of the taker and the offers of the makers do not make a coinjoin at this fee rate: the taker or a maker could not be given the matches it needs.");
		}

		try
		{
			var scripts = answers.ToDictionary(x => x.Offer.Key, x => x.Scripts);
			scripts[TakerId] = wallet.GetOutputScripts(plan.Taker.Outputs.Count);
			var transaction = CoinjoinTransaction.Build(plan, scripts, network, random);

			var origins = new Dictionary<uint256, Transaction>();
			foreach (var origin in answers.SelectMany(x => x.Origins.Values).Concat(coins.Select(x => x.Transaction.Transaction)))
			{
				origins[origin.GetHash()] = origin;
			}

			var spentOutputs = CoinjoinTransaction.GetSpentOutputs(transaction, origins);

			// Every maker checks the transaction by itself and signs its inputs. If one does not, there is no coinjoin.
			var signRequests = answers.Select(x => SignAsync(x, transaction, origins.Values, cancellationToken)).ToArray();
			foreach (var witnesses in await Task.WhenAll(signRequests).ConfigureAwait(false))
			{
				foreach (var (index, witness) in witnesses)
				{
					transaction.Inputs[index].WitScript = witness;
				}
			}

			foreach (var (index, witness) in wallet.Sign(transaction, spentOutputs))
			{
				transaction.Inputs[index].WitScript = witness;
			}

			var validator = transaction.CreateValidator(spentOutputs);
			for (var i = 0; i < transaction.Inputs.Count; i++)
			{
				ScriptError? error = validator.ValidateInput(i).Error;
				if (error.HasValue)
				{
					throw new InvalidOperationException($"The signature of the input {transaction.Inputs[i].PrevOut} is not valid: {error.Value}");
				}
			}

			return new TakerResult(transaction, plan, leftOut);
		}
		catch
		{
			// The makers that did not sign get their coins back at once. One that signed waits for the coinjoin by itself.
			foreach (var answer in answers)
			{
				Release(answer);
			}

			throw;
		}
	}

	private async Task<MakerAnswer> FillAsync(MakerOffer offer, FeeRate feeRate, CancellationToken cancellationToken)
	{
		var answer = await transport.SendAsync(
			offer.Endpoint,
			new JsonObject
			{
				["method"] = "fill",
				["offer"] = offer.OfferId,
				["kind"] = MakerOffer.KindName(offer.Kind),
				["value"] = offer.Value.Satoshi,
				["feeRate"] = CoinjoinMessages.FeeRateToString(feeRate),
				["commitment"] = null // Reserved for the proof that the taker owns a coin (PoDLE).
			},
			cancellationToken).ConfigureAwait(false);

		var session = CoinjoinMessages.GetString(answer, "session");
		try
		{
			return await ReadFillAsync(offer, session, answer, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			// The maker keeps its coins for this taker. It is told that it need not.
			_ = CancelAsync(offer.Endpoint, session);
			throw;
		}
	}

	private async Task<MakerAnswer> ReadFillAsync(MakerOffer offer, string session, JsonObject answer, CancellationToken cancellationToken)
	{
		// The answer must come from the maker that signed the offer, for the kind of offer, at the prices and with
		// the fee rate that are listed.
		if (CoinjoinMessages.GetString(answer, "makerId") != offer.MakerId
			|| CoinjoinMessages.GetKind(answer) != offer.Kind
			|| CoinjoinMessages.GetRate(answer, "buyRate") != offer.BuyRate
			|| CoinjoinMessages.GetRate(answer, "sellRate") != offer.SellRate
			|| CoinjoinMessages.GetFeeRate(answer) != offer.FeeRate)
		{
			throw new InvalidOperationException("The maker does not stand by its offer.");
		}

		var inputs = new List<CoinjoinInput>();
		var origins = new Dictionary<uint256, Transaction>();
		foreach (var node in CoinjoinMessages.GetArray(answer, "inputs"))
		{
			var item = node as JsonObject ?? throw new FormatException("An input is not described.");
			var origin = Transaction.Parse(CoinjoinMessages.GetString(item, "origin"), network);
			var outpoint = new OutPoint(origin.GetHash(), (uint)CoinjoinMessages.GetLong(item, "index"));
			if (outpoint.Hash.ToString() != CoinjoinMessages.GetString(item, "txid") || outpoint.N >= origin.Outputs.Count)
			{
				throw new InvalidOperationException("The maker sent a transaction that does not create its coin.");
			}

			if (inputs.Count >= Settlement.InputCount(offer.Kind) || inputs.Any(x => x.Outpoint == outpoint))
			{
				throw new InvalidOperationException("The maker does not bring what its kind of offer says.");
			}

			var input = await inputVerifier.VerifyAsync(outpoint, origin, cancellationToken).ConfigureAwait(false)
				?? throw new InvalidOperationException("A coin of the maker is not confirmed, is spent or cannot be checked.");

			// The sizes that the mining fees are made of are those of Taproot. A coin that enters the pool has no match yet,
			// and the coins of the other kinds of offers have one: they are what fills the taker's matching inputs.
			if (!origin.Outputs[(int)outpoint.N].ScriptPubKey.IsScriptType(ScriptType.Taproot)
				|| (offer.Kind != OfferKind.Entry && !input.IsMatched))
			{
				throw new InvalidOperationException(offer.Kind == OfferKind.Entry
					? "The coin of the maker is not a Taproot coin."
					: "A coin of the maker is not a matched Taproot coin.");
			}

			inputs.Add(input);
			origins[outpoint.Hash] = origin;
		}

		if (inputs.Count != Settlement.InputCount(offer.Kind))
		{
			throw new InvalidOperationException("The maker does not bring what its kind of offer says.");
		}

		var scripts = CoinjoinMessages.GetArray(answer, "scripts")
			.Select(x => Script.FromHex(x!.GetValue<string>()))
			.ToList();
		Money inputSum = inputs.Sum(x => x.Amount);
		Money? payment = null;
		Money listed;

		if (offer.Kind == OfferKind.Exit)
		{
			var paymentItem = answer["payment"] as JsonObject ?? throw new InvalidOperationException("The maker does not tell the payment of its Exit offer.");
			payment = Money.Satoshis(CoinjoinMessages.GetLong(paymentItem, "amount"));

			// A payment of exactly the amount of the coin takes the whole coin. Any other leaves a change.
			if (payment < Settlement.MinOutput || (payment != inputSum && payment > inputSum - Settlement.MinOutput))
			{
				throw new InvalidOperationException("The payment of the maker does not fit its coin.");
			}

			// The outputs of the maker in their order: the payment, then the change if there is one.
			// The offer is listed for the larger of the two.
			scripts.Insert(0, CoinjoinMessages.GetScript(paymentItem, "script"));
			listed = Money.Max(payment, inputSum - payment);
		}
		else
		{
			// A Merge offer is listed for the larger of its two coins. The other kinds have one coin.
			listed = inputs.Max(x => x.Amount)!;
		}

		if (listed != offer.Value)
		{
			throw new InvalidOperationException("The maker does not stand by its offer.");
		}

		var outputsToPay = payment is null ? Settlement.MaxOutputCount(offer.Kind) : Settlement.ExitOutputCount(inputSum, payment);
		if (scripts.Count < outputsToPay || scripts.Distinct().Count() != scripts.Count || scripts.Any(x => !x.IsScriptType(ScriptType.Taproot)))
		{
			throw new InvalidOperationException("The maker did not give the addresses its kind of offer needs.");
		}

		return new MakerAnswer(offer, session, [.. inputs], origins, [.. scripts], payment);
	}

	/// <summary>Tells a maker that it is not needed. Whether it hears that or not, its coins are free again after a while.</summary>
	private void Release(MakerAnswer maker) => _ = CancelAsync(maker.Offer.Endpoint, maker.Session);

	private async Task CancelAsync(string endpoint, string session)
	{
		try
		{
			using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
			await transport.SendAsync(endpoint, new JsonObject { ["method"] = "cancel", ["session"] = session }, timeoutCts.Token).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			Logger.LogDebug($"A maker could not be told that it is not needed: {ex.Message}");
		}
	}

	private async Task<Dictionary<int, WitScript>> SignAsync(MakerAnswer maker, Transaction transaction, IEnumerable<Transaction> origins, CancellationToken cancellationToken)
	{
		var answer = await transport.SendAsync(
			maker.Offer.Endpoint,
			new JsonObject
			{
				["method"] = "sign",
				["session"] = maker.Session,
				["transaction"] = transaction.ToHex(),
				["origins"] = new JsonArray([.. origins.Select(x => (JsonNode)x.ToHex())])
			},
			cancellationToken).ConfigureAwait(false);

		var ownOutpoints = maker.Inputs.Select(x => x.Outpoint).ToHashSet();
		var witnesses = new Dictionary<int, WitScript>();
		foreach (var node in CoinjoinMessages.GetArray(answer, "witnesses"))
		{
			var item = node as JsonObject ?? throw new FormatException("A signature is not described.");
			var index = (int)CoinjoinMessages.GetLong(item, "index");

			// A maker signs its own inputs and nothing else.
			if (index >= transaction.Inputs.Count || !ownOutpoints.Contains(transaction.Inputs[index].PrevOut))
			{
				throw new InvalidOperationException("The maker sent a signature for an input that is not its own.");
			}

			witnesses[index] = new WitScript(Convert.FromHexString(CoinjoinMessages.GetString(item, "witness")));
		}

		if (witnesses.Count != ownOutpoints.Count)
		{
			throw new InvalidOperationException("The maker did not sign all its inputs.");
		}

		return witnesses;
	}
}
