using System.Diagnostics;

namespace BlackHole.BundledApps;

/// <summary>
/// Factory for <see cref="ProcessStartInfo"/> with pre-defined properties as needed in Black Hole.
/// </summary>
public class ProcessStartInfoFactory
{
	/// <summary>
	/// Creates new <see cref="ProcessStartInfo"/> instance using ArgumentList for proper escaping.
	/// This is the preferred overload for security-sensitive operations like HWI where user-provided
	/// data may flow into arguments.
	/// </summary>
	/// <param name="processPath">Path to process.</param>
	/// <param name="arguments">Process arguments as separate elements (each will be properly escaped).</param>
	/// <returns><see cref="ProcessStartInfo"/> instance.</returns>
	public static ProcessStartInfo Make(string processPath, IReadOnlyList<string> arguments)
	{
		var p = new ProcessStartInfo
		{
			FileName = processPath,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			WindowStyle = ProcessWindowStyle.Normal
		};

		foreach (var arg in arguments)
		{
			p.ArgumentList.Add(arg);
		}

		return p;
	}
}
