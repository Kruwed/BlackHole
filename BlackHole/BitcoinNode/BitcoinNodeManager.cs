using System.Diagnostics;
using System.IO;
using BlackHole.BitcoinRpc;
using BlackHole.BundledApps;

namespace BlackHole.BitcoinNode;

/// <summary>
/// Runs the Bitcoin Core node that is shipped with Black Hole.
/// </summary>
public class BitcoinNodeManager(BitcoinNodeSettings settings, IRPCClient rpcClient, string? bitcoindPath = null)
{
	private static readonly TimeSpan EarlyExitCheck = TimeSpan.FromSeconds(3);

	/// <remarks>Writing the chain state to the disk can take minutes.</remarks>
	private static readonly TimeSpan StopTimeout = TimeSpan.FromMinutes(5);

	private readonly string _bitcoindPath = bitcoindPath ?? BundledAppHelpers.GetBinaryPath(BundledApp.Bitcoind);
	private Process? _process;

	public BitcoinNodeSettings Settings { get; } = settings;

	/// <summary>
	/// Starts the node, unless it is already running (for example it was left running by a previous run of Black Hole).
	/// </summary>
	/// <remarks>The method does not wait until the node is synchronized, that can take days.</remarks>
	public async Task StartAsync(CancellationToken cancellationToken)
	{
		if (await IsRpcRespondingAsync(cancellationToken).ConfigureAwait(false))
		{
			Logger.LogInfo("The Bitcoin node is already running.");
			return;
		}

		if (!File.Exists(_bitcoindPath))
		{
			throw new FileNotFoundException($"The Bitcoin node executable was not found at '{_bitcoindPath}'.");
		}

		Directory.CreateDirectory(Settings.DataDir);

		var startInfo = ProcessStartInfoFactory.Make(_bitcoindPath, Settings.GetArguments());
		var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

		// The node logs into its own debug.log file. Only what it reports on the console is logged here, typically the reason why it cannot start.
		process.OutputDataReceived += (_, e) => LogNodeOutput(e.Data);
		process.ErrorDataReceived += (_, e) => LogNodeOutput(e.Data);
		process.Exited += (_, _) => Logger.LogInfo($"The Bitcoin node exited with code {GetExitCode(process)}.");

		Logger.LogInfo($"Starting the Bitcoin node. Data folder: '{Settings.DataDir}'.");
		process.StartWithExceptionLogging();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		_process = process;

		// A node that cannot start (wrong option, locked or broken data folder, no disk space) exits right away.
		using var earlyExitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		earlyExitCts.CancelAfter(EarlyExitCheck);
		try
		{
			await process.WaitForExitAsync(earlyExitCts.Token).ConfigureAwait(false);
			throw new InvalidOperationException($"The Bitcoin node could not start (exit code {GetExitCode(process)}). See '{Path.Combine(Settings.DataDir, "debug.log")}'.");
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			Logger.LogInfo($"The Bitcoin node is running (process id {process.Id}). Its RPC interface listens on {Settings.RpcUri}.");
		}
	}

	/// <summary>
	/// Asks the node to stop and waits until it has written everything to the disk.
	/// </summary>
	public async Task StopAsync()
	{
		using var cts = new CancellationTokenSource(StopTimeout);

		try
		{
			Logger.LogInfo("Stopping the Bitcoin node.");
			await rpcClient.StopAsync(cts.Token).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			if (_process is null or { HasExited: true })
			{
				return;
			}

			// The RPC interface does not answer, for example because the node is still starting. SIGTERM makes the node shut down properly as well.
			Logger.LogDebug($"The Bitcoin node did not accept the stop request ({ex.Message}). Sending the termination signal.");
			SendTerminationSignal(_process);
		}

		if (_process is not { } process)
		{
			return;
		}

		try
		{
			await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
			Logger.LogInfo("The Bitcoin node is stopped.");
		}
		catch (OperationCanceledException)
		{
			// The node is never killed: it finishes writing its data on its own.
			Logger.LogWarning("The Bitcoin node is still shutting down. It is left to finish on its own.");
		}
		finally
		{
			process.Dispose();
			_process = null;
		}
	}

	private async Task<bool> IsRpcRespondingAsync(CancellationToken cancellationToken)
	{
		if (!File.Exists(Settings.RpcCookieFilePath))
		{
			return false;
		}

		using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		cts.CancelAfter(TimeSpan.FromSeconds(5));
		try
		{
			await rpcClient.GetBlockchainInfoAsync(cts.Token).ConfigureAwait(false);
			return true;
		}
		catch (Exception) when (!cancellationToken.IsCancellationRequested)
		{
			return false;
		}
	}

	private static void SendTerminationSignal(Process process)
	{
		try
		{
			using var kill = Process.Start(ProcessStartInfoFactory.Make("kill", ["-TERM", process.Id.ToString()]));
			kill?.WaitForExit(5000);
		}
		catch (Exception ex)
		{
			Logger.LogDebug($"Could not send the termination signal to the Bitcoin node: {ex.Message}");
		}
	}

	private static void LogNodeOutput(string? line)
	{
		if (!string.IsNullOrWhiteSpace(line))
		{
			Logger.LogWarning($"Bitcoin node: {line}");
		}
	}

	private static string GetExitCode(Process process)
	{
		try
		{
			return process.ExitCode.ToString();
		}
		catch (InvalidOperationException)
		{
			return "unknown";
		}
	}
}
