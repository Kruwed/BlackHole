namespace BlackHole.WabiSabi.Client.StatusChangedEvents;

public class WalletStartedCoinJoinEventArgs : StatusChangedEventArgs
{
	public WalletStartedCoinJoinEventArgs(Wallet wallet, ImmutableArray<OutPoint> selectedCoins) : base(wallet)
	{
		SelectedCoins = selectedCoins;
	}

	/// <summary>
	/// The coins the user selected for the coinjoin. They belong to the coinjoin until it is stopped or it is done,
	/// also while they are not registered in a round.
	/// </summary>
	public ImmutableArray<OutPoint> SelectedCoins { get; }
}
