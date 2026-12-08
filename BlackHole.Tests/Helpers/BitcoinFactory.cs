using NBitcoin;
using NBitcoin.RPC;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Models;
using BlackHole.Tests.UnitTests.Mocks;

namespace BlackHole.Tests.Helpers;

public static class BitcoinFactory
{
	public static SmartTransaction CreateSmartTransaction(int othersInputCount = 1, int othersOutputCount = 1, int ownInputCount = 0, int ownOutputCount = 0, bool orderByAmount = false, Height? height = null)
		=> CreateSmartTransaction(othersInputCount, Enumerable.Repeat(Money.Coins(1m), othersOutputCount), Enumerable.Repeat(Money.Coins(1.1m), ownInputCount), Enumerable.Repeat(Money.Coins(1m), ownOutputCount), orderByAmount, height ?? Height.Mempool);

	public static SmartTransaction CreateSmartTransaction(int othersInputCount, IEnumerable<Money> othersOutputs, IEnumerable<Money> ownInputs, IEnumerable<Money> ownOutputs, bool orderByAmount = false, Height? height = null)
	{
		var km = ServiceFactory.CreateKeyManager();
		return CreateSmartTransaction(othersInputCount, othersOutputs, ownInputs.Select(x => (x, CreateHdPubKey(km))).ToArray(), ownOutputs.Select(x => (x, CreateHdPubKey(km))).ToArray(), orderByAmount, height ?? Height.Mempool);
	}

	public static SmartTransaction CreateSmartTransaction(int othersInputCount, IEnumerable<Money> othersOutputs, IEnumerable<(Money value, HdPubKey hdpk)> ownInputs, IEnumerable<(Money value, HdPubKey hdpk)> ownOutputs, bool orderByAmount = false, Height? heigth = null)
		=> CreateSmartTransaction(othersInputCount, othersOutputs.Select(x => new TxOut(x, CreateScript())), ownInputs, ownOutputs, orderByAmount, heigth ?? Height.Mempool);

	public static SmartTransaction CreateSmartTransaction(int othersInputCount, IEnumerable<TxOut> othersOutputs, IEnumerable<(Money value, HdPubKey hdpk)> ownInputs, IEnumerable<(Money value, HdPubKey hdpk)> ownOutputs, bool orderByAmount, Height height)
	{
		var tx = Transaction.Create(Network.Main);
		var walletInputs = new HashSet<SmartCoin>();
		var walletOutputs = new HashSet<SmartCoin>();

		var othersOutputSum = othersOutputs.Sum(x => x.Value);
		List<(Money value, HdPubKey hdpk)> remainingOwnInputs = ownInputs.ToList();
		if (orderByAmount)
		{
			remainingOwnInputs = ownInputs.OrderByDescending(x => x.value).ToList();

			// If our input is larger than everyone else's outputs sum, then we know it's the largest input and so it can be added to the beginning.
			foreach (var input in remainingOwnInputs)
			{
				if (input.value > othersOutputSum)
				{
					AddInput(tx, walletInputs, input.value, input.hdpk);
				}
				else
				{
					break;
				}
			}

			remainingOwnInputs = remainingOwnInputs.Skip(tx.Inputs.Count).ToList();
		}

		for (int i = 0; i < othersInputCount; i++)
		{
			tx.Inputs.Add(CreateOutPoint());
		}

		foreach (var (value, hdpk) in remainingOwnInputs)
		{
			AddInput(tx, walletInputs, value, hdpk);
		}

		var outputs = new List<(TxOut txout, HdPubKey? own)>();
		foreach (var output in othersOutputs)
		{
			outputs.Add((output, null));
		}

		foreach (var output in ownOutputs)
		{
			outputs.Add((new TxOut(output.value, output.hdpk.P2Taproot), output.hdpk));
		}

		if (orderByAmount)
		{
			outputs = outputs.OrderByDescending(x => x.txout.Value).ToList();
		}

		var stx = new SmartTransaction(tx, height);
		var idx = 0u;
		foreach (var output in outputs)
		{
			tx.Outputs.Add(output.txout);

			if (output.own is { } hdpk)
			{
				var sc = new SmartCoin(stx, idx, hdpk);
				walletOutputs.Add(sc);
			}

			idx++;
		}

		foreach (var sc in walletInputs)
		{
			stx.TryAddWalletInput(sc);
		}
		foreach (var sc in walletOutputs)
		{
			stx.TryAddWalletOutput(sc);
		}

		return stx;
	}

	private static void AddInput(Transaction tx, HashSet<SmartCoin> walletInputs, Money value, HdPubKey hdpk)
	{
		var sc = CreateSmartCoin(hdpk, value);
		tx.Inputs.Add(sc.Outpoint);
		walletInputs.Add(sc);
	}

	/// <summary>Takes a key of the key manager that was never handed out before.</summary>
	public static HdPubKey CreateHdPubKey(KeyManager km)
		=> CreateHdPubKey(km, isInternal: false);

	/// <summary>Takes a key of the key manager that was never handed out before.</summary>
	public static HdPubKey CreateHdPubKey(KeyManager km, bool isInternal)
		=> isInternal ? km.GetNextCoinJoinKeys(1)[0] : km.GetNextReceiveKey();

	public static SmartCoin CreateSmartCoin(HdPubKey pubKey, decimal amountBtc, bool confirmed = true)
		=> CreateSmartCoin(pubKey, Money.Coins(amountBtc), confirmed);

	public static SmartCoin CreateSmartCoin(HdPubKey pubKey, Money amount, bool confirmed = true)
		=> CreateSmartCoin(Transaction.Create(Network.Main), pubKey, amount, confirmed);

	public static SmartCoin CreateSmartCoin(Transaction tx, HdPubKey pubKey, Money amount, bool confirmed = true)
	{
		Height height = confirmed ? new Height.ChainHeight((uint)Random.Shared.Next(0, 201)) : Height.Mempool;
		pubKey.SetKeyState(KeyState.Used);
		tx.Outputs.Add(new TxOut(amount, pubKey.GetAssumedScriptPubKey()));
		tx.Inputs.Add(CreateOutPoint());
		var stx = new SmartTransaction(tx, height);

		return new SmartCoin(stx, (uint)tx.Outputs.Count - 1, pubKey);
	}

	public static OutPoint CreateOutPoint()
		=> new(CreateUint256(), (uint)Random.Shared.Next(0, 101));

	public static uint256 CreateUint256()
	{
		var bytes = new byte[32];
		Random.Shared.NextBytes(bytes);
		return new uint256(bytes);
	}

	/// <summary>Creates a Taproot script, the only script type that can take part in a coinjoin.</summary>
	public static Script CreateScript(Key? key = null)
	{
		if (key is null)
		{
			using Key k = new();
			return k.PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86);
		}
		else
		{
			return key.PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86);
		}
	}

	public static BitcoinAddress CreateTaprootAddress()
	{
		using Key key = new();
		return key.PubKey.GetAddress(ScriptPubKeyType.TaprootBIP86, Network.Main);
	}

	/// <summary>Creates an address of somebody else. Payments to SegWit v0 addresses are still possible.</summary>
	public static BitcoinAddress CreateSegwitAddress()
	{
		using Key key = new();
		return key.PubKey.GetAddress(ScriptPubKeyType.Segwit, Network.Main);
	}

	/// <summary>
	/// Creates and configures an fake RPC client used to simulate the
	/// interaction with our bitcoin full node RPC server.
	/// </summary>
	public static MockRpcClient GetMockMinimalRpc()
	{
		var mockRpc = new MockRpcClient();
		mockRpc.OnGetMempoolInfoAsync = () => Task.FromResult(
			new MemPoolInfo
			{
				MemPoolMinFee = 0.00001000, // 1 s/b (default value)
				Histogram = []
			});

		mockRpc.OnEstimateSmartFeeAsync = (target, mode) => Task.FromResult(
			new EstimateSmartFeeResponse()
			{
				Blocks = target,
				FeeRate = new FeeRate(Money.Satoshis(5000))
			});

		// We don't use the result, but we need not to throw NotImplementedException.
		mockRpc.OnGetBlockCountAsync = () => Task.FromResult(0);
		mockRpc.OnUptimeAsync = () => Task.FromResult(TimeSpan.FromDays(365));
		mockRpc.OnGetTxOutAsync = (txId, i, arg3) =>
		{
			var tx = GetTransaction(txId);
			return tx?.Outputs.Count > i
				? new GetTxOutResponse {Confirmations = 100, TxOut = tx.Outputs[i] }
				: null;
		};
		mockRpc.OnGetBlockAsync = blockHash => Task.FromResult(mockRpc.Blockchain.First(x => x.GetHash() == blockHash));
		mockRpc.OnSendRawTransactionAsync = transaction =>
		{
			mockRpc.Mempool.Add(transaction);
			return transaction.GetHash();
		};
		mockRpc.OnGetRawTransactionAsync = (txId, _) => Task.FromResult(GetTransaction(txId))!;
		mockRpc.OnGetRawMempoolAsync = () => Task.FromResult(mockRpc.Mempool.Select(x => x.GetHash()).ToArray());
		mockRpc.OnGenerateToAddressAsync = (n, address) =>
		{
			var prevBlock = mockRpc.Blockchain.LastOrDefault();
			var prevBlockHash = prevBlock?.GetHash() ?? uint256.Zero;
			var consensusFactory = mockRpc.Network.Consensus.ConsensusFactory;
			for (var i = 0; i < n; i++)
			{
				var block = consensusFactory.CreateBlock();
				block.Header.HashPrevBlock = prevBlockHash;
				var coinbaseTx = consensusFactory.CreateTransaction();
				coinbaseTx.Outputs.Add(Money.Coins(50), address);
				block.Transactions.Add(coinbaseTx);
				block.Transactions.AddRange(mockRpc.Mempool);
				mockRpc.Mempool.Clear();
				mockRpc.Blockchain.Add(block);
				prevBlockHash = block.GetHash();
			}

			var txIds = mockRpc.Blockchain.TakeLast(n).Select(x => x.GetHash()).ToArray();
			return Task.FromResult(txIds);
		};

		return mockRpc;

		Transaction? GetTransaction(uint256 txId) =>
			mockRpc.Blockchain.SelectMany(x => x.Transactions)
				.Concat(mockRpc.Mempool)
				.FirstOrDefault(tx => tx.GetHash() == txId);

	}

	public static Transaction CreateTransaction() => CreateSmartTransaction(1, 0, 0, 1).Transaction;
}
