using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// "boundsperf folder file": loads a save (a copy: it is never saved), waits for every loaded volumetric rock, then for each
    /// one prints a hash of its undug densities (bit-exact, on a fixed set of chunks) and times the Core's work on a copy of its
    /// field: MayHaveSurface over a box, LOD selection and meshing, and digs. Compare runs of two builds by the NOTE lines.
    /// </summary>
    public sealed class BoundsPerf : DevTest
    {
        public string Folder, File;
        private bool _done;
        protected override bool Complete => _done;

        protected override IEnumerator Run()
        {
            if (Folder == "spawn")
            {
                // no save: a probe in a new sandbox, and stock rocks of classes C and E spawned near it
                yield return EnterFlight("probe", () => new[] { ProtoVessel.CreatePartNode("probeCoreCube", NewPartId()) });
                SpawnAsteroid("perf C", UntrackedObjectClass.C, 20012, 300);
                SpawnAsteroid("perf E", UntrackedObjectClass.E, 20014, 600);
                yield return Until(() => FlightGlobals.VesselsLoaded.Count(v => v.FindPartModuleImplementing<ModuleVolumetricAsteroid>() != null) >= 2, 120, "both rocks loaded");
            }
            else
            {
                yield return new WaitForSecondsRealtime(5);
                Game g = GamePersistence.LoadGame(File, Folder, true, false);
                if (!Check(g != null && g.flightState != null, "save " + Folder + "/" + File + " loads")) yield break;
                HighLogic.CurrentGame = g; HighLogic.SaveFolder = Folder;
                FlightDriver.StartAndFocusVessel(g, g.flightState.activeVesselIdx);
                yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null, 240, "flight");
            }
            ModuleVolumetricAsteroid[] rocks = null;
            yield return Until(() =>
            {
                rocks = FlightGlobals.VesselsLoaded.Where(v => v != null).Select(v => v.FindPartModuleImplementing<ModuleVolumetricAsteroid>()).Where(x => x != null).ToArray();
                return rocks.Length > 0 && rocks.All(x => x.Shown || x.HasFailed);
            }, 300, "every loaded rock shown");
            yield return new WaitForSecondsRealtime(3);
            foreach (ModuleVolumetricAsteroid m in rocks)
            {
                if (!Check(m.Shown && m.Field != null, m.vessel.vesselName + " shown")) continue;
                DensityField live = m.Field;
                Trace("NOTE rock " + m.vessel.vesselName + " recipe " + m.RecipeName + " extent " + S(m.Extent) + " voxel " + S(live.VoxelSize) + " edited chunks " + live.EditedChunkCount);
                Trace("NOTE " + m.vessel.vesselName + " undug density hash " + Hash(live, m.Extent));
                for (int run = 0; run < 3; run++) { Trace("NOTE " + m.vessel.vesselName + " run " + run + ": " + Time(live, m.Extent)); yield return null; }
            }
            _done = true;
        }

        // densities of the undug rock at every sample of 17^3 grids on chunks along fixed directions
        private static string Hash(DensityField f, double extent)
        {
            var block = new SampleBlock(); var d = new double[17 * 17 * 17];
            ulong h = 14695981039346656037; int chunks = 0;
            for (int i = 0; i < 48; i++)
            {
                double z = 1 - (i + 0.5) / 24, rr = Math.Sqrt(1 - z * z), a = i * 2.399963229728653;
                var dir = new Double3(rr * Math.Cos(a), rr * Math.Sin(a), z);
                for (double r = 0; r <= extent + f.ChunkSize; r += f.ChunkSize * 2)
                {
                    ChunkCoord c = f.ChunkAt(dir * r);
                    f.SampleLevel(0, c.X * 16, c.Y * 16, c.Z * 16, 17, false, block, d);
                    foreach (double v in d) h = unchecked((h ^ (ulong)BitConverter.DoubleToInt64Bits(v)) * 1099511628211);
                    chunks++;
                }
            }
            return h + " over " + chunks + " chunks";
        }

        private static string Time(DensityField live, double extent)
        {
            var f = new DensityField(live.Shape, live.VoxelSize) { Edits = live.Edits };
            int gc0 = GC.CollectionCount(0);
            var sw = Stopwatch.StartNew();
            int level = 0;
            while ((int)Math.Ceiling(extent / (f.ChunkSize * (1 << level))) + 1 > 24) level++;
            int may = 0, all = 0;
            for (int l = level; l <= level + 2; l++)
            {
                double size = f.ChunkSize * (1 << l); int n = (int)Math.Ceiling(extent / size) + 1;
                for (int z = -n; z < n; z++) for (int y = -n; y < n; y++) for (int x = -n; x < n; x++) { all++; if (f.MayHaveSurface(l, new ChunkCoord(x, y, z))) may++; }
            }
            double tMay = sw.Elapsed.TotalMilliseconds;
            var eyes = new[] { new Double3(extent * 1.3, extent * 0.2, 0), new Double3(-extent * 0.2, -extent * 1.5, extent * 0.3) };
            sw.Reset(); sw.Start();
            var keys = new LodTree(f, extent, 3, eyes).Select();
            double tSel = sw.Elapsed.TotalMilliseconds;
            var mesher = new LodMesher(); var surf = new LodSurface { Field = f, OriginStep = 0, LowestRadius = extent * 0.5, HighestRadius = extent };
            sw.Reset(); sw.Start();
            int meshes = 0, tris = 0;
            foreach (LodKey k in keys) { LodMesh mesh = mesher.Build(surf, k); if (mesh != null) { meshes++; tris += mesh.Triangles.Length / 3; } }
            double tMesh = sw.Elapsed.TotalMilliseconds;
            int gcMesh = GC.CollectionCount(0) - gc0;
            sw.Reset(); sw.Start();
            for (int i = 0; i < 20; i++)
            {
                double z = 1 - (i + 0.5) / 10, rr = Math.Sqrt(1 - z * z), a = i * 2.399963229728653;
                var dir = new Double3(rr * Math.Cos(a), rr * Math.Sin(a), z);
                double r = extent;
                while (r > 0 && f.Evaluate(dir * r) < 0) r -= live.VoxelSize;
                f.Dig(new DigCapsule(dir * (r + 1), dir * (r - Math.Min(6, extent * 0.3)), Math.Min(2, extent * 0.1)));
            }
            double tDig = sw.Elapsed.TotalMilliseconds;
            return FormattableString.Invariant($"MayHaveSurface levels {level}-{level + 2}: {may}/{all} true {tMay:F1} ms | select {keys.Count} keys {tSel:F1} ms | mesh {meshes} meshes {tris} tris {tMesh:F0} ms | 20 digs {tDig:F0} ms, edited {f.EditedChunkCount} | gen0 GCs {GC.CollectionCount(0) - gc0} (mesh {gcMesh})");
        }
    }
}
