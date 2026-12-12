using NBitcoin;
using NBitcoin.RPC;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BlackHole.Blockchain.TransactionOutputs;
using BlackHole.Coordinator.WabiSabi;
using BlackHole.Tests.Helpers;
using BlackHole.Tests.UnitTests.Services;
using BlackHole.Tests.UnitTests.WabiSabi.Backend.Rounds.Utils;
using BlackHole.WabiSabi.Client;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Client.RoundStateAwaiters;
using BlackHole.WabiSabi.Coordinator;
using BlackHole.WabiSabi.Coordinator.DoSPrevention;
using BlackHole.WabiSabi.Coordinator.Rounds;
using BlackHole.WabiSabi.Models;
using BlackHole.WabiSabi.Models.MultipartyTransaction;
using Xunit;

namespace BlackHole.Tests.UnitTests.WabiSabi.Backend.PhaseStepping;

public class StepTransactionSigningTests
{
	private TimeSpan TestTimeout { get; } = TimeSpan.FromMinutes(3);

	[Fact]
	public async Task EveryoneSignedAsync()
	{
		using CancellationTokenSource cancellationTokenSource = new(TestTimeout);
		var token = cancellationTokenSource.Token;

		WabiSabiConfig cfg = new()
		{
			MaxInputCountByRound = 2,
			MinInputCountByRoundMultiplier = 0.5,
		};
		var (keyChain, coin1, coin2) = WabiSabiFactory.CreateCoinKeyPairs();

		var mockRpc = WabiSabiFactory.CreatePreconfiguredRpcClient(coin1.Coin, coin2.Coin);
		mockRpc.OnSendRawTransactionAsync = tx => tx.GetHash();
		using Arena arena = await ArenaBuilder.From(cfg).With(mockRpc).CreateAndStartAsync();
		var (round, aliceClient1, aliceClient2) = await CreateRoundWithOutputsRegisteredAsync(arena, keyChain, coin1, coin2);

		await arena.TriggerAndWaitRoundAsync(token);
		Assert.Equal(Phase.TransactionSigning, round.Phase);

		var signedCoinJoin = round.Assert<SigningState>().CreateUnsignedPsbt();

		await aliceClient1.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await aliceClient2.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await arena.TriggerAndWaitRoundAsync(token);
		Assert.DoesNotContain(round, arena.GetActiveRounds());
		Assert.Equal(Phase.Ended, round.Phase);
		Assert.Equal(EndRoundState.TransactionBroadcasted, round.EndRoundState);

		// The coordinator has no key, so the round had no script of the coordinator and there is nothing to mark as used.
		Assert.Null(round.CoordinatorScript);
		Assert.Equal(1, cfg.CoordinatorExtPubKeyCurrentDepth);

		await arena.StopAsync(token);
	}

	[Fact]
	public async Task ScriptOfTheCoordinatorIsUsedOnlyOnceAsync()
	{
		using CancellationTokenSource cancellationTokenSource = new(TestTimeout);
		var token = cancellationTokenSource.Token;

		WabiSabiConfig cfg = new()
		{
			MaxInputCountByRound = 2,
			MinInputCountByRoundMultiplier = 0.5,
			CoordinatorExtPubKey = WabiSabiFactory.CreateCoordinatorExtPubKey(),
		};
		var firstScript = cfg.GetNextCleanCoordinatorScript();
		Assert.NotNull(firstScript);

		var (keyChain, coin1, coin2) = WabiSabiFactory.CreateCoinKeyPairs();

		var mockRpc = WabiSabiFactory.CreatePreconfiguredRpcClient(coin1.Coin, coin2.Coin);
		mockRpc.OnSendRawTransactionAsync = tx => tx.GetHash();
		using Arena arena = await ArenaBuilder.From(cfg).With(mockRpc).CreateAndStartAsync();
		var (round, aliceClient1, aliceClient2) = await CreateRoundWithOutputsRegisteredAsync(arena, keyChain, coin1, coin2);

		await arena.TriggerAndWaitRoundAsync(token);
		Assert.Equal(Phase.TransactionSigning, round.Phase);
		Assert.Equal(firstScript, round.CoordinatorScript);

		var signedCoinJoin = round.Assert<SigningState>().CreateUnsignedPsbt();

		await aliceClient1.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await aliceClient2.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await arena.TriggerAndWaitRoundAsync(token);
		Assert.Equal(EndRoundState.TransactionBroadcasted, round.EndRoundState);

		// The script of the broadcast coinjoin is not handed out again: the next round gets the next one.
		Assert.Equal(2, cfg.CoordinatorExtPubKeyCurrentDepth);
		Assert.NotEqual(firstScript, cfg.GetNextCleanCoordinatorScript());

		await arena.StopAsync(token);
	}

	[Fact]
	public async Task FailsBroadcastAsync()
	{
		using CancellationTokenSource cancellationTokenSource = new(TestTimeout);
		var token = cancellationTokenSource.Token;

		WabiSabiConfig cfg = WabiSabiFactory.CreateWabiSabiConfig();
		var (keyChain, coin1, coin2) = WabiSabiFactory.CreateCoinKeyPairs();

		var mockRpc = WabiSabiFactory.CreatePreconfiguredRpcClient(coin1.Coin, coin2.Coin);
		mockRpc.OnSendRawTransactionAsync = (_) =>
			throw new RPCException(RPCErrorCode.RPC_TRANSACTION_REJECTED, "", null);

		Prison prison = WabiSabiFactory.CreatePrison();
		using Arena arena = await ArenaBuilder.From(cfg, mockRpc, prison).CreateAndStartAsync();
		var (round, aliceClient1, aliceClient2) = await CreateRoundWithOutputsRegisteredAsync(arena, keyChain, coin1, coin2);

		await arena.TriggerAndWaitRoundAsync(token);
		Assert.Equal(Phase.TransactionSigning, round.Phase);

		var signedCoinJoin = round.Assert<SigningState>().CreateUnsignedPsbt();

		await aliceClient1.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await aliceClient2.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await arena.TriggerAndWaitRoundAsync(token);
		Assert.DoesNotContain(round, arena.Rounds.Where(x => x.Phase != Phase.Ended));
		Assert.Equal(Phase.Ended, round.Phase);
		Assert.Equal(EndRoundState.TransactionBroadcastFailed, round.EndRoundState);

		var now = DateTimeOffset.UtcNow;
		Assert.All(
			new[] { aliceClient1.SmartCoin.Outpoint, aliceClient2.SmartCoin.Outpoint },
			prevOut => Assert.False(prison.IsBanned(prevOut, cfg.GetDoSConfiguration(), now)));

		await arena.StopAsync(token);
	}

	[Fact]
	public async Task AlicesSpentAsync()
	{
		using CancellationTokenSource cancellationTokenSource = new(TestTimeout);
		var token = cancellationTokenSource.Token;

		WabiSabiConfig cfg = WabiSabiFactory.CreateWabiSabiConfig();
		var (keyChain, coin1, coin2) = WabiSabiFactory.CreateCoinKeyPairs();

		var mockRpc = WabiSabiFactory.CreatePreconfiguredRpcClient(coin1.Coin, coin2.Coin);
		mockRpc.OnSendRawTransactionAsync = (_) =>
			throw new RPCException(RPCErrorCode.RPC_TRANSACTION_REJECTED, "", null);

		Prison prison = WabiSabiFactory.CreatePrison();
		using Arena arena = await ArenaBuilder.From(cfg, mockRpc, prison).CreateAndStartAsync();

		var (round, aliceClient1, aliceClient2) = await CreateRoundWithOutputsRegisteredAsync(arena, keyChain, coin1, coin2);

		await arena.TriggerAndWaitRoundAsync(token);
		Assert.Equal(Phase.TransactionSigning, round.Phase);

		var signedCoinJoin = round.Assert<SigningState>().CreateUnsignedPsbt();

		await aliceClient1.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await aliceClient2.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await arena.TriggerAndWaitRoundAsync(token);
		Assert.DoesNotContain(round, arena.Rounds.Where(x => x.Phase != Phase.Ended));
		Assert.Equal(Phase.Ended, round.Phase);
		Assert.Equal(EndRoundState.TransactionBroadcastFailed, round.EndRoundState);

		// There should be no inmate, because we aren't punishing spenders with banning
		// as there's no reason to ban already spent UTXOs,
		// the cost of spending the UTXO is the punishment instead.
		var now = DateTimeOffset.UtcNow;
		Assert.All(
			new[] { aliceClient1.SmartCoin.Outpoint, aliceClient2.SmartCoin.Outpoint },
			prevOut => Assert.False(prison.IsBanned(prevOut, cfg.GetDoSConfiguration(), now)));

		await arena.StopAsync(token);
	}

	[Fact]
	public async Task TimeoutInsufficientPeersAsync()
	{
		using CancellationTokenSource cancellationTokenSource = new(TestTimeout);
		var token = cancellationTokenSource.Token;

		var cfg = WabiSabiFactory.CreateWabiSabiConfig() with
		{
			MinInputCountByRoundMultiplier = 1,
			MinInputCountByBlameRoundMultiplier = 1,
			TransactionSigningTimeout = TimeSpan.Zero,
		};

		var (keyChain, coin1, coin2) = WabiSabiFactory.CreateCoinKeyPairs();

		var mockRpc = WabiSabiFactory.CreatePreconfiguredRpcClient(coin1.Coin, coin2.Coin);
		mockRpc.OnSendRawTransactionAsync = (_) =>
			throw new RPCException(RPCErrorCode.RPC_TRANSACTION_REJECTED, "", null);

		Prison prison = WabiSabiFactory.CreatePrison();
		using Arena arena = await ArenaBuilder.From(cfg, mockRpc, prison).CreateAndStartAsync();
		var (round, aliceClient1, aliceClient2) = await CreateRoundWithOutputsRegisteredAsync(arena, keyChain, coin1, coin2);

		await arena.TriggerAndWaitRoundAsync(token);
		Assert.Equal(Phase.TransactionSigning, round.Phase);

		var signedCoinJoin = round.Assert<SigningState>().CreateUnsignedPsbt();
		await aliceClient2.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await arena.TriggerAndWaitRoundAsync(token);
		Assert.DoesNotContain(round, arena.Rounds.Where(x => x.Phase != Phase.Ended));
		Assert.Equal(Phase.Ended, round.Phase);
		Assert.Equal(EndRoundState.AbortedNotEnoughAlicesSigned, round.EndRoundState);
		Assert.DoesNotContain(arena.Rounds, x => x is BlameRound);

		Assert.True(prison.IsBanned(aliceClient1.SmartCoin.Outpoint, cfg.GetDoSConfiguration(), DateTimeOffset.UtcNow));

		await arena.StopAsync(token);
	}

	[Fact]
	public async Task TimeoutSufficientPeersAsync()
	{
		using CancellationTokenSource cancellationTokenSource = new(TestTimeout);
		var token = cancellationTokenSource.Token;

		var cfg = WabiSabiFactory.CreateWabiSabiConfig() with
		{
			MinInputCountByRoundMultiplier = 1,
			TransactionSigningTimeout = TimeSpan.Zero,
			FailFastOutputRegistrationTimeout = TimeSpan.Zero,
		};

		var (keyChain, coin1, coin2) = WabiSabiFactory.CreateCoinKeyPairs();

		var mockRpc = WabiSabiFactory.CreatePreconfiguredRpcClient(coin1.Coin, coin2.Coin);
		mockRpc.OnSendRawTransactionAsync = (_) =>
			throw new RPCException(RPCErrorCode.RPC_TRANSACTION_REJECTED, "", null);

		Prison prison = WabiSabiFactory.CreatePrison();
		using Arena arena = await ArenaBuilder.From(cfg, mockRpc, prison).CreateAndStartAsync();
		var (round, aliceClient1, aliceClient2) = await CreateRoundWithOutputsRegisteredAsync(arena, keyChain, coin1, coin2);

		// Make sure not all alices signed.
		var alice3 = WabiSabiFactory.CreateAlice(round);
		alice3.ConfirmedConnection = true;
		round.Alices.Add(alice3);
		round.CoinjoinState = round.Assert<ConstructionState>().AddInput(alice3.Coin, alice3.OwnershipProof, WabiSabiFactory.CreateCommitmentData(round.Id));
		await arena.TriggerAndWaitRoundAsync(token);
		Assert.Equal(Phase.TransactionSigning, round.Phase);

		var signedCoinJoin = round.Assert<SigningState>().CreateUnsignedPsbt();
		await aliceClient1.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await aliceClient2.SignTransactionAsync(signedCoinJoin, keyChain, token);
		await arena.TriggerAndWaitRoundAsync(token);
		Assert.DoesNotContain(round, arena.Rounds.Where(x => x.Phase != Phase.Ended));
		Assert.Single(arena.Rounds, x => x is BlameRound);
		var badOutpoint = alice3.Coin.Outpoint;
		Assert.True(prison.IsBanned(badOutpoint, cfg.GetDoSConfiguration(), DateTimeOffset.UtcNow));

		var onlyRound = arena.Rounds.Single(x => x is BlameRound);
		var blameRound = Assert.IsType<BlameRound>(onlyRound);
		Assert.NotNull(blameRound.BlameOf);
		Assert.Equal(round.Id, blameRound.BlameOf.Id);

		var whitelist = blameRound.BlameWhitelist;
		Assert.Contains(aliceClient1.SmartCoin.Outpoint, whitelist);
		Assert.Contains(aliceClient2.SmartCoin.Outpoint, whitelist);
		Assert.DoesNotContain(badOutpoint, whitelist);

		await arena.StopAsync(token);
	}

	private async Task<(Round Round, AliceClient AliceClient1, AliceClient AliceClient2)> CreateRoundWithOutputsRegisteredAsync(Arena arena, IKeyChain keyChain, SmartCoin coin1, SmartCoin coin2)
	{
		var (round, aliceClients) = await CreateRoundWithOutputsRegisteredAsync(arena, keyChain, [coin1, coin2]).ConfigureAwait(false);
		return (round, aliceClients[0], aliceClients[1]);
	}

	private async Task<(Round Round, AliceClient[] AliceClients)> CreateRoundWithOutputsRegisteredAsync(Arena arena, IKeyChain keyChain, params SmartCoin[] coins)
	{
		using var cancellationTokenSource = new CancellationTokenSource(TestTimeout);
		var token = cancellationTokenSource.Token;

		// Create the round.
		await arena.TriggerAndWaitRoundAsync(token).ConfigureAwait(false);

		var round = Assert.Single(arena.Rounds);
		var arenaClient = WabiSabiFactory.CreateArenaClient(arena);

		// Register Alices.
		using var roundStateUpdater = RoundStateUpdaterForTesting.Create(arena);
		var roundStateProvider = new RoundStateProvider(roundStateUpdater);

		var aliceTasks = coins
			.Select(coin => AliceClient.CreateRegisterAndConfirmInputAsync(RoundState.FromRound(round), arenaClient, coin, keyChain, roundStateProvider, token, token, token))
			.ToArray();

		while (Phase.OutputRegistration != round.Phase)
		{
			await arena.TriggerAndWaitRoundAsync(token).ConfigureAwait(false);
		}

		var aliceClients = await Task.WhenAll(aliceTasks);

		// Register outputs.
		var bobClient = new BobClient(round.Id, arenaClient);
		foreach (var aliceClient in aliceClients)
		{
			using var destKey = new Key();
			await bobClient.RegisterOutputAsync(
				destKey.PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86),
				aliceClient.IssuedAmountCredentials.Take(ProtocolConstants.CredentialNumber),
				aliceClient.IssuedVsizeCredentials.Take(ProtocolConstants.CredentialNumber),
				token).ConfigureAwait(false);
		}

		// The phase lasts until its timeout: nobody signals that the registration is done.
		round.OutputRegistrationTimeFrame = TimeFrame.Create(TimeSpan.Zero).StartNow();

		return (round, aliceClients);
	}
}
