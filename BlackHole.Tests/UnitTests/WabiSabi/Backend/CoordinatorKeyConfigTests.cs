using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NBitcoin;
using BlackHole.Tests.Helpers;
using BlackHole.WabiSabi.Coordinator;
using Xunit;

namespace BlackHole.Tests.UnitTests.WabiSabi.Backend;

/// <summary>
/// Tests for the key that the output of the coordinator is paid to, as the config file of the coordinator keeps it.
/// </summary>
public class CoordinatorKeyConfigTests
{
	/// <summary>The key that the first versions had as a default. It comes with the source code of Wasabi Wallet.</summary>
	private const string KeyOfWasabiWalletSource = "xpub6C13JhXzjAhVRgeTcRSWqKEPe1vHi3Tmh2K9PN1cZaZFVjjSaj76y5NNyqYjc2bugj64LVDFYu8NZWtJsXNYKFb9J94nehLAPAKqKiXcebC";

	private const string KeyField = "CoordinatorExtPubKey";

	[Fact]
	public void ThereIsNoKeyByDefault()
	{
		var config = new WabiSabiConfig();

		Assert.Null(config.CoordinatorExtPubKey);
		Assert.Null(config.GetNextCleanCoordinatorScript());
	}

	[Fact]
	public async Task FirstStartWritesDefaultConfigWithoutKeyAsync()
	{
		var workDir = await Common.GetEmptyWorkDirAsync();
		var filePath = Path.Combine(workDir, "Config.json");

		// There is no config file yet, so the default one is written for the operator to start from.
		Assert.Null(WabiSabiConfig.TryLoadFile(filePath));

		var defaultConfig = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(workDir, "Config.Default.json"), TestContext.Current.CancellationToken))!.AsObject();
		Assert.Equal("", defaultConfig[KeyField]!.GetValue<string>());
	}

	[Fact]
	public async Task ConfigWithoutKeyIsSavedAndLoadedAsync()
	{
		var filePath = await WriteConfigAsync(await Common.GetEmptyWorkDirAsync());

		var loaded = WabiSabiConfig.TryLoadFile(filePath);

		Assert.NotNull(loaded);
		Assert.Null(loaded.CoordinatorExtPubKey);
	}

	[Fact]
	public async Task ConfigWithKeyIsSavedAndLoadedAsync()
	{
		var key = WabiSabiFactory.CreateCoordinatorExtPubKey();
		var filePath = await WriteConfigAsync(await Common.GetEmptyWorkDirAsync(), key);

		var loaded = WabiSabiConfig.TryLoadFile(filePath);

		Assert.NotNull(loaded);
		Assert.NotNull(loaded.CoordinatorExtPubKey);
		Assert.Equal(key.ToString(Network.Main), loaded.CoordinatorExtPubKey.ToString(Network.Main));
		Assert.Equal(
			key.Derive(0, false).Derive(1, false).PubKey.GetScriptPubKey(ScriptPubKeyType.TaprootBIP86),
			loaded.GetNextCleanCoordinatorScript());
	}

	[Fact]
	public async Task KeyCanBeNullInTheFileAsync()
	{
		var filePath = await WriteConfigAsync(await Common.GetEmptyWorkDirAsync(), change: json => json[KeyField] = null);

		var loaded = WabiSabiConfig.TryLoadFile(filePath);

		Assert.NotNull(loaded);
		Assert.Null(loaded.CoordinatorExtPubKey);
	}

	[Fact]
	public async Task KeyCanBeLeftOutOfTheFileAsync()
	{
		var filePath = await WriteConfigAsync(await Common.GetEmptyWorkDirAsync(), change: json => json.Remove(KeyField));

		var loaded = WabiSabiConfig.TryLoadFile(filePath);

		Assert.NotNull(loaded);
		Assert.Null(loaded.CoordinatorExtPubKey);
	}

	[Fact]
	public async Task MistypedKeyIsAnErrorAsync()
	{
		// A key that cannot be read must not be taken for no key: the operator would give away what they meant to collect.
		var mistypedKey = WabiSabiFactory.CreateCoordinatorExtPubKey().ToString(Network.Main)[..^1];
		var filePath = await WriteConfigAsync(await Common.GetEmptyWorkDirAsync(), change: json => json[KeyField] = mistypedKey);

		Assert.Null(WabiSabiConfig.TryLoadFile(filePath));
	}

	[Fact]
	public async Task KeyOfWasabiWalletSourceIsIgnoredAsync()
	{
		// This is what a config file made with the first versions looks like when the operator did not change the key.
		var filePath = await WriteConfigAsync(await Common.GetEmptyWorkDirAsync(), change: json => json[KeyField] = KeyOfWasabiWalletSource);

		var loaded = WabiSabiConfig.TryLoadFile(filePath);

		Assert.NotNull(loaded);
		Assert.Null(loaded.CoordinatorExtPubKey);
		Assert.Null(loaded.GetNextCleanCoordinatorScript());
	}

	[Fact]
	public void OnlyTheKeyOfWasabiWalletSourceIsRecognizedAsSuch()
	{
		Assert.True(WabiSabiConfig.IsKeyOfWasabiWalletSource(ExtPubKey.Parse(KeyOfWasabiWalletSource, Network.Main)));
		Assert.False(WabiSabiConfig.IsKeyOfWasabiWalletSource(WabiSabiFactory.CreateCoordinatorExtPubKey()));
	}

	/// <summary>Writes the config file of a coordinator the way the coordinator does, then changes it the way an operator could.</summary>
	private static async Task<string> WriteConfigAsync(string workDir, ExtPubKey? key = null, Action<JsonObject>? change = null)
	{
		var filePath = Path.Combine(workDir, "Config.json");
		new WabiSabiConfig(filePath) { CoordinatorExtPubKey = key }.ToFile();

		if (change is not null)
		{
			var json = JsonNode.Parse(await File.ReadAllTextAsync(filePath, TestContext.Current.CancellationToken))!.AsObject();
			change(json);
			await File.WriteAllTextAsync(filePath, json.ToJsonString(), TestContext.Current.CancellationToken);
		}

		return filePath;
	}
}
