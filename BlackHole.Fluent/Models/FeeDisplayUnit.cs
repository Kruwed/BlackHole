using BlackHole.Models;

namespace BlackHole.Fluent.Models;

public enum FeeDisplayUnit
{
	BTC,

	[FriendlyName("sats")]
	Satoshis,
}
