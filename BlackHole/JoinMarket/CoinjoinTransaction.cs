using BlackHole.Crypto.Randomness;

namespace BlackHole.JoinMarket;

/// <summary>The coinjoin transaction of a taker with makers: how it is put together and what a maker checks before it signs.</summary>
public static class CoinjoinTransaction
{
	/// <summary>Builds the transaction of a plan. The order of inputs and outputs tells nothing about who owns them.</summary>
	/// <param name="scripts">The output scripts of every participant, by its id. They are used in the order of its outputs.</param>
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
			.SelectMany(x => x.Outputs.Select((output, i) => new TxOut(output.Amount, scripts[x.Participant.Id][i])))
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
	/// What a maker checks before it signs: its coins and only its coins are spent, its outputs are what its kind of offer
	/// accepts, and they add up to what the rules give it. The maker computes the points of its outputs and its payment by itself.
	/// </summary>
	/// <param name="kind">The kind of the offer the taker took.</param>
	/// <param name="ownInputs">The coins of the offer.</param>
	/// <param name="ownScripts">The output scripts the maker gave to the taker.</param>
	/// <param name="payment">
	/// Exit: where the payment goes and its exact amount. An amount that is exactly the amount of the coin means the whole
	/// coin: the payment is then the one output of the maker, and it is what the maker is owed.
	/// </param>
	/// <param name="isOwnScript">Whether any script belongs to the wallet of the maker.</param>
	/// <param name="buyPrice">Sats the maker pays for the first point a coin gains: the buying rate of its offer at the fee rate of its offer.</param>
	/// <param name="sellPrice">Sats the maker asks for the first point of a coin that loses points: the selling rate of its offer at the fee rate of its offer.</param>
	/// <param name="offerFeeRate">
	/// The mining fee rate the maker posted with its offer: it joins no coinjoin that pays less, it pays this rate
	/// for its own part of the mining fee, and it is paid the penalty for a change output at this rate.
	/// </param>
	/// <param name="feeRate">
	/// The mining fee rate of the coinjoin, as the taker named it. The transaction must pay it. What the maker is owed
	/// does not depend on it, so a taker gains nothing by naming another rate than it pays.
	/// </param>
	/// <returns>What the maker is owed.</returns>
	/// <exception cref="InvalidOperationException">The transaction is not acceptable. The message tells why.</exception>
	public static Money VerifyAsMaker(
		Transaction transaction,
		IReadOnlyDictionary<uint256, Transaction> origins,
		OfferKind kind,
		IReadOnlyCollection<CoinjoinInput> ownInputs,
		IReadOnlySet<Script> ownScripts,
		TxOut? payment,
		Func<Script, bool> isOwnScript,
		decimal buyPrice,
		decimal sellPrice,
		FeeRate offerFeeRate,
		FeeRate feeRate)
	{
		if (feeRate < offerFeeRate)
		{
			throw new InvalidOperationException("The coinjoin pays the miners a lower fee rate than the offer names.");
		}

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

		if (Settlement.TransactionVBytes(transaction.Inputs.Count, transaction.Outputs.Count) > Settlement.MaxStandardVBytes)
		{
			throw new InvalidOperationException("The transaction is too large to be relayed.");
		}

		Money totalIn = spentOutputs.Sum(x => x.Value);
		var miningFee = totalIn - transaction.TotalOut;
		if (miningFee < Settlement.TransactionFee(transaction.Inputs.Count, transaction.Outputs.Count, feeRate))
		{
			throw new InvalidOperationException("The mining fee is lower than agreed.");
		}

		// The outputs of the maker: what is paid to the addresses it gave, and the payment of an Exit offer.
		var ownOutputs = transaction.Outputs.Where(x => ownScripts.Contains(x.ScriptPubKey)).ToList();
		if (ownOutputs.Select(x => x.ScriptPubKey).Distinct().Count() != ownOutputs.Count)
		{
			throw new InvalidOperationException("An address is paid twice.");
		}

		if (kind == OfferKind.Exit)
		{
			if (payment is null)
			{
				throw new InvalidOperationException("An Exit offer makes a payment.");
			}

			var paymentOutputs = transaction.Outputs.Where(x => x.ScriptPubKey == payment.ScriptPubKey).ToArray();
			Money coin = ownInputs.Sum(x => x.Amount);
			if (Settlement.ExitOutputCount(coin, payment.Value) == 1)
			{
				// The whole coin is paid out. What arrives is what the maker is owed, which is checked below.
				if (paymentOutputs.Length != 1)
				{
					throw new InvalidOperationException("The payment is not made exactly once.");
				}

				if (ownOutputs.Count != 0)
				{
					throw new InvalidOperationException("An Exit offer that pays out its whole coin has the payment and no other output.");
				}
			}
			else
			{
				if (paymentOutputs.Length != 1 || paymentOutputs[0].Value != payment.Value)
				{
					throw new InvalidOperationException("The payment is not made exactly once with its exact amount.");
				}

				if (ownOutputs.Count != 1)
				{
					throw new InvalidOperationException("An Exit offer has the payment and one output for the change.");
				}
			}

			ownOutputs.Insert(0, paymentOutputs[0]);
		}
		else if (ownOutputs.Count < 1 || ownOutputs.Count > Settlement.MaxOutputCount(kind))
		{
			throw new InvalidOperationException(kind == OfferKind.Merge
				? "A Merge offer has exactly one output."
				: "The maker accepts one or two outputs.");
		}

		var ownAmounts = ownOutputs.Select(x => x.Value).ToArray();
		if (ownAmounts.Distinct().Count() != ownAmounts.Length)
		{
			// Two outputs of the same value would pass for a match that is none: both belong to the maker.
			throw new InvalidOperationException("The maker would receive two outputs of the same value.");
		}

		var maximumScore = AnonymityPoints.MaximumScore(transaction, origins);
		var outputs = Settlement.DescribeOutputs(ownAmounts, transaction.Outputs.Select(x => x.Value).ToArray(), maximumScore);

		if (!outputs.Any(x => x.IsPrivate))
		{
			throw new InvalidOperationException("The maker would receive no private output: none of its outputs has a match.");
		}

		if (Settlement.NeedsEveryOutputPrivate(kind) && !outputs.All(x => x.IsPrivate))
		{
			throw new InvalidOperationException("An output of the maker has no match: the payment and the change of an Exit offer must both be private.");
		}

		var entitlement = Settlement.MakerEntitlement(kind, ownInputs, outputs, buyPrice, sellPrice, offerFeeRate);
		Money received = ownAmounts.Sum();

		if (received < entitlement)
		{
			throw new InvalidOperationException($"The outputs add up to {received.Satoshi} sats, {entitlement.Satoshi} sats are owed.");
		}

		return entitlement;
	}
}
