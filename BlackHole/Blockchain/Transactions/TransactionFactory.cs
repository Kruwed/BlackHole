using NBitcoin.Policy;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Exceptions;
using BlackHole.Wallets.SilentPayment;

namespace BlackHole.Blockchain.Transactions;

public class TransactionFactory
{
	public TransactionFactory(Network network, KeyManager keyManager, ICoinsView coins, ITransactionStore transactionStore)
	{
		Network = network;
		KeyManager = keyManager;
		Coins = coins;
		_transactionStore = transactionStore;
	}

	public Network Network { get; }
	public KeyManager KeyManager { get; }
	public ICoinsView Coins { get; }
	private readonly ITransactionStore _transactionStore;

	public UnsignedTransactionResult BuildTransaction(
		TransactionParameters parameters,
		Func<LockTime>? lockTimeSelector = null)
	{
		lockTimeSelector ??= () => LockTime.Zero;

		var payments = parameters.PaymentIntent;
		long totalAmount = payments.TotalAmount.Satoshi;
		if (totalAmount is < 0 or > Constants.MaximumNumberOfSatoshis)
		{
			throw new ArgumentOutOfRangeException($"{nameof(payments)}.{nameof(payments.TotalAmount)} sum cannot be smaller than 0 or greater than {Constants.MaximumNumberOfSatoshis}.");
		}

		var isSilentPayment = payments.Requests.Select(x => x.Destination).OfType<Destination.Silent>().Any();
		if (isSilentPayment && KeyManager.IsWatchOnly)
		{
			throw new InvalidOperationException("Silent payments requires a hot wallet.");
		}

		// Get allowed coins to spend.
		var availableCoinsView = Coins.Unspent();
		if (parameters.AllowDoubleSpend)
		{
			var doubleSpends = new List<SmartCoin>();
			foreach (var input in parameters.AllowedInputs)
			{
				if (((CoinsRegistry)Coins).AsAllCoinsView().TryGetByOutPoint(input, out var coin)
					&& coin.SpenderTransaction is not null
					&& !coin.SpenderTransaction.Confirmed)
				{
					doubleSpends.Add(coin);
				}
			}
			availableCoinsView = new CoinsView(availableCoinsView.ToList().Concat(doubleSpends));
		}

		List<SmartCoin> allowedSmartCoinInputs = parameters.AllowUnconfirmed // Inputs that can be used to build the transaction.
			? availableCoinsView.ToList()
			: availableCoinsView.Confirmed().ToList();

		// Coins are never selected automatically: the transaction spends exactly the coins the user selected.
		if (!parameters.AllowedInputs.Any())
		{
			throw new ArgumentException($"{nameof(parameters.AllowedInputs)} is empty.");
		}

		allowedSmartCoinInputs = allowedSmartCoinInputs
			.Where(x => parameters.AllowedInputs.Any(y => y.Hash == x.TransactionId && y.N == x.Index))
			.ToList();

		var selectedAmount = allowedSmartCoinInputs.Sum(x => x.Amount);
		if (allowedSmartCoinInputs.Count == 0 || selectedAmount < payments.TotalAmount)
		{
			// No other coin is added to the selected ones.
			throw new InsufficientBalanceException(payments.TotalAmount, selectedAmount);
		}

		var builder = new TransactionBuilderWithSilentPaymentSupport(Network);
		builder.SetCoinSelector(new AllCoinsSelector());
		builder.AddCoins(allowedSmartCoinInputs.Select(c => c.Coin));
		builder.SetLockTime(lockTimeSelector());

		foreach (var request in payments.Requests.Where(x => x.Amount is MoneyRequest.Value).Select(x => (x.Destination, Amount: (MoneyRequest.Value)x.Amount, x.Amount.SubtractFee)))
		{
			builder.Send(request.Destination, request.Amount.Amount);
			if (request.SubtractFee)
			{
				builder.SubtractFees();
			}
		}

		HdPubKey? changeHdPubKey;

		if (payments.TryGetCustomRequest(out DestinationRequest? customChange))
		{
			var changeScript = customChange.Destination.GetScriptPubKey();
			KeyManager.TryGetKeyForScriptPubKey(changeScript, out HdPubKey? hdPubKey);
			changeHdPubKey = hdPubKey;

			var changeStrategy = payments.ChangeStrategy;
			if (changeStrategy == ChangeStrategy.Custom)
			{
				builder.SetChange(customChange.Destination);
			}
			else if (changeStrategy == ChangeStrategy.AllRemainingCustom)
			{
				builder.SendAllRemaining(customChange.Destination);
			}
			else
			{
				throw new NotSupportedException(payments.ChangeStrategy.ToString());
			}
		}
		else
		{
			changeHdPubKey = KeyManager.GetNextChangeKey();

			builder.SetChange(changeHdPubKey.GetAssumedScriptPubKey());
		}

		builder.SendEstimatedFees(parameters.FeeRate);

		var psbt = builder.BuildPSBT(false);

		// For sub-1 sat/vB fee rates, NBitcoin's FeeRate truncates because _FeePerK is a long
		// (e.g. 0.1 sat/vB × 141 vB = 14.1 -> 14 sats -> effective 0.099 sat/vB).
		// Rebuild with a FeeRate whose _FeePerK is ceiled to guarantee the fee covers the target.
		if (parameters.FeeRate.SatoshiPerByte < 1m && psbt.TryGetVirtualSize(out var estimatedVSize))
		{
			var adjustedFee = parameters.FeeRate.GetAdjustedFee(estimatedVSize);
			var truncatedFee = parameters.FeeRate.GetFee(estimatedVSize);
			if (truncatedFee < adjustedFee)
			{
				var ceilFeePerK = (long)Math.Ceiling(adjustedFee.Satoshi * 1000m / estimatedVSize);
				builder.SendEstimatedFees(new FeeRate(Money.Satoshis(ceilFeePerK)));
				psbt = builder.BuildPSBT(false);
			}
		}

		var spentCoins = psbt.Inputs.Select(txin => allowedSmartCoinInputs.First(y => y.Outpoint == txin.PrevOut)).ToArray();

		var loudScripts = payments.Requests
			.Select(x => x.Destination)
			.OfType<Destination.Loudly>()
			.Select(x => x.ScriptPubKey)
			.ToHashSet();
		var realToSend = psbt.Outputs
			.Where(o => o.HasSilentPaymentInfo() || loudScripts.Contains(o.ScriptPubKey))
			.ToArray();

		if (!psbt.TryGetFee(out var fee))
		{
			throw new InvalidOperationException("Impossible to get the fees of the PSBT, this should never happen.");
		}

		if (!psbt.TryGetVirtualSize(out var vSize)) //builder.EstimateSize(psbt.ExtractTransaction(), true);
		{
			throw new InvalidOperationException("It was not possible to estimate the size of the transaction");
		}

		// Do some checks
		Money totalSendAmountNoFee = realToSend.Sum(x => x.Value);
		if (totalSendAmountNoFee == Money.Zero)
		{
			throw new InvalidOperationException("The amount after subtracting the fee is too small to be sent.");
		}

		Money totalOutgoingAmountNoFee;
		if (changeHdPubKey is null)
		{
			totalOutgoingAmountNoFee = totalSendAmountNoFee;
		}
		else
		{
			totalOutgoingAmountNoFee = realToSend.Where(x => !changeHdPubKey.ContainsScript(x.ScriptPubKey)).Sum(x => x.Value);
		}

		decimal totalOutgoingAmountNoFeeDecimal = totalOutgoingAmountNoFee.ToDecimal(MoneyUnit.BTC);
		decimal feeDecimal = fee.ToDecimal(MoneyUnit.BTC);

		decimal feePercentage;
		if (payments.ChangeStrategy == ChangeStrategy.AllRemainingCustom)
		{
			// In this scenario since the amount changes as the fee changes, we need to compare against the total sum / 2,
			// as with this, we will make sure the fee cannot be higher than the amount.
			decimal inputSumDecimal = spentCoins.Sum(x => x.Amount.ToDecimal(MoneyUnit.BTC));
			feePercentage = 100 * (feeDecimal / (inputSumDecimal / 2));
		}
		else
		{
			// In this scenario the amount is fixed, so we can compare against it.
			// Cannot divide by zero, so use the closest number we have to zero.
			decimal totalOutgoingAmountNoFeeDecimalDivisor = totalOutgoingAmountNoFeeDecimal == 0 ? decimal.MinValue : totalOutgoingAmountNoFeeDecimal;
			feePercentage = 100 * (feeDecimal / totalOutgoingAmountNoFeeDecimalDivisor);
		}
		if (feePercentage > 100 && !parameters.OverrideFeeOverpaymentProtection)
		{
			throw new TransactionFeeOverpaymentException(feePercentage);
		}

		// Build the unsigned PSBT with key paths and previous transactions for signers
		psbt.AddKeyPaths(KeyManager);
		psbt.AddPrevTxs(_transactionStore);

		var tx = psbt.GetGlobalTransaction();

		var smartTransaction = new SmartTransaction(tx);
		foreach (var coin in spentCoins)
		{
			smartTransaction.TryAddWalletInput(coin);
		}

		for (var i = 0U; i < tx.Outputs.Count; i++)
		{
			TxOut output = tx.Outputs[i];
			if (KeyManager.TryGetKeyForScriptPubKey(output.ScriptPubKey, out HdPubKey? foundKey))
			{
				var smartCoin = new SmartCoin(smartTransaction, i, foundKey);
				smartTransaction.TryAddWalletOutput(smartCoin);
			}
		}

		Logger.LogDebug($"Built tx: {totalOutgoingAmountNoFee.ToString(fplus: false, trimExcessZero: true)} BTC. Fee: {fee.Satoshi} sats. Vsize: {vSize} vBytes. Fee/Total ratio: {feePercentage:0.#}%. Tx hash: {tx.GetHash()}.");
		return new UnsignedTransactionResult(smartTransaction, psbt, fee, feePercentage);
	}
}

/// <summary>
/// Coin selector that selects every coin it is offered. The user selects the coins to spend, so there is nothing to choose from.
/// </summary>
public class AllCoinsSelector : ICoinSelector
{
	public IEnumerable<ICoin> Select(IEnumerable<ICoin> coins, IMoney target) => coins;
}

public class TransactionBuilderWithSilentPaymentSupport
{
	private readonly TransactionBuilder _builder;
	private readonly List<(Script FakeScriptPubKey, SilentPaymentAddress Address)> _silentPaymentOutputs = [];

	public TransactionBuilderWithSilentPaymentSupport(Network network)
	{
		_builder = network.CreateTransactionBuilder();
		_builder.SetVersion(2);
		_builder.StandardTransactionPolicy.MinRelayTxFee = Constants.MinRelayFeeRate;
	}

	public Func<OutPoint, ICoin>? CoinFinder
	{
		set => _builder.CoinFinder = value;
	}

	public void SetCoinSelector(ICoinSelector coinSelector) =>
		_builder.SetCoinSelector(coinSelector);

	public void AddCoins(IEnumerable<Coin> coins) =>
		_builder.AddCoins(coins);

	public void SetLockTime(LockTime lockTime) =>
		_builder.SetLockTime(lockTime);

	public void SubtractFees() =>
		_builder.SubtractFees();

	public void SendEstimatedFees(FeeRate feeRate) =>
		_builder.SendEstimatedFees(feeRate);

	public void AddKeys(Key[] keys) =>
		_builder.AddKeys(keys);

	public void SignPSBT(PSBT psbt) =>
		_builder.SignPSBT(psbt);

	public TransactionPolicyError[] Check(Transaction tx) =>
		_builder.Check(tx);

	public int EstimateSize(Transaction tx, bool virtualSize) =>
		_builder.EstimateSize(tx, virtualSize);

	public void Send(Destination destination, Money amount)
	{
		switch (destination)
		{
			case Destination.Loudly l:
				_builder.Send(l.ScriptPubKey, amount);
				break;

			case Destination.Silent s:
				var placeholder = CreateUniquePlaceholder(s.Address);
				_builder.Send(placeholder, amount);
				_silentPaymentOutputs.Add((placeholder, s.Address));
				break;
		}
	}

	public void SetChange(Destination destination)
	{
		switch (destination)
		{
			case Destination.Loudly l:
				_builder.SetChange(l.ScriptPubKey);
				break;

			case Destination.Silent s:
				var placeholder = CreateUniquePlaceholder(s.Address);
				_builder.SetChange(placeholder);
				_silentPaymentOutputs.Add((placeholder, s.Address));
				break;
		}
	}

	public void SendAllRemaining(Destination destination)
	{
		switch (destination)
		{
			case Destination.Loudly l:
				_builder.SendAllRemaining(l.ScriptPubKey);
				break;

			case Destination.Silent s:
				var placeholder = CreateUniquePlaceholder(s.Address);
				_builder.SendAllRemaining(placeholder);
				_silentPaymentOutputs.Add((placeholder, s.Address));
				break;
		}
	}

	private Script CreateUniquePlaceholder(SilentPaymentAddress address)
	{
		// Create index bytes for tweaking (use current count as unique index)
		var indexBytes = BitConverter.GetBytes(_silentPaymentOutputs.Count);

		// Tweak the scan key with index to create a unique placeholder per output
		var tweakedKey = address.ScanKey.AddTweak(address.SpendKey.ToXOnlyPubKey().ToBytes());
		var finalKey = tweakedKey.AddTweak(indexBytes.Concat(new byte[32 - indexBytes.Length]).ToArray());

		return new PubKey(finalKey.ToBytes()).GetScriptPubKey(ScriptPubKeyType.TaprootBIP86);
	}

	public PSBT BuildPSBT(bool sign)
	{
		// Use PSBTv2 only when silent payments are present (for BIP-375 metadata)
		var version = _silentPaymentOutputs.Count > 0 ? PSBTVersion.PSBTv2 : PSBTVersion.PSBTv0;
		var psbt = _builder.BuildPSBT(sign, version);

		var placeholderMap = _silentPaymentOutputs.ToDictionary(x => x.FakeScriptPubKey, x => x.Address);
		foreach (var output in psbt.Outputs)
		{
			if (placeholderMap.TryGetValue(output.ScriptPubKey, out var address))
			{
				output.SetSilentPaymentInfo(address);
			}
		}

		return psbt;
	}
}
