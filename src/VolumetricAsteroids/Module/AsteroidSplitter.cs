using System;
using System.Globalization;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Handles spawning independent child asteroid vessels when <see cref="RockSplitter"/> detects that digging
    /// has severed an asteroid into two or more disconnected solid components.
    /// </summary>
    public static class AsteroidSplitter
    {
        public static int Splits { get; private set; }

        /// <summary>
        /// Isolates component 0 on the parent asteroid and spawns an independent <see cref="Vessel"/> for each
        /// detached fragment (components 1..N-1), preserving shape, digs, split mass, resource templates, and momentum.
        /// </summary>
        public static void Apply(ModuleVolumetricAsteroid parent, RockSplitResult split, ConfigNode savedShape, double voxelSize, double shapeRadius, string sizeClass)
        {
            if (parent == null || parent.part == null || parent.vessel == null || split == null || split.Components.Count < 2) return;
            if (HighLogic.CurrentGame == null || parent.Field == null || parent.Surface == null) return;

            RockComponent main = split.Components[0];
            // Snapshot edits before modifying the parent
            EditTree baseEdits = parent.Field.Edits;

            // 1. Remove all detached fragments from the parent asteroid
            IDigShape parentMask = split.MaskKeeping(main.Label);
            if (parent.Field.CanDig(parentMask)) parent.Surface.Dig(parentMask);

            var info = parent.part.FindModuleImplementing<ModuleSpaceObjectInfo>();
            var astMod = parent.part.FindModuleImplementing<ModuleAsteroid>();
            var cometMod = astMod == null ? parent.part.FindModuleImplementing<ModuleComet>() : null;
            bool isComet = cometMod != null;
            int seed = astMod != null ? astMod.seed : (cometMod != null ? cometMod.seed : 0);
            double totalMass = info != null ? info.currentMassVal : parent.part.mass;
            double totalThreshold = info != null ? info.massThresholdVal : totalMass * 0.2;

            DigFolder folder = DigFolder.Of(KSPUtil.ApplicationRootPath + "saves", HighLogic.SaveFolder);
            var packer = new DigPacker(parent.Field.Shape, parent.Field.VoxelSize);

            // 2. Spawn each detached fragment as a new PotatoRoid vessel
            for (int i = 1; i < split.Components.Count; i++)
            {
                RockComponent comp = split.Components[i];
                try
                {
                    // Build the fragment's isolated EditTree and save its .vad file
                    var childField = new DensityField(parent.Field.Shape, parent.Field.VoxelSize) { Edits = baseEdits };
                    IDigShape childMask = split.MaskKeeping(comp.Label);
                    if (childField.CanDig(childMask)) childField.Dig(childMask);

                    string digFile = null;
                    if (folder != null)
                    {
                        DigBytes bytes = packer.Pack(childField.Edits);
                        if (bytes != null)
                        {
                            uint fid = ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState);
                            digFile = DigFolder.NameOf(fid, bytes);
                            folder.Write(digFile, bytes);
                        }
                    }

                    uint partId = ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState);
                    ConfigNode partNode = ProtoVessel.CreatePartNode(isComet ? "PotatoComet" : "PotatoRoid", partId);

                    ConfigNode mAst = partNode.AddNode("MODULE");
                    mAst.AddValue("name", isComet ? "ModuleComet" : "ModuleAsteroid");
                    mAst.AddValue("isEnabled", "True");
                    mAst.AddValue("seed", seed);
                    mAst.AddValue("currentState", 1);

                    ConfigNode mInfo = partNode.AddNode("MODULE");
                    mInfo.AddValue("name", isComet ? "ModuleCometInfo" : "ModuleAsteroidInfo");
                    mInfo.AddValue("isEnabled", "True");
                    mInfo.AddValue("currentMassVal", (totalMass * comp.Share).ToString("G17", CultureInfo.InvariantCulture));
                    mInfo.AddValue("massThresholdVal", (totalThreshold * comp.Share).ToString("G17", CultureInfo.InvariantCulture));

                    ConfigNode mVol = partNode.AddNode("MODULE");
                    mVol.AddValue("name", nameof(ModuleVolumetricAsteroid));
                    mVol.AddValue("isEnabled", "True");
                    mVol.AddValue("startMass", "done");
                    if (savedShape != null) mVol.AddNode(savedShape.CreateCopy());
                    if (voxelSize > 0) mVol.AddValue("voxelSize", voxelSize.ToString("G17", CultureInfo.InvariantCulture));
                    if (shapeRadius > 0) mVol.AddValue("shapeRadius", shapeRadius.ToString("G17", CultureInfo.InvariantCulture));
                    if (digFile != null) mVol.AddValue(ModuleVolumetricAsteroid.DigsKey, digFile);
                    if (parent.Template != null && parent.Template.Primary != null && !string.IsNullOrEmpty(parent.Template.Primary.Name))
                        mVol.AddValue("resourceTemplate", parent.Template.Primary.Name);
                    if (parent.Template != null && parent.Template.Secondary != null && !string.IsNullOrEmpty(parent.Template.Secondary.Name))
                    {
                        mVol.AddValue("veinTemplate", parent.Template.Secondary.Name);
                        mVol.AddValue("veinFraction", parent.Template.Fraction.ToString("G17", CultureInfo.InvariantCulture));
                    }

                    // Position & gentle outward separation velocity in world space
                    Orbit srcOrb = parent.vessel.orbit;
                    CelestialBody body = srcOrb.referenceBody;
                    double ut = Planetarium.GetUniversalTime();
                    Vector3d rOrb = srcOrb.getRelativePositionAtUT(ut);
                    Vector3d vOrb = srcOrb.getOrbitalVelocityAtUT(ut);
                    Vector3 localSep = AsteroidCollision.V(comp.Centroid - main.Centroid);
                    Vector3 worldSep = localSep.sqrMagnitude > 1e-4f ? parent.part.transform.TransformDirection(localSep.normalized) : parent.part.transform.right;
                    // Orbit frame uses (x, z, y) swap relative to world space
                    Vector3d sepVel = new Vector3d(worldSep.x, worldSep.z, worldSep.y) * 0.25;
                    var childOrbit = new Orbit();
                    childOrbit.UpdateFromStateVectors(rOrb, vOrb + sepVel, body, ut);

                    double life = KSPUtil.dateTimeFormatter.Day * 30.0;
                    ConfigNode discovery = ProtoVessel.CreateDiscoveryNode(DiscoveryLevels.Owned, UntrackedObjectClass.C, life, life);
                    string fragName = parent.vessel.vesselName + " Fragment " + (char)('A' + Math.Min(25, i - 1));
                    ConfigNode vNode = ProtoVessel.CreateVesselNode(fragName, VesselType.SpaceObject, childOrbit, 0, new[] { partNode }, new ConfigNode("ACTIONGROUPS"), discovery);
                    if (!string.IsNullOrEmpty(sizeClass))
                    {
                        ConfigNode mods = vNode.GetNode("VESSELMODULES") ?? vNode.AddNode("VESSELMODULES");
                        ConfigNode spawn = mods.AddNode(nameof(AsteroidSpawn));
                        spawn.AddValue(AsteroidSpawn.ClassKey, sizeClass);
                    }
                    HighLogic.CurrentGame.AddVessel(vNode);
                    Splits++;
                    Debug.Log("[VolumetricAsteroids] split " + parent.vessel.vesselName + " -> spawned " + fragName + " (share " + (comp.Share * 100).ToString("F1") + "%)");
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }
    }
}
