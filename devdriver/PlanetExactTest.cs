using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// Test oracle only: runs a PQS's own mod stack for one direction as it builds a quad's vertex (height mods, then vertex
    /// mods), with every mod told its quad is being built. Main thread only; never used by the plugin.
    /// </summary>
    public sealed class VertexStack
    {
        private static readonly System.Reflection.MethodInfo MapCoords = typeof(PQS).GetMethod("BuildVertexMapCoords", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private static readonly System.Reflection.FieldInfo Override = typeof(PQSMod).GetField("overrideQuadBuildCheck", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private readonly PQS _pqs;
        private readonly PQSMod[] _mods;
        private readonly Action<PQS.VertexBuildData> _coords;
        private readonly PQS.VertexBuildData _data = new PQS.VertexBuildData();

        public VertexStack(PQS pqs)
        {
            _pqs = pqs;
            _mods = PlanetStack.Mods(pqs);
            _coords = (Action<PQS.VertexBuildData>)Delegate.CreateDelegate(typeof(Action<PQS.VertexBuildData>), pqs, MapCoords);
        }

        public List<string> Steps;
        public double Sample(Double3 d, float[] into)
        {
            PQS.VertexBuildData v = _data;
            v.Reset();
            v.directionFromCenter = new Vector3d(d.X, d.Y, d.Z).normalized;
            v.vertHeight = _pqs.radius;
            v.vertColor = Color.white;
            v.u = v.v = v.u2 = v.v2 = v.u3 = v.v3 = v.u4 = v.v4 = 0;
            v.allowScatter = false;
            if (_pqs.reqVertexMapCoods) _coords(v);
            foreach (PQSMod m in _mods) Override.SetValue(m, true);
            // decals check no override flag: as while their quad is built (in range, building heights), with the per-vertex
            // inclusion test PQS uses when it builds maps
            bool maps = _pqs.isBuildingMaps;
            _pqs.isBuildingMaps = true;
            foreach (PQSMod m in _mods)
                if (m is PQSMod_MapDecal || m is PQSMod_MapDecalTangent)
                {
                    m.GetType().GetField("quadActive", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(m, true);
                    m.GetType().GetField("buildHeight", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(m, true);
                }
            try
            {
                for (int i = 0; i < _mods.Length; i++) _mods[i].OnVertexBuildHeight(v);
                if (Steps != null) Steps.Add("start " + v.vertColor);
                for (int i = 0; i < _mods.Length; i++) { _mods[i].OnVertexBuild(v); if (Steps != null && PlanetStack.Paint(_mods[i].GetType())) Steps.Add(_mods[i].GetType().Name + " " + v.vertColor.ToString("G6")); }
            }
            finally { foreach (PQSMod m in _mods) Override.SetValue(m, false); _pqs.isBuildingMaps = maps; }
            Color c = v.vertColor;
            into[0] = c.r; into[1] = c.g; into[2] = c.b; into[3] = c.a;
            into[4] = (float)v.u3; into[5] = (float)v.v3; into[6] = (float)v.u4; into[7] = (float)v.v4;
            return v.vertHeight;
        }
    }

    /// <summary>Milestone 3 exactness: our ported terrain against PQS's own vertex for the same direction, per body.</summary>
    public class PlanetExactTest : DevTest
    {
        public string[] Only = new string[0];
        private bool _done;
        protected override bool Complete => _done;

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(3);
            var bodies = Planets.Survey().Where(v => v.Value == null).Select(v => v.Key).Where(b => Only.Length == 0 || Only.Contains(b.bodyName)).ToList();
            int ported = 0;
            foreach (CelestialBody b in bodies)
            {
                yield return null;
                PqsStack stack = null; string why = null;
                var w = System.Diagnostics.Stopwatch.StartNew();
                try { stack = PlanetPort.Port(b.pqsController, out why); }
                catch (Exception e) { why = "port threw " + e; }
                if (stack == null) { Trace("EXEMPT " + b.bodyName + ": " + why); continue; }
                ported++;
                Trace(b.bodyName + ": ported " + stack.Mods.Count + " mods in " + S(Math.Round(w.Elapsed.TotalMilliseconds)) + " ms: " + string.Join(", ", stack.Mods.Select(m => m.Name).ToArray()));
                Compare(b, stack);
                PlanetPort.Forget();
            }
            Trace("ported " + ported + " of " + bodies.Count + " replaced bodies");
            _done = true;
        }

        private static double Gauss(System.Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

        private void Compare(CelestialBody b, PqsStack stack)
        {
            PQS pqs = b.pqsController;
            var oracle = new VertexStack(pqs);
            var rng = new System.Random(b.bodyName.GetHashCode());
            float[] a = new float[PqsStack.Channels], o = new float[PqsStack.Channels];
            // "near the vessel": the launch pad on Kerbin, else a spot 25 degrees off the sub-solar point (where the planets test lands)
            Vector3d spot;
            if (b.bodyName == "Kerbin") spot = b.GetRelSurfaceNVector(-0.0972, -74.5577);
            else { Vector3d sun = (FlattenSun(b)); spot = sun; }
            Vector3 lp = pqs.transform.InverseTransformDirection(new Vector3((float)spot.x, (float)spot.y, (float)spot.z));
            Double3 here = new Double3(lp.x, lp.y, lp.z).Normalized;
            Double3 e1 = Double3.Cross(here, new Double3(0.6, 0.8, 0)).Normalized, e2 = Double3.Cross(here, e1), f1x = e1, f2x = e2;
            foreach (var (label, n, span) in new[] { ("random", 10000, -1.0), ("near", 2000, 2000.0) })
            {
                int heightOnlyDiff = 0;
                double hw = 0, cw = 0, uvw = 0, sum = 0; Double3 worstDir = default, worstC = default; int bad = 0; float[] ca = null, co = null;
                for (int i = 0; i < n; i++)
                {
                    Double3 d = span < 0 ? new Double3(Gauss(rng), Gauss(rng), Gauss(rng)).Normalized
                        : (here + e1 * ((rng.NextDouble() * 2 - 1) * span / b.Radius) + e2 * ((rng.NextDouble() * 2 - 1) * span / b.Radius)).Normalized;
                    double ho = oracle.Sample(d, o), ha = stack.Sample(d, a);
                    if (stack.Height(d) != ha) heightOnlyDiff++;
                    double e = Math.Abs(ho - ha);
                    if (e > hw) { hw = e; worstDir = d; }
                    if (e > 0.001) bad++;
                    sum += e;
                    for (int k = 0; k < 4; k++) if (Math.Abs(a[k] - o[k]) > cw) { cw = Math.Abs(a[k] - o[k]); worstC = d; ca = (float[])a.Clone(); co = (float[])o.Clone(); }
                    for (int k = 4; k < 8; k++) uvw = Math.Max(uvw, Math.Abs(a[k] - o[k]));
                }
                Trace(b.bodyName + " " + label + " (" + n + "): height max " + S(hw.ToString("G3")) + " m mean " + S((sum / n).ToString("G3")) + " m, " + bad + " over 1 mm; colour max "
                    + S(cw.ToString("G3")) + ", uv3/uv4 max " + S(uvw.ToString("G3")) + (hw > 0.001 ? " worst at " + worstDir.X.ToString("R") + "," + worstDir.Y.ToString("R") + "," + worstDir.Z.ToString("R") : ""));
                if (cw > 1e-5)
                {
                    oracle.Steps = new List<string>(); oracle.Sample(worstC, o);
                    Trace("  PQS steps: " + string.Join(" | ", oracle.Steps.ToArray())); oracle.Steps = null;
                    var lcm = b.pqsController.GetComponentsInChildren<PQSLandControl>(true).FirstOrDefault();
                    if (lcm != null) Trace("  PQS land deltas: " + string.Join(" ", lcm.landClasses.Select(c => c.landClassName + "=" + c.delta.ToString("G6") + "(a" + c.altDelta.ToString("G4") + ",la" + c.latDelta.ToString("G4") + ",lo" + c.lonDelta.ToString("G4") + ",nb" + c.noiseBlend + ",cb" + c.coverageBlend + ")").ToArray()));
                    Trace("  our steps: " + string.Join(" | ", stack.PaintSteps(worstC).ToArray()));
                }
                if (cw > 1e-5) Trace("  worst colour at " + worstC.X.ToString("R") + "," + worstC.Y.ToString("R") + "," + worstC.Z.ToString("R") + " ours " + string.Join(" ", ca.Take(4).Select(x => x.ToString("G6")).ToArray()) + " PQS " + string.Join(" ", co.Take(4).Select(x => x.ToString("G6")).ToArray())
                    + " decal angles " + string.Join(" ", PlanetStack.Mods(b.pqsController).Where(m => m is PQSMod_MapDecal || m is PQSMod_MapDecalTangent).Select(m => { var p = (Vector3d)m.GetType().GetField("posNorm", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(m); return (Math.Acos(Math.Min(1, worstC.X * p.x + worstC.Y * p.y + worstC.Z * p.z)) * 180 / Math.PI).ToString("F3") + "/" + ((double)m.GetType().GetField("inclusionAngle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(m) * 180 / Math.PI).ToString("F3"); }).ToArray()));
                Check(hw <= 0.001, b.bodyName + " " + label + ": heights within 1 mm of PQS");
                Check(heightOnlyDiff == 0, b.bodyName + " " + label + ": the height-only path gives the same heights (" + heightOnlyDiff + " differ)");
                Check(cw <= 1e-5f && uvw <= 1e-5f, b.bodyName + " " + label + ": colour and uv within 1e-5 of PQS");
            }
            // bounds: every sampled height inside the bound of a cone around it, over many cones at several sizes; and how tight
            int outside = 0;
            var tight = new List<string>();
            foreach (double ang in new[] { 1e-6, 1e-5, 1e-4, 1e-3, 1e-2, 1e-1 })
            {
                double width = 0, range = 0;
                for (int i = 0; i < 150; i++)
                {
                    Double3 c = new Double3(Gauss(rng), Gauss(rng), Gauss(rng)).Normalized;
                    Interval iv = stack.Bound(new PqsCone(c, ang));
                    Double3 f1 = Double3.Cross(c, new Double3(0.6, 0.8, 0)).Normalized, f2 = Double3.Cross(c, f1);
                    double lo = double.MaxValue, hi = double.MinValue;
                    for (int k = 0; k < 24; k++)
                    {
                        double aa = Math.Sqrt(rng.NextDouble()) * ang * 0.999, t = rng.NextDouble() * 2 * Math.PI;
                        Double3 d = (c * Math.Cos(aa) + (f1 * Math.Cos(t) + f2 * Math.Sin(t)) * Math.Sin(aa)).Normalized;
                        double h = stack.Height(d);
                        lo = Math.Min(lo, h); hi = Math.Max(hi, h);
                        if (h < iv.Lo - 1e-6 || h > iv.Hi + 1e-6) outside++;
                    }
                    width += iv.Hi - iv.Lo; range += hi - lo;
                }
                tight.Add(ang.ToString("G1") + ":" + (width / Math.Max(1e-9, range)).ToString("G3"));
            }
            // the ball bound the surface uses: densities at points of balls near the ground inside it
            int nearOut = 0, empty = 0, rejected = 0;
            for (int i = 0; i < 150; i++)
            {
                Double3 dir = new Double3(Gauss(rng), Gauss(rng), Gauss(rng)).Normalized;
                double r = Math.Pow(10, rng.NextDouble() * 3);
                Double3 c = dir * (stack.Height(dir) + (rng.NextDouble() * 2 - 1) * 3 * r);
                Interval nb = PlanetNear.Bound(stack, c, r, 1 / 63.5);
                bool pos = false, neg = false;
                for (int k = 0; k < 40; k++)
                {
                    var oo = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1);
                    if (oo.Length > 1) continue;
                    Double3 p = c + oo * r; double v = stack.Height(p) - p.Length;
                    pos |= v > 0; neg |= v < 0;
                    if (v < nb.Lo - 1e-6 || v > nb.Hi + 1e-6) nearOut++;
                }
                if (!(pos && neg)) { empty++; if (!(nb.Lo <= 1 / 63.5 && nb.Hi >= -1 / 63.5)) rejected++; }
            }
            // per-sample cost, per height mod, over directions near one spot (as a node's samples are)
            {
                PqsVertex pv = stack.NewVertex();
                int n = 20000; var dirs = new Double3[n];
                for (int i = 0; i < n; i++) dirs[i] = (here + f1x * (rng.NextDouble() * 1e-3) + f2x * (rng.NextDouble() * 1e-3)).Normalized;
                var mods = stack.HeightMods; var ticks = new long[mods.Count + 1];
                var sw = new System.Diagnostics.Stopwatch();
                for (int i = 0; i < n; i++)
                {
                    sw.Restart(); stack.Begin(pv, dirs[i]); ticks[mods.Count] += sw.ElapsedTicks;
                    for (int k = 0; k < mods.Count; k++) { sw.Restart(); mods[k].HeightOnly(pv); ticks[k] += sw.ElapsedTicks; }
                }
                var all = System.Diagnostics.Stopwatch.StartNew();
                var blk = new SampleBlock();
                blk.SetPoints(n, here * b.Radius, 1e-3 * b.Radius);
                for (int i = 0; i < n; i++) { blk.X[i] = dirs[i].X * b.Radius; blk.Y[i] = dirs[i].Y * b.Radius; blk.Z[i] = dirs[i].Z * b.Radius; blk.D[i] = double.NegativeInfinity; }
                all.Restart(); stack.Densities(blk); double us = all.Elapsed.TotalMilliseconds * 1000 / n;
                double per(long t) => t * 1e6 / System.Diagnostics.Stopwatch.Frequency / n;
                Trace(b.bodyName + " per sample " + us.ToString("F2") + " us (density); start " + per(ticks[mods.Count]).ToString("F2") + ", " + string.Join(", ", mods.Select((m, k) => m.Name + " " + per(ticks[k]).ToString("F2")).ToArray()));
            }
            {
                var w = new List<string>();
                foreach (double ang in new[] { 1e-6, 1e-4 })
                {
                    Interval hh = new Interval(stack.Sphere.Radius, stack.Sphere.Radius);
                    foreach (PqsMod m in stack.Mods) if (m.ChangesHeight) { Interval nx = m.Bound(new PqsCone(here, ang), hh); w.Add(ang.ToString("G1") + " " + m.Name + " " + ((nx.Hi - nx.Lo) - (hh.Hi - hh.Lo)).ToString("G3")); hh = nx; }
                }
                Trace(b.bodyName + " width added per mod near the spot: " + string.Join(", ", w.ToArray()));
                foreach (PqsMod m in stack.Mods) if (m is PqsLandControl lcm && m.ChangesHeight) Trace(b.bodyName + " land classes:" + lcm.Describe());
            }
            Trace(b.bodyName + " bound tightness (cone angle: bound width / sampled range) " + string.Join(" ", tight.ToArray()) + "; balls: " + rejected + " of " + empty + " sampled-empty rejected");
            Check(outside == 0 && nearOut == 0, b.bodyName + ": heights inside their cone bounds (" + outside + " outside) and ball bounds (" + nearOut + " outside); body " + S(Math.Round(stack.Min)) + " to " + S(Math.Round(stack.Max)) + " m");
        }

        private static Vector3d FlattenSun(CelestialBody b)
        {
            Vector3d sun = (FlightGlobals.Bodies[0].position - b.position).normalized;
            double lat = Math.Max(-70, Math.Min(70, b.GetLatitude(b.position + sun * b.Radius) + 25)), lon = b.GetLongitude(b.position + sun * b.Radius);
            return b.GetRelSurfaceNVector(lat, lon);
        }
    }
}
