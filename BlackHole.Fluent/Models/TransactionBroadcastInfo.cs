using BlackHole.Fluent.Models.Wallets;

namespace BlackHole.Fluent.Models;

public record TransactionBroadcastInfo(string TransactionId, int InputCount, int OutputCount, Amount? InputAmount, Amount? OutputAmount, Amount? NetworkFee);
