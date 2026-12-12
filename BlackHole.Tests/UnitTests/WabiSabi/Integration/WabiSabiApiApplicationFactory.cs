using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using NBitcoin;
using BlackHole.BitcoinRpc;
using BlackHole.Crypto.Randomness;
using BlackHole.FeeRateEstimation;
using BlackHole.Tests.Helpers;
using BlackHole.WabiSabi.Client;
using BlackHole.WabiSabi.Models;
using BlackHole.WabiSabi.Models.MultipartyTransaction;
using BlackHole.Services;
using BlackHole.WabiSabi.Client.CoinJoin.Client;
using BlackHole.WabiSabi.Coordinator;
using BlackHole.WabiSabi.Coordinator.DoSPrevention;
using BlackHole.WabiSabi.Coordinator.Rounds;
using BlackHole.Tests.UnitTests.Mocks;
using BlackHole.Coordinator.WabiSabi;
using BlackHole.Extensions;

namespace BlackHole.Tests.UnitTests.WabiSabi.Integration;

public class WabiSabiApiApplicationFactory<TStartup> : WebApplicationFactory<TStartup> where TStartup : class
{
	// There is a deadlock in the current version of the asp.net testing framework
	// https://www.strathweb.com/2021/05/the-curious-case-of-asp-net-core-integration-test-deadlock/
	protected override IHost CreateHost(IHostBuilder builder)
	{
		var host = builder.Build();
		Task.Run(() => host.StartAsync()).GetAwaiter().GetResult();
		return host;
	}

	protected override void ConfigureClient(HttpClient client)
	{
		client.Timeout = TimeSpan.FromMinutes(10);
	}

	protected override IHostBuilder CreateHostBuilder()
	{
		var builder = Host.CreateDefaultBuilder().ConfigureWebHostDefaults(x => x.UseStartup<TStartup>().UseTestServer());
		return builder;
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		// The default content root is a folder named after the test assembly, which does not exist.
		builder.UseContentRoot(AppContext.BaseDirectory);

		// will be called after the `ConfigureServices` from the Startup
		builder.ConfigureTestServices(services =>
		{
			services.AddBackgroundService<Arena>();
			services.AddSingleton(_ => Network.RegTest);
			services.AddSingleton<IRPCClient>(_ => BitcoinFactory.GetMockMinimalRpc());
			services.AddSingleton<Prison>(_ => WabiSabiFactory.CreatePrison());
			services.AddSingleton<WabiSabiConfig>();
			services.AddSingleton<RoundParametersFactory>(s =>
			{
				var config = s.GetRequiredService<WabiSabiConfig>();
				return (feeRate, minInputCountByRound) => RoundParameters.Create(config, feeRate, minInputCountByRound);
			});
			services.AddSingleton(typeof(TimeSpan), _ => TimeSpan.FromSeconds(2));
			services.AddSingleton(s => FeeRateProviders.RpcAsync(s.GetRequiredService<IRPCClient>()));
			services.AddHttpClient();
		});
		builder.ConfigureLogging(o =>
		{
			// The tests run with the settings file of the coordinator, which asks the console for debug messages: dozens of lines for every
			// request, which slow the rounds down. Only rules for the console overrule that file, a general minimum level does not.
			o.SetMinimumLevel(LogLevel.Warning);
			o.AddFilter<ConsoleLoggerProvider>(category: null, LogLevel.Warning);
			o.AddFilter<ConsoleLoggerProvider>("Microsoft", LogLevel.Warning);

			// Suppress warnings about request body size limits - TestServer doesn't support IHttpRequestBodySizeFeature
			o.AddFilter<ConsoleLoggerProvider>("Microsoft.AspNetCore.Mvc.Filters.RequestSizeLimitFilter", LogLevel.None);
			o.AddFilter<ConsoleLoggerProvider>("Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware", LogLevel.None);
		});
	}

	public Task<ArenaClient> CreateArenaClientAsync(HttpClient httpClient) =>
		CreateArenaClientAsync(CreateWabiSabiHttpApiClient(httpClient));

	public async Task<ArenaClient> CreateArenaClientAsync(WabiSabiHttpApiClient wabiSabiHttpApiClient)
	{
		using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));

		RoundState? round;
		do
		{
			var roundStateResponse = await wabiSabiHttpApiClient.GetStatusAsync(RoundStateRequest.Empty, timeout.Token);
			var rounds = roundStateResponse.RoundStates;
			round = rounds.FirstOrDefault(x => x.CoinjoinState is ConstructionState);
			if (round is null)
			{
				await Task.Delay(50, timeout.Token);
			}
		}
		while (round is null);

		var arenaClient = new ArenaClient(
			round.CreateAmountCredentialClient(InsecureRandom.Instance),
			round.CreateVsizeCredentialClient(InsecureRandom.Instance),
			round.CoinjoinState.Parameters.CoordinationIdentifier,
			wabiSabiHttpApiClient);
		return arenaClient;
	}

	public WabiSabiHttpApiClient CreateWabiSabiHttpApiClient(HttpClient httpClient) =>
		new("identity", new MockHttpClientFactory { OnCreateClient = _ => httpClient});
}
