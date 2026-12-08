using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;

namespace BlackHole.Helpers;

public static class EnvironmentHelpers
{
	// appName, dataDir
	private static ConcurrentDictionary<string, string> DataDirDict { get; } = new();

	// Do not change the output of this function. Backwards compatibility depends on it.
	public static string GetDataDir(string appName)
	{
		if (DataDirDict.TryGetValue(appName, out string? dataDir))
		{
			return dataDir;
		}

		string directory;

		var home = Environment.GetEnvironmentVariable("HOME");
		if (!string.IsNullOrEmpty(home))
		{
			directory = Path.Combine(home, "." + appName.ToLowerInvariant());
		}
		else
		{
			throw new DirectoryNotFoundException("Could not find suitable datadir.");
		}

		if (Directory.Exists(directory))
		{
			DataDirDict.TryAdd(appName, directory);
			return directory;
		}

		Directory.CreateDirectory(directory);

		DataDirDict.TryAdd(appName, directory);
		return directory;
	}


	// This method removes the path and file extension.
	public static string ExtractFileName(string callerFilePath)
	{
		var lastSeparatorIndex = callerFilePath.LastIndexOf('\\');
		if (lastSeparatorIndex == -1)
		{
			lastSeparatorIndex = callerFilePath.LastIndexOf('/');
		}

		var fileName = callerFilePath;

		if (lastSeparatorIndex != -1)
		{
			lastSeparatorIndex++;
			fileName = callerFilePath[lastSeparatorIndex..]; // From lastSeparatorIndex until the end of the string.
		}

		var fileNameWithoutExtension = fileName.TrimEnd(".cs", StringComparison.InvariantCultureIgnoreCase);
		return fileNameWithoutExtension;
	}

	public static string GetFullBaseDirectory()
	{
		var fullBaseDirectory = Path.GetFullPath(AppContext.BaseDirectory);

		if (!fullBaseDirectory.StartsWith('/'))
		{
			fullBaseDirectory = fullBaseDirectory.Insert(0, "/");
		}

		return fullBaseDirectory;
	}

	public static string GetExecutablePath()
	{
		var fullBaseDir = GetFullBaseDirectory();
		var blackholeFileName = Path.Combine(fullBaseDir, Constants.ExecutableName);
		if (File.Exists(blackholeFileName))
		{
			return blackholeFileName;
		}
		var assemblyName = Assembly.GetEntryAssembly()?.GetName().Name ?? throw new NullReferenceException("Assembly or Assembly's Name was null.");
		return Path.Combine(fullBaseDir, assemblyName);
	}

	public static string GetDefaultBitcoinDataDir()
	{
		var home = Environment.GetEnvironmentVariable("HOME");
		return string.IsNullOrEmpty(home) ? "" : Path.Combine(home, ".bitcoin");
	}
}

public static class PlatformInformation
{
	public static bool IsDebianBasedOS()
	{
		if (!File.Exists("/etc/os-release"))
		{
			return false;
		}

		var osReleaseContent = File.ReadAllText("/etc/os-release");

		// Check for Debian as base
		if (osReleaseContent.Contains("ID_LIKE=debian") ||
			osReleaseContent.Contains("ID=debian"))
		{
			return true;
		}

		// Check for known Debian derivatives
		var debianDerivatives = new[] {"ubuntu", "linuxmint", "elementary", "pop", "zorin"};
		foreach (var derivative in debianDerivatives)
		{
			if (osReleaseContent.Contains($"ID={derivative}") ||
				osReleaseContent.Contains($"ID_LIKE=") && osReleaseContent.Contains(derivative))
			{
				return true;
			}
		}

		return false;
	}

	private static bool TryGetLinuxOSRelease([NotNullWhen(true)] out string? content)
	{
		if (File.Exists("/etc/os-release"))
		{
			try
			{
				content = File.ReadAllText("/etc/os-release");
				return true;
			}
			catch (Exception ex)
			{
				Logger.LogDebug($"Failed to read /etc/os-release for operating system detection: {ex.Message}");
			}
		}

		content = null;
		return false;
	}

	public static bool IsTailsOS() =>
		TryGetLinuxOSRelease(out var osReleaseContent) && (
			osReleaseContent.Contains("ID=tails", StringComparison.OrdinalIgnoreCase) ||
			osReleaseContent.Contains("NAME=\"Tails\"", StringComparison.OrdinalIgnoreCase));

	public static bool IsWhonix() =>
		TryGetLinuxOSRelease(out var osReleaseContent) && (
			osReleaseContent.Contains("ID=whonix", StringComparison.OrdinalIgnoreCase) ||
			osReleaseContent.Contains("NAME=\"Whonix\"", StringComparison.OrdinalIgnoreCase) ||
			osReleaseContent.Contains("ID_LIKE=debian whonix", StringComparison.OrdinalIgnoreCase));
}
