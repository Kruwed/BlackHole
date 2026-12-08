using BlackHole.WabiSabi.Coordinator.Rounds;

namespace BlackHole.WabiSabi.Coordinator.Models;

public record WrongPhaseExceptionData(Phase CurrentPhase) : ExceptionData;
