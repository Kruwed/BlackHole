using System.Runtime.CompilerServices;
using BlackHole.Blockchain.Keys;
using BlackHole.Blockchain.TransactionProcessing;

namespace BlackHole.Tests.Helpers;

public static class TransactionProcessorExtensions
{
	private static readonly ConditionalWeakTable<HdPubKey, string> Names = new();

	/// <summary>Takes a key of the wallet that was never handed out before.</summary>
	/// <param name="name">Identifies the key in the test. The wallet knows nothing about it.</param>
	public static HdPubKey NewKey(this TransactionProcessor me, string name)
	{
		var key = me.KeyManager.GetNextCoinJoinKeys(1)[0];
		Names.AddOrUpdate(key, name);
		return key;
	}

	/// <summary>The name the test gave to the key with <see cref="NewKey"/>.</summary>
	public static string? TestName(this HdPubKey key) =>
		Names.TryGetValue(key, out var name) ? name : null;
}
