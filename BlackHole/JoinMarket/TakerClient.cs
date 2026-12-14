using System.Globalization;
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
		var transactionPoints = await resolver
			.TryGetTransactionPointsAsync(new SmartTransaction(origin, new Height.ChainHeight((uint)height), blockHash), cancellationToken)
			.ConfigureAwait(false);
		if (transactionPoints is null)
		{
			return null;
		}

		return new CoinjoinInput(
			outpoint,
			claimed.Value,
			AnonymityPoints.InputScore(origin, outpoint.N),
			AnonymityPoints.CoinPoints(transactionPoints.Value, AnonymityPoints.OutputScore(origin, outpoint.N)));
	}
}

/// <param name="Transaction">The signed coinjoin, ready to be broadcast.</param>
/// <param name="FailedMakers">The makers that were asked and did not take part, with the reason.</param>
public record TakerResult(Transaction Transaction, CoinjoinPlan Plan, IReadOnlyDictionary<string, string> FailedMakers);

/// <summary>
/// The taker of a coinjoin: asks makers for their coins, decides the output amounts, collects the signatures.
/// The taker knows who owns every input and output, which is what lets it settle the anonymity points with every maker.
/// </summary>
public class TakerClient(IMakerTransport transport, IMakerInputVerifier inputVerifier, Network network, RandomnessProvider random)
{
	private const string TakerId = "taker";

	private sealed record MakerAnswer(MakerOffer Offer, Money Amount, string Session, CoinjoinInput[] Inputs, Dictionary<uint256, Transaction> Origins, Script[] Scripts);

	/// <param name="coins">The coins of the taker that go into the coinjoin.</param>
	/// <param name="offers">
	/// The makers to ask. A maker is asked for what the taker needs: as much as the taker brings itself, so that all
	/// of the taker's amount finds a match, or all the maker offers if that is less. Asking for more would make the taker
	/// pay the mining fee of inputs it has no use for. A maker that wants a higher mining fee rate is left out.
	/// </param>
	/// <exception cref="InvalidOperationException">The coinjoin could not be made. Nothing was signed by the taker.</exception>
	public async Task<TakerResult> CreateCoinjoinAsync(
		IMarketWallet wallet,
		IReadOnlyList<SmartCoin> coins,
		IReadOnlyList<MakerOffer> offers,
		FeeRate feeRate,
		CancellationToken cancellationToken)
	{
		if (coins.Count == 0 || offers.Count == 0)
		{
			throw new InvalidOperationException("A coinjoin needs coins of the taker and at least one maker.");
		}

		if (coins.Any(x => !x.ScriptPubKey.IsScriptType(ScriptType.Taproot)))
		{
			throw new InvalidOperationException("Only Taproot coins can be used.");
		}

		// A participant gets at most one output in every layer and one for what is left.
		var outputsPerParticipant = Math.Min(offers.Count + 2, CoinjoinMessages.MaxOutputsPerParticipant);

		var failed = new Dictionary<string, string>();
		var answers = new List<MakerAnswer>();
		var takerOutpoints = coins.Select(x => x.Outpoint).ToHashSet();

		Money needed = coins.Sum(x => x.Amount);
		var fills = offers
			.Select(offer => offer.MinFeeRate > feeRate.SatoshiPerByte
				? Task.FromException<MakerAnswer>(new InvalidOperationException(
					$"The maker joins no coinjoin below {offer.MinFeeRate.ToString(CultureInfo.InvariantCulture)} sat/vB."))
				: FillAsync(offer, Money.Min(offer.MaxAmount, needed), feeRate, outputsPerParticipant, cancellationToken))
			.ToArray();
		for (var i = 0; i < fills.Length; i++)
		{
			try
			{
				var answer = await fills[i].ConfigureAwait(false);

				// No coin may come twice, from two makers or from a maker and the taker.
				if (answer.Inputs.Any(x => takerOutpoints.Contains(x.Outpoint) || answers.Any(a => a.Inputs.Any(y => y.Outpoint == x.Outpoint))))
				{
					throw new InvalidOperationException("The maker offers a coin that is in the coinjoin already.");
				}

				answers.Add(answer);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				failed[offers[i].MakerId] = ex.Message;
			}
		}

		if (answers.Count == 0)
		{
			throw new InvalidOperationException($"No maker joined: {string.Join("; ", failed.Values.Distinct())}");
		}

		var taker = new CoinjoinParticipant(
			TakerId,
			IsTaker: true,
			[.. coins.Select(x => new CoinjoinInput(x.Outpoint, x.Amount, AnonymityPoints.InputScore(x.Transaction.Transaction, x.Index), x.AnonymityPoints ?? 0))],
			Money.Zero,
			Money.Zero,
			Money.Zero);
		var makers = answers.Select(x => new CoinjoinParticipant(x.Offer.MakerId, IsTaker: false, x.Inputs, x.Amount, x.Offer.BuyRate, x.Offer.SellRate));

		var plan = CoinjoinPlanner.Plan([taker, .. makers], feeRate)
			?? throw new InvalidOperationException("The coins of the taker and the makers do not make a coinjoin at this fee rate.");

		var scripts = answers.ToDictionary(x => x.Offer.MakerId, x => x.Scripts);
		scripts[TakerId] = wallet.GetOutputScripts(plan.Participants.Single(x => x.Participant.IsTaker).Outputs.Count);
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

		return new TakerResult(transaction, plan, failed);
	}

	private async Task<MakerAnswer> FillAsync(MakerOffer offer, Money amount, FeeRate feeRate, int outputCount, CancellationToken cancellationToken)
	{
		var answer = await transport.SendAsync(
			offer.Endpoint,
			new JsonObject
			{
				["method"] = "fill",
				["amount"] = amount.Satoshi,
				["feeRate"] = CoinjoinMessages.FeeRateToString(feeRate),
				["outputs"] = outputCount,
				["commitment"] = null // Reserved for the proof that the taker owns a coin (PoDLE).
			},
			cancellationToken).ConfigureAwait(false);

		// The answer must come from the maker that signed the offer, at the prices of the offer.
		if (CoinjoinMessages.GetString(answer, "makerId") != offer.MakerId
			|| CoinjoinMessages.GetLong(answer, "buyRate") != offer.BuyRate.Satoshi
			|| CoinjoinMessages.GetLong(answer, "sellRate") != offer.SellRate.Satoshi)
		{
			throw new InvalidOperationException("The maker does not stand by its offer.");
		}

		var scripts = CoinjoinMessages.GetArray(answer, "scripts")
			.Select(x => Script.FromHex(x!.GetValue<string>()))
			.ToArray();
		if (scripts.Length < outputCount || scripts.Distinct().Count() != scripts.Length || scripts.Any(x => !x.IsScriptType(ScriptType.Taproot)))
		{
			throw new InvalidOperationException("The maker did not give the addresses it was asked for.");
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

			var input = await inputVerifier.VerifyAsync(outpoint, origin, cancellationToken).ConfigureAwait(false)
				?? throw new InvalidOperationException("A coin of the maker is not confirmed, is spent or cannot be checked.");

			// The taker pays the mining fee of matched Taproot inputs only, and of up to 3 of a maker.
			if (!input.IsMatched || !origin.Outputs[(int)outpoint.N].ScriptPubKey.IsScriptType(ScriptType.Taproot) || inputs.Any(x => x.Outpoint == outpoint))
			{
				throw new InvalidOperationException("A coin of the maker is not a matched Taproot coin.");
			}

			inputs.Add(input);
			origins[outpoint.Hash] = origin;
		}

		if (inputs.Count is 0 or > MakerLiquidity.MaxMatchedInputs || inputs.Sum(x => x.Amount) < amount)
		{
			throw new InvalidOperationException("The maker does not bring what it was asked for.");
		}

		return new MakerAnswer(offer, amount, CoinjoinMessages.GetString(answer, "session"), [.. inputs], origins, scripts);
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
