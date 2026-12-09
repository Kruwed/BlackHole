using Avalonia.Data.Converters;
using BlackHole.BitcoinRpc;
using BlackHole.Helpers;
using BlackHole.Models;

namespace BlackHole.Fluent.Converters;

public static class StatusConverters
{
	public static readonly IValueConverter TorStatusToString =
		new FuncValueConverter<TorStatus, string>(x => x switch
		{
			TorStatus.Running => "is running",
			TorStatus.NotRunning => "is not running",
			TorStatus.TurnedOff => "is turned off",
			{ } => x.ToString()
		});

	public static readonly IValueConverter FeeRateToString =
		new FuncValueConverter<decimal, string>(x => x == 0 ? "No data" : $"{x:0.##} sat/vB");

	/// <summary>The height of the last block the Bitcoin node has, or what is wrong with the node.</summary>
	public static readonly IValueConverter RpcStatusToBlockHeight =
		new FuncValueConverter<Result<ConnectedRpcStatus, string>, string>(status => status is not null
			? status.Match(s => $"{s.Blocks:N0}", e => e)
			: "No data");
}
