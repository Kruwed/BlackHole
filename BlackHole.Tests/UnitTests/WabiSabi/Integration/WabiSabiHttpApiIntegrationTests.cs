using Microsoft.Extensions.DependencyInjection;
using NBitcoin;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Blockchain.Transactions;
using BlackHole.Coordinator.WabiSabi;
using BlackHole.Models;
using BlackHole.Tests.Helpers;
using BlackHole.Tests.UnitTests.Mocks;
using BlackHole.Tests.UnitTests.Services;
using BlackHole.WabiSabi.Client;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Client.CoinJoinProgressEvents;
using BlackHole.WabiSabi.Client.RoundStateAwaiters;
using BlackHole.WabiSabi.Coordinator;
using BlackHole.WabiSabi.Coordinator.Models;
using BlackHole.WabiSabi.Coordinator.Rounds;
using BlackHole.WabiSabi.Models;
using BlackHole.WabiSabi.Models.MultipartyTransaction;
using Xunit;
using static BlackHole.WabiSabi.Client.CoinJoin.Client.CoinJoinClient;

namespace BlackHole.Tests.UnitTests.WabiSabi.Integration;

/// <seealso cref="XunitConfiguration.SerialCollectionDefinition"/>
[Collection("Serial unit tests collection")]
public class WabiSabiHttpApiIntegrationTests : IClassFixture<WabiSabiApiApplicationFactory<Startup>>
{
	private readonly WabiSabiApiApplicationFactory<Startup> _apiApplicationFactory;
	private readonly ITestOutputHelper _output;

	public WabiSabiHttpApiIntegrationTests(WabiSabiApiApplicationFactory<Startup> apiApplicationFactory, ITestOutputHelper output)
	{
		_apiApplicationFactory = apiApplicationFactory;
		_output = output;
	}

	[Fact]
	public async Task RegisterSpentOrInNonExistentCoinAsync()
	{
		var httpClient = _apiApplicationFactory.CreateClient();
		await Task.Delay(100);
		var apiClient = await _apiApplicationFactory.CreateArenaClientAsync(httpClient);
		var rounds = (await apiClient.GetStatusAsync(RoundStateRequest.Empty, CancellationToken.None)).RoundStates;
		var round = rounds.First(x => x.CoinjoinState is ConstructionState);

		// If an output is not in the UTXO dataset then it is not unspent, this
		// means that the output is spent or simply doesn't even exist.
		var nonExistingOutPoint = new OutPoint();
		using var signingKey = new Key();
		var ownershipProof = WabiSabiFactory.CreateOwnershipProof(signingKey, round.Id);

		var ex = await Assert.ThrowsAsync<WabiSabiProtocolException>(async () =>
		   await apiClient.RegisterInputAsync(round.Id, nonExistingOutPoint, ownershipProof, CancellationToken.None));

		Assert.Equal(WabiSabiProtocolErrorCode.InputSpent, ex.ErrorCode);
	}

	[Fact]
	public async Task RegisterBannedCoinAsync()
	{
		using CancellationTokenSource timeoutCts = new(TimeSpan.FromMinutes(2));

		using var signingKey = new Key();
		var coin = WabiSabiFactory.CreateCoin(signingKey);
		var bannedOutPoint = coin.Outpoint;

		await using var coordinatorApp = _apiApplicationFactory.WithWebHostBuilder(builder =>
			builder.ConfigureServices(services =>
			{
				var rpc = BitcoinFactory.GetMockMinimalRpc();

				// Make the coordinator believe that the coins are real and
				// that they exist in the blockchain with many confirmations.
				rpc.OnGetTxOutAsync = (_, _, _) => new()
				{
					Confirmations = 101,
					IsCoinBase = false,
					ScriptPubKeyType = "witness_v0_keyhash",
					TxOut = coin.TxOut
				};
				services.AddSingleton<IRPCClient>(s => rpc);

				var prison = WabiSabiFactory.CreatePrison();
				prison.FailedVerification(bannedOutPoint, uint256.One);
				services.AddSingleton(_ => prison);
			}));

		using var httpClient = coordinatorApp.CreateClient();

		await Task.Delay(100);
		var apiClient = await _apiApplicationFactory.CreateArenaClientAsync(httpClient);
		var rounds = (await apiClient.GetStatusAsync(RoundStateRequest.Empty, timeoutCts.Token)).RoundStates;
		var round = rounds.First(x => x.CoinjoinState is ConstructionState);

		// If an output is not in the UTXO dataset then it is not unspent, this
		// means that the output is spent or simply doesn't even exist.
		var ownershipProof = WabiSabiFactory.CreateOwnershipProof(signingKey, round.Id);

		var ex = await Assert.ThrowsAsync<WabiSabiProtocolException>(async () =>
			await apiClient.RegisterInputAsync(round.Id, bannedOutPoint, ownershipProof, timeoutCts.Token));

		Assert.Equal(WabiSabiProtocolErrorCode.InputBanned, ex.ErrorCode);
		var inputBannedData = Assert.IsType<InputBannedExceptionData>(ex.ExceptionData);
		Assert.True(inputBannedData.BannedUntil > DateTimeOffset.UtcNow);
	}

	[Theory]
	[InlineData(new long[] { 10_000_000, 20_000_000, 30_000_000, 40_000_000, 100_000_000 })]
	public async Task SoloCoinJoinTestAsync(long[] amounts)
	{
		int inputCount = amounts.Length;

		// At the end of the test a coinjoin transaction has to be created and broadcasted.
		var transactionCompleted = new TaskCompletionSource<Transaction>();

		// Create a key manager and use it to create fake coins.
		_output.WriteLine("Creating key manager...");
		KeyManager keyManager = CreateUnlockedKeyManager();

		var coins = GenerateSmartCoins(keyManager, amounts, inputCount);

		_output.WriteLine("Coins were created successfully");

		await using var coordinatorApp = _apiApplicationFactory.WithWebHostBuilder(builder =>
			builder.AddMockRpcClient(coins,
				rpc =>

					// Make the coordinator believe that the transaction is being
					// broadcasted using the RPC interface. Once we receive this tx
					// (the `SendRawTransactionAsync` was invoked) we stop waiting
					// and finish the waiting tasks to finish the test successfully.
					rpc.OnSendRawTransactionAsync = (tx) =>
					{
						transactionCompleted.SetResult(tx);
						return tx.GetHash();
					})
			.ConfigureServices(services =>
				// Instruct the coordinator DI container to use these two scoped
				// services to build everything (WabiSabi controller, arena, etc)
				services.AddSingleton(s => new WabiSabiConfig
				{
					MaxInputCountByRound = inputCount - 1,  // Make sure that at least one IR fails for WrongPhase
					StandardInputRegistrationTimeout = TimeSpan.FromSeconds(20),
					ConnectionConfirmationTimeout = TimeSpan.FromSeconds(20),
					OutputRegistrationTimeout = OutputRegistrationFallbackTimeout,
					TransactionSigningTimeout = TimeSpan.FromSeconds(20),
				})));

		using var httpClient = coordinatorApp.CreateClient();

		// Create the coinjoin client
		var apiClient = _apiApplicationFactory.CreateWabiSabiHttpApiClient(httpClient);

		// Total test timeout.
		using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200));
		cts.Token.Register(() => transactionCompleted.TrySetCanceled(), useSynchronizationContext: false);

		using var roundStateUpdater = RoundStateUpdaterForTesting.Create(
			apiClient,
			onMessage: EndOutputRegistrationWhenEveryoneIsDone(coordinatorApp.Services.GetRequiredService<Arena>(), coins));
		var roundStateProvider = new RoundStateProvider(roundStateUpdater);

		var coinJoinClient = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient, keyManager, roundStateProvider);

		CoinsLeftInProgress? coinsLeftInProgress = null;
		coinJoinClient.CoinJoinClientProgress += (_, e) => coinsLeftInProgress = e as CoinsLeftInProgress ?? coinsLeftInProgress;

		// Run the coinjoin client task.
		var coinjoinResult = await coinJoinClient.StartCoinJoinAsync(() => coins, cts.Token);
		var success = Assert.IsType<SuccessfulCoinJoinResult>(coinjoinResult);

		// The wallet has not seen the broadcast transaction yet, so the coins it spends are left in progress.
		// The coin that did not fit into the round is free again.
		Assert.All(success.Coins, coin => Assert.True(coin.CoinJoinInProgress));
		Assert.All(coins.Except(success.Coins), coin => Assert.False(coin.CoinJoinInProgress));
		Assert.Equal(inputCount - 1, success.Coins.Count);

		// The coins that were left in progress are announced, so they can be released when the wallet sees them spent.
		Assert.NotNull(coinsLeftInProgress);
		Assert.Equal(
			success.Coins.Select(coin => coin.Outpoint).ToHashSet(),
			coinsLeftInProgress.Coins.Select(coin => coin.Outpoint).ToHashSet());

		var broadcastedTx = await transactionCompleted.Task; // wait for the transaction to be broadcasted.
		Assert.NotNull(broadcastedTx);
	}

	/// <summary>
	/// A participant whose signature request fails for one input must still join the blame round with the
	/// inputs it did sign: the coordinator removes only the unsigned input and whitelists the rest.
	/// </summary>
	[Theory]
	[InlineData(new long[] { 30_000_000, 40_000_000 }, new long[] { 50_000_000, 60_000_000 }, new long[] { 70_000_000, 80_000_000 })]
	public async Task CoinJoinWithPartiallySigningParticipantJoinsBlameRoundTestAsync(long[] satAmounts1, long[] satAmounts2, long[] satAmounts3)
	{
		int inputCount = satAmounts1.Length;

		var broadcastedTxTcs = new TaskCompletionSource<Transaction>(TaskCreationOptions.RunContinuationsAsynchronously);

		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
		cts.Token.Register(() => broadcastedTxTcs.TrySetCanceled(), useSynchronizationContext: false);

		KeyManager keyManager1 = CreateUnlockedKeyManager();
		KeyManager keyManager2 = CreateUnlockedKeyManager();
		KeyManager keyManager3 = CreateUnlockedKeyManager();

		// The second participant signs all but one of its inputs.
		var participant1Coins = GenerateSmartCoins(keyManager1, satAmounts1, inputCount);
		var participant2Coins = GenerateSmartCoins(keyManager2, satAmounts2, inputCount);
		var participant3Coins = GenerateSmartCoins(keyManager3, satAmounts3, inputCount);

		await using var coordinatorApp = _apiApplicationFactory.WithWebHostBuilder(builder =>
			builder.AddMockRpcClient(
				Enumerable.Concat(participant1Coins, participant2Coins).Concat(participant3Coins).ToImmutableList(),
				rpc =>
				{
					rpc.OnGetRawTransactionAsync = (txid, throwIfNotFound) =>
					{
						var tx = Transaction.Create(Network.Main);
						return Task.FromResult(tx);
					};

					rpc.OnSendRawTransactionAsync = (tx) =>
					{
						broadcastedTxTcs.SetResult(tx);
						return tx.GetHash();
					};
				})
			.ConfigureServices(services =>
				services.AddSingleton(s => new WabiSabiConfig
				{
					AllowP2trInputs = true,
					AllowP2trOutputs = true,
					MaxInputCountByRound = 3 * inputCount,
					// The test ends the output registration phase as soon as every participant is done with it.
					OutputRegistrationTimeout = OutputRegistrationFallbackTimeout,
					TransactionSigningTimeout = TimeSpan.FromSeconds(4 * inputCount),
				})));

		await Task.Delay(100);

		var apiClient1 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(coordinatorApp.CreateClient());
		using var roundStateUpdater = RoundStateUpdaterForTesting.Create(
			apiClient1,
			cts.Token,
			EndOutputRegistrationWhenEveryoneIsDone(coordinatorApp.Services.GetRequiredService<Arena>(), participant1Coins, participant2Coins, participant3Coins));
		var roundStateProvider = new RoundStateProvider(roundStateUpdater);

		using var httpClient = coordinatorApp.CreateClient();

		// Forwards every request except the first transaction signature of the first round, which is lost on the way.
		var signatureRequests = 0;
		using var partiallySigningHttpClientMock = new MockHttpClient()
		{
			BaseAddress = httpClient.BaseAddress,
			OnSendAsync = req =>
			{
				Assert.NotNull(req.RequestUri);

				if (req.RequestUri.ToString().Contains("transaction-signature") && Interlocked.Increment(ref signatureRequests) == 1)
				{
					throw new HttpRequestException("The request was lost.");
				}

				return httpClient.SendAsync(req, CancellationToken.None);
			}
		};

		var apiClient2 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(partiallySigningHttpClientMock);
		var apiClient3 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(coordinatorApp.CreateClient());

		var coinJoinClient1 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient1, keyManager1, roundStateProvider);
		var coinJoinClient2 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient2, keyManager2, roundStateProvider);
		var coinJoinClient3 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient3, keyManager3, roundStateProvider);

		// The first participant signs right away, but the first round only fails when its signing phase times out.
		// Its coins have to stay in progress all that time: the transaction they signed can be broadcast until the round is over.
		var participant1RoundEnds = new ConcurrentQueue<(EndRoundState EndRoundState, bool AreCoinsInProgress)>();
		coinJoinClient1.CoinJoinClientProgress += (_, e) =>
		{
			if (e is RoundEnded roundEnded)
			{
				participant1RoundEnds.Enqueue((roundEnded.LastRoundState.EndRoundState, participant1Coins.All(coin => coin.CoinJoinInProgress)));
			}
		};

		var participant1CoinjoinTask = coinJoinClient1.StartCoinJoinAsync(() => participant1Coins, cts.Token);
		var participant2CoinjoinTask = coinJoinClient2.StartCoinJoinAsync(() => participant2Coins, cts.Token);
		var participant3CoinjoinTask = coinJoinClient3.StartCoinJoinAsync(() => participant3Coins, cts.Token);

		await Task.WhenAll(participant1CoinjoinTask, participant2CoinjoinTask, participant3CoinjoinTask);

		Assert.IsType<SuccessfulCoinJoinResult>(await participant1CoinjoinTask);
		var participant2Result = Assert.IsType<SuccessfulCoinJoinResult>(await participant2CoinjoinTask);
		Assert.IsType<SuccessfulCoinJoinResult>(await participant3CoinjoinTask);

		Assert.Equal(
			[(EndRoundState.NotAllAlicesSign, true), (EndRoundState.TransactionBroadcasted, true)],
			participant1RoundEnds);

		// The coins the broadcast transaction spends are left in progress. The input that was removed from the blame round is free again.
		Assert.All(participant1Coins, coin => Assert.True(coin.CoinJoinInProgress));
		Assert.All(participant2Result.Coins, coin => Assert.True(coin.CoinJoinInProgress));
		Assert.All(participant2Coins.Except(participant2Result.Coins), coin => Assert.False(coin.CoinJoinInProgress));

		var broadcastedTx = await broadcastedTxTcs.Task;

		// The second participant is in the blame round with the input it signed, and only with that one.
		var participant2Inputs = participant2Coins.Select(x => x.Coin.Outpoint).ToHashSet();
		var participant2InputsInTx = broadcastedTx.Inputs.Select(x => x.PrevOut).Where(participant2Inputs.Contains).ToList();
		Assert.Single(participant2InputsInTx);
		Assert.Equal(participant2InputsInTx, participant2Result.Coins.Select(x => x.Coin.Outpoint));

		var honestInputs = participant1Coins.Concat(participant3Coins).Select(x => x.Coin.Outpoint);
		Assert.Equal(
			honestInputs.Concat(participant2InputsInTx).Select(x => x.ToString()).Order(),
			broadcastedTx.Inputs.Select(x => x.PrevOut.ToString()).Order());
	}

	/// <summary>
	/// A participant must not sign an input whose coin another transaction spent during the round. The coordinator
	/// removes that input when signing times out, and everyone else, the participant's other input too, coinjoins in the blame round.
	/// </summary>
	[Theory]
	[InlineData(new long[] { 30_000_000, 40_000_000 }, new long[] { 50_000_000, 60_000_000 }, new long[] { 70_000_000, 80_000_000 })]
	public async Task CoinJoinWithCoinSpentDuringRoundJoinsBlameRoundTestAsync(long[] satAmounts1, long[] satAmounts2, long[] satAmounts3)
	{
		int inputCount = satAmounts1.Length;

		var broadcastedTxTcs = new TaskCompletionSource<Transaction>(TaskCreationOptions.RunContinuationsAsynchronously);

		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
		cts.Token.Register(() => broadcastedTxTcs.TrySetCanceled(), useSynchronizationContext: false);

		KeyManager keyManager1 = CreateUnlockedKeyManager();
		KeyManager keyManager2 = CreateUnlockedKeyManager();
		KeyManager keyManager3 = CreateUnlockedKeyManager();

		var participant1Coins = GenerateSmartCoins(keyManager1, satAmounts1, inputCount);
		var participant2Coins = GenerateSmartCoins(keyManager2, satAmounts2, inputCount);
		var participant3Coins = GenerateSmartCoins(keyManager3, satAmounts3, inputCount);

		// The second participant pays with one of its registered coins during output registration.
		var spentCoin = participant2Coins[0];
		var payment = Transaction.Create(Network.Main);
		payment.Inputs.Add(spentCoin.Outpoint);
		payment.Outputs.Add(spentCoin.Amount - Money.Satoshis(1_000), BitcoinFactory.CreateScript());
		var paymentTransaction = new SmartTransaction(payment, Height.Mempool);

		await using var coordinatorApp = _apiApplicationFactory.WithWebHostBuilder(builder =>
			builder.AddMockRpcClient(
				Enumerable.Concat(participant1Coins, participant2Coins).Concat(participant3Coins).ToImmutableList(),
				rpc =>
				{
					rpc.OnGetRawTransactionAsync = (txid, throwIfNotFound) =>
					{
						var tx = Transaction.Create(Network.Main);
						return Task.FromResult(tx);
					};

					rpc.OnSendRawTransactionAsync = (tx) =>
					{
						broadcastedTxTcs.SetResult(tx);
						return tx.GetHash();
					};
				})
			.ConfigureServices(services =>
				services.AddSingleton(s => new WabiSabiConfig
				{
					AllowP2trInputs = true,
					AllowP2trOutputs = true,
					MaxInputCountByRound = 3 * inputCount,
					// The test ends the output registration phase as soon as every participant is done with it.
					OutputRegistrationTimeout = OutputRegistrationFallbackTimeout,
					TransactionSigningTimeout = TimeSpan.FromSeconds(4 * inputCount),
				})));

		await Task.Delay(100);

		var apiClient1 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(coordinatorApp.CreateClient());
		using var roundStateUpdater = RoundStateUpdaterForTesting.Create(
			apiClient1,
			cts.Token,
			EndOutputRegistrationWhenEveryoneIsDone(coordinatorApp.Services.GetRequiredService<Arena>(), participant1Coins, participant2Coins, participant3Coins));
		var roundStateProvider = new RoundStateProvider(roundStateUpdater);

		using var httpClient = coordinatorApp.CreateClient();

		using var payingHttpClientMock = new MockHttpClient()
		{
			BaseAddress = httpClient.BaseAddress,
			OnSendAsync = req =>
			{
				Assert.NotNull(req.RequestUri);

				if (req.RequestUri.ToString().Contains("output-registration"))
				{
					spentCoin.SpenderTransaction = paymentTransaction;
				}

				return httpClient.SendAsync(req, CancellationToken.None);
			}
		};

		var apiClient2 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(payingHttpClientMock);
		var apiClient3 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(coordinatorApp.CreateClient());

		var coinJoinClient1 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient1, keyManager1, roundStateProvider);
		var coinJoinClient2 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient2, keyManager2, roundStateProvider);
		var coinJoinClient3 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient3, keyManager3, roundStateProvider);

		var participant1CoinjoinTask = coinJoinClient1.StartCoinJoinAsync(() => participant1Coins, cts.Token);
		var participant2CoinjoinTask = coinJoinClient2.StartCoinJoinAsync(() => participant2Coins, cts.Token);
		var participant3CoinjoinTask = coinJoinClient3.StartCoinJoinAsync(() => participant3Coins, cts.Token);

		try
		{
			await Task.WhenAll(participant1CoinjoinTask, participant2CoinjoinTask, participant3CoinjoinTask);
		}
		catch (InvalidOperationException e) when (e.Message.Contains("No valid output denominations found.")
		                                         || e.Message.Contains("Not enough coins registered to participate in the coinjoin."))
		{
			// See CoinJoinWithBlameRoundTestAsync.
			return;
		}

		Assert.IsType<SuccessfulCoinJoinResult>(await participant1CoinjoinTask);
		var participant2Result = Assert.IsType<SuccessfulCoinJoinResult>(await participant2CoinjoinTask);
		Assert.IsType<SuccessfulCoinJoinResult>(await participant3CoinjoinTask);

		var broadcastedTx = await broadcastedTxTcs.Task;

		var unspentCoins = participant1Coins.Concat(participant2Coins).Concat(participant3Coins).Where(x => x != spentCoin).ToList();
		Assert.Equal(
			unspentCoins.Select(x => x.Coin.Outpoint.ToString()).Order(),
			broadcastedTx.Inputs.Select(x => x.PrevOut.ToString()).Order());
		Assert.Equal([participant2Coins[1].Outpoint], participant2Result.Coins.Select(x => x.Outpoint));
	}

	[Theory]
	[InlineData(new long[] { 30_000_000, 40_000_000 }, new long[] { 50_000_000, 60_000_000 }, new long[] { 70_000_000, 80_000_000 })]
	public async Task CoinJoinWithBlameRoundTestAsync(long[] satAmounts1, long[] satAmounts2, long[] satAmounts3)
	{
		int inputCount = satAmounts1.Length;

		// At the end of the test a coinjoin transaction has to be created and broadcasted.
		var broadcastedTxTcs = new TaskCompletionSource<Transaction>(TaskCreationOptions.RunContinuationsAsynchronously);

		// Total test timeout.
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
		cts.Token.Register(() => broadcastedTxTcs.TrySetCanceled(), useSynchronizationContext: false);

		KeyManager keyManager1 = CreateUnlockedKeyManager();
		KeyManager keyManager2 = CreateUnlockedKeyManager();
		KeyManager keyManager3 = CreateUnlockedKeyManager();

		// There are three participants. The second participant will not sign and will enforce a blame round.
		var participant1Coins = GenerateSmartCoins(keyManager1, satAmounts1, inputCount);
		var participant2CoinsBad = GenerateSmartCoins(keyManager2, satAmounts2, inputCount);
		var participant3Coins = GenerateSmartCoins(keyManager3, satAmounts3, inputCount);

		await using var coordinatorApp = _apiApplicationFactory.WithWebHostBuilder(builder =>
			builder.AddMockRpcClient(
				Enumerable.Concat(participant1Coins, participant2CoinsBad).Concat(participant3Coins).ToImmutableList(),
				rpc =>
				{
					rpc.OnGetRawTransactionAsync = (txid, throwIfNotFound) =>
					{
						var tx = Transaction.Create(Network.Main);
						return Task.FromResult(tx);
					};

					// Make the coordinator believe that the transaction is being
					// broadcasted using the RPC interface. Once we receive this tx
					// (the `SendRawTransactionAsync` was invoked) we stop waiting
					// and finish the waiting tasks to finish the test successfully.
					rpc.OnSendRawTransactionAsync = (tx) =>
					{
						broadcastedTxTcs.SetResult(tx);
						return tx.GetHash();
					};
				})
			.ConfigureServices(services =>

				// Instruct the coordinator DI container to use this scoped services to build everything (WabiSabi controller, arena, etc)
				//
				// Only the signing phase has to time out, because the second participant never signs. The other coinjoin phases (such as input
				// registration, connection confirmation, etc.) keep their defaults, each ends as soon as every participant has acted. A short
				// window would drop slow participants, and one below a minute opens a new round on every tick.
				services.AddSingleton(s => new WabiSabiConfig
				{
					AllowP2trInputs = true,
					AllowP2trOutputs = true,
					MaxInputCountByRound = 3 * inputCount, // To make the input phase end as early as all inputs are registered.
					// The test ends the output registration phase as soon as every participant is done with it.
					OutputRegistrationTimeout = OutputRegistrationFallbackTimeout,
					TransactionSigningTimeout = TimeSpan.FromSeconds(4 * inputCount),
				})));

		await Task.Delay(100);

		// Create the coinjoin client
		var apiClient1 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(coordinatorApp.CreateClient());
		using var roundStateUpdater = RoundStateUpdaterForTesting.Create(
			apiClient1,
			cts.Token,
			EndOutputRegistrationWhenEveryoneIsDone(coordinatorApp.Services.GetRequiredService<Arena>(), participant1Coins, participant2CoinsBad, participant3Coins));
		var roundStateProvider = new RoundStateProvider(roundStateUpdater);

		var roundState = await roundStateProvider.CreateRoundAwaiterAsync(roundState => roundState.Phase == Phase.InputRegistration, cts.Token);

		using var httpClient = coordinatorApp.CreateClient();

		// Creates a mocked HttpClient that forwards all HTTP requests except for the transaction signature request, which is answered with 200 OK without being sent!
		using var nonSigningHttpClientMock = new MockHttpClient()
		{
			BaseAddress = httpClient.BaseAddress,
			OnSendAsync = req =>
			{
				Assert.NotNull(req.RequestUri);

				if (req.RequestUri.ToString().Contains("transaction-signature"))
				{
					return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
				}

				return httpClient.SendAsync(req, CancellationToken.None);
			}
		};

		var apiClient2Bad = _apiApplicationFactory.CreateWabiSabiHttpApiClient(nonSigningHttpClientMock);
		var apiClient3 = _apiApplicationFactory.CreateWabiSabiHttpApiClient(coordinatorApp.CreateClient());

		var coinJoinClient1 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient1, keyManager1, roundStateProvider);
		var coinJoinClient2Bad = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient2Bad, keyManager2, roundStateProvider);
		var coinJoinClient3 = WabiSabiFactory.CreateTestCoinJoinClient(_ => apiClient3, keyManager3, roundStateProvider);

		var participant1CoinjoinTask = coinJoinClient1.StartCoinJoinAsync(() => participant1Coins, cts.Token);
		var participant2CoinjoinTaskBad = coinJoinClient2Bad.StartRoundAsync(participant2CoinsBad, UnrestrictedRound.Instance, roundState, cts.Token);
		var participant3CoinjoinTask = coinJoinClient3.StartCoinJoinAsync(() => participant3Coins, cts.Token);

		await Task.WhenAll(new Task[] { participant2CoinjoinTaskBad, participant1CoinjoinTask, participant3CoinjoinTask });

		var participant1Result = await participant1CoinjoinTask;
		var participant2ResultBad = await participant2CoinjoinTaskBad;
		var participant3Result = await participant3CoinjoinTask;

		Assert.IsType<SuccessfulCoinJoinResult>(participant1Result);

		// The mock acknowledges signatures without forwarding them to the coordinator.
		// Its local result can be disrupted or failed, but it must never succeed.
		Assert.IsNotType<SuccessfulCoinJoinResult>(participant2ResultBad);

		Assert.IsType<SuccessfulCoinJoinResult>(participant3Result);

		var broadcastedTx = await broadcastedTxTcs.Task; // wait for the transaction to be broadcasted.
		Assert.NotNull(broadcastedTx);

		// Only coins of the honest participants (the first one and the third one) are expected here. The second participant did not sign and was blamed.
		var expectedInputs = participant1Coins.Concat(participant3Coins)
			.Select(x => x.Coin.Outpoint.ToString())
			.Order()
			.ToList();

		var actualInputs = broadcastedTx.Inputs
			.Select(x => x.PrevOut.ToString())
			.Order();

		Assert.Equal(expectedInputs, actualInputs);
	}

	[Theory]
	[InlineData(123456, 0.00, 0.00)]
	public async Task MultiClientsCoinJoinTestAsync(
		int seed,
		double faultInjectorMonkeyAggressiveness,
		double delayInjectorMonkeyAggressiveness)
	{
		// Total test timeout.
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));

		const int NumberOfParticipants = 10;
		const int NumberOfCoinsPerParticipant = 2;
		const int ExpectedInputNumber = (NumberOfParticipants * NumberOfCoinsPerParticipant) / 2;

		var coinJoinBroadcasted = new TaskCompletionSource<Transaction>();
		var rpc = BitcoinFactory.GetMockMinimalRpc();
		var onSendRawTransaction = rpc.OnSendRawTransactionAsync;
		rpc.OnSendRawTransactionAsync = tx =>
		{
			onSendRawTransaction?.Invoke(tx);
			if (tx.Inputs.Count > 1)
			{
				coinJoinBroadcasted.SetResult(tx);
			}

			return tx.GetHash();
		};

		await using var coordinatorApp = _apiApplicationFactory.WithWebHostBuilder(builder =>
			builder.ConfigureServices(services =>
			{
				// Instruct the coordinator DI container to use these two scoped
				// services to build everything (WabiSabi controller, arena, etc)
				services.AddSingleton<IRPCClient>(s => rpc);
				services.AddSingleton(s => new WabiSabiConfig(Path.GetTempFileName())
				{
					MaxRegistrableAmount = Money.Coins(500m),
					MaxInputCountByRound = (int)(ExpectedInputNumber / (1 + (10 * (faultInjectorMonkeyAggressiveness + delayInjectorMonkeyAggressiveness)))),
					StandardInputRegistrationTimeout = TimeSpan.FromSeconds(5 * ExpectedInputNumber),
					BlameInputRegistrationTimeout = TimeSpan.FromSeconds(2 * ExpectedInputNumber),
					ConnectionConfirmationTimeout = TimeSpan.FromSeconds(2 * ExpectedInputNumber),
					OutputRegistrationTimeout = TimeSpan.FromSeconds(5 * ExpectedInputNumber),
					TransactionSigningTimeout = TimeSpan.FromSeconds(3 * ExpectedInputNumber),
				});
			}));

		using var httpClient = coordinatorApp.CreateClient();

		await Task.Delay(100);
		using var httpClientWrapper = new MonkeyHttpClient(
			httpClient,
			() => // This monkey injects `HttpRequestException` randomly to simulate errors in the communication.
			{
				if (Random.Shared.NextDouble() < faultInjectorMonkeyAggressiveness)
				{
					throw new HttpRequestException("Crazy monkey hates you, donkey.");
				}
				return Task.CompletedTask;
			},
			async () => // This monkey injects `Delays` randomly to simulate slow response times.
			{
				await Task.Delay(TimeSpan.FromSeconds(5 * delayInjectorMonkeyAggressiveness), cts.Token).ConfigureAwait(false);
			});
		httpClientWrapper.BaseAddress = httpClient.BaseAddress;

		var apiClient = new WabiSabiHttpApiClient("", new MockHttpClientFactory {OnCreateClient = _ => httpClientWrapper});

		var participants = Enumerable
			.Range(0, NumberOfParticipants)
			.Select(i => new Participant($"participant{i}", rpc, _ => apiClient))
			.ToArray();

		foreach (var participant in participants)
		{
			await participant.GenerateSourceCoinAsync(cts.Token);
		}
		var dummyWallet = new TestWallet("dummy", rpc);
		await dummyWallet.GenerateAsync(101, cts.Token);
		foreach (var participant in participants)
		{
			await participant.GenerateCoinsAsync(NumberOfCoinsPerParticipant, seed, cts.Token);
		}
		await dummyWallet.GenerateAsync(101, cts.Token);

		var tasks = participants.Select(x => x.StartParticipatingAsync(cts.Token)).ToArray();

		var coinjoinTransactionCompletionTask = coinJoinBroadcasted.Task.WaitAsync(cts.Token);
		var participantsFinishedTask = Task.WhenAll(tasks);
		var finishedTask = await Task.WhenAny(participantsFinishedTask, coinjoinTransactionCompletionTask);

		if (finishedTask == coinjoinTransactionCompletionTask)
		{
			var broadcastedCoinjoinTransaction = await coinjoinTransactionCompletionTask;
			var mempool = await rpc.GetRawMempoolAsync();
			var coinjoinFromMempool = await rpc.GetRawTransactionAsync(mempool.Single(), cancellationToken: cts.Token);

			Assert.Equal(broadcastedCoinjoinTransaction.GetHash(), coinjoinFromMempool.GetHash());
		}
		else if (finishedTask == participantsFinishedTask)
		{
			var participantsFinishedSuccessfully = tasks
				.Where(t => t.IsCompletedSuccessfully)
				.Select(t => t.Result)
				.ToArray();

			// In case some participants claim to have finished successfully then wait a second for seeing
			// the coinjoin in the mempool. This seems really hard to believe but just in case.
			if (participantsFinishedSuccessfully.All(x => x is SuccessfulCoinJoinResult))
			{
				await Task.Delay(TimeSpan.FromSeconds(1), cts.Token);
				var mempool = await rpc.GetRawMempoolAsync(cts.Token);
				Assert.Single(mempool);
			}
			else if (participantsFinishedSuccessfully.All(x => x is FailedCoinJoinResult))
			{
				throw new Exception("All participants finished, but CoinJoin still not in the mempool (no more blame rounds).");
			}
			else if (participantsFinishedSuccessfully.Length == 0 && !cts.IsCancellationRequested)
			{
				var exceptions = tasks
					.Where(x => x.IsFaulted)
					.Select(x => new Exception("Something went wrong", x.Exception))
					.ToArray();
				throw new AggregateException(exceptions);
			}
			else
			{
				throw new Exception("All participants finished, but CoinJoin still not in the mempool.");
			}
		}
		else
		{
			throw new Exception("This is not so possible.");
		}
	}

	[Fact]
	public async Task RegisterCoinIdempotencyAsync()
	{
		using var signingKey = new Key();
		Coin coinToRegister = new(
			fromOutpoint: BitcoinFactory.CreateOutPoint(),
			fromTxOut: new TxOut(Money.Coins(1), signingKey.PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86)));

		await using var coordinatorApp = _apiApplicationFactory.WithWebHostBuilder(builder =>
			builder.ConfigureServices(services =>
			{
				var rpc = BitcoinFactory.GetMockMinimalRpc();
				rpc.OnGetTxOutAsync = (_, _, _) => new()
				{
					Confirmations = 101,
					IsCoinBase = false,
					ScriptPubKeyType = "witness_v0_keyhash",
					TxOut = coinToRegister.TxOut
				};
				rpc.OnGetRawTransactionAsync = (txid, throwIfNotFound) =>
				{
					var tx = Transaction.Create(Network.Main);
					return Task.FromResult(tx);
				};
				services.AddSingleton<IRPCClient>(s => rpc);
			}));

		using var httpClient = coordinatorApp.CreateClient();

		var apiClient = await _apiApplicationFactory.CreateArenaClientAsync(httpClient);
		var rounds = (await apiClient.GetStatusAsync(RoundStateRequest.Empty, CancellationToken.None)).RoundStates;
		var round = rounds.First(x => x.CoinjoinState is ConstructionState);
		using var stutteredHttpClient = new StuttererHttpClient(httpClient);
		var stutteredApiClient = new ArenaClient(
			apiClient.AmountCredentialClient,
			apiClient.VsizeCredentialClient,
			apiClient.CoordinatorIdentifier,
			_apiApplicationFactory.CreateWabiSabiHttpApiClient(stutteredHttpClient));

		var ownershipProof = WabiSabiFactory.CreateOwnershipProof(signingKey, round.Id);
		var response = await stutteredApiClient.RegisterInputAsync(round.Id, coinToRegister.Outpoint, ownershipProof, CancellationToken.None);

		Assert.NotEqual(Guid.Empty, response.Value);
	}

	/// <summary>
	/// How long the output registration phase lasts when nothing ends it before. The tests below end it themselves,
	/// so the time only matters when a participant never gets done: it is long enough for the slowest machine.
	/// </summary>
	private static readonly TimeSpan OutputRegistrationFallbackTimeout = TimeSpan.FromMinutes(3);

	/// <summary>
	/// Makes the coordinator end the output registration phase of a round as soon as every participant is done with it.
	/// </summary>
	/// <remarks>
	/// The coordinator cannot tell when the participants are done, so the phase lasts until its timeout. How long the participants need
	/// depends on the machine: dozens of proofs are made and verified for each of them. A short timeout fails the tests on a slow or busy
	/// machine, and a long one makes every round last that long. A test knows more than the coordinator: a participant asks to be told
	/// about the signing phase of the round right after it registered its outputs.
	/// </remarks>
	/// <param name="participants">The coins of every participant.</param>
	/// <returns>What has to see the messages of the round state updater that the participants share.</returns>
	private static Action<RoundUpdateMessage> EndOutputRegistrationWhenEveryoneIsDone(Arena arena, params IEnumerable<SmartCoin>[] participants)
	{
		Dictionary<uint256, int> doneCountByRound = [];

		return message =>
		{
			if (message is not RoundUpdateMessage.CreateRoundAwaiter { RoundId: { } roundId, Phase: Phase.TransactionSigning })
			{
				return;
			}

			var doneCount = doneCountByRound.GetValueOrDefault(roundId) + 1;
			doneCountByRound[roundId] = doneCount;

			if (FindRound(arena, roundId) is not { Phase: Phase.OutputRegistration } round)
			{
				return;
			}

			// The inputs of the round are final in this phase, so it is known which participants are in it.
			var inputs = round.Alices.Select(alice => alice.Coin.Outpoint).ToHashSet();
			var participantCount = participants.Count(coins => coins.Any(coin => inputs.Contains(coin.Outpoint)));

			if (doneCount >= participantCount)
			{
				round.OutputRegistrationTimeFrame = TimeFrame.Create(TimeSpan.Zero).StartNow();
				arena.TriggerRound();
			}
		};
	}

	/// <summary>
	/// Finds a round of the arena from outside of the arena. The arena can add or remove a round during the search, then the search starts again.
	/// </summary>
	private static Round? FindRound(Arena arena, uint256 roundId)
	{
		while (true)
		{
			try
			{
				return arena.Rounds.FirstOrDefault(round => round.Id == roundId);
			}
			catch (InvalidOperationException)
			{
			}
		}
	}

	/// <summary>
	/// Creates a wallet whose key is already decrypted, as it is in the application once the user has logged in.
	/// Otherwise every input decrypts the key when it is registered, all of them at once, which takes seconds of the round on a busy machine.
	/// </summary>
	private static KeyManager CreateUnlockedKeyManager()
	{
		KeyManager keyManager = ServiceFactory.CreateKeyManager("");
		keyManager.GetMasterExtKey("");
		return keyManager;
	}

	private ImmutableList<SmartCoin> GenerateSmartCoins(KeyManager keyManager, long[] amounts, int inputCount)
	{
		return keyManager.GetKeys()
			.Take(inputCount)
			.Select((x, i) => BitcoinFactory.CreateSmartCoin(x, Money.Satoshis(amounts[i])))
			.ToImmutableList();
	}

	public class TestableRpcClient : RpcClientBase
	{
		public TestableRpcClient(RpcClientBase rpc)
			: base(rpc.RpcClient)
		{
		}

		public Action<Transaction>? AfterSendRawTransaction { get; set; }

		public override async Task<uint256> SendRawTransactionAsync(Transaction transaction, CancellationToken cancellationToken = default)
		{
			var ret = await base.SendRawTransactionAsync(transaction, cancellationToken).ConfigureAwait(false);
			AfterSendRawTransaction?.Invoke(transaction);
			return ret;
		}
	}
}
