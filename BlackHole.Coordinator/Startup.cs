using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NBitcoin;
using NBitcoin.RPC;
using BlackHole.BitcoinRpc;
using BlackHole.Cache;
using BlackHole.Coordinator.WabiSabi;
using BlackHole.Discoverability;
using BlackHole.Extensions;
using BlackHole.FeeRateEstimation;
using BlackHole.Helpers;
using BlackHole.Logging;
using BlackHole.Models;
using BlackHole.Serialization;
using BlackHole.Tor;
using BlackHole.WabiSabi.Coordinator;
using BlackHole.WabiSabi.Coordinator.DoSPrevention;
using BlackHole.WabiSabi.Coordinator.Rounds;
using BlackHole.WebClients.HttpClients;

[assembly: ApiController]

namespace BlackHole.Coordinator;

public class Startup(IConfiguration configuration)
{
	public IConfiguration Configuration { get; } = configuration;

	// This method gets called by the runtime. Use this method to add services to the container.
	public void ConfigureServices(IServiceCollection services)
	{
		string dataDir = Configuration["datadir"] ?? EnvironmentHelpers.GetDataDir(Path.Combine("BlackHole", "Coordinator"));

		// Set up logger.
		LogLevel logLevel = Enum.TryParse(Configuration["loglevel"], ignoreCase: true, out LogLevel parsedLevel)
			? parsedLevel
			: LogLevel.Info;

		Logger.Configure(Path.Combine(dataDir, "Logs.txt"), logLevel);

		services.AddMemoryCache();

		services.AddMvc(options => {
			options.InputFormatters.Insert(0, new BlackHoleJsonInputFormatter(Decode.CoordinatorMessageFromStreamAsync));
			options.InputFormatters.RemoveType<SystemTextJsonInputFormatter>();
			options.OutputFormatters.Insert(0, new BlackHoleJsonOutputFormatter(Encode.CoordinatorMessage));
			options.OutputFormatters.RemoveType<SystemTextJsonOutputFormatter>();
			options.ModelMetadataDetailsProviders.Add(new SuppressChildValidationMetadataProvider(typeof(Script)));
		})
		.AddControllersAsServices();

		services.AddControllers();

		var configFilePath = Path.Combine(dataDir, "Config.json");
		var config = WabiSabiConfig.TryLoadFile(configFilePath) ??
			throw new InvalidDataException($"Failed to load '{configFilePath}' config.");

		services.AddSingleton(config);

		var torSetting = new TorSettings(dataDir,
			blackHoleInstallationFolderPath: EnvironmentHelpers.GetFullBaseDirectory(),
			true, TorMode.Enabled, 37155, 37156);

		services.AddSingleton(torSetting);

		services.AddSingleton<IdempotencyRequestCache>();
		services.AddSingleton<IRPCClient>(provider =>
		{
			string host;
			if (config.Network == Network.Main)
			{
				host = config.MainNetBitcoinRpcUri;
			}
			else if (config.Network == Bitcoin.Instance.Signet)
			{
				host = config.SignetBitcoinRpcUri;
			}
			else if (config.Network == Network.RegTest)
			{
				host = config.RegTestBitcoinRpcUri;
			}
			else
			{
				throw new NotSupportedException($"Network {config.Network} is not supported");
			}

			RPCClient rpcClient = new(
				authenticationString: config.BitcoinRpcConnectionString,
				hostOrUri: host,
				network: config.Network);

			IMemoryCache memoryCache = provider.GetRequiredService<IMemoryCache>();
			CachedRpcClient cachedRpc = new(rpcClient, memoryCache);
			return cachedRpc;
		});

		var network = config.Network;
		services.AddSingleton(_ => network);

		services.AddSingleton<Prison>(s => s.GetRequiredService<Warden>().Prison);
		services.AddBackgroundService<Warden>(s => new Warden(Path.Combine(dataDir, "Prison.txt")));
		services.AddSingleton<RoundParametersFactory>(s =>
		{
			var config = s.GetRequiredService<WabiSabiConfig>();
			return (feeRate, minInputCountByRound) => RoundParameters.Create(config, feeRate, minInputCountByRound);
		});
		services.AddBackgroundService<Arena>();

		if (config.AnnouncerConfig.IsEnabled)
		{
			services.AddSingleton<AnnouncerConfig>(_ => config.AnnouncerConfig);
			services.AddBackgroundService<CoordinatorAnnouncer>();
		}

		services.AddSingleton<IHttpClientFactory>(s =>
			config.PublishAsOnionService
				? new OnionHttpClientFactory(torSetting.SocksEndpoint.ToUri("socks5"))
				: new HttpClientFactory()
			);

		services.AddSingleton<FeeRateProvider>(s => FeeRateProviders.RpcAsync(s.GetRequiredService<IRPCClient>()));

		services.AddSingleton<IdempotencyRequestCache>();
		services.AddStartupTask<StartupTask>();
		services.AddResponseCompression();
		services.AddRequestTimeouts(options =>
			options.DefaultPolicy =
				new RequestTimeoutPolicy
				{
					Timeout = TimeSpan.FromSeconds(5)
				});

		if (config.PublishAsOnionService)
		{
			services.AddBackgroundService<TorManagerService>();
		}
	}

	[SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "This method gets called by the runtime. Use this method to configure the HTTP request pipeline")]
	public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
	{
		app.UseRouting();
		app.UseResponseCompression();
		app.UseEndpoints(endpoints => endpoints.MapControllers());
		app.UseRequestTimeouts();
	}
}
