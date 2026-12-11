namespace BlackHole.Fluent.ViewModels.Wallets.Coins;

/// <summary>
/// What the single symbol of a coin shows in the list of the coins.
/// </summary>
public enum CoinStatus
{
	/// <summary>The coin is confirmed and nothing else is to be told about it.</summary>
	Confirmed,

	/// <summary>The coin is registered in a round, or it signed a coinjoin transaction whose fate is not known yet.</summary>
	Coinjoining,

	/// <summary>The coordinator does not let the coin take part in rounds for a while.</summary>
	Banned,

	/// <summary>The coin is not confirmed yet.</summary>
	Pending
}
