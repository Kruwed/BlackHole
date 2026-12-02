using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WalletWasabi.Fluent.Models.Wallets.Market;
using WalletWasabi.JoinMarket.OrderBook;
using WalletWasabi.Logging;

namespace WalletWasabi.Fluent.ViewModels.Wallets.Market;

/// <summary>
/// Where coins of the wallet are locked in a fidelity bond, which is what the page behind "Create a Bond" of the
/// settings shows: the coins of the wallet on the left, and on the right the form that locks the picked ones. While
/// the wallet has a bond, the right side tells about that bond in place of the form, and pays it back to the wallet
/// once it has unlocked.
/// </summary>
/// <remarks>
/// Only coins with at least one anonymity point can be locked: the others are greyed out. Before anything is sent, a
/// question states the amount, the lock and the fee.
/// </remarks>
public partial class BondScreenViewModel : MakerCoinListViewModel
{
	private static readonly string[] BondProperties =
	[
		nameof(HasBond), nameof(BondError), nameof(HasBondError), nameof(BondAmount), nameof(BondBlocks), nameof(BondFeeRate)
	];

	private readonly Func<BondQuote, Task<bool>> _confirmBond;
	private readonly Func<Task<bool>> _authorize;

	[AutoNotify(SetterModifier = AccessModifier.Private)] private IReadOnlyList<BondCardViewModel> _bonds = [];

	/// <param name="confirmBond">Asks the user whether to lock the bond that a question describes.</param>
	/// <param name="authorize">Asks the user for what the wallet needs to sign, if it needs anything.</param>
	public BondScreenViewModel(IMarket market, Func<BondQuote, Task<bool>> confirmBond, Func<Task<bool>> authorize) : base(market, MakerForm.Bond)
	{
		_confirmBond = confirmBond;
		_authorize = authorize;

		var notBusy = this.WhenAnyValue(x => x.IsBusy).Select(isBusy => !isBusy);

		BondCommand = ReactiveCommand.CreateFromTask(LockBondAsync, notBusy);
		RedeemCommand = ReactiveCommand.Create<MarketBondInfo>(bond => Market.RedeemBond(bond));

		Refresh();
	}

	public ICommand BondCommand { get; }

	/// <summary>Opens what pays a bond that has unlocked back to the wallet.</summary>
	public ICommand RedeemCommand { get; }

	/// <summary>Whether coins of the wallet are locked in a bond. The bond is told then, in place of the form.</summary>
	public bool HasBond => Desk.HasBond;

	public string? BondError => State.BondError;

	public bool HasBondError => State.BondError is not null;

	public string BondAmount
	{
		get => View.BondAmount;
		set => Type(State with { BondAmount = MakerDesk.CleanNumber(value, 8), BondError = null }, View.BondAmount, value);
	}

	public string BondBlocks
	{
		get => State.BondBlocks;
		set => Type(State with { BondBlocks = MakerDesk.CleanNumber(value, 0), BondError = null }, State.BondBlocks, value);
	}

	public string BondFeeRate
	{
		get => State.BondFeeRate;
		set => Type(State with { BondFeeRate = MakerDesk.CleanNumber(value), BondError = null }, State.BondFeeRate, value);
	}

	protected override IReadOnlyList<string> FormProperties => BondProperties;

	/// <summary>Locks the bond of the form, if the form is complete and the user confirms it. Otherwise the form says what is missing.</summary>
	public async Task LockBondAsync()
	{
		var (draft, state) = Desk.ValidateBond(State);
		Apply(state);

		if (draft is null)
		{
			return;
		}

		IsBusy = true;

		try
		{
			var (quote, error) = await Market.QuoteBondAsync(draft, CancellationToken.None);

			if (quote is null)
			{
				Apply(State with { BondError = error ?? "The bond cannot be locked." });
				return;
			}

			if (!await _confirmBond(quote))
			{
				return;
			}

			// An empty answer is the user giving up at the last step. That is no error to tell.
			if (await Market.LockBondAsync(quote, _authorize, CancellationToken.None) is { } lockError)
			{
				Apply(State with { BondError = lockError.Length > 0 ? lockError : null });
				return;
			}

			RenewDesk();
			Apply(Desk.AfterBondLocked(State));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
			Apply(State with { BondError = ex.Message });
		}
		finally
		{
			IsBusy = false;
		}
	}

	protected override void RefreshForm()
	{
		Bonds = [.. Market.Bonds.Select(bond => new BondCardViewModel(bond, BondFigures.GetStanding(bond.Amount, Market.Book), RedeemCommand))];
	}
}
