namespace BlackHole.WabiSabi.Client.CoinJoinProgressEvents;

/// <summary>
/// The round is over, but these coins of the wallet were left in progress: a transaction that the wallet has not seen yet spends them, or may spend them.
/// The client does not touch them anymore, whoever listens has to release them.
/// </summary>
public class CoinsLeftInProgress(ImmutableList<SmartCoin> coins) : CoinJoinProgressEventArgs
{
	public ImmutableList<SmartCoin> Coins { get; } = coins;
}
