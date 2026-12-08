using System.Linq;
using System.Collections.Generic;
using BlackHole.WabiSabi.Coordinator.Rounds;
using BlackHole.Coordinator.WabiSabi;

namespace BlackHole.Tests.UnitTests.WabiSabi.Backend.Rounds.Utils;

public static class ArenaExtensions
{
	public static IEnumerable<Round> GetActiveRounds(this Arena arena)
		=> arena.Rounds.Where(x => x.Phase != Phase.Ended);
}
