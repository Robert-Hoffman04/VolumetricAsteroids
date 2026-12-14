using System.Collections;

namespace VolumetricAsteroidsDev
{
    /// <summary>Only the last part of planetjump: the craft of saves/va-user afloat in its bore. Word: planetsea.</summary>
    public class PlanetSeaTest : PlanetJumpTest
    {
        protected override IEnumerator Jump() { yield return UserSea(); }
    }
}
