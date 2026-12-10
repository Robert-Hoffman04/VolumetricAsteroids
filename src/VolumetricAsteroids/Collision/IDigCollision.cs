using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>Colliders a surface updates when its field is dug: an asteroid's, or a replaced body's ground. New colliders for the
    /// dug chunks are meshed beside the old ones while the picture is made and swapped in with it.</summary>
    public interface IDigCollision
    {
        AsteroidCollision.Batch Begin(ChangedChunks changed, DensityField field);
        void Work(AsteroidCollision.Batch b);
        void Commit(AsteroidCollision.Batch b);
        void Cancel(AsteroidCollision.Batch b);
        void Refresh(ChangedChunks changed);
    }
}
