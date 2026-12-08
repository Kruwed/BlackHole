using BlackHole.JsonConverters;

namespace BlackHole.WabiSabi.Client.Banning;

public record PrisonedCoinRecord
{
	public PrisonedCoinRecord(OutPoint outpoint, DateTimeOffset bannedUntil)
	{
		Outpoint = outpoint;
		BannedUntil = bannedUntil;
	}

	public OutPoint Outpoint { get; set; }

	public DateTimeOffset BannedUntil { get; set; }
}
