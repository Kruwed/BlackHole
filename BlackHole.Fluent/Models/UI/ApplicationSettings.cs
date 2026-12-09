using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using NBitcoin;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading.Tasks;
using BlackHole.Client.Configuration;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Helpers;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Helpers;
using BlackHole.Logging;
using BlackHole.Services;
using Unit = System.Reactive.Unit;
using BlackHole.Fluent.Configuration;

namespace BlackHole.Fluent.Models.UI;

[AppLifetime]
public partial class ApplicationSettings : ReactiveObject
{
	private const int ThrottleTime = 500;

	private readonly IServices _services;
	private readonly Subject<bool> _isRestartNeeded = new();
	private readonly string _persistentConfigFilePath;
	private readonly PersistentConfig _startupConfig;
	private readonly Config _config;
	private readonly UiConfig _uiConfig;

	// Advanced

	// Bitcoin
	[AutoNotify] private Network _network;

	[AutoNotify] private string _bitcoinRpcUri;
	[AutoNotify] private bool _runBitcoinNode;
	[AutoNotify] private string _bitcoinNodeDataDir;
	[AutoNotify] private string _bitcoinRpcCredentialString;

	// Coordinator
	[AutoNotify] private string _coordinatorUri;
	[AutoNotify] private string _maxCoinJoinMiningFeeRate;
	[AutoNotify] private string _dustForfeitLimit;
	[AutoNotify] private string _absoluteMinInputCount;

	// General
	[AutoNotify] private TorMode _useTor;
	[AutoNotify] private bool _terminateTorOnExit;

	[AutoNotify] private bool _oobe;
	[AutoNotify] private WindowState _windowState;

	// Non-persistent

	public ApplicationSettings(IServices services, PersistentConfig persistentConfig, Config config, UiConfig uiConfig)
	{
		_services = services;
		_persistentConfigFilePath = services.PersistentConfigFilePath;
		_startupConfig = persistentConfig;

		_config = config;
		_uiConfig = uiConfig;

		// Connections
		_useTor = Config.ObjectToTorMode(persistentConfig.UseTor);

		// Bitcoin
		_network = persistentConfig.Network;
		_bitcoinRpcUri = persistentConfig.BitcoinRpcUri;
		_runBitcoinNode = persistentConfig.RunBitcoinNode;
		_bitcoinNodeDataDir = persistentConfig.BitcoinNodeDataDir;
		_bitcoinRpcCredentialString = persistentConfig.BitcoinRpcCredentialString;

		// Coordinator
		_coordinatorUri = persistentConfig.CoordinatorUri;

		_maxCoinJoinMiningFeeRate = persistentConfig.MaxCoinJoinMiningFeeRate.ToString(CultureInfo.InvariantCulture);
		_dustForfeitLimit = persistentConfig.DustForfeitLimit.ToString("0.00000000", CultureInfo.InvariantCulture);
		_absoluteMinInputCount = persistentConfig.AbsoluteMinInputCount.ToString(CultureInfo.InvariantCulture);

		// General
		_terminateTorOnExit = persistentConfig.TerminateTorOnExit;

		_oobe = uiConfig.Oobe;

		_windowState = Enum.Parse<WindowState>(uiConfig.WindowState);
		SetupObservables();
	}

	private void SetupObservables()
	{
		// Save on change
		var configSaveTrigger1 =
			this.WhenAnyValue(
					x => x.Network,
					x => x.BitcoinRpcCredentialString,
					x => x.BitcoinRpcUri,
					x => x.UseTor,
					x => x.TerminateTorOnExit,
					x => x.RunBitcoinNode,
					x => x.BitcoinNodeDataDir,
					(_, _, _, _, _, _, _) => Unit.Default)
				.Skip(1);
		var configSaveTrigger2 =
			this.WhenAnyValue(
					x => x.MaxCoinJoinMiningFeeRate,
					x => x.AbsoluteMinInputCount,
					x => x.CoordinatorUri,
					x => x.DustForfeitLimit,
					(_, _, _, _) => Unit.Default)
				.Skip(1);

		Observable
			.Merge(configSaveTrigger1, configSaveTrigger2)
			.ObserveOn(RxApp.MainThreadScheduler)
			.Throttle(TimeSpan.FromMilliseconds(ThrottleTime))
			.Do(_ => Save())
			.Subscribe();


		// Save UiConfig on change
		this.WhenAnyValue(
				x => x.Oobe,
				x => x.WindowState,
				(_, _) => Unit.Default)
			.Skip(1)
			.Throttle(TimeSpan.FromMilliseconds(ThrottleTime))
			.Do(_ => ApplyUiConfigChanges())
			.Subscribe();


	}

	public bool IsOverridden => _config.IsOverridden;

	public IObservable<bool> IsRestartNeeded => _isRestartNeeded;

	/// <remarks>
	/// Only the network and the Tor settings need a restart. Everything else is applied to the running application.
	/// </remarks>
	public bool CheckIfRestartIsNeeded(PersistentConfig config)
	{
		return _startupConfig.Network != config.Network
			|| _startupConfig.UseTor != config.UseTor
			|| _startupConfig.TerminateTorOnExit != config.TerminateTorOnExit;
	}

	private async Task ApplyToRunningApplicationAsync(PersistentConfig config)
	{
		try
		{
			await Task.Run(() => _services.ApplyConfigAsync(config));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
			NotificationHelpers.ShowError("Settings", ex.Message);
		}
	}

	private void Save()
	{
		RxApp.MainThreadScheduler.Schedule(
			() =>
			{
				try
				{
					var currentConfig = PersistentConfigManager.LoadFile(_persistentConfigFilePath);
					var newConfig = ApplyChanges(currentConfig);
					PersistentConfigManager.ToFile(_persistentConfigFilePath, newConfig);
					PersistentConfigManager.UpdateNetwork(_persistentConfigFilePath, newConfig.Network);

					_isRestartNeeded.OnNext(CheckIfRestartIsNeeded(newConfig));
					_ = ApplyToRunningApplicationAsync(newConfig);
				}
				catch (Exception ex)
				{
					Logger.LogDebug(ex);
				}
			});
	}

	private PersistentConfig ApplyChanges(PersistentConfig config)
	{
		PersistentConfig result = config;

		// Advanced

		// Bitcoin
		if (string.IsNullOrWhiteSpace(BitcoinRpcUri))
		{
			result = result with { BitcoinRpcUri = "", BitcoinRpcCredentialString = BitcoinRpcCredentialString };
		}
		else if (Uri.TryCreate(BitcoinRpcUri, UriKind.Absolute, out var uri))
		{
			result = result with { BitcoinRpcUri = uri.ToString(), BitcoinRpcCredentialString = BitcoinRpcCredentialString };
		}

		result = result with { RunBitcoinNode = RunBitcoinNode, BitcoinNodeDataDir = BitcoinNodeDataDir.Trim() };

		result = result with { CoordinatorUri = CoordinatorUri };

		result = result with
		{
			Network = Network,
			MaxCoinJoinMiningFeeRate = decimal.TryParse(MaxCoinJoinMiningFeeRate, out var maxCoinjoinMiningFeeRate) ?
				maxCoinjoinMiningFeeRate :
				Constants.DefaultMaxCoinJoinMiningFeeRate,
			DustForfeitLimit = decimal.TryParse(DustForfeitLimit.Replace(" ", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var dustForfeitLimit) ?
				Math.Clamp(dustForfeitLimit, Constants.MinDustForfeitLimit, Constants.MaxDustForfeitLimit) :
				Constants.DefaultDustForfeitLimit,
			AbsoluteMinInputCount = int.TryParse(AbsoluteMinInputCount, out var absoluteMinInputCount) ?
				absoluteMinInputCount :
				Constants.DefaultAbsoluteMinInputCount,
		};

		// General
		result = result with
		{
			UseTor = UseTor.ToString(),
			TerminateTorOnExit = TerminateTorOnExit,
		};

		return result;
	}

	private void ApplyUiConfigChanges()
	{
		_uiConfig.Oobe = Oobe;
		_uiConfig.WindowState = WindowState.ToString();
	}
}
