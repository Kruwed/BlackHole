using System.IO;
using System.Runtime.CompilerServices;
using BlackHole.Logging;
using BlackHole.Tests.Helpers;

namespace BlackHole.Tests;

public static class ModuleInitializer
{
	[ModuleInitializer]
	internal static void Initialize()
	{
		Logger.Configure(Path.Combine(Common.DataDir, "Logs.txt"), LogLevel.Info, [LogMode.Debug, LogMode.File]);
	}
}
