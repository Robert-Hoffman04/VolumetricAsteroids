using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>Integer position of a voxel chunk in asteroid-local space.</summary>
    public readonly struct ChunkCoord : IEquatable<ChunkCoord>
    {
        /// <summary>Voxel cells along each edge of a chunk.</summary>
        public const int Size = 16;

        public readonly int X, Y, Z;

        public ChunkCoord(int x, int y, int z) { X = x; Y = y; Z = z; }

        /// <summary>Chunk containing a voxel cell; floors correctly for negative cells.</summary>
        public static ChunkCoord FromCell(int x, int y, int z) => new ChunkCoord(x >> 4, y >> 4, z >> 4);

        public bool Equals(ChunkCoord o) => X == o.X && Y == o.Y && Z == o.Z;
        public override bool Equals(object obj) => obj is ChunkCoord c && Equals(c);
        public override int GetHashCode() => unchecked((X * 73856093) ^ (Y * 19349663) ^ (Z * 83492791));
    }
}
