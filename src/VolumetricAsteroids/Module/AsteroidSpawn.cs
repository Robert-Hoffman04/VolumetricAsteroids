using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Where an asteroid appeared, for choosing its shape recipe: the body it orbited then, and the spawn group that made it.
    /// The body is kept with the vessel, so a rock that later drifts into another body's sphere of influence keeps it. Rocks that
    /// were in a save before this mod record the body they orbit when the game first sees them.
    /// </summary>
    public class AsteroidSpawn : VesselModule
    {
        private const string BodyKey = "spawnBody";
        /// <summary>A size class beyond stock's (GiantClasses), given by this mod's spawner; the vessel's stock class is only its prefab.</summary>
        public const string ClassKey = "sizeClass";
        /// <summary>Kopernicus names the vessels of its asteroid groups this way (DiscoverableObjects.LaunchedFromName).</summary>
        private const string GroupPrefix = "AST-";

        private string _body, _class;

        public override Activation GetActivation() => Activation.Always;

        public override bool ShouldBeActive() => vessel != null && vessel.vesselType == VesselType.SpaceObject;

        protected override void OnLoad(ConfigNode node)
        {
            string b = node.GetValue(BodyKey);
            if (!string.IsNullOrEmpty(b)) _body = b;
            string c = node.GetValue(ClassKey);
            if (!string.IsNullOrEmpty(c)) _class = c;
        }

        protected override void OnStart() => Record();

        protected override void OnSave(ConfigNode node)
        {
            Record();
            if (_body != null) node.AddValue(BodyKey, _body);
            if (_class != null) node.AddValue(ClassKey, _class);
        }

        private void Record()
        {
            if (_body == null && vessel != null && vessel.vesselType == VesselType.SpaceObject && vessel.orbit?.referenceBody != null)
                _body = vessel.orbit.referenceBody.bodyName;
        }

        /// <summary>The body the asteroid orbited when it appeared.</summary>
        public string Body { get { Record(); return _body; } }

        /// <summary>The spawn group that made the asteroid, or null when no group did (stock's spawner and contracts).</summary>
        public string Group => GroupOf(vessel);

        public static string GroupOf(Vessel v)
        {
            string from = v?.launchedFrom;
            return from != null && from.StartsWith(GroupPrefix) && from.Length > GroupPrefix.Length ? from.Substring(GroupPrefix.Length) : null;
        }

        /// <summary>The body for a vessel, from its module when it has one.</summary>
        public static string BodyOf(Vessel v)
        {
            if (v == null) return null;
            var m = v.FindVesselModuleImplementing<AsteroidSpawn>();
            return m != null ? m.Body : v.orbit?.referenceBody?.bodyName;
        }

        /// <summary>The giant size class of a vessel (L, M), or null for a stock one. Works for unloaded vessels too.</summary>
        public static string ClassOf(Vessel v)
        {
            if (v == null || v.vesselType != VesselType.SpaceObject) return null;
            var m = v.FindVesselModuleImplementing<AsteroidSpawn>();
            if (m != null && m._class != null) return m._class;
            ConfigNode n = v.protoVessel?.vesselModules?.GetNode(nameof(AsteroidSpawn));
            string c = n?.GetValue(ClassKey);
            return string.IsNullOrEmpty(c) ? null : c;
        }

        /// <summary>For testing: sets the recorded body.</summary>
        public void SetBody(string body) { _body = body; Debug.Log("[VolumetricAsteroids] spawn body of " + vessel?.vesselName + " set to " + body); }
    }
}
