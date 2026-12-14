using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Blockchain.Transactions;
using BlackHole.JoinMarket;
using BlackHole.Models;
using BlackHole.Tests.UnitTests.Mocks;
using Xunit;

namespace BlackHole.Tests.UnitTests.JoinMarket;

public class AnonymityPointsTests
{
	[Fact]
	public void OutputScores()
	{
		// 3 or more equal outputs: 1 point each. Exactly 2: half a point each. No match: 0.
		var scores = AnonymityPoints.OutputScores(Tx([], 5, 5, 5, 5, 3, 3, 2, 1));
		Assert.Equal([1m, 1m, 1m, 1m, 0.5m, 0.5m, 0m, 0m], scores);

		Assert.Empty(AnonymityPoints.OutputScores(Tx([])));
		Assert.Equal([0m], AnonymityPoints.OutputScores(Tx([], 7)));
	}

	/// <summary>The coinjoin of a taker and two makers that defines the scoring.</summary>
	[Fact]
	public void TakerWithTwoMakersExample()
	{
		// Taker: an ordinary payment, no equal output.
		var payment = TxSats([], 8_000_000, 12_345_678);

		// Maker 1: one of 5 equal outputs of an earlier coinjoin.
		var coinjoinOfFive = TxSats([], 7_100_000, 7_100_000, 7_100_000, 7_100_000, 7_100_000, 911_000);

		// Maker 2: one of exactly 2 equal outputs, and a change output.
		var coinjoinOfTwo = TxSats([], 4_000_000, 4_000_000, 1_500_000);
		var withChange = TxSats([], 9_000_000, 9_000_000, 9_000_000, 3_100_000);

		var origins = new[] { payment, coinjoinOfFive, coinjoinOfTwo, withChange }.ToDictionary(x => x.GetHash());

		OutPoint[] inputs =
		[
			new(payment, 0),
			new(coinjoinOfFive, 2),
			new(coinjoinOfTwo, 1),
			new(withChange, 3)
		];

		// On the input side a coin that had any match counts a full point, also the one that comes from a pair.
		var inputScores = inputs.Select(x => AnonymityPoints.InputScore(origins[x.Hash], x.N)).ToArray();
		Assert.Equal([0m, 1m, 1m, 0m], inputScores);

		// Three times 0.05, twice 0.021 and the change of the taker. The mining fee is 1,500 sats.
		var coinjoin = TxSats(inputs, 5_000_000, 5_000_000, 5_000_000, 2_100_000, 2_100_000, 2_998_500);
		Assert.Equal(Money.Satoshis(1_500), inputs.Sum(x => origins[x.Hash].Outputs[x.N].Value) - coinjoin.TotalOut);

		// On the output side of the coinjoin that creates it, an output of a pair adds half a point.
		var outputScores = AnonymityPoints.OutputScores(coinjoin);
		Assert.Equal([1m, 1m, 1m, 0.5m, 0.5m, 0m], outputScores);
		Assert.Equal(2m, inputScores.Sum());
		Assert.Equal(4m, outputScores.Sum());

		var points = AnonymityPoints.TransactionPoints(coinjoin, origins);
		Assert.Equal(2m, points);

		// A matched output carries the whole value, also an output of a pair. The change carries nothing.
		Assert.Equal(2m, AnonymityPoints.CoinPoints(points, outputScores[0]));
		Assert.Equal(2m, AnonymityPoints.CoinPoints(points, outputScores[3]));
		Assert.Equal(0m, AnonymityPoints.CoinPoints(points, outputScores[5]));
	}

	[Fact]
	public void PairCountsHalfOnlyWhereItIsCreated()
	{
		// Two coins that were never matched make a pair: the inputs bring nothing, so the pair is worth nothing yet.
		var payment = Tx([], 1, 2);
		var origins = new Dictionary<uint256, Transaction> { [payment.GetHash()] = payment };
		var pair = Tx([new(payment, 0), new(payment, 1)], 1.4m, 1.4m);
		Assert.Equal([0.5m, 0.5m], AnonymityPoints.OutputScores(pair));
		Assert.Equal(0m, AnonymityPoints.TransactionPoints(pair, origins));

		// Remixed, each coin of the pair is a full point on the input side.
		origins[pair.GetHash()] = pair;
		var remix = Tx([new(pair, 0), new(pair, 1)], 0.9m, 0.9m, 0.9m);
		Assert.Equal(1m, AnonymityPoints.InputScore(pair, 0));
		Assert.Equal(2m, AnonymityPoints.TransactionPoints(remix, origins));
	}

	[Fact]
	public void UnmatchedInputsMakeNoPoints()
	{
		// The matched outputs of a coinjoin of coins that were never matched count one transaction later.
		var payment = Tx([], 1, 2, 3);
		var origins = new Dictionary<uint256, Transaction> { [payment.GetHash()] = payment };
		var first = Tx([new(payment, 0), new(payment, 1), new(payment, 2)], 1, 1, 1);
		Assert.Equal(0m, AnonymityPoints.TransactionPoints(first, origins));

		origins[first.GetHash()] = first;
		var second = Tx([new(first, 0), new(first, 1), new(first, 2)], 0.5m, 0.5m, 0.5m, 0.5m, 0.5m);
		Assert.Equal(3m, AnonymityPoints.TransactionPoints(second, origins));
	}

	[Fact]
	public void DisplayString()
	{
		Assert.Equal("0", AnonymityPoints.ToDisplayString(0m));
		Assert.Equal("3", AnonymityPoints.ToDisplayString(3.0m));
		Assert.Equal("1.5", AnonymityPoints.ToDisplayString(1.5m));
	}

	[Fact]
	public async Task ResolverAsksTheNodeForForeignOriginsAsync()
	{
		var foreign = Tx([], 1, 1, 1, 0.3m);
		var own = Tx([], 2, 2, 0.1m);
		var coinjoin = Tx([new(foreign, 1), new(own, 0)], 0.9m, 0.9m, 0.9m, 0.2m);

		var blockHash = uint256.One;
		var originBlockHash = new uint256(7);
		var store = new TestStore(own);
		var rpc = new MockRpcClient
		{
			OnGetPrevoutHeightsAsync = (txid, hash) =>
			{
				Assert.Equal(coinjoin.GetHash(), txid);
				Assert.Equal(blockHash, hash);
				return Task.FromResult(new[] { 100, 90 });
			},
			OnGetBlockHashAsync = height => Task.FromResult(height == 100 ? originBlockHash : uint256.Zero),
			OnGetRawTransactionFromBlockAsync = (txid, hash) =>
			{
				Assert.Equal(foreign.GetHash(), txid);
				Assert.Equal(originBlockHash, hash);
				return Task.FromResult(foreign);
			}
		};
		var resolver = new TransactionPointsResolver(rpc, store);

		var confirmed = new SmartTransaction(coinjoin, new Height.ChainHeight(101), blockHash);
		Assert.Equal(2m, await resolver.TryGetTransactionPointsAsync(confirmed, CancellationToken.None));

		// A transaction without matched outputs is worth nothing, and the node is not asked.
		var plain = new SmartTransaction(Tx([new(foreign, 0)], 0.4m, 0.5m), Height.Mempool);
		Assert.Equal(0m, await new TransactionPointsResolver(new MockRpcClient(), store).TryGetTransactionPointsAsync(plain, CancellationToken.None));

		// The node does not know the origin of an unconfirmed transaction: the points stay unknown.
		var unknownRpc = new MockRpcClient { OnGetRawTransactionAsync = (_, _) => Task.FromResult<Transaction>(null!) };
		var unconfirmed = new SmartTransaction(coinjoin, Height.Mempool);
		Assert.Null(await new TransactionPointsResolver(unknownRpc, store).TryGetTransactionPointsAsync(unconfirmed, CancellationToken.None));

		// A node that answers with another transaction is not believed.
		var lyingRpc = new MockRpcClient { OnGetRawTransactionAsync = (_, _) => Task.FromResult(own) };
		Assert.Null(await new TransactionPointsResolver(lyingRpc, store).TryGetTransactionPointsAsync(unconfirmed, CancellationToken.None));

		// From the mempool the origin is found by its id alone.
		var mempoolRpc = new MockRpcClient { OnGetRawTransactionAsync = (_, _) => Task.FromResult(foreign) };
		Assert.Equal(2m, await new TransactionPointsResolver(mempoolRpc, store).TryGetTransactionPointsAsync(unconfirmed, CancellationToken.None));
	}

	private static Transaction Tx(OutPoint[] inputs, params decimal[] outputsBtc) =>
		TxSats(inputs, outputsBtc.Select(x => Money.Coins(x).Satoshi).ToArray());

	private static Transaction TxSats(OutPoint[] inputs, params long[] outputs)
	{
		var tx = Network.RegTest.CreateTransaction();
		foreach (var input in inputs)
		{
			tx.Inputs.Add(input);
		}

		if (inputs.Length == 0)
		{
			// Something to spend, so that the transaction is not taken for newly mined coins and has an id of its own.
			tx.Inputs.Add(new OutPoint(new uint256((ulong)Interlocked.Increment(ref _counter)), 0));
		}

		foreach (var value in outputs)
		{
			using var key = new Key();
			tx.Outputs.Add(Money.Satoshis(value), key.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86));
		}

		return tx;
	}

	private static long _counter = 1000;

	private class TestStore(params Transaction[] transactions) : ITransactionStore
	{
		public bool TryGetTransaction(uint256 hash, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SmartTransaction? sameStx)
		{
			sameStx = transactions.Where(x => x.GetHash() == hash).Select(x => new SmartTransaction(x, Height.Mempool)).FirstOrDefault();
			return sameStx is not null;
		}
	}
}
