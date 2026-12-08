using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.FeeRateEstimation;
using BlackHole.Fluent.ViewModels.Wallets.Send;
using BlackHole.Helpers;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Helpers;

public static class TransactionFeeHelper
{
	public static bool TryGetFeeEstimates(Wallet wallet, [NotNullWhen(true)] out FeeRateEstimations? estimates)
		=> TryGetFeeEstimates(wallet.FeeRateEstimations, wallet.Network, out estimates);

	public static bool TryGetFeeEstimates(FeeRateEstimations? feeRateEstimations, Network network, [NotNullWhen(true)] out FeeRateEstimations? estimates)
	{
		if (feeRateEstimations is { Estimations.Count: > 0 })
		{
			estimates = feeRateEstimations;
			return true;
		}

		estimates = null;
		return false;
	}

	/// <summary>
	/// Seeks for the maximum possible fee rate that the transaction can pay.
	/// </summary>
	/// <remarks>The method does not throw any exception.</remarks>
	/// <remarks>Stores the found fee rate in the received <see cref="TransactionInfo"/> object. </remarks>
	/// <returns>True if the seeking was successful, False if not.</returns>
	public static async Task<bool> TrySetMaxFeeRateAsync(UiContext uiContext, Wallet wallet, TransactionInfo info)
	{
		var maxFeeRate =
			await Task.Run(() =>
			{
				bool found;
				FeeRate? rate;

				if (info.IsPayToMany)
				{
					var intent = TransactionHelpers.BuildPayToManyIntent(info);
					found = FeeHelpers.TryGetMaxFeeRateForPayToMany(wallet, intent, info.FeeRate, info.Coins, out rate);
				}
				else
				{
					found = FeeHelpers.TryGetMaxFeeRate(wallet, info.Destination, info.Amount, info.FeeRate, info.Coins, info.SubtractFee, out rate);
				}

				return found ? rate! : new FeeRate(0m);
			});

		if (EnsureFeeRateIsPossible(uiContext, wallet, maxFeeRate))
		{
			info.MaximumPossibleFeeRate = maxFeeRate;
			info.FeeRate = maxFeeRate;

			return true;
		}

		return false;
	}

	/// <summary>
	/// Temporary solution for making sure if a fee rate can be found in the fee chart.
	/// It is needed otherwise we cannot predict the confirmation time and the fee chart would crash.
	/// TODO: Remove this hack when the issues mentioned above are fixed.
	/// </summary>
	private static bool EnsureFeeRateIsPossible(UiContext uiContext, Wallet wallet, FeeRate feeRate)
	{
		if (!TryGetFeeEstimates(wallet, out var feeEstimates))
		{
			return false;
		}

		var feeChartViewModel = new FeeChartViewModel(uiContext);
		if (!feeChartViewModel.TryUpdateFeeEstimates(feeEstimates.WildEstimations) ||
			!feeChartViewModel.TryGetConfirmationTarget(feeRate, out var blockTarget))
		{
			return false;
		}

		var newFeeRate = new FeeRate(feeChartViewModel.GetSatoshiPerByte(blockTarget));
		return newFeeRate <= feeRate;
	}
}
