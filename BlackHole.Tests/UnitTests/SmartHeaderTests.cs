using NBitcoin;
using BlackHole.Blockchain.Blocks;
using BlackHole.Models;
using Xunit;

namespace BlackHole.Tests.UnitTests;

public class SmartHeaderTests
{
	[Fact]
	public void ConstructorTests()
	{
		var blockTime = DateTimeOffset.UtcNow;
		new SmartHeader(uint256.Zero, uint256.One, 0, blockTime);
		new SmartHeader(uint256.Zero, uint256.One, 1, blockTime);
		new SmartHeader(uint256.Zero, uint256.One, 1, blockTime);
	}
}
