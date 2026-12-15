using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Wallets;

namespace BlackHole.JoinMarket;

/// <summary>What the market needs from a wallet, as a maker and as a taker.</summary>
public interface IMarketWallet
{
	MakerSettings MakerSettings { get; }

	/// <summary>The unspent coins of the wallet.</summary>
	IEnumerable<SmartCoin> Coins { get; }

	/// <summary>The wallet is unlocked: it can sign.</summary>
	bool CanSign { get; }

	/// <summary>
	/// Puts another payment, or none, in the place of the payment the owner asks for. Nothing happens if the owner
	/// asks for something else by now.
	/// </summary>
	void ReplacePayment(ExitPayment current, ExitPayment? replacement);

	/// <summary>The transaction that spent a coin of the wallet, <c>null</c> if the coin is not spent or not known.</summary>
	Transaction? GetSpendingTransaction(OutPoint coin);

	/// <summary>Scripts of addresses that were never handed out before.</summary>
	Script[] GetOutputScripts(int count);

	/// <summary>Signs the inputs of the transaction that belong to the wallet.</summary>
	/// <param name="spentOutputs">What every input of the transaction spends, in the order of the inputs.</param>
	/// <returns>The witnesses of the inputs of the wallet, by the index of the input.</returns>
	IReadOnlyDictionary<int, WitScript> Sign(Transaction transaction, IReadOnlyList<TxOut> spentOutputs);
}

public class MarketWallet(Wallet wallet) : IMarketWallet
{
	public MakerSettings MakerSettings => wallet.KeyManager.GetMakerSettings();

	public IEnumerable<SmartCoin> Coins => wallet.Coins;

	public bool CanSign => wallet.KeyChain is not null;

	public void ReplacePayment(ExitPayment current, ExitPayment? replacement)
	{
		var settings = wallet.KeyManager.GetMakerSettings();
		if (settings.Payment == current)
		{
			wallet.KeyManager.SetMakerSettings(settings with { Payment = replacement });
		}
	}

	public Transaction? GetSpendingTransaction(OutPoint coin) =>
		wallet.GetAllCoins().FirstOrDefault(x => x.Outpoint == coin)?.SpenderTransaction?.Transaction;

	public Script[] GetOutputScripts(int count) =>
		wallet.DestinationProvider.GetNextDestinations(count).Select(x => x.ScriptPubKey).ToArray();

	public IReadOnlyDictionary<int, WitScript> Sign(Transaction transaction, IReadOnlyList<TxOut> spentOutputs)
	{
		var keyChain = wallet.KeyChain ?? throw new InvalidOperationException("The wallet is locked.");
		var ownScripts = wallet.Coins.Select(x => x.ScriptPubKey).ToHashSet();
		return SignWith(transaction, spentOutputs, wallet.Network, keyChain.Sign, ownScripts.Contains);
	}

	/// <summary>Signs through a PSBT: a Taproot signature commits to everything all the inputs spend.</summary>
	public static IReadOnlyDictionary<int, WitScript> SignWith(
		Transaction transaction,
		IReadOnlyList<TxOut> spentOutputs,
		Network network,
		Func<PSBT, PSBT> sign,
		Func<Script, bool> isOwn)
	{
		var unsigned = transaction.Clone();
		foreach (var input in unsigned.Inputs)
		{
			input.WitScript = WitScript.Empty;
		}

		var psbt = PSBT.FromTransaction(unsigned, network);
		psbt.AddCoins(unsigned.Inputs.Select((input, i) => new Coin(input.PrevOut, spentOutputs[i])).ToArray());
		psbt = sign(psbt);

		var witnesses = new Dictionary<int, WitScript>();
		for (var i = 0; i < psbt.Inputs.Count; i++)
		{
			if (!isOwn(spentOutputs[i].ScriptPubKey))
			{
				continue;
			}

			var input = psbt.Inputs[i];
			input.FinalizeInput();
			witnesses[i] = input.FinalScriptWitness ?? throw new InvalidOperationException($"Input {i} could not be signed.");
		}

		return witnesses;
	}
}
