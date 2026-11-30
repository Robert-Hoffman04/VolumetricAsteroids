using VolumetricAsteroids.Core;
using Xunit;

public class ChunkCoordTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(15, 0)]
    [InlineData(16, 1)]
    [InlineData(-1, -1)]
    [InlineData(-16, -1)]
    [InlineData(-17, -2)]
    public void FromCellFloors(int cell, int chunk)
    {
        Assert.Equal(new ChunkCoord(chunk, chunk, chunk), ChunkCoord.FromCell(cell, cell, cell));
    }
}
