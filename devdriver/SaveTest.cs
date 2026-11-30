using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // Save and load (M4). Words after "spike S": part names; none = all but cross. "import" opens what the other game left in saves/cross-<game>.
    public sealed partial class PhysicsSpike
    {
        private string Other => Application.unityVersion.StartsWith("2019") ? "retooled" : "stock";
        private string Mine => Application.unityVersion.StartsWith("2019") ? "stock" : "retooled";
        private Guid _rockId, _craftId, _observerId;

        // field, and every collider within 20 m of the chamber
        private string Hashes()
        {
            AsteroidSave s = _m.Current;
            ulong h = 0; int n = 0;
            foreach (ChunkCoord c in _col.Loaded.Where(c => Touches(c, P(_chamber), 20)).OrderBy(c => c.X).ThenBy(c => c.Y).ThenBy(c => c.Z)) { n++; h = unchecked(h * 31 + _col.Surface(c).Hash()); }
            return s.Hash().ToString("X16") + " colliders " + h.ToString("X16") + " of " + n + ", " + s.Chunks.Count + " edited chunks";
        }

        private IEnumerator Settled()
        {
            yield return Until(() => _m.HasFailed || !_m.Surface.Busy && !_m.EncodePending, 60, "digs and data");
            _col.Ensure(P(_chamber), 24);
            yield return Steps(5);
        }

        private void SaveAs(string name)
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), name, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            Data("save " + name, F(w.Elapsed.TotalMilliseconds, "F1") + " ms in all, asteroid " + _m.SavedLength + " characters, made in " + F(_m.EncodeMs, "F1") + " ms, waited for " + _m.SyncEncodes);
        }

        /// <summary>Loads a save as the game's quickload does and finds everything again.</summary>
        private IEnumerator LoadBack(string name, string folder = Save)
        {
            Game g = GamePersistence.LoadGame(name, folder, true, false);
            if (g == null) throw new Exception("no game in " + name);
            int at = g.flightState.protoVessels.FindIndex(v => v.vesselID == _craftId);
            if (at < 0) at = g.flightState.activeVesselIdx;
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = folder;
            _col = null; _m = null; _field = null; _rock = null;
            Destroy(_view);
            FlightDriver.StartAndFocusVessel(g, at);
            yield return null;
            Coroutine watch = StartCoroutine(Spikes(name));
            yield return Found();
            StopCoroutine(watch);
            Data("frames on loading " + name, "shown: " + string.Join(" ", _spikes.OrderByDescending(x => x.Value).Take(4).Select(x => F(x.Value, "F0") + " ms at " + F(x.Key, "F2") + " s").ToArray()) + "; build " + F(_m.BuildMs, "F0") + " ms in the background, worst upload " + F(_m.Surface == null ? 0 : _m.Surface.WorstUploadMs, "F1") + " ms");
        }

        private readonly List<KeyValuePair<float, float>> _spikes = new List<KeyValuePair<float, float>>();
        // Frames from the first one in which the game flies and our module exists.
        private IEnumerator Spikes(string name)
        {
            _spikes.Clear();
            while (!(HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null)) yield return null;
            yield return null;
            float t0 = Time.realtimeSinceStartup;
            for (;;) { yield return null; _spikes.Add(new KeyValuePair<float, float>(Time.realtimeSinceStartup - t0, Time.unscaledDeltaTime * 1000)); }
        }

        private IEnumerator Found(bool rockOnly = false)
        {
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && FlightGlobals.VesselsLoaded.Any(v => v.parts.Any(p => p.FindModuleImplementing<ModuleVolumetricAsteroid>() != null)), 120, "flight and the rock");
            float t0 = Time.realtimeSinceStartup;
            _rock = FlightGlobals.VesselsLoaded.SelectMany(v => v.parts).First(p => p.FindModuleImplementing<ModuleVolumetricAsteroid>() != null);
            _ast = _rock.vessel;
            _m = _rock.FindModuleImplementing<ModuleVolumetricAsteroid>();
            if (!rockOnly) _craft = FlightGlobals.ActiveVessel;
            _observer = FlightGlobals.VesselsLoaded.FirstOrDefault(v => v.id == _observerId) ?? _observer;
            bool packedUntil = true; float lost = -1;
            yield return Until(() =>
            {
                if (_m == null) return true;
                bool active = _m.Collision != null && _m.Collision.Active;
                if (!active && !_craft.packed && _craft != _rock.vessel && (_craft.CoM - _rock.transform.position).magnitude < _m.Extent * 1.5 + 60) { packedUntil = false; if (lost < 0) lost = Time.realtimeSinceStartup - t0; }
                return _m.HasFailed || active;
            }, 120, "the module to take over");
            Check(!_m.HasFailed, _tag + " took over after a load in " + F(Time.realtimeSinceStartup - t0, "F1") + " s, " + _m.Error);
            if (_m.Current != null && _m.Current.Chunks.Count > 0) Check(packedUntil, _tag + " no physics for a craft at the rock before the colliders" + (packedUntil ? "" : ", but after " + F(lost, "F1") + " s"));
            _col = _m.Collision; _field = _m.Field;
            yield return Until(() => !_craft.packed && !_rock.vessel.packed && _rock.rb != null && !_rock.rb.isKinematic, 60, "unpacking");
            foreach (Vessel v in FlightGlobals.VesselsLoaded) Ranges(v);
            yield return Steps(20);
        }

        private Vector3 InRock(Vessel v) => _rock.transform.InverseTransformPoint(v.rootPart.transform.position);

        // Dug, hollow and lived in: the state every part starts from.
        private IEnumerator StartState()
        {
            yield return Adopt(false);
            yield return Cave();
            _rockId = _ast.id; _craftId = _homeCraft = _craft.id; _observerId = _observer.id;
            Place(_craft, _chamber, Vector3.right, Vector3.zero);
            yield return Steps(20);
            yield return Settled();
        }

        private IEnumerator Saving()
        {
            if (Only.Contains("bare")) { yield return Guarded(BareFrames(), "bare"); yield break; }
            if (Only.Contains("lumpy")) Lumpy();
            yield return StartState();
            if (Only.Contains("frames"))
            {
                MakeOutside(); yield return Steps(20); SaveAs("m4out");
                Place(_craft, _chamber, Vector3.right, Vector3.zero); yield return Steps(20);
                yield return Guarded(LoadFrames(), "frames"); yield break;
            }
            if (Only.Contains("import")) yield return Guarded(Import(), "cross-game");
            if (Only.Contains("import")) yield break;
            SaveAs("m4a");
            if (Want("quick")) yield return Guarded(Quick(), "quick");
            if (Want("config")) yield return Guarded(Config(), "config");
            if (Want("far")) yield return Guarded(FarAway(false), "far");
            if (Want("farjump")) yield return Guarded(FarAway(true), "farjump");
            if (Want("dock")) yield return Guarded(Docking(), "dock");
            if (Want("failing")) yield return Guarded(FailingSave(), "failing");
            if (Want("rate")) yield return Guarded(Rate(), "rate");
            if (Want("scenes")) yield return Guarded(Scenes(), "scenes");
            if (Want("unload")) yield return Guarded(Unloading(), "unload");
            if (Want("corrupt")) yield return Guarded(Corrupt(), "corrupt");
            if (Want("nomod")) yield return Guarded(NoMod(), "nomod");
            if (Want("many")) yield return Guarded(Many(), "many");
            if (Want("clawed")) yield return Guarded(Clawed(), "clawed");
        }

        // where the game thinks things are, against where they are
        private void Where(string when)
        {
            Vector3d live = _craft.rootPart.transform.position - _rock.transform.position;
            Vector3d byOrbit = (_craft.orbit.getRelativePositionAtUT(Planetarium.GetUniversalTime()) - _rock.vessel.orbit.getRelativePositionAtUT(Planetarium.GetUniversalTime())).xzy;
            Trace("NOTE where " + when + ": root to root " + F(live.magnitude) + " m, CoM to CoM " + F((_craft.CoMD - _rock.vessel.CoMD).magnitude) + ", by orbits " + F(byOrbit.magnitude)
                + "; rock CoM from root " + F((_rock.vessel.CoMD - (Vector3d)_rock.transform.position).magnitude) + ", localCoM " + F(_rock.vessel.localCoM.magnitude) + ", body CoM " + F(_rock.rb.centerOfMass.magnitude) + ", CoMOffset " + F(_rock.CoMOffset.magnitude)
                + "; turned " + F(Quaternion.Angle(_rock.vessel.srfRelRotation, Quaternion.Inverse(_rock.vessel.mainBody.bodyTransform.rotation) * _rock.transform.rotation)) + " deg");
        }

        private IEnumerator Quick()
        {
            Where("before saving");
            string h1 = Hashes(); Vector3 at = InRock(_craft); int parts = _craft.parts.Count;
            SaveAs("m4a");
            yield return LoadBack("m4a");
            yield return Settled();
            string h2 = Hashes();
            Where("after loading");
            Check(h1 == h2 && !h1.Contains(" of 0"), _tag + " quicksave and load: " + h1 + " -> " + h2);
            float moved = (InRock(_craft) - at).magnitude, speed = (_craft.rootPart.rb.velocity - _rock.rb.GetPointVelocity(_craft.rootPart.transform.position)).magnitude;
            Check(_craft.id == _craftId && _craft.parts.Count == parts && moved < 0.2f && Fullest(_craft) < 0, _tag + " craft in the tunnel: " + _craft.parts.Count + " of " + parts + " parts, moved " + F(moved) + " m, " + F(speed) + " m/s, field " + F(Fullest(_craft), "F2"));
            yield return Steps(250);
            Check(_craft != null && _craft.parts.Count == parts && (InRock(_craft) - at).magnitude < 0.5f, _tag + " 5 s later: " + _craft.parts.Count + " parts, moved " + F((InRock(_craft) - at).magnitude) + " m");
            Same("after a load", _chamber);
            // a save with a dig in progress and one queued: only what is shown
            int n = _m.Surface.Digs;
            _m.Surface.HoldSwap = true;
            _m.DigSphere(P(_chamber + new Vector3(0, 5, 0)), 3);
            yield return Until(() => _m.Surface.SwapPending, 20, "the dig to be ready");
            _m.DigSphere(P(_chamber + new Vector3(0, -5, 0)), 3);
            string during = Hashes();
            SaveAs("m4b");
            _m.Surface.HoldSwap = false;
            yield return Dug(n, 2);
            yield return Settled();
            string after = Hashes();
            Check(during == h1 && after != h1, _tag + " while a dig was in progress: " + during + ", when done: " + after);
            SaveAs("m4c");
            yield return LoadBack("m4b"); yield return Settled();
            Check(Hashes() == h1, _tag + " save during a dig loads as before the dig: " + Hashes());
            yield return LoadBack("m4c"); yield return Settled();
            Check(Hashes() == after, _tag + " later save: " + Hashes());
            yield return LoadBack("m4a"); yield return Settled();
            Check(Hashes() == h1, _tag + " reverted to the older save: " + Hashes());
            // for the other game
            string from = KSPUtil.ApplicationRootPath + "saves/" + Save + "/m4a.sfs", to = KSPUtil.ApplicationRootPath + "saves/cross-" + Mine;
            Directory.CreateDirectory(to);
            File.Copy(from, to + "/persistent.sfs", true);
            File.WriteAllText(to + "/hash.txt", h1 + "|" + _craftId + "|" + _observerId + "|" + string.Join("|", new[] { _chamber.x, _chamber.y, _chamber.z }.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).ToArray()));
        }

        private IEnumerator Import()
        {
            string dir = KSPUtil.ApplicationRootPath + "saves/cross-" + Other;
            string[] p = File.ReadAllText(dir + "/hash.txt").Split('|');
            _craftId = new Guid(p[1]); _observerId = new Guid(p[2]);
            _chamber = new Vector3(Num(p[3]), Num(p[4]), Num(p[5]));
            yield return LoadBack("persistent", "cross-" + Other);
            yield return Settled();
            Check(Hashes() == p[0], _tag + " save from " + Other + ": " + p[0] + " -> " + Hashes());
            Check(_craft.id == _craftId && _craft.parts.Count == 4 && Fullest(_craft) < 0, _tag + " craft in its tunnel, " + _craft.parts.Count + " parts, field " + F(Fullest(_craft), "F2"));
            Same("from the other game", _chamber);
        }
        private static float Num(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        private IEnumerator Scenes()
        {
            string h = Hashes(); Vector3 at = InRock(_craft);
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            _col = null; _field = null;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space centre");
            yield return new WaitForSecondsRealtime(8);
            yield return LoadBack("persistent");
            yield return Settled();
            Check(Hashes() == h && _craft.parts.Count == 4 && (InRock(_craft) - at).magnitude < 0.5f, _tag + " space centre and back: " + h + " -> " + Hashes() + ", craft moved " + F((InRock(_craft) - at).magnitude) + " m");
        }

        private IEnumerator Unloading()
        {
            string h = Hashes();
            var old = _m;
            Vessel craft = _craft;
            Free();
            foreach (Vessel v in FlightGlobals.VesselsLoaded.ToList()) if (v != craft && v != _ast) v.Die();
            _observer = null;
            _ast.vesselRanges.orbit.load = 2000; _ast.vesselRanges.orbit.unload = 2500; _ast.vesselRanges.orbit.pack = 350;
            Place(craft, _outward * (_mouth.magnitude + 150), Vector3.right, Vector3.zero);
            yield return Steps(10);
            Vessel ast = _ast;
            _col = null; _field = null;
            craft.SetPosition(craft.transform.position + WorldDir(_outward) * 3000);
            yield return Until(() => !ast.loaded, 30, "the rock to unload");
            yield return Steps(50);
            Check(!ast.loaded && old == null, _tag + " rock unloaded at " + F((ast.GetWorldPos3D() - craft.GetWorldPos3D()).magnitude, "F0") + " m");
            ProtoPartModuleSnapshot snap = ast.protoVessel.protoPartSnapshots[0].FindModule("ModuleVolumetricAsteroid");
            Check(snap != null && snap.moduleValues.HasValue(ModuleVolumetricAsteroid.DataKey), _tag + " unloaded rock keeps its data");
            Vector3d to = ast.GetWorldPos3D() - craft.GetWorldPos3D();
            craft.SetPosition(craft.transform.position + (Vector3)(to.normalized * (to.magnitude - 250)));
            yield return Until(() => ast.loaded && ast.rootPart != null, 60, "the rock to load");
            yield return Found();
            yield return Settled();
            Check(Hashes().Split(' ')[0] == h.Split(' ')[0] && _m != old, _tag + " rock loaded again: " + h + " -> " + Hashes());
            Same("after unloading", _chamber);
            yield return LoadBack("m4a"); yield return Settled();
        }

        private void EditSave(string from, string to, Action<ConfigNode> act)
        {
            string dir = KSPUtil.ApplicationRootPath + "saves/" + Save + "/";
            ConfigNode root = ConfigNode.Load(dir + from + ".sfs");
            foreach (ConfigNode v in root.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL"))
                foreach (ConfigNode p in v.GetNodes("PART"))
                    foreach (ConfigNode m in p.GetNodes("MODULE").ToList())
                        if (m.GetValue("name") == "ModuleVolumetricAsteroid") act(m);
            root.Save(dir + to + ".sfs");
        }

        private IEnumerator Corrupt()
        {
            SaveAs("m4d");
            string clean = null;
            foreach (string kind in new[] { "cut", "changed", "newer", "comment" })
            {
                string bad = null;
                EditSave("m4d", "m4e", m =>
                {
                    string d = m.GetValue(ModuleVolumetricAsteroid.DataKey);
                    bad = kind == "cut" ? d.Substring(0, d.Length / 2) : kind == "changed" ? d.Substring(0, 500) + (d[500] == 'A' ? 'B' : 'A') + d.Substring(501) : kind == "newer" ? d.Substring(0, 2) + "EJ" + d.Substring(4) : d.Substring(0, 100) + "!" + d.Substring(101);
                    m.SetValue(ModuleVolumetricAsteroid.DataKey, bad);
                });
                int warnings = 0, errors = 0;
                string warning = "";
                Application.LogCallback log = (s, st, type) => { if (s.Contains("saved digs that can't")) { warnings++; warning = s; } if (type == LogType.Exception) errors++; };
                Application.logMessageReceived += log;
                // no craft in the rock: an undug rock has no tunnel
                string back = null;
                _craftId = _observerId;
                yield return LoadBack("m4e");
                Application.logMessageReceived -= log;
                yield return Settled();
                AsteroidSave now = _m.Current;
                clean = clean ?? now.Hash().ToString("X16");
                SaveAs("m4f");
                EditSave("m4f", "m4g", m => back = m.GetValue(ModuleVolumetricAsteroid.UnreadableKey));
                Check(warnings == 1 && errors == 0 && now.Chunks.Count == 0 && now.Hash().ToString("X16") == clean && back == bad && !_m.HasFailed, _tag + " " + kind + ": " + warnings + " warning, " + errors + " exceptions, " + now.Chunks.Count + " edited chunks, data kept " + (back == bad) + ": " + warning);
            }
        }

        private IEnumerator NoMod()
        {
            double mass = -1, ore = -1;
            SaveAs("m4h");
            string dir = KSPUtil.ApplicationRootPath + "saves/" + Save + "/";
            // as a save made without the mod: no such module at all
            ConfigNode bare = ConfigNode.Load(dir + "m4h.sfs");
            foreach (ConfigNode v in bare.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL"))
                foreach (ConfigNode p in v.GetNodes("PART"))
                    for (int i = 0; i < p.nodes.Count; i++)
                        if (p.nodes[i].name == "MODULE" && p.nodes[i].GetValue("name") == "ModuleVolumetricAsteroid") { p.nodes.Remove(p.nodes[i]); i--; }
            bare.Save(dir + "m4i.sfs");
            Check(!File.ReadAllText(dir + "m4i.sfs").Contains("ModuleVolumetricAsteroid"), _tag + " save without the mod's module");
            Func<double> threshold = () => _rock.FindModuleImplementing<ModuleAsteroidInfo>().massThresholdVal;
            mass = _rock.mass; ore = threshold();
            _craftId = _observerId;
            yield return LoadBack("m4i");
            yield return Settled();
            Check(mass > 0 && _rock.mass == (float)mass && threshold() == ore && _m.Shown && _m.Current.Chunks.Count == 0, _tag + " converted: mass " + mass + " -> " + _rock.mass + ", ore limit " + ore + " -> " + threshold() + ", edits " + _m.Current.Chunks.Count);
            SaveAs("m4j");
            yield return LoadBack("m4j");
            Check(_m.Current.Hash() != 0 && _rock.mass == (float)mass, _tag + " and saved again");
        }

        private IEnumerator Many()
        {
            yield return Back();
            int n = _m.Surface.Digs;
            var rng = new System.Random(4);
            int asked = 0;
            for (int i = 0; i < 200; i++)
            {
                Double3 d = new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized;
                double far = _m.Extent;
                while (far > 5 && _m.Field.Shape.Evaluate(d * far) < 0) far -= 0.5;
                if (_m.DigSphere(d * (far - 3), 3)) asked++;
                if (i % 4 == 3) yield return null;
            }
            yield return Dug(n, asked, 120);
            SaveAs("m4k"); // right after the last dig: the save waits
            yield return Settled();
            string h = Hashes();
            float worst = 0;
            yield return Steps(50);
            SaveAs("m4k2");
            Trace("NOTE file " + new FileInfo(KSPUtil.ApplicationRootPath + "saves/" + Save + "/m4k2.sfs").Length + " bytes");
            var w = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 60; i++) { yield return null; worst = Math.Max(worst, Time.unscaledDeltaTime); }
            Data("frames after the save", F(worst * 1000, "F1") + " ms at worst");
            AsteroidSave now = _m.Current;
            w.Restart(); string t = now.ToText(); double write = w.Elapsed.TotalMilliseconds;
            w.Restart(); AsteroidSave.FromText(t); double read = w.Elapsed.TotalMilliseconds;
            Data("200 digs", t.Length + " characters, written in " + F(write, "F1") + " ms, read in " + F(read, "F1") + " ms");
            now.Chunks = new Dictionary<ChunkCoord, sbyte[]>();
            Data("undug", now.ToText().Length + " characters");
            yield return LoadBack("m4k2");
            worst = 0;
            yield return Settled();
            Check(asked == 200 && Hashes().Split(' ')[0] == h.Split(' ')[0], _tag + " " + asked + " digs: " + h + " -> " + Hashes() + ", built in the background in " + F(_m.BuildMs, "F0") + " ms, worst upload " + F(_m.Surface.WorstUploadMs, "F1") + " ms, swap " + F(_m.Surface.LastSwapMs, "F1") + " ms");
        }

        // to the state with the craft in the cave, after parts that looked at it from another craft
        private IEnumerator Back()
        {
            _craftId = _homeCraft != Guid.Empty ? _homeCraft : _craftId;
            yield return LoadBack("m4a");
            yield return Settled();
        }
        private Guid _homeCraft;

        private IEnumerator Clawed()
        {
            yield return Back();
            if (_impactor == null) yield return Spawn("impactor", VesselType.Probe, -100, Stack("trussPiece1x"), v => _impactor = v);
            _craft = FlightGlobals.ActiveVessel;
            _parking = _outward * (_mouth.magnitude + 90);
            yield return Steps(20);
            _whileClawed = SaveClawed;
            yield return Bounded(Claw(), "claw", 400);
            _whileClawed = null;
        }

        private IEnumerator SaveClawed(Part[] ship, Part core)
        {
            string before = Hashes();
            int n = _m.Surface.Digs;
            _m.DigSphere(P(_chamber + new Vector3(0, 5, 0)), 3);
            yield return Dug(n, 1);
            yield return Settled();
            string h = Hashes();
            int parts = _rock.vessel.parts.Count;
            Vector3 at = _rock.transform.InverseTransformPoint(core.transform.position);
            uint coreId = core.flightID;
            SaveAs("m4l");
            _craftId = _rock.vessel.id;
            yield return LoadBack("m4l");
            yield return Settled();
            Part c2 = _rock.vessel.parts.FirstOrDefault(p => p.flightID == coreId);
            Check(c2 != null, _tag + " ship still on the rock after the load");
            float moved = (_rock.transform.InverseTransformPoint(c2.transform.position) - at).magnitude;
            Check(h != before && Hashes() == h && _rock.vessel.parts.Count == parts && moved < 0.1f, _tag + " saved while attached: " + h + " -> " + Hashes() + ", " + _rock.vessel.parts.Count + " of " + parts + " parts, moved " + F(moved) + " m");
            Same("with the ship attached, after a load", _chamber);
            ModuleGrappleNode g = _rock.vessel.FindPartModuleImplementing<ModuleGrappleNode>();
            string state = g.state;
            g.Release();
            yield return Steps(100);
            Check(g.vessel != _rock.vessel && g.part != null && g.vessel.parts.Count == parts - 1 && Hashes() == h, _tag + " released (was " + state + "): ship of " + g.vessel.parts.Count + " parts, rock " + Hashes());
            SaveAs("m4m");
            _craftId = g.vessel.id;
            yield return LoadBack("m4m");
            yield return Settled();
            Check(Hashes() == h && _craft.parts.Count == parts - 1, _tag + " saved after the release: " + Hashes() + ", ship of " + _craft.parts.Count + " parts");
        }

        private static void Lumpy()
        {
            ConfigNode n = GameDatabase.Instance.GetConfigNodes(ShapeRecipe.NodeName).First(c => c.GetValue("name") == "devLumpy").CreateCopy();
            n.name = ShapeRecipe.NodeName;
            n.SetValue("classes", "F");
            Recipes.All.Clear();
            Recipes.All.Add(ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n)));
        }

        // The configs say something else after saving.
        private IEnumerator Config()
        {
            yield return Back();
            string h = Hashes(), recipe = _m.RecipeName;
            bool lumpy = Only.Contains("lumpy");
            if (lumpy) Recipes.Reload(); else Lumpy();
            yield return LoadBack("m4a"); yield return Settled();
            Check(Hashes() == h && _m.RecipeName == recipe && (recipe == "devLumpy") == lumpy, _tag + " recipes changed after saving, still " + _m.RecipeName + ": " + h + " -> " + Hashes());
            if (lumpy) Lumpy(); else Recipes.Reload();
        }

        // The craft stays in the tunnel while both unload, and is there when the player comes back.
        private IEnumerator FarAway(bool jump)
        {
            yield return Back();
            string h = Hashes(); Vector3 at = InRock(_craft);
            Vessel craft = _craft, ast = _ast, obs = _observer;
            Place(obs, _outward * (_mouth.magnitude + 150), Vector3.up, Vector3.zero);
            yield return Steps(10);
            FlightGlobals.ForceSetActiveVessel(obs);
            foreach (Vessel v in FlightGlobals.Vessels.ToList()) if (v.loaded && v != craft && v != ast && v != obs) v.Die();
            _impactor = null;
            yield return Steps(20);
            foreach (Vessel v in new[] { craft, ast }) { v.vesselRanges.orbit.load = 2000; v.vesselRanges.orbit.unload = 2500; v.vesselRanges.orbit.pack = 350; v.vesselRanges.orbit.unpack = 300; }
            _col = null; _field = null;
            obs.SetPosition(obs.transform.position + WorldDir(_outward) * 3000);
            yield return Until(() => !ast.loaded && !craft.loaded, 30, "both to unload");
            yield return Steps(100);
            Vector3d to = ast.GetWorldPos3D() - obs.GetWorldPos3D();
            Check(FlightGlobals.ActiveVessel == obs && to.magnitude > 2500, _tag + " rock and the craft in its tunnel unloaded at " + F(to.magnitude, "F0") + " m");
            if (!jump)
            {
                // as a player comes: it loads first, and gets physics much nearer
                obs.SetPosition(obs.transform.position + (Vector3)(to.normalized * (to.magnitude - 1500)));
                yield return Until(() => ast.loaded && craft.loaded, 60, "both to load");
                yield return new WaitForSecondsRealtime(3);
                Check(ast.packed && craft.packed, _tag + " both loaded and packed at 1500 m");
                to = ast.GetWorldPos3D() - obs.GetWorldPos3D();
            }
            obs.SetPosition(obs.transform.position + (Vector3)(to.normalized * (to.magnitude - 250)));
            yield return Until(() => ast.loaded && ast.rootPart != null && craft.loaded && craft.rootPart != null, 60, "both to load");
            _craft = craft;
            yield return Found(true);
            yield return Settled();
            Check(Hashes() == h && craft.parts.Count == 4 && (InRock(craft) - at).magnitude < 0.2f && Fullest(craft) < 0, _tag + " craft in the tunnel while the rock was unloaded" + (jump ? ", loaded at 250 m: " : ": ") + h + " -> " + Hashes() + ", " + craft.parts.Count + " parts, moved " + F((InRock(craft) - at).magnitude) + " m, field " + F(Fullest(craft), "F2"));
            Same("after both unloaded", _chamber);
        }

        private IEnumerator Docking()
        {
            yield return Back();
            string h = Hashes();
            Vessel a = null, b = null;
            yield return Spawn("dock a", VesselType.Probe, -60, Stack("probeCoreHex_v2", "up:dockingPort2"), v => a = v);
            yield return Spawn("dock b", VesselType.Probe, -80, Stack("probeCoreHex_v2", "up:dockingPort2"), v => b = v);
            Vector3 side = Vector3.Cross(_outward, Vector3.up).normalized, place = _outward * (_mouth.magnitude + 15);
            Func<Vessel, ModuleDockingNode> port = v => v.FindPartModuleImplementing<ModuleDockingNode>();
            Place(a, place, side, Vector3.zero);
            Place(b, place + side * 6, -side, Vector3.zero);
            yield return Steps(5);
            float gap = Vector3.Dot(port(b).nodeTransform.position - port(a).nodeTransform.position, WorldDir(side));
            Place(a, place, side, Vector3.zero);
            Place(b, place + side * (6 - gap + 0.2f), -side, -side * 0.15f);
            Vessel va = a, vb = b;
            for (int i = 0; i < 200 && va.parts.Count == 2 && vb.parts.Count == 2; i++) yield return Steps(1);
            if (va.parts.Count == 2 && vb.parts.Count == 2)
            {
                // the ports of these bare test ships don't catch each other by themselves
                Trace("NOTE dock: joined by the game's own call, ports " + port(va).state + " " + port(vb).state);
                port(vb).DockToVessel(port(va));
            }
            yield return Steps(100);
            Vessel ship = va != null && va.parts.Count == 4 ? va : vb;
            uint id = ship.rootPart.flightID;
            Vector3 at = InRock(ship);
            Check(ship.parts.Count == 4 && Hashes() == h, _tag + " two ships docked at the rock: " + ship.parts.Count + " parts, " + Hashes());
            SaveAs("m4n");
            _craftId = ship.id;
            yield return LoadBack("m4n"); yield return Settled();
            Check(_craft.parts.Count == 4 && _craft.rootPart.flightID == id && Hashes() == h && (InRock(_craft) - at).magnitude < 0.5f, _tag + " saved docked: " + _craft.parts.Count + " parts, moved " + F((InRock(_craft) - at).magnitude) + " m, " + Hashes());
            ModuleDockingNode d = _craft.parts.SelectMany(p => p.FindModulesImplementing<ModuleDockingNode>()).First(x => x.vesselInfo != null);
            string was = d.state;
            d.Undock();
            yield return Steps(150);
            Check(_craft.parts.Count == 2 && Hashes() == h, _tag + " undocked (was " + was + "): " + _craft.parts.Count + " parts, " + Hashes());
            SaveAs("m4o");
            yield return LoadBack("m4o"); yield return Settled();
            Check(_craft.parts.Count == 2 && Hashes() == h, _tag + " saved undocked: " + _craft.parts.Count + " parts, " + Hashes());
        }

        // The surface has failed, the colliders stay for the craft in the tunnel.
        private IEnumerator FailingSave()
        {
            yield return Back();
            string h = Hashes().Split(' ')[0];
            _m.Surface.Failed(new Exception("made by the test"));
            yield return Steps(50);
            Check(!_m.HasFailed && !_m.Shown && _m.Error == "made by the test", _tag + " failing, craft in the tunnel: " + _m.Error);
            SaveAs("m4p");
            yield return LoadBack("m4p"); yield return Settled();
            Check(Hashes().Split(' ')[0] == h && _m.Shown, _tag + " saved while failing: " + h + " -> " + Hashes());
            Check(_craft.parts.Count == 4 && Fullest(_craft) < 0, _tag + " and the craft in its tunnel: " + _craft.parts.Count + " parts, field " + F(Fullest(_craft), "F2"));
        }

        // What a save costs the main thread while digging goes on.
        private IEnumerator Rate()
        {
            yield return Back();
            var rng = new System.Random(4);
            var cost = new List<double>();
            int sync = _m.SyncEncodes;
            for (int i = 0; i < 240; i++)
            {
                Double3 d = new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized;
                double far = _m.Extent;
                while (far > 5 && _m.Field.Shape.Evaluate(d * far) < 0) far -= 0.5;
                _m.DigSphere(d * (far - 3), 3);
                yield return Steps(5);
                if (i < 20 || i % 10 != 9) continue;
                var w = System.Diagnostics.Stopwatch.StartNew();
                _m.OnSave(new ConfigNode("MODULE"));
                cost.Add(w.Elapsed.TotalMilliseconds);
            }
            AsteroidSave now = _m.Current;
            Check(_m.SyncEncodes > sync && cost.Count > 10, _tag + " " + (_m.SyncEncodes - sync) + " saves while digging, " + now.Chunks.Count + " chunks, " + _m.SavedLength + " characters");
            Data("saving while digging", "ms: " + string.Join(" ", cost.Select(c => F(c, "F1")).ToArray()));
            ulong wasHash = now.Hash();
            string t = now.ToText();
            _m.OnSave(new ConfigNode("MODULE"));
            yield return Settled();
            Check(AsteroidSave.FromText(t).Hash() == wasHash, _tag + " text reads back");
            yield return LoadBack("m4a");
        }
    }
}
