using System.Threading;
using System.Threading.Tasks;
using BlackHole.BitcoinRpc;
using BlackHole.Coordinator.WabiSabi;
using BlackHole.FeeRateEstimation;
using BlackHole.Helpers;
using BlackHole.WabiSabi.Coordinator;
using BlackHole.WabiSabi.Coordinator.DoSPrevention;
using BlackHole.WabiSabi.Coordinator.Rounds;

namespace BlackHole.Tests.Helpers;

/// <summary>
/// Builder class for <see cref="Arena"/>.
/// </summary>
public class ArenaBuilder
{
	public static ArenaBuilder Default => new();

	/// <summary>The first step of an arena takes milliseconds. The limit is there for an arena that never finishes it.</summary>
	private static readonly TimeSpan FirstStepTimeout = TimeSpan.FromMinutes(2);

	public TimeSpan? Period { get; set; }
	public WabiSabiConfig? Config { get; set; }
	public IRPCClient? Rpc { get; set; }
	public Prison? Prison { get; set; }
	public RoundParametersFactory? RoundParametersFactory { get; set; }

	/// <param name="rounds">Rounds to initialize <see cref="Arena"/> with.</param>
	public Arena Create(params Round[] rounds)
	{
		TimeSpan period = Period ?? TimeSpan.FromHours(1);
		Prison prison = Prison ?? WabiSabiFactory.CreatePrison();
		WabiSabiConfig config = Config ?? new();
		IRPCClient rpc = Rpc ?? WabiSabiFactory.CreatePreconfiguredRpcClient();
		RoundParametersFactory roundParametersFactory = RoundParametersFactory ?? CreateRoundParametersFactory(config);
		FeeRateProvider feeProvider = FeeRateProviders.RpcAsync(rpc);

		Arena arena = new(config, rpc, prison, roundParametersFactory, feeProvider, period:period);

		foreach (var round in rounds)
		{
			arena.Rounds.Add(round);
		}

		return arena;
	}

	public Task<Arena> CreateAndStartAsync(params Round[] rounds)
		=> CreateAndStartAsync(rounds, CancellationToken.None);

	/// <summary>
	/// Creates an arena, starts it and waits until it has taken its first step.
	/// </summary>
	/// <remarks>
	/// A started arena takes its first step on its own, in the background. Without the wait that step can still be running when the test
	/// goes on, in the middle of what the test does next: an Alice whose deadline the test has just set to the past is removed
	/// before the test confirms her connection, for example. After the wait the arena only steps when the test triggers it.
	/// </remarks>
	public async Task<Arena> CreateAndStartAsync(Round[] rounds, CancellationToken cancellationToken = default)
	{
		Arena? toDispose = null;

		try
		{
			toDispose = Create(rounds);
			Arena arena = toDispose;

			TaskCompletionSource firstStepTaken = new(TaskCreationOptions.RunContinuationsAsynchronously);
			void OnTick(object? sender, TimeSpan duration) => firstStepTaken.TrySetResult();

			arena.Tick += OnTick;
			try
			{
				await arena.StartAsync(cancellationToken).ConfigureAwait(false);
				await firstStepTaken.Task.WaitAsync(FirstStepTimeout, cancellationToken).ConfigureAwait(false);
			}
			catch (TimeoutException ex)
			{
				throw new TimeoutException($"The arena did not finish its first step in {FirstStepTimeout.TotalSeconds} seconds.", ex);
			}
			finally
			{
				arena.Tick -= OnTick;
			}

			toDispose = null;
			return arena;
		}
		finally
		{
			toDispose?.Dispose();
		}
	}

	public ArenaBuilder With(IRPCClient rpc)
	{
		Rpc = rpc;
		return this;
	}

	public ArenaBuilder With(RoundParametersFactory roundParametersFactory)
	{
		RoundParametersFactory = roundParametersFactory;
		return this;
	}

	public static ArenaBuilder From(WabiSabiConfig cfg) => new() { Config = cfg };

	public static ArenaBuilder From(WabiSabiConfig cfg, Prison prison) => new() { Config = cfg, Prison = prison };

	public static ArenaBuilder From(WabiSabiConfig cfg, IRPCClient mockRpc, Prison prison) => new() { Config = cfg, Rpc = mockRpc, Prison = prison };

	private static RoundParametersFactory CreateRoundParametersFactory(WabiSabiConfig cfg) =>
		WabiSabiFactory.CreateRoundParametersFactory(cfg, Constants.P2trInputVirtualSize + Constants.P2trOutputVirtualSize);
}
