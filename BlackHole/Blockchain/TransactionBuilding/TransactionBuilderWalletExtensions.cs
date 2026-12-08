using BlackHole.Blockchain.Transactions;

namespace BlackHole.Blockchain.TransactionBuilding;

public static class TransactionBuilderWalletExtensions
{
	/// <param name="allowUnconfirmed">Allow to spend unconfirmed transactions, if necessary.</param>
	/// <param name="allowedInputs">The coins the user selected. All of them are spent by the transaction, no other coin is ever added.</param>
	/// <exception cref="ArgumentException"></exception>
	/// <exception cref="ArgumentNullException"></exception>
	/// <exception cref="ArgumentOutOfRangeException"></exception>
	public static UnsignedTransactionResult BuildTransaction(
		this Wallet wallet,
		PaymentIntent payments,
		FeeStrategy feeStrategy,
		IEnumerable<OutPoint> allowedInputs,
		bool allowUnconfirmed = false,
		bool allowDoubleSpend = false,
		bool overrideFeeOverpaymentProtection = false)
	{
		FeeRate? feeRate;

		if (feeStrategy.TryGetTarget(out int? target))
		{
			feeRate = wallet.FeeRateEstimations?.GetFeeRate(target.Value)
				?? throw new InvalidOperationException("Cannot get fee estimations.");
		}
		else if (!feeStrategy.TryGetFeeRate(out feeRate))
		{
			throw new NotSupportedException(feeStrategy.Type.ToString());
		}

		TransactionParameters parameters = new (
			payments,
			FeeRate: feeRate,
			AllowUnconfirmed: allowUnconfirmed,
			AllowDoubleSpend: allowDoubleSpend,
			AllowedInputs: allowedInputs,
			OverrideFeeOverpaymentProtection: overrideFeeOverpaymentProtection);

		var factory = new TransactionFactory(wallet.Network, wallet.KeyManager, wallet.Coins, wallet.TransactionStore);
		return factory.BuildTransaction(
			parameters,
			lockTimeSelector: () =>
			{
				var currentTipHeight = wallet.ChainTip.Height;
				return LockTimeSelector.Instance.GetLockTimeBasedOnDistribution(currentTipHeight);
			});
	}

	public static UnsignedTransactionResult BuildChangelessTransaction(
		this Wallet wallet,
		Destination destination,
		FeeRate feeRate,
		IEnumerable<SmartCoin> allowedInputs,
		bool allowDoubleSpend = false)
		=> wallet.BuildChangelessTransaction(destination, feeRate, allowedInputs.Select(coin => coin.Outpoint), allowDoubleSpend);

	public static UnsignedTransactionResult BuildChangelessTransaction(
		this Wallet wallet,
		Destination destination,
		FeeRate feeRate,
		IEnumerable<OutPoint> allowedInputs,
		bool allowDoubleSpend = false)
	{
		var intent = destination switch
			{
				Destination.Loudly loudly => new PaymentIntent(
					scriptPubKey: loudly.ScriptPubKey,
					amount: MoneyRequest.CreateAllRemaining(subtractFee: true)),
				Destination.Silent silent => new PaymentIntent(
					address: silent.Address,
					amount: MoneyRequest.CreateAllRemaining(subtractFee: true)),
				_ => throw new InvalidOperationException("Unknown destination type")
			};

		var txRes = wallet.BuildTransaction(
			intent,
			FeeStrategy.CreateFromFeeRate(feeRate),
			allowUnconfirmed: true,
			allowedInputs: allowedInputs,
			allowDoubleSpend: allowDoubleSpend);

		return txRes;
	}

	public static UnsignedTransactionResult BuildTransaction(
		this Wallet wallet,
		Destination destination,
		Money amount,
		FeeRate feeRate,
		IEnumerable<SmartCoin> coins,
		bool subtractFee)
	{
		var intent = new PaymentIntent(
			destination: destination,
			amount: amount,
			subtractFee: subtractFee);

		var txRes = wallet.BuildTransaction(
			payments: intent,
			feeStrategy: FeeStrategy.CreateFromFeeRate(feeRate),
			allowUnconfirmed: true,
			allowedInputs: coins.Select(coin => coin.Outpoint));

		return txRes;
	}

	public static UnsignedTransactionResult BuildTransactionWithoutOverpaymentProtection(
		this Wallet wallet,
		PaymentIntent payments,
		FeeStrategy feeStrategy,
		IEnumerable<OutPoint> allowedInputs,
		bool allowUnconfirmed = false,
		bool allowDoubleSpend = false)
		=> BuildTransaction(
			wallet,
			payments,
			feeStrategy,
			allowedInputs,
			allowUnconfirmed,
			allowDoubleSpend,
			overrideFeeOverpaymentProtection: true);
}
