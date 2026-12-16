using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Debug = UnityEngine.Debug;

namespace VolumetricAsteroids
{
    /// <summary>Which bodies get diggable rock for terrain, and how their heights are taken from the game.</summary>
    public static class Planets
    {
        /// <summary>Edge of a planet voxel, metres; also the spacing of the finest height samples.</summary>
        public const double Voxel = 1;

        /// <summary>Why a body keeps the game's terrain; null if it is replaced. By what the body is, never by its name, but for the
        /// player's blacklist.</summary>
        public static string Exempt(CelestialBody b)
        {
            if (b == null) return "no body";
            if (b.isStar) return "star";
            if (b.pqsController == null) return "no terrain (no PQS)";
            if (!b.hasSolidSurface) return "no solid surface";
            if (Settings.PlanetBlacklist.Contains(b.bodyName)) return "blacklisted";
            double top = b.pqsController.radiusMax > b.Radius ? b.pqsController.radiusMax : b.Radius * 1.1;
            string fit = PlanetShape.Fits(top, Voxel);
            return fit;
        }

        /// <summary>Every body of the live system and its verdict, for the log: what the body is, then whether its mod stack ports
        /// (the cached port where it was made; a body not ported yet counts as replaced, its port is made on its first visit).</summary>
        public static List<KeyValuePair<CelestialBody, string>> Survey() =>
            FlightGlobals.Bodies.Select(b => new KeyValuePair<CelestialBody, string>(b, Verdict(b))).ToList();

        private static string Verdict(CelestialBody b)
        {
            string why = Exempt(b);
            if (why != null) return why;
            // bodies not ported yet are replaced pending their port (made when first visited)
            if (!PlanetSphere.Known(b.pqsController, out PqsStack s, out why)) return null;
            return s == null ? why ?? "no port" : null;
        }

        public static string Describe(List<KeyValuePair<CelestialBody, string>> survey) =>
            "replaced: " + string.Join(", ", survey.Where(v => v.Value == null).Select(v => v.Key.bodyName).ToArray())
            + "; kept: " + string.Join(", ", survey.Where(v => v.Value != null).Select(v => v.Key.bodyName + " (" + v.Value + ")").ToArray());
    }

    /// <summary>
    /// What a body's PQS quads carry per vertex, for our surface: the mod stack's colour and uv3/uv4 (from the ported mods, per vertex),
    /// and what PQSMod_UVPlanetRelativePosition writes (uv = position x, y; uv2 = position z, 1 - cos of the slope), tangents
    /// as PQS builds them for its quads (across one cube axis).
    /// </summary>
    public sealed class PlanetPaint : SurfacePaint
    {
        private readonly PqsStack _stack;
        private readonly bool _relative, _sphereUv;
        [ThreadStatic] private static float[] _buffer;

        public PlanetPaint(PQS pqs, PqsStack stack)
        {
            _stack = stack;
            _relative = pqs.GetComponentsInChildren<PQSMod>(true).Any(m => m.sphere == pqs && m.modEnabled && m is PQSMod_UVPlanetRelativePosition);
            _sphereUv = !_relative;
        }

        public override void Paint(Double3 p, Vector3 n, out Color color, out Vector2 uv, out Vector2 uv2, out Vector2 uv3, out Vector2 uv4, out Vector4 tangent)
        {
            float[] c = _buffer ?? (_buffer = new float[PqsStack.Channels]);
            _stack.Sample(p, c);
            color = new Color(c[0], c[1], c[2], c[3]);
            uv3 = new Vector2(c[4], c[5]); uv4 = new Vector2(c[6], c[7]);
            Double3 d = p.Normalized;
            if (_relative)
            {
                uv = new Vector2((float)p.X, (float)p.Y);
                uv2 = new Vector2((float)p.Z, (float)(1 - (d.X * n.x + d.Y * n.y + d.Z * n.z)));
            }
            else
            {
                double lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))), xz = Math.Sqrt(d.X * d.X + d.Z * d.Z);
                double lon = xz > 0 ? (d.Z >= 0 ? Math.Asin(d.X / xz) : Math.PI - Math.Asin(d.X / xz)) : 0;
                uv = _sphereUv ? new Vector2((float)(lon / Math.PI * 0.5), (float)(lat / Math.PI + 0.5)) : Vector2.zero;
                uv2 = Vector2.zero;
            }
            // PQS's quads: tangent = normal x axis, the axis X on the Z and Y faces and Z on the X faces
            double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
            Vector3 t = ax >= ay && ax >= az ? new Vector3(-n.y, n.x, 0) : new Vector3(0, -n.z, n.y);
            t = t.sqrMagnitude > 1e-12f ? t.normalized : new Vector3(0, 1, 0);
            tangent = new Vector4(t.x, t.y, t.z, -1);
        }
    }

    /// <summary>In flight: the rock of the body the active vessel is at, drawn near the camera with the body's terrain material.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class PlanetTerrain : MonoBehaviour
    {
        public static PlanetTerrain Instance { get; private set; }

        public CelestialBody Body { get; private set; }
        public PqsStack Stack { get; private set; }
        /// <summary>The body's built shape recipe (stock terrain if it has none) and its height stage.</summary>
        public PlanetBuild Shape { get; private set; }
        /// <summary>Underground open air can exist: digs, or a recipe volume stage (caves, shells).</summary>
        public bool MayHaveCaves => (Field != null && !Field.Edits.IsEmpty) || (Shape != null && Shape.HasVolume);
        public PlanetHeight Heights { get; private set; }
        public DensityField Field { get; private set; }
        public AsteroidSurface Surface { get; private set; }
        /// <summary>Where the vessel was when it was built, a unit direction of the PQS frame.</summary>
        public Double3 Around { get; private set; }
        /// <summary>Time to read the mods' parameters and maps.</summary>
        public double PortMs { get; private set; }

        public PlanetCollision Collision { get; private set; }
        /// <summary>The body's ocean, drawn like its terrain with the ocean sphere's material; null if it has none.</summary>
        public AsteroidSurface Ocean { get; private set; }
        public PQS OceanSphere { get; private set; }
        /// <summary>When the loading picture went (real time since scene start, s); negative while it is held.</summary>
        public float ShownAt = -1;
        private float _start;
        /// <summary>Real time (s since startup) the flight scene started.</summary>
        public float StartedAt => _start;
        /// <summary>Finest level of the ocean: it is a sphere, 2^6 m cells sag 64^2 / 8 R (under 1 mm on Kerbin) from it.</summary>
        public static int OceanFloor = 6;
        private readonly List<PQSSurfaceObject> _cities = new List<PQSSurfaceObject>();

        private void Awake()
        {
            Instance = this;
            _start = Time.realtimeSinceStartup;
            PlanetSphere.Holding = Holding;
            if (!Settings.Planets) return;
            // whatever an earlier scene built on a replaced body goes before the first frame is drawn
            foreach (CelestialBody b in FlightGlobals.Bodies)
                if (b != null && b.pqsController != null && PlanetSphere.Off(b.pqsController)) PlanetSphere.Shut(b.pqsController);
        }

        /// <summary>Whether the scene must stay behind the loading picture: our ground is not drawn, or not solid under every
        /// loaded vessel, yet. Never longer than a minute.</summary>
        private bool Holding()
        {
            if (!Settings.Planets) return false;
            if (NearWaiting() || (_covered && _waitBody == null && Time.realtimeSinceStartup - _waitSince < 30 && Body != null && (Surface == null || !Surface.Ready || Collision == null || !Collision.ReadyAroundVessels()))) return true;
            if (Time.realtimeSinceStartup - _start > 180) return false;
            if (FlightGlobals.ActiveVessel == null) return true;
            if (Planets.Exempt(FlightGlobals.ActiveVessel.mainBody) != null || PlanetSphere.Stack(FlightGlobals.ActiveVessel.mainBody.pqsController, out _) == null) return false;
            string wait = Body != FlightGlobals.ActiveVessel.mainBody ? "body" : Surface == null || !Surface.Ready ? "surface" : Collision == null || !Collision.ReadyAroundVessels() ? "colliders" : null;
            if (wait != null && Time.frameCount % 60 == 0) Debug.Log("[VolumetricAsteroids] loading picture held: waiting for " + wait + (Surface != null ? ", surface busy " + Surface.Busy + " budget used " + FrameBudget.Used.ToString("F1") : ""));
            return wait != null;
        }

        private IEnumerator Start()
        {
            while (!FlightGlobals.ready || FlightGlobals.ActiveVessel == null) { if (Settings.Planets) OrbitPhysicsManager.HoldVesselUnpack(2); yield return null; }
            if (!Settings.Planets) { Debug.Log("[VolumetricAsteroids] planets off in the settings: no body changed"); yield break; }
            Debug.Log("[VolumetricAsteroids] planets " + Planets.Describe(Planets.Survey()));
            GameEvents.onDominantBodyChange.Add(OnBody);
            using (MainClock.Use("planet build")) Build(FlightGlobals.ActiveVessel.mainBody);
            if (Collision != null) using (MainClock.Use("collider ensure")) Collision.EnsureAll();
            // vessels stay packed, and the loading picture up, until the ground is there
            while (Holding()) { OrbitPhysicsManager.HoldVesselUnpack(2); if (Collision != null) using (MainClock.Use("collider ensure")) Collision.EnsureAll(); PinHeld(); yield return null; }
            // the pins hold until each craft unpacks (a few frames after the release)
            float until = Time.realtimeSinceStartup + 10;
            while (_pins.Count > 0 && Time.realtimeSinceStartup < until) { PinHeld(); yield return null; }
            _pins.Clear();
            ShownAt = Time.realtimeSinceStartup - _start;
            PlanetSphere.ReleaseMask();
            Debug.Log("[VolumetricAsteroids] planet ground ready " + ShownAt.ToString("F1") + " s after scene start");
        }

        // Craft held packed in or by a dug hole, pinned to the spot they were loaded at (lat, lon, alt).
        private readonly Dictionary<Vessel, Vector3d> _pins = new Dictionary<Vessel, Vector3d>();
        private float _pinLog;

        /// <summary>
        /// While the scene is held a packed craft that is not LANDED rides its orbit. One saved resting in a dug hole (FLYING to
        /// stock, which measures from the 2D ground) would fall through the ground and be killed before the colliders exist. Keep
        /// a slow craft in or by a dug hole at its loaded spot, LANDED, until it unpacks. Fast craft (real falls) are left alone.
        /// </summary>
        private void PinHeld()
        {
            if (Body == null || Field == null || Field.Edits.IsEmpty || Collision == null) return;
            bool log = Time.realtimeSinceStartup >= _pinLog;
            if (log) _pinLog = Time.realtimeSinceStartup + 1;
            for (int i = 0; i < FlightGlobals.VesselsLoaded.Count; i++)
            {
                Vessel v = FlightGlobals.VesselsLoaded[i];
                if (v == null || v.mainBody != Body) continue;
                if (!v.packed) { if (_pins.Remove(v)) Debug.Log("[VolumetricAsteroids] " + v.vesselName + " unpacked at altitude " + v.altitude.ToString("F2")); continue; }
                if (!_pins.TryGetValue(v, out Vector3d at))
                {
                    if (v.Splashed || (!v.Landed && v.srfSpeed > 1.0) || !PlanetQueries.InDugAir(this, v.vesselTransform.position)) continue;
                    at = new Vector3d(v.latitude, v.longitude, v.altitude);
                    _pins[v] = at;
                    Debug.Log("[VolumetricAsteroids] " + v.vesselName + " held packed in a dug hole (" + v.situation + ", srf speed " + v.srfSpeed.ToString("F2") + ", altitude " + v.altitude.ToString("F1") + "): pinned there, LANDED");
                }
                if (!v.Landed) { v.Landed = true; v.situation = Vessel.Situations.LANDED; }
                v.latitude = at.x; v.longitude = at.y; v.altitude = at.z;
                // its orbit too: stock puts an unpacking craft where its orbit says, so make that the spot, at rest on the ground
                Vector3d w = Body.GetWorldSurfacePosition(at.x, at.y, at.z);
                v.SetPosition(w);
                if (v.orbitDriver != null && v.orbitDriver.orbit != null)
                    v.orbitDriver.orbit.UpdateFromStateVectors((w - Body.position).xzy, Body.getRFrmVel(w).xzy, Body, Planetarium.GetUniversalTime());
                if (log) Debug.Log("[VolumetricAsteroids] held " + v.vesselName + ": altitude " + Body.GetAltitude(v.vesselTransform.position).ToString("F2") + " (pinned " + at.z.ToString("F2") + ")");
            }
        }

        private void OnBody(GameEvents.FromToAction<CelestialBody, CelestialBody> a)
        {
            _waitBody = null;
            // a body whose port is not made yet (an SOI change in flight): port it on a worker, build when it is done
            if (!PlanetSphere.TestSyncPorts && a.to != null && a.to.pqsController != null && Planets.Exempt(a.to) == null && !PlanetSphere.Ready(a.to.pqsController))
            {
                Clear();
                PlanetSphere.PortAhead(a.to);
                _waitBody = a.to; _waitSince = Time.realtimeSinceStartup;
                Debug.Log("[VolumetricAsteroids] planet " + a.to.bodyName + ": waiting for its port before building");
                return;
            }
            using (MainClock.Use("planet build")) Build(a.to);
        }

        /// <summary>Tests: no port ahead of an SOI change.</summary>
        public static bool TestNoAhead;
        private CelestialBody _waitBody;
        private float _waitSince, _aheadCheck;
        private bool _covered;

        /// <summary>The vessel is close enough to the body waiting for its port to see or touch its ground: it stays behind the
        /// loading picture until the port is done (stock's terrain stays off, and our ground is not there yet).</summary>
        private bool NearWaiting()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (_waitBody == null || v == null || v.mainBody != _waitBody) return false;
            return v.altitude < _waitBody.pqsController.radiusMax - _waitBody.Radius + 50000;
        }

        /// <summary>Main thread, each frame: build a body whose port finished; port ahead, on a worker, the bodies the active
        /// vessel's planned orbit enters, then the bodies next to its own (lowest priority: only once the ground is shown).</summary>
        private void Waiting()
        {
            if (_waitBody != null)
            {
                if (NearWaiting() && !_covered) _covered = PlanetSphere.ShowMask();
                if (!PlanetSphere.Ready(_waitBody.pqsController)) return;
                CelestialBody b = _waitBody;
                _waitBody = null;
                Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + ": port done " + ((Time.realtimeSinceStartup - _waitSince) * 1000).ToString("F0") + " ms after the SOI change, building");
                if (FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel.mainBody == b) using (MainClock.Use("planet build")) Build(b);
                return;
            }
            // the cover goes once our ground and colliders are there (at most 30 s after the SOI change)
            if (_covered && (Time.realtimeSinceStartup - _waitSince > 30 || Body == null || (Surface != null && Surface.Ready && Collision != null && Collision.ReadyAroundVessels()))) { _covered = false; PlanetSphere.ReleaseMask(); }
            if (ShownAt < 0 || TestNoAhead || PlanetSphere.TestSyncPorts || PlanetSphere.PortBusy || Time.realtimeSinceStartup - _aheadCheck < 1f) return;
            _aheadCheck = Time.realtimeSinceStartup;
            Vessel v = FlightGlobals.ActiveVessel;
            if (v == null || v.orbit == null) return;
            for (Orbit o = v.orbit.nextPatch; o != null && o.activePatch; o = o.nextPatch) if (PlanetSphere.PortAhead(o.referenceBody)) return;
            CelestialBody here = v.mainBody;
            if (here == null) return;
            if (PlanetSphere.PortAhead(here.referenceBody)) return;
            foreach (CelestialBody c in here.orbitingBodies) if (PlanetSphere.PortAhead(c)) return;
        }

        /// <summary>Starts our terrain, colliders and sites on a body; clears what was there. False if it keeps stock's.</summary>
        public bool Build(CelestialBody b)
        {
            Clear();
            string why = Planets.Exempt(b);
            if (why != null) { Debug.Log("[VolumetricAsteroids] planet " + (b != null ? b.bodyName : "none") + " keeps its terrain: " + why); return false; }
            PQS pqs = b.pqsController;
            Vessel v = FlightGlobals.ActiveVessel;
            Vector3 local = pqs.transform.InverseTransformPoint(v != null ? v.transform.position : b.transform.position + Vector3.up);
            Around = new Double3(local.x, local.y, local.z).Normalized;
            Stack = PlanetSphere.Stack(pqs, out string unported);
            PortMs = PlanetSphere.PortMs.TryGetValue(pqs, out double ms) ? ms : 0;
            if (Stack == null) { Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + " keeps its terrain: " + unported); return false; }
            Stack.StockGridCells = pqs.maxLevel > 0 ? Math.Max(1, PQS.cacheSideVertCount - 1) * (1 << Math.Min(pqs.maxLevel, 16)) : 0;
            PlanetRecipe recipe = PlanetRecipes.For(b.bodyName);
            try { Shape = PlanetShape.Build(Stack, b.bodyName, recipe); }
            catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] planet shape " + recipe?.Name + " for " + b.bodyName + " failed, stock terrain used: " + e.Message); Shape = PlanetShape.Build(Stack, b.bodyName); }
            Heights = Shape.Height;
            string fits = PlanetShape.Fits(Shape.MaxHeight, Planets.Voxel);
            if (fits != null) { Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + " keeps its terrain: shape " + fits); Shape = null; Heights = null; return false; }
            if (recipe != null) Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + " shape " + recipe.Name + ": heights " + Heights.Min.ToString("F0") + " to " + Heights.Max.ToString("F0") + " m, hash " + Shape.Hash.ToString("x16") + (Shape.HasVolume ? ", volume stage" : ""));
            PlanetSphere.Shut(pqs);
            Body = b;
            PlanetQueries.Register(pqs, Heights);
            if (Shape.HasVolume) { long bake = Shape.Shape.Prepare(); if (bake > 0) Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + " shell direction map baked in " + bake + " ms, before the first mesh"); }
            Field = new DensityField(Shape.Shape, Planets.Voxel) { Near = Shape.HasVolume ? null : Heights.IsPlain ? PlanetNear.For(Stack, Planets.Voxel / DensityField.PerVoxel) : PlanetNear.For(Heights, Planets.Voxel / DensityField.PerVoxel), Height = Heights.IsPlain ? (Func<Double3, double>)Stack.Height : Heights.Height, HeightRadius = Stack.Sphere.Radius, Volume = Shape.VolumeNear, Keeps = Shape.VolumeKeeps, Undug = Shape.HeightShape };
            var lod = new LodSurface { Field = Field, LowestRadius = Heights.Min, HighestRadius = Shape.MaxHeight, OriginStep = 1000 };
            Surface = AsteroidSurface.CreatePlanet(pqs.transform, lod, Shape.MaxHeight + 4 * Planets.Voxel, 15, pqs.surfaceMaterial, new PlanetPaint(pqs, Stack));
            Surface.Failed = e => Debug.LogException(e);
            Surface.FirstFloor = Settings.PlanetFirstFloor;
            Surface.FirstRadius = Settings.PlanetFirstRadius;
            if (Shape.HasVolume) Bury(b);
            float built = Time.realtimeSinceStartup;
            Surface.First = () => Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + " surface first shown " + (Time.realtimeSinceStartup - built).ToString("F1") + " s after it was started");
            if (recipe?.Ocean != null) StartRecipeOcean(b, recipe.Ocean); else StartOcean(pqs);
            Collision = PlanetCollision.Create(b, Field, Shape.MaxHeight + 4 * Planets.Voxel);
            Collision.Failed = e => Debug.LogException(e);
            // full-detail pieces next to a coarser level connect to it; their colliders take the same neighbour mask
            Collision.CoarserOf = k => Surface != null && Surface.Level0.TryGetValue(k, out int m) ? m : 0;
            Surface.Swapped += () => { if (Collision != null) Collision.Remask(); };
            Surface.Collision = Collision; // dug chunks: new colliders swapped in with their pictures, as an asteroid's
            PlanetDigs.Attach(this);
            Surface.Measure = edits => PlanetDigs.Measure(this, edits);
            Surface.Dug = edits => PlanetDigs.Dug(this, edits);
            StartSites(pqs);
            try { Scatter = PlanetScatter.For(pqs, Stack, Field, Heights); } catch (Exception e) { Debug.LogException(e); }
            _link = pqs.GetComponentsInChildren<PQSMod_CelestialBodyTransform>(true).FirstOrDefault(m => m.sphere == pqs);
            Fade();
            Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + ": " + Stack.Mods.Count + " mods ported in " + PortMs.ToString("F0") + " ms, heights " + Heights.Min.ToString("F0") + " to "
                + Heights.Max.ToString("F0") + " m from the centre, material " + (pqs.surfaceMaterial != null ? pqs.surfaceMaterial.shader.name : "none") + ", " + _cities.Count + " sites, collider material "
                + (Collision.Material != null ? Collision.Material.name : "none"));
            return true;
        }

        /// <summary>Caves and shells reach under the lowest ground, where the sun's shadows, which stop at the shadow distance, no
        /// longer keep the sun off: rock there, under the lowest ground (less a few voxels), is drawn unlit away from the camera
        /// (see AsteroidSurface.Bury).</summary>
        private void Bury(CelestialBody b)
        {
            float below = (float)(Heights.Min - 4 * Planets.Voxel);
            if (Surface.Bury(below)) Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + ": rock under " + below.ToString("F0") + " m from the centre drawn without sunlight beyond the camera's near range");
            else Debug.LogWarning("[VolumetricAsteroids] planet " + b.bodyName + ": no unlit shader, buried rock keeps the sun beyond its shadows");
        }

        /// <summary>A recipe's OCEAN: the body's Radius (KSP's sea level) and ocean fields were already moved by RecipeSeaLevels. The sphere is drawn by the ocean path below: flat at that radius, painted and textured like the
        /// material body's ocean.</summary>
        private void StartRecipeOcean(CelestialBody b, PlanetOcean o)
        {
            CelestialBody m = FlightGlobals.Bodies.FirstOrDefault(c => c.bodyName == o.Material);
            PQS src = m != null && m.pqsController != null ? m.pqsController.GetComponentsInChildren<PQS>(true).FirstOrDefault(c => c != m.pqsController && c.transform.parent != null && c.transform.parent.GetComponentInParent<PQS>() == m.pqsController) : null;
            if (src == null || src.surfaceMaterial == null) { Debug.LogWarning("[VolumetricAsteroids] planet " + b.bodyName + " ocean: body " + o.Material + " has no ocean, none made"); return; }
            PqsStack paint = PlanetSphere.OceanStack(src, out string why);
            if (paint == null) { Debug.LogWarning("[VolumetricAsteroids] planet " + b.bodyName + " ocean: " + why); return; }
            double r = b.Radius; // sea level: set once at the main menu by RecipeSeaLevels, before any vessel exists
            PQS own = b.pqsController.GetComponentsInChildren<PQS>(true).FirstOrDefault(c => c != b.pqsController && c.transform.parent != null && c.transform.parent.GetComponentInParent<PQS>() == b.pqsController);
            if (own != null) PlanetSphere.Shut(own);
            var flat = new PqsStack(new PqsSphere { Radius = r, RadiusMin = r, RadiusMax = r }, new PqsMod[0]);
            var field = new DensityField(PlanetShape.Of(flat), Planets.Voxel) { Height = flat.Height, HeightRadius = r };
            var lod = new LodSurface { Field = field, LowestRadius = r - 1, HighestRadius = r + 1, OriginStep = 1000 };
            Material look = OceanLook(src);
            if (look == null) { Debug.LogWarning("[VolumetricAsteroids] planet " + b.bodyName + " ocean: " + o.Material + "'s ocean has no visible material (" + src.surfaceMaterial.shader.name + "), none made"); return; }
            Material mat = m == b ? look : new Material(look);
            Ocean = AsteroidSurface.CreatePlanet(b.pqsController.transform, lod, r + 4 * Planets.Voxel, 15, mat, new PlanetPaint(src, paint));
            Ocean.Failed = e => Debug.LogException(e);
            Ocean.FirstFloor = Settings.PlanetFirstFloor;
            Ocean.FirstRadius = Settings.PlanetFirstRadius;
            Ocean.MinFloor = OceanFloor;
            if (m == b) { OceanSphere = src; _oceanFx = src.GetComponentsInChildren<PQSMod_OceanFX>(true).FirstOrDefault(x => x.sphere == src && x.modEnabled); }
            else
            {
                // A copy of another body's ocean material gets none of the per-frame updates its own body's live sphere gives it (the
                // altitude fades of its PQSMod_CelestialBodyTransform, PQSMod_OceanFX): drive the material body's machinery for our
                // viewer and mirror the result onto the copy each frame (MirrorOcean).
                _oceanSrc = src; _oceanCopy = mat; _oceanLook = look;
                _oceanLink = m.pqsController.GetComponentsInChildren<PQSMod_CelestialBodyTransform>(true).FirstOrDefault(x => x.sphere == m.pqsController);
                _oceanSrcFx = src.GetComponentsInChildren<PQSMod_OceanFX>(true).FirstOrDefault(x => x.sphere == src && x.modEnabled);
                if (_oceanSrcFx != null && look != src.surfaceMaterial) _oceanSrcFx.waterMat = look;
            }
            Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + " ocean: sea level " + o.Altitude.ToString("F0") + " m (radius " + r.ToString("F0") + " m), material " + o.Material + " " + look.shader.name + (look != src.surfaceMaterial ? " (in place of " + src.surfaceMaterial.shader.name + ")" : ""));
        }

        private static bool Invisible(Material m) => m == null || m.shader == null || m.shader.name.IndexOf("invisible", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>An ocean sphere's own material. Scatterer puts Scatterer/invisible in its place and draws its own waves, but only on
        /// the bodies it has an ocean config for: a recipe's ocean on another body copied the invisible one and never showed. The
        /// material stock chose stays in the sphere's field for the shader quality (PQS.SetupMaterial's order).</summary>
        private static Material OceanLook(PQS s)
        {
            if (!Invisible(s.surfaceMaterial)) return s.surfaceMaterial;
            Material[] all = { s.ultraQualitySurfaceMaterial, s.highQualitySurfaceMaterial, s.mediumQualitySurfaceMaterial, s.lowQualitySurfaceMaterial, s.fallbackMaterial };
            for (int i = Mathf.Clamp(3 - GameSettings.TERRAIN_SHADER_QUALITY, 0, 3); i < all.Length; i++) if (!Invisible(all[i])) return all[i];
            return all.FirstOrDefault(x => !Invisible(x));
        }

        private void StartOcean(PQS pqs)
        {
            PQS ocean = pqs.GetComponentsInChildren<PQS>(true).FirstOrDefault(c => c != pqs && c.transform.parent != null && c.transform.parent.GetComponentInParent<PQS>() == pqs);
            if (ocean == null) return;
            PqsStack stack = PlanetSphere.OceanStack(ocean, out string why);
            if (stack == null || ocean.surfaceMaterial == null) return;
            PlanetSphere.Shut(ocean);
            // Scatterer replaces the stock ocean material with Scatterer/invisible and renders its own FFT ocean: don't waste
            // 1,400+ invisible pieces drawing it.
            if (ocean.surfaceMaterial.shader != null && ocean.surfaceMaterial.shader.name.IndexOf("invisible", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                OceanSphere = ocean;
                Debug.Log("[VolumetricAsteroids] ocean " + ocean.name + ": material " + ocean.surfaceMaterial.shader.name + ", skipping invisible mesh");
                return;
            }
            var field = new DensityField(PlanetShape.Of(stack), Planets.Voxel) { Height = stack.Height, HeightRadius = stack.Sphere.Radius };
            var lod = new LodSurface { Field = field, LowestRadius = stack.Min - 1, HighestRadius = stack.Max + 1, OriginStep = 1000 };
            Ocean = AsteroidSurface.CreatePlanet(ocean.transform, lod, stack.Max + 4 * Planets.Voxel, 15, ocean.surfaceMaterial, new PlanetPaint(ocean, stack));
            Ocean.Failed = e => Debug.LogException(e);
            Ocean.FirstFloor = Settings.PlanetFirstFloor;
            Ocean.FirstRadius = Settings.PlanetFirstRadius;
            Ocean.MinFloor = OceanFloor;
            OceanSphere = ocean;
            _oceanFx = ocean.GetComponentsInChildren<PQSMod_OceanFX>(true).FirstOrDefault(m => m.sphere == ocean && m.modEnabled);
        }

        // ---- sites (PQSCity, PQSCity2): what PQS's update loop does for them, with the sphere off ----

        private void StartSites(PQS pqs)
        {
            _cities.Clear();
            if (Scatter != null) Scatter.Clear();
            Scatter = null;
            foreach (PQSSurfaceObject o in pqs.GetComponentsInChildren<PQSSurfaceObject>(true))
                if ((o is PQSCity || o is PQSCity2) && o.sphere == pqs) _cities.Add(o);
            Target();
            foreach (PQSSurfaceObject c in _cities)
                try { ((PQSMod)c).OnPostSetup(); } catch (Exception e) { Debug.LogException(e); }
            UpdateSites();
        }

        private void Target()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (Body != null && v != null && Body.pqsController.target != v.transform) Body.pqsController.SetTarget(v.transform);
        }

        private void UpdateSites()
        {
            Target();
            foreach (PQSSurfaceObject c in _cities)
                if (c != null) try { ((PQSMod)c).OnUpdateFinished(); } catch (Exception e) { Debug.LogException(e); }
        }

        private void Update()
        {
            if (Settings.Planets && FlightGlobals.ready) using (MainClock.Use("port ahead")) Waiting();
            if (Body == null) return;
            using (MainClock.Use("terrain update")) Tick();
        }

        private void Tick()
        {
            Visible();
            Fade();
            ParallaxLook();
            if (_cities.Count > 0) UpdateSites();
            if (_oceanFx != null && OceanSphere != null) UpdateOceanFx();
            if (_oceanCopy != null) MirrorOcean();
            if (Scatter != null && FlightGlobals.ActiveVessel != null) try { using (MainClock.Use("scatter", true)) Scatter.Update(FlightGlobals.ActiveVessel.transform.position); } catch (Exception e) { Debug.LogException(e); Scatter = null; }
        }

        private object _parallax;
        private float _parallaxCheck;

        /// <summary>Parallax Continued swaps each stock quad's material in PQSMod_Parallax.OnQuadBuilt (TerrainShaderQuadData) to one of
        /// its per-body terrain materials, picked by the quad's lowest/highest vertex altitude against the body's _LowMidBlend*/
        /// _MidHighBlend* heights (DetermineMaterial), each with its keyword. Our pieces aren't PQ quads, so we pick the same way per piece
        /// once Parallax has loaded the body (it loads asynchronously on the dominant body change).</summary>
        private void ParallaxLook()
        {
            if (Surface == null || Time.realtimeSinceStartup - _parallaxCheck < 1f) return;
            _parallaxCheck = Time.realtimeSinceStartup;
            object tb = ParallaxBody(Body.bodyName);
            if (tb == null || tb == _parallax) return;
            object mats = tb.GetType().GetField("parallaxMaterials")?.GetValue(tb);
            // TerrainShaderQuadData.Initialize also enables these per quad material; no stock quad is built on a replaced body to do it
            object gs = null;
            try { object g = tb.GetType().Assembly.GetType("Parallax.ConfigLoader")?.GetField("parallaxGlobalSettings")?.GetValue(null); gs = g?.GetType().GetField("terrainGlobalSettings")?.GetValue(g); } catch { }
            bool GB(string f) { try { return gs?.GetType().GetField(f)?.GetValue(gs) is bool b && b; } catch { return false; } }
            bool emissive = tb.GetType().GetField("emissive")?.GetValue(tb) is bool e && e, adv = GB("advancedTextureBlending"), ao = GB("ambientOcclusion");
            Material Get(string f, string kw)
            {
                var m = mats?.GetType().GetField(f)?.GetValue(mats) as Material;
                if (m == null) return null;
                m.EnableKeyword(kw);
                if (emissive) m.EnableKeyword("EMISSION");
                if (adv) m.EnableKeyword("ADVANCED_BLENDING");
                if (ao) m.EnableKeyword("AMBIENT_OCCLUSION");
                return m;
            }
            Material full = Get("parallaxFull", "PARALLAX_FULL"), low = Get("parallaxLow", "PARALLAX_SINGLE_LOW"), mid = Get("parallaxMid", "PARALLAX_SINGLE_MID"),
                high = Get("parallaxHigh", "PARALLAX_SINGLE_HIGH"), lowMid = Get("parallaxLowMid", "PARALLAX_DOUBLE_LOWMID"), midHigh = Get("parallaxMidHigh", "PARALLAX_DOUBLE_MIDHIGH");
            if (full == null) { PlxLog(Body.bodyName, "loaded but parallaxFull null"); return; }
            object props = tb.GetType().GetField("terrainShaderProperties")?.GetValue(tb);
            var floats = props?.GetType().GetField("shaderFloats")?.GetValue(props) as IDictionary;
            float F(string k) => floats != null && floats.Contains(k) ? (float)floats[k] : 0f;
            float lms = F("_LowMidBlendStart"), lme = F("_LowMidBlendEnd"), mhs = F("_MidHighBlendStart"), mhe = F("_MidHighBlendEnd");
            float r = (float)Body.Radius;
            Material[] A(Material m) => m != null ? new[] { m } : new[] { full };
            // Parallax's shader compiles ADVANCED_BLENDING only into its ForwardBase (and Deferred) pass; its ForwardAdd and
            // ShadowCaster passes always displace by the plain slope blend. Where the two blends differ the base pass's
            // tessellated floor lies above the add pass's, so a lamp's ForwardAdd light fails the depth test there: hard-edged
            // dark patches on lamp-lit cave floors and dug spots. Pieces reaching caves or digs take copies without it, so every
            // pass displaces the same; the sunlit surface keeps it.
            // They also take no tessellated displacement: Parallax displaces along the interpolated vertex normal by a biplanar
            // height sample, tuned for PQS quads (smooth normals near the planet's up, an even grid). Dug and cave faces point
            // every way and their marching-cubes vertices are uneven, so the projection plane flips between neighbouring
            // vertices and the height jumps: sharp spikes whose shadows make dark patches. Texturing stays.
            Material Plain(Material m)
            {
                if (m == null) return m;
                var c = new Material(m) { name = m.name + " (cave: no displacement, no advanced blending)" };
                c.DisableKeyword("ADVANCED_BLENDING");
                if (c.HasProperty("_DisplacementScale")) c.SetFloat("_DisplacementScale", 0);
                return c;
            }
            Material[] aFull = A(full), aLow = A(low), aMid = A(mid), aHigh = A(high), aLowMid = A(lowMid), aMidHigh = A(midHigh);
            Material pFullM = Plain(full);
            Material[] P(Material m) => m != null ? new[] { Plain(m) } : new[] { pFullM };
            Material[] pFull = new[] { pFullM }, pLow = P(low), pMid = P(mid), pHigh = P(high), pLowMid = P(lowMid), pMidHigh = P(midHigh);
            _parallax = tb;
            // TerrainShaderQuadData.DetermineMaterial, on altitudes above the body's radius
            Surface.SetPlanetPicker((lo, hi, opened) =>
            {
                float min = lo - r, max = hi - r;
                if (min < lme && max > mhs) return opened ? pFull : aFull;
                if (min > mhe) return opened ? pHigh : aHigh;
                if (min > lme && max < mhs) return opened ? pMid : aMid;
                if (max < lms) return opened ? pLow : aLow;
                if (min < lme && max > lms) return opened ? pLowMid : aLowMid;
                if (min < mhe && max > mhs) return opened ? pMidHigh : aMidHigh;
                return opened ? pFull : aFull;
            });
            Debug.Log("[VolumetricAsteroids] planet " + Body.bodyName + " drawn with Parallax terrain materials (" + full.shader.name + "), blends " + lms + "/" + lme + "/" + mhs + "/" + mhe
                + ", keywords " + string.Join(" ", full.shaderKeywords) + ", tessellation range " + (full.HasProperty("_MaxTessellationRange") ? full.GetFloat("_MaxTessellationRange").ToString() : "-"));
        }

        private static System.Reflection.FieldInfo _plxBodies;
        private static bool _plxLooked;

        private static float _plxLog;
        private static void PlxLog(string body, string why)
        {
            if (Time.realtimeSinceStartup - _plxLog < 10f) return;
            _plxLog = Time.realtimeSinceStartup;
            Debug.Log("[VolumetricAsteroids] Parallax look for " + body + ": " + why);
        }

        private static object ParallaxBody(string body)
        {
            if (!_plxLooked)
            {
                _plxLooked = true;
                Type t = AssemblyLoader.loadedAssemblies.Select(a => a.assembly.GetType("Parallax.ConfigLoader", false)).FirstOrDefault(x => x != null);
                _plxBodies = t != null ? t.GetField("parallaxTerrainBodies", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) : null;
            }
            if (_plxBodies == null) { PlxLog(body, "no Parallax.ConfigLoader"); return null; }
            var all = _plxBodies.GetValue(null) as IDictionary;
            if (all == null || !all.Contains(body)) { PlxLog(body, "not a Parallax terrain body"); return null; }
            object tb = all[body];
            var loaded = tb.GetType().GetProperty("Loaded");
            if (loaded != null && !(bool)loaded.GetValue(tb, null))
            {
                // Parallax's EventHandler loads the current main body; ask it too in case it hasn't (same call it makes)
                PlxLog(body, "not loaded yet, requesting");
                try { _plxBodies.DeclaringType.Assembly.GetType("Parallax.EventHandler")?.GetMethod("RequestLoad")?.Invoke(null, new object[] { body, "VolumetricAsteroids" }); }
                catch (Exception e) { Debug.LogException(e); }
                return null;
            }
            return tb;
        }

        private PQSMod_CelestialBodyTransform _link;
        private PQSMod_OceanFX _oceanFx;
        /// <summary>Stock land-control scatter on the max-level quads around the vessel.</summary>
        public PlanetScatter Scatter { get; private set; }
        private float _visLog;

        /// <summary>What a live sphere's UpdateQuads sets each frame and the scaled body's faders (stock ScaledSpaceFader, Kopernicus
        /// SharedScaledSpaceFader) read to hide the scaled body near the ground: visibleAltitude = the higher of the target (vessel)
        /// and secondary target (camera) altitudes over the sphere radius. A shut sphere keeps a stale value, so the scaled body
        /// stayed drawn over our terrain.</summary>
        private void Visible()
        {
            PQS pqs = Body.pqsController;
            if (pqs == null) return;
            Vessel v = FlightGlobals.ActiveVessel;
            double r = pqs.radius > 0 ? pqs.radius : Body.Radius;
            double tgt = v != null ? (v.transform.position - Body.transform.position).magnitude - r : double.MinValue;
            Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            double sec = cam != null ? (cam.transform.position - Body.transform.position).magnitude - r : double.MinValue;
            double alt = Math.Max(tgt, sec);
            if (alt == double.MinValue) return;
            pqs.targetAltitude = tgt != double.MinValue ? tgt : alt;
            pqs.visibleAltitude = alt;
            // Mods like Scatterer read pqsController.isActive to distinguish local PQS space from scaled space (driving the FFT
            // ocean, local atmosphere, godrays and caustics). Mirror PQSMod_CelestialBodyTransform's activation altitude while
            // keeping isDisabled=true and isAlive=false so stock PQS never runs UpdateSphere.
            double deact = _link != null
                ? (GameSettings.TERRAIN_SHADER_QUALITY >= 2 && _link.highQualityShaderDeactivateAltitude > 0
                    ? _link.highQualityShaderDeactivateAltitude : _link.deactivateAltitude)
                : double.MaxValue;
            pqs.isActive = !MapView.MapIsEnabled && alt < deact;
            if (OceanSphere != null) OceanSphere.visibleAltitude = alt;
            if (Time.realtimeSinceStartup - _visLog > 5f && Body.scaledBody != null)
            {
                _visLog = Time.realtimeSinceStartup;
                Renderer sr = Body.scaledBody.GetComponent<Renderer>();
                Debug.Log("[VolumetricAsteroids] scaled " + Body.bodyName + ": visibleAltitude " + alt.ToString("F0") + " m, renderer "
                    + (sr == null ? "none" : (sr.enabled ? "on" : "off")));
            }
        }

        /// <summary>What PQSMod_CelestialBodyTransform.OnUpdateFinished does each frame of a live sphere: the terrain material's and the
        /// scaled body's fades by the viewing altitude. A reset sphere (Shut) fades its material out, which left our surface unseen.</summary>
        private void Fade()
        {
            if (_link == null || _link.sphere != Body.pqsController) return;
            Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            double alt = cam != null ? (cam.transform.position - Body.transform.position).magnitude - Body.Radius
                : FlightGlobals.ActiveVessel != null ? FlightGlobals.ActiveVessel.altitude : 0;
            try
            {
                if (_link.overrideFade) alt = 0;
                _link.planetFade.DoFade(alt);
                foreach (PQSMod_CelestialBodyTransform.AltitudeFade f in _link.secondaryFades) f.DoFade(alt);
            }
            catch (Exception e) { Debug.LogException(e); _link = null; }
        }

        private void UpdateOceanFx()
        {
            if (_oceanFx.waterMat == null) return;
            try
            {
                Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
                if (cam != null)
                {
                    OceanSphere.secondaryTarget = cam.transform;
                    OceanSphere.relativeSecondaryTargetPosition = OceanSphere.transform.InverseTransformPoint(cam.transform.position);
                }
                _oceanFx.OnUpdateFinished();
            }
            catch (Exception e) { Debug.LogException(e); _oceanFx = null; }
        }

        private PQS _oceanSrc;
        private Material _oceanCopy, _oceanLook;
        private PQSMod_CelestialBodyTransform _oceanLink;
        private PQSMod_OceanFX _oceanSrcFx;

        /// <summary>The ocean material copied from another body (m != b): run that body's ocean fades and OceanFX at our viewer's altitude
        /// over our sea level (they write the source material), then copy every property onto our copy.</summary>
        private void MirrorOcean()
        {
            try
            {
                Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
                double alt = cam != null ? (cam.transform.position - Body.transform.position).magnitude - Body.Radius : 0;
                if (_oceanLink != null)
                {
                    if (_oceanLink.overrideFade) alt = 0;
                    foreach (PQSMod_CelestialBodyTransform.AltitudeFade f in _oceanLink.secondaryFades) f.DoFade(alt);
                }
                if (_oceanSrcFx != null && _oceanSrcFx.waterMat != null)
                {
                    if (cam != null)
                    {
                        _oceanSrc.secondaryTarget = cam.transform;
                        _oceanSrc.relativeSecondaryTargetPosition = Body.pqsController.transform.InverseTransformPoint(cam.transform.position);
                    }
                    _oceanSrcFx.OnUpdateFinished();
                }
                _oceanCopy.CopyPropertiesFromMaterial(_oceanLook);
            }
            catch (Exception e) { Debug.LogException(e); _oceanCopy = null; }
        }

        /// <summary>Every float/colour/vector property of the drawn ocean material, for the ocean test's diff.</summary>
        public string OceanProps()
        {
            Renderer rr = Ocean != null ? Ocean.GetComponentsInChildren<Renderer>(true).FirstOrDefault() : null;
            Material mt = rr != null ? rr.sharedMaterial : null;
            if (mt == null) return "none";
            var sb = new System.Text.StringBuilder(mt.shader.name);
            for (int i = 0; i < mt.shader.GetPropertyCount(); i++)
            {
                string n = mt.shader.GetPropertyName(i);
                var t = mt.shader.GetPropertyType(i);
                string v = t == UnityEngine.Rendering.ShaderPropertyType.Texture ? (mt.GetTexture(n) != null ? mt.GetTexture(n).name : "null")
                    : t == UnityEngine.Rendering.ShaderPropertyType.Color ? mt.GetColor(n).ToString("F3")
                    : t == UnityEngine.Rendering.ShaderPropertyType.Vector ? mt.GetVector(n).ToString("F3") : mt.GetFloat(n).ToString("F3");
                sb.Append(' ').Append(n).Append('=').Append(v);
            }
            sb.Append(" kw=").Append(string.Join(",", mt.shaderKeywords));
            return sb.ToString();
        }

        public void Clear()
        {
            foreach (PQSSurfaceObject c in _cities) if (c != null) try { ((PQSMod)c).OnSphereInactive(); } catch (Exception e) { Debug.LogException(e); }
            _cities.Clear();
            if (Scatter != null) { Scatter.Clear(); Scatter = null; }
            if (Body != null && Field != null) PlanetDigs.Detach(this);
            if (Body != null)
            {
                PlanetQueries.Unregister(Body.pqsController);
                if (Body.pqsController != null) Body.pqsController.isActive = false;
            }
            if (_link != null) try { _link.FadeOutSphere(); } catch (Exception e) { Debug.LogException(e); }
            _link = null; _oceanFx = null; _oceanCopy = null; _oceanLook = null; _oceanSrc = null; _oceanLink = null; _oceanSrcFx = null;
            if (Surface != null) { Surface.Stop(); Destroy(Surface.gameObject); }
            if (Ocean != null) { Ocean.Stop(); Destroy(Ocean.gameObject); }
            Ocean = null; OceanSphere = null;
            if (Collision != null) Destroy(Collision.gameObject);
            Surface = null; Field = null; Stack = null; Shape = null; Heights = null; Body = null; Collision = null; _parallax = null; // a new surface needs the picker again
        }

        private void OnDestroy()
        {
            GameEvents.onDominantBodyChange.Remove(OnBody);
            Clear();
            if (Instance == this) Instance = null;
            if (PlanetSphere.Holding == (Func<bool>)Holding) PlanetSphere.Holding = null;
        }
    }
}
