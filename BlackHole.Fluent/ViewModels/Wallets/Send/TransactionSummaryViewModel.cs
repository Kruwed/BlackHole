using System.Collections.Generic;
using System.Linq;
using NBitcoin;
using BlackHole.Blockchain.TransactionBuilding;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.ViewModels.Wallets.Transactions.Inputs;
using BlackHole.Fluent.ViewModels.Wallets.Transactions.Outputs;

namespace BlackHole.Fluent.ViewModels.Wallets.Send;

public partial class TransactionSummaryViewModel : ViewModelBase
{
	private readonly IWalletModel _wallet;
	private UnsignedTransactionResult? _transaction;
	[AutoNotify] private bool _isCustomFeeUsed;
	[AutoNotify] private Amount? _fee;
	[AutoNotify] private Amount? _amount;
	[AutoNotify] private FeeRate? _feeRate;
	[AutoNotify] private InputsCoinListViewModel? _inputList;
	[AutoNotify] private OutputsCoinListViewModel? _outputList;
	[AutoNotify] private IReadOnlyList<RecipientSummaryViewModel> _recipients = [];

	public TransactionSummaryViewModel(UiContext uiContext, TransactionPreviewViewModel parent, IWalletModel wallet, TransactionInfo info) : base(uiContext)
	{
		Parent = parent;
		_wallet = wallet;
		IsPayToMany = info.IsPayToMany;
		AddressText = info.Destination.ToString(_wallet.Network);
	}

	public TransactionPreviewViewModel Parent { get; }

	public string AddressText { get; }

	public bool IsPayToMany { get; }

	public void UpdateTransaction(UnsignedTransactionResult unsignedTransactionResult, TransactionInfo info)
	{
		_transaction = unsignedTransactionResult;

		Money destinationAmount;
		if (info.IsPayToMany)
		{
			var fee = _transaction.Fee;
			var hasSubtractFee = info.AllRecipients.Any(r => r.IsSubtractFee);

			// For pay-to-many, show per-recipient amounts. If a recipient used "Max" (SubtractFee),
			// display their actual received amount (requested minus fee) instead of the raw request.
			Recipients = info.AllRecipients.Select(r =>
			{
				var displayAmount = r.IsSubtractFee ? r.Amount - fee : r.Amount;
				return new RecipientSummaryViewModel(
					UiContext,
					r.Destination.ToString(_wallet.Network),
					Amount.Create(displayAmount));
			}).ToList();

			// Total destination amount: subtract fee only if one of the recipients absorbs it.
			destinationAmount = hasSubtractFee
				? info.TotalAmount - fee
				: info.TotalAmount;
		}
		else
		{
			destinationAmount = _transaction.CalculateDestinationAmount(info.Destination);
		}

		// Collect all destination scriptPubKeys (single or multiple recipients) so the outputs
		// list can distinguish actual destinations from change.
		var destinationScripts = info.AllRecipients
			.Select(r => r.Destination.GetScriptPubKey())
			.ToHashSet();

		Amount = Amount.Create(destinationAmount);
		Fee = Amount.Create(_transaction.Fee);
		FeeRate = info.FeeRate;

		InputList = new InputsCoinListViewModel(
			UiContext,
			unsignedTransactionResult.Transaction.WalletInputs,
			_wallet.Network,
			unsignedTransactionResult.Transaction.WalletInputs.Count + unsignedTransactionResult.Transaction.ForeignInputs.Count,
			InputList?.TreeDataGridSource.Items.First().IsExpanded);

		OutputList = new OutputsCoinListViewModel(
			UiContext,
			unsignedTransactionResult.Transaction.WalletOutputs.Select(x => x.TxOut).ToList(),
			unsignedTransactionResult.Transaction.ForeignOutputs.Select(x => x.TxOut).ToList(),
			_wallet.Network,
			destinationScripts,
			OutputList?.TreeDataGridSource.Items.First().IsExpanded);

		IsCustomFeeUsed = info.IsCustomFeeUsed;
	}
}
