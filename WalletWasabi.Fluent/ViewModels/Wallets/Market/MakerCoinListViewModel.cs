using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Windows.Input;
using WalletWasabi.Fluent.Models.Wallets.Market;
using WalletWasabi.JoinMarket.OrderBook;

namespace WalletWasabi.Fluent.ViewModels.Wallets.Market;

/// <summary>
/// A list of the coins of the wallet in which a maker picks coins, with the form that the coins are picked for. There
/// are two of them: the Maker tab of the Coinjoin dialog, where coins are offered, and the page behind "Create a Bond"
/// of the settings, where coins are locked. This is what the two have in common: the list with its ticks and its
/// heads, and how it follows the wallet.
/// </summary>
/// <remarks>
/// Everything that is worked out here is worked out by <see cref="MakerDesk"/>. What a screen does with coins it does
/// through the market that it was given.
/// </remarks>
public abstract partial class MakerCoinListViewModel : ReactiveObject
{
	private readonly MakerForm _form;

	/// <summary>
	/// The state that the list opened with, for as long as nothing was set on it: no coin ticked, nothing typed, no
	/// head clicked. See <see cref="Rebase"/>.
	/// </summary>
	private MakerDeskState? _opening;

	[AutoNotify(SetterModifier = AccessModifier.Private)] private IReadOnlyList<MakerCoinRowViewModel> _coins = [];
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _isAllSelected;
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _isSomeSelected;
	[AutoNotify(SetterModifier = AccessModifier.Private)] private bool _isAnySelected;
	[AutoNotify(SetterModifier = AccessModifier.Protected)] private bool _isBusy;

	/// <param name="form">What the coins of the list are picked for.</param>
	protected MakerCoinListViewModel(IMarket market, MakerForm form)
	{
		Market = market;
		_form = form;

		Desk = CreateDesk();
		State = Desk.Open();
		_opening = State;
		View = Desk.GetView(State);

		ToggleCommand = ReactiveCommand.Create<string>(id => Apply(Desk.Toggle(State, id)));
		ToggleAllCommand = ReactiveCommand.Create(() => Apply(Desk.ToggleAll(State)));
		ToggleAddressesCommand = ReactiveCommand.Create(() => Apply(Desk.ToggleAddresses(State)));
		SortByPointsCommand = ReactiveCommand.Create(() => Apply(Desk.SortBy(State, CoinSortKey.Points)));
		SortByAmountCommand = ReactiveCommand.Create(() => Apply(Desk.SortBy(State, CoinSortKey.Amount)));
	}

	/// <summary>Picks a coin by its name, or lets it go.</summary>
	public ICommand ToggleCommand { get; }

	public ICommand ToggleAllCommand { get; }

	/// <summary>The list names the coins by their addresses, or by the outputs that they are.</summary>
	public ICommand ToggleAddressesCommand { get; }

	public ICommand SortByPointsCommand { get; }

	public ICommand SortByAmountCommand { get; }

	public bool IsSample => Market.IsSample;

	/// <summary>What the second column of the list is called: the coins are named by their outputs or by their addresses.</summary>
	public string ReferenceHeader => State.ShowsAddresses ? "Address" : "UTXO";

	public bool IsSortedByAmount => State.SortKey == CoinSortKey.Amount;

	public bool IsSortedByPoints => State.SortKey == CoinSortKey.Points;

	public bool IsSortAscending => State.SortAscending;

	protected IMarket Market { get; }

	protected MakerDesk Desk { get; private set; }

	protected MakerDeskState State { get; private set; }

	protected MakerDeskView View { get; private set; }

	/// <summary>Follows the market for as long as the list shows: the coins, the bonds, the offers and the book.</summary>
	public void Activate(CompositeDisposable disposables)
	{
		Market.Changed
			.Subscribe(_ => Rebase())
			.DisposeWith(disposables);

		Rebase();
	}

	/// <summary>The names of the properties of the form that may have changed with the state.</summary>
	protected abstract IReadOnlyList<string> FormProperties { get; }

	/// <summary>Shows what the form has to show besides its boxes, the cards of what was made with it for instance.</summary>
	protected abstract void RefreshForm();

	/// <summary>Takes the coins and the offers of the market as they are now. A screen does that after it changed them itself.</summary>
	protected void RenewDesk() => Desk = CreateDesk();

	protected void Apply(MakerDeskState state)
	{
		State = state;
		Refresh();
	}

	/// <summary>What was typed into a box of the form is the state of the form, cleaned of what no number has.</summary>
	protected void Type(MakerDeskState state, string shown, string typed)
	{
		if (typed != shown)
		{
			Apply(state);
		}
	}

	/// <summary>Shows what the state has to show. The screen calls it once it is made.</summary>
	protected void Refresh()
	{
		View = Desk.GetView(State);

		var infos = Market.Coins.ToDictionary(coin => coin.Coin.Id);

		// While the list has the same coins in the same order, its rows are told what changed and stay where they are:
		// a list that is made again starts at its top again, under the hand of whoever ticked a coin further down.
		if (Coins.Count == View.Coins.Count && Coins.Zip(View.Coins).All(pair => pair.First.Coin.Equals(pair.Second.Coin)))
		{
			foreach (var (shown, row) in Coins.Zip(View.Coins))
			{
				shown.Update(row, infos.GetValueOrDefault(row.Coin.Id), State.ShowsAddresses);
			}
		}
		else
		{
			Coins = [.. View.Coins.Select(row => new MakerCoinRowViewModel(row, infos.GetValueOrDefault(row.Coin.Id), State.ShowsAddresses, ToggleCommand))];
		}

		IsAllSelected = View.SelectAll == SelectAllState.All;
		IsSomeSelected = View.SelectAll == SelectAllState.Some;
		IsAnySelected = View.SelectAll != SelectAllState.None;

		RefreshForm();

		string[] properties = [nameof(ReferenceHeader), nameof(IsSortedByAmount), nameof(IsSortedByPoints), nameof(IsSortAscending)];

		foreach (var property in properties.Concat(FormProperties))
		{
			this.RaisePropertyChanged(property);
		}
	}

	private MakerDesk CreateDesk() =>
		new(
			_form,
			[.. Market.Coins.Select(coin => coin.Coin)],
			Market.Offers.SelectMany(offer => offer.CoinIds).ToHashSet());

	/// <summary>
	/// Takes the coins and the offers as they are now, and carries over what was set. A list on which nothing was set
	/// yet opens anew with them instead. The list of a wallet is made when the wallet is opened: the wallet has not
	/// told its coins then, and the list would stay as empty as it was made, with nothing picked and no amount in its
	/// form.
	/// </summary>
	private void Rebase()
	{
		Desk = CreateDesk();

		if (ReferenceEquals(State, _opening))
		{
			_opening = Desk.Open();
			Apply(_opening);
		}
		else
		{
			_opening = null;
			Apply(Desk.Rebase(State));
		}
	}
}
