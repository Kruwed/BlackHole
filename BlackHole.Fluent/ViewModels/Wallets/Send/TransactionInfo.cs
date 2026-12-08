using System.Collections.Generic;
using System.Linq;
using NBitcoin;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Fluent.Models.Transactions;

namespace BlackHole.Fluent.ViewModels.Wallets.Send;

public partial class TransactionInfo
{
	[AutoNotify] private FeeRate _feeRate = FeeRate.Zero;
	[AutoNotify] private IEnumerable<SmartCoin> _coins = Enumerable.Empty<SmartCoin>();

	public TransactionInfo(Destination destination)
	{
		Destination = destination;

		this.WhenAnyValue(x => x.Coins)
			.Subscribe(_ => OnCoinsChanged());
	}

	public Money Amount { get; init; } = Money.Zero;

	public Destination Destination { get; init; }

	public FeeRate? MaximumPossibleFeeRate { get; set; }

	public bool IsCustomFeeUsed { get; set; }

	public bool SubtractFee { get; init; }

	public bool IsSelectedCoinModificationEnabled { get; set; } = true;

	public bool IsFixedAmount { get; init; }

	public IReadOnlyList<RecipientInfo> AdditionalRecipients { get; init; } = [];

	public bool IsPayToMany => AdditionalRecipients.Count > 0;

	public IEnumerable<RecipientInfo> AllRecipients
	{
		get
		{
			yield return new RecipientInfo(Destination, Amount, IsSubtractFee: SubtractFee);
			foreach (var r in AdditionalRecipients)
			{
				yield return r;
			}
		}
	}

	public Money TotalAmount => AllRecipients.Aggregate(Money.Zero, (sum, r) => sum + r.Amount);

	private void OnCoinsChanged()
	{
		MaximumPossibleFeeRate = null;
	}

	public TransactionInfo Clone()
	{
		return new TransactionInfo(Destination)
		{
			FeeRate = FeeRate,
			Coins = Coins,
			Amount = Amount,
			Destination = Destination,
			MaximumPossibleFeeRate = MaximumPossibleFeeRate,
			IsCustomFeeUsed = IsCustomFeeUsed,
			SubtractFee = SubtractFee,
			IsSelectedCoinModificationEnabled = IsSelectedCoinModificationEnabled,
			IsFixedAmount = IsFixedAmount,
			AdditionalRecipients = AdditionalRecipients
		};
	}
}
