using NBitcoin;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BlackHole.Extensions;
using BlackHole.Helpers;
using BlackHole.Tests.Helpers;
using BlackHole.Wallets;
using Xunit;

namespace BlackHole.Tests.UnitTests;

public class WalletDirectoriesTests
{
	private async Task<string> CleanupWalletDirectoriesAsync(string baseDir)
	{
		var walletsPath = Path.Combine(baseDir, WalletDirectories.WalletsDirName);
		await IoHelpers.TryDeleteDirectoryAsync(walletsPath);

		return walletsPath;
	}

	[Fact]
	public async Task CreatesWalletDirectoriesAsync()
	{
		var baseDir = Common.GetWorkDir();
		string walletsPath = await CleanupWalletDirectoriesAsync(baseDir);

		_ = new WalletDirectories(Network.Main, baseDir);
		Assert.True(Directory.Exists(walletsPath));

		// Testing what happens if the directories are already exist.
		_ = new WalletDirectories(Network.Main, baseDir);
		Assert.True(Directory.Exists(walletsPath));
	}

	[Fact]
	public async Task TestPathsAsync()
	{
		var baseDir = Common.GetWorkDir();
		await CleanupWalletDirectoriesAsync(baseDir);

		var mainWd = new WalletDirectories(Network.Main, baseDir);
		Assert.Equal(Network.Main, mainWd.Network);
		Assert.Equal(Path.Combine(baseDir, "Wallets"), mainWd.WalletsDir);

		var regWd = new WalletDirectories(Network.RegTest, baseDir);
		Assert.Equal(Network.RegTest, regWd.Network);
		Assert.Equal(Path.Combine(baseDir, "Wallets", "RegTest"), regWd.WalletsDir);
	}

	[Fact]
	public async Task ServesWalletFilesAsync()
	{
		var baseDir = Common.GetWorkDir();
		await CleanupWalletDirectoriesAsync(baseDir);

		var walletDirectories = new WalletDirectories(Network.Main, baseDir);
		string walletName = "FooWallet.json";

		string walletPath = walletDirectories.GetWalletFilePaths(walletName);

		Assert.Equal(Path.Combine(walletDirectories.WalletsDir, walletName), walletPath);
	}

	[Fact]
	public async Task EnsuresJsonAsync()
	{
		var baseDir = Common.GetWorkDir();
		await CleanupWalletDirectoriesAsync(baseDir);

		var walletDirectories = new WalletDirectories(Network.Main, baseDir);
		string walletName = "FooWallet";
		string walletFileName = $"{walletName}.json";

		string walletPath = walletDirectories.GetWalletFilePaths(walletName);

		Assert.Equal(Path.Combine(walletDirectories.WalletsDir, walletFileName), walletPath);
	}

	[Fact]
	public async Task EnumerateFilesAsync()
	{
		var baseDir = Common.GetWorkDir();
		await CleanupWalletDirectoriesAsync(baseDir);

		var walletDirectories = new WalletDirectories(Network.Main, baseDir);

		var wallets = new List<string>();
		const int NumberOfWallets = 4;
		for (int i = 0; i < NumberOfWallets; i++)
		{
			var walletFile = Path.Combine(walletDirectories.WalletsDir, $"FooWallet{i}.json");
			var dummyFile = Path.Combine(walletDirectories.WalletsDir, $"FooWallet{i}.dummy");

			await File.Create(walletFile).DisposeAsync();
			await File.Create(dummyFile).DisposeAsync();

			wallets.Add(walletFile);
		}

		Assert.True(wallets.ToHashSet().SetEquals(walletDirectories.EnumerateWalletFiles().Select(x => x.FullName).ToHashSet()));
	}

	[Fact]
	public async Task EnumerateOrdersByAccessAsync()
	{
		var baseDir = Common.GetWorkDir();
		await CleanupWalletDirectoriesAsync(baseDir);

		var walletDirectories = new WalletDirectories(Network.Main, baseDir);

		var walletFile1 = Path.Combine(walletDirectories.WalletsDir, $"FooWallet1.json");
		await File.Create(walletFile1).DisposeAsync();
		File.SetLastAccessTimeUtc(walletFile1, new DateTime(2005, 1, 1, 1, 1, 1, DateTimeKind.Utc));

		var walletFile2 = Path.Combine(walletDirectories.WalletsDir, $"FooWallet2.json");
		await File.Create(walletFile2).DisposeAsync();
		File.SetLastAccessTimeUtc(walletFile2, new DateTime(2000, 1, 1, 1, 1, 1, DateTimeKind.Utc));

		var walletFile3 = Path.Combine(walletDirectories.WalletsDir, $"FooWallet3.json");
		await File.Create(walletFile3).DisposeAsync();
		File.SetLastAccessTimeUtc(walletFile3, new DateTime(2010, 1, 1, 1, 1, 1, DateTimeKind.Utc));

		var orderedWallets = new[] { walletFile3, walletFile1, walletFile2 };

		Assert.Equal(orderedWallets, walletDirectories.EnumerateWalletFiles().Select(x => x.FullName));
	}
}
