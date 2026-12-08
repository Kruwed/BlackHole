namespace BlackHole.WabiSabi.Client.StatusChangedEvents;

public class WalletStartedCoinJoinEventArgs : StatusChangedEventArgs
{
	public WalletStartedCoinJoinEventArgs(Wallet wallet) : base(wallet)
	{
	}
}
