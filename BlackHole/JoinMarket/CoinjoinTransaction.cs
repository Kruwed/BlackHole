using BlackHole.Crypto.Randomness;

namespace BlackHole.JoinMarket;

/// <summary>The coinjoin transaction of a taker with makers: how it is put together and what a maker checks before it signs.</summary>
public static class CoinjoinTransaction
{
	/// <summary>Builds the transaction of a plan. The order of inputs and outputs tells nothing about who owns them.</summary>
	/// <param name="scripts">The output scripts every participant gave, by its id. They are used in the order of its outputs.</param>
	public static Transaction Build(CoinjoinPlan plan, IReadOnlyDictionary<string, Script[]> scripts, Network network, RandomnessProvider random)
	{
		var transaction = network.CreateTransaction();
		transaction.Version = 2;

		var inputs = plan.Participants.SelectMany(x => x.Participant.Inputs).Select(x => x.Outpoint).ToArray().Shuffle(random);
		foreach (var outpoint in inputs)
		{
			transaction.Inputs.Add(new TxIn(outpoint) { Sequence = new Sequence(0xFFFFFFFE) });
		}

		var outputs = plan.Participants
			.SelectMany(x => x.Outputs.Select((amount, i) => new TxOut(amount, scripts[x.Participant.Id][i])))
			.OrderByDescending(x => x.Value)
			.ThenBy(x => x.ScriptPubKey.ToHex(), StringComparer.Ordinal);
		transaction.Outputs.AddRange(outputs);

		return transaction;
	}

	/// <summary>What every input spends, in the order of the inputs.</summary>
	/// <exception cref="InvalidOperationException">An origin transaction is missing or is not the one the input names.</exception>
	public static TxOut[] GetSpentOutputs(Transaction transaction, IReadOnlyDictionary<uint256, Transaction> origins) =>
		transaction.Inputs
			.Select(input => origins.TryGetValue(input.PrevOut.Hash, out var origin) && input.PrevOut.N < origin.Outputs.Count
				? origin.Outputs[(int)input.PrevOut.N]
				: throw new InvalidOperationException($"The origin of the input {input.PrevOut} is missing."))
			.ToArray();

	/// <summary>Origin transactions by id. The id is computed here, so a transaction cannot pass for another one.</summary>
	public static Dictionary<uint256, Transaction> IndexOrigins(IEnumerable<Transaction> origins)
	{
		var result = new Dictionary<uint256, Transaction>();
		foreach (var origin in origins)
		{
			result[origin.GetHash()] = origin;
		}

		return result;
	}

	/// <summary>
	/// What a maker checks before it signs: its coins and only its coins are spent, and its outputs add up to what the rules
	/// give it. The maker computes the point value of the coinjoin and its payment by itself.
	/// </summary>
	/// <param name="ownInputs">The coins the maker offered to the taker.</param>
	/// <param name="ownScripts">The output scripts the maker gave to the taker.</param>
	/// <param name="isOwnScript">Whether any script belongs to the wallet of the maker.</param>
	/// <returns>What the maker is owed.</returns>
	/// <exception cref="InvalidOperationException">The transaction is not acceptable. The message tells why.</exception>
	public static Money VerifyAsMaker(
		Transaction transaction,
		IReadOnlyDictionary<uint256, Transaction> origins,
		IReadOnlyCollection<CoinjoinInput> ownInputs,
		IReadOnlySet<Script> ownScripts,
		Func<Script, bool> isOwnScript,
		Money valueTarget,
		Money buyRate,
		Money sellRate,
		FeeRate feeRate)
	{
		var spentOutputs = GetSpentOutputs(transaction, origins);

		if (transaction.Inputs.Select(x => x.PrevOut).Distinct().Count() != transaction.Inputs.Count)
		{
			throw new InvalidOperationException("An input is spent twice.");
		}

		// The sizes that the fee shares are made of are those of Taproot.
		if (spentOutputs.Concat(transaction.Outputs).Any(x => !x.ScriptPubKey.IsScriptType(ScriptType.Taproot)))
		{
			throw new InvalidOperationException("Only Taproot inputs and outputs are accepted.");
		}

		var ownOutpoints = ownInputs.Select(x => x.Outpoint).ToHashSet();
		for (var i = 0; i < transaction.Inputs.Count; i++)
		{
			var isOffered = ownOutpoints.Contains(transaction.Inputs[i].PrevOut);
			if (isOffered != isOwnScript(spentOutputs[i].ScriptPubKey))
			{
				throw new InvalidOperationException("The transaction spends other coins of the wallet than the ones offered.");
			}
		}

		if (transaction.Inputs.Count(x => ownOutpoints.Contains(x.PrevOut)) != ownOutpoints.Count)
		{
			throw new InvalidOperationException("The transaction does not spend all the coins offered.");
		}

		Money totalIn = spentOutputs.Sum(x => x.Value);
		var miningFee = totalIn - transaction.TotalOut;
		if (miningFee < Settlement.TransactionFee(transaction.Inputs.Count, transaction.Outputs.Count, feeRate))
		{
			throw new InvalidOperationException("The mining fee is lower than agreed.");
		}

		var points = AnonymityPoints.TransactionPoints(transaction, origins);
		var scores = AnonymityPoints.OutputScores(transaction);
		var ownOutputs = transaction.Outputs.Select((output, i) => (output, score: scores[i])).Where(x => ownScripts.Contains(x.output.ScriptPubKey)).ToArray();

		if (ownOutputs.Select(x => x.output.ScriptPubKey).Distinct().Count() != ownOutputs.Length)
		{
			throw new InvalidOperationException("An address is paid twice.");
		}

		var entitlement = Settlement.MakerEntitlement(ownInputs, valueTarget, buyRate, sellRate, points, ownOutputs.Count(x => x.score == 0), feeRate);
		Money received = ownOutputs.Sum(x => x.output.Value);

		if (received < entitlement)
		{
			throw new InvalidOperationException($"The outputs add up to {received.Satoshi} sats, {entitlement.Satoshi} sats are owed.");
		}

		return entitlement;
	}
}
