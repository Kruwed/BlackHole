using BlackHole.WabiSabi.Coordinator.Models;

namespace BlackHole.WabiSabi.Models;

public record Error(
	string Type,
	string ErrorCode,
	string Description,
	ExceptionData ExceptionData
);
