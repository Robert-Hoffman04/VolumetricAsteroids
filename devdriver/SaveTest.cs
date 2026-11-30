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
            ulong h = 0; int n = 0;
            foreach (ChunkCoord c in _col.Loaded.Where(c => Touches(c, P(_chamber), 20)).OrderBy(c => c.X).ThenBy(c => c.Y).ThenBy(c => c.Z)) { n++; h = unchecked(h * 31 + _col.Surface(c).Hash()); }
            return FieldHash() + " colliders " + h.ToString("X16") + " of " + n + ", " + (_m.Edits.Leaves + _m.Edits.Voids) + " edited chunks";
        }

        private string FieldHash()
        {
            ulong h = 14695981039346656037;
            var samples = new sbyte[4096];
            foreach (var n in _m.Edits.All()) // always in the same order
            {
                h = unchecked((h ^ (ulong)(n.Coord.GetHashCode() * 31 + n.Level)) * 1099511628211);
                n.Node.Expand(samples);
                foreach (sbyte v in samples) h = unchecked((h ^ (byte)v) * 1099511628211);
            }
            return h.ToString("X16");
        }

        private string SaveDir { get { return KSPUtil.ApplicationRootPath + "saves/" + Save + "/"; } }
        private string DigDir { get { return SaveDir + DigFolder.Name + "/"; } }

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
            Data("save " + name, F(w.Elapsed.TotalMilliseconds, "F1") + " ms in all, asteroid " + _m.SavedLength + " bytes in " + _m.DigsName + ", made in " + F(_m.EncodeMs, "F1") + " ms, waited for " + _m.SyncEncodes);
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
            if (Only.Contains("huge")) foreach (Vessel v in FlightGlobals.VesselsLoaded) Ranges(v); // its centre is further away than the game gives physics
            yield return Until(() =>
            {
                if (_m == null) return true;
                bool active = _m.Collision != null && _m.Collision.Active;
                if (!active && !_craft.packed && _craft != _rock.vessel && (_craft.CoM - _rock.transform.position).magnitude < _m.Extent * 1.5 + 60) { packedUntil = false; if (lost < 0) lost = Time.realtimeSinceStartup - t0; }
                return _m.HasFailed || active;
            }, 120, "the module to take over");
            Check(!_m.HasFailed, _tag + " took over after a load in " + F(Time.realtimeSinceStartup - t0, "F1") + " s, " + _m.Error);
            if (_m.Edits != null && _m.Field.EditedChunkCount > 0) Check(packedUntil, _tag + " no physics for a craft at the rock before the colliders" + (packedUntil ? "" : ", but after " + F(lost, "F1") + " s"));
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
            if (Only.Contains("huge")) { yield return Guarded(Huge(), "huge"); yield break; }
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
            if (Want("cycles")) yield return Guarded(Cycles(), "cycles");
            if (Want("config")) yield return Guarded(Config(), "config");
            if (Want("far")) yield return Guarded(FarAway(false), "far");
            if (Want("farjump")) yield return Guarded(FarAway(true), "farjump");
            if (Want("dock")) yield return Guarded(Docking(), "dock");
            if (Want("failing")) yield return Guarded(FailingSave(), "failing");
            if (Want("rate")) yield return Guarded(Rate(), "rate");
            if (Want("scenes")) yield return Guarded(Scenes(), "scenes");
            if (Want("unload")) yield return Guarded(Unloading(), "unload");
            if (Want("corrupt")) yield return Guarded(Corrupt(), "corrupt");
            if (Want("cleanup")) yield return Guarded(Cleanup(), "cleanup");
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
                + "; rock CoM from root " + F((_rock.vessel.CoMD - (Vector3d)_rock.transform.position).magnitude) + ", localCoM " + F(_rock.vessel.localCoM.magnitude) + ", body CoM " + F(_rock.rb.centerOfMass.magnitude) + ", set " + _rock.FindModuleImplementing<ModuleVolumetricAsteroid>().CentreSets + " of " + _rock.FindModuleImplementing<ModuleVolumetricAsteroid>().KeepCentreCalls + ", CoMOffset " + F(_rock.CoMOffset.magnitude)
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
            Directory.CreateDirectory(to + "/" + DigFolder.Name);
            File.Copy(DigDir + _m.DigsName, to + "/" + DigFolder.Name + "/" + _m.DigsName, true);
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
            Check(_craft.id == _craftId && _craft.parts.Count == 4 && Fullest(_craft) < 0 && (InRock(_craft) - _chamber).magnitude < 0.1f, _tag + " craft in its tunnel, " + F((InRock(_craft) - _chamber).magnitude, "F4") + " m off, " + _craft.parts.Count + " parts, field " + F(Fullest(_craft), "F2"));
            Same("from the other game", _chamber);
        }
        private static float Num(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        private IEnumerator Scenes()
        {
            yield return Back(); // docking before this leaves the craft moving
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

        // Saved again after every load, so that errors add up. First the rock still, then turning, then with another centre of mass.
        private IEnumerator Cycles()
        {
            Vector3 first = InRock(_craft);
            for (int i = 0; i < 12; i++)
            {
                bool scene = i % 2 == 1, turning = i >= 6, moved = i >= 9;
                if (i == 9) { _rock.CoMOffset = new Vector3(3, -4, 2); ModuleVolumetricAsteroid.TestCentre = _rock.CoMOffset; yield return Steps(20); Where("centre moved"); }
                if (turning)
                {
                    Vector3 spin = _rock.transform.TransformDirection(new Vector3(0.004f, 0.003f, 0));
                    foreach (Part p in _craft.parts.Concat(new[] { _rock }))
                        if (p.rb != null) { p.rb.angularVelocity = spin; p.rb.velocity = _rock.rb.velocity + Vector3.Cross(spin, p.rb.worldCenterOfMass - _rock.rb.worldCenterOfMass); }
                    yield return Steps(5);
                }
                Vector3 at = InRock(_craft);
                SaveAs("cyc");
                // the game stops a rock's turning on a load, but a craft keeps its way along
                Vector3 way = _rock.transform.InverseTransformDirection((Vector3)(_craft.orbit.GetVel() - _rock.vessel.orbit.GetVel()));
                double ut = Planetarium.GetUniversalTime();
                if (scene)
                {
                    _col = null; _field = null;
                    HighLogic.LoadScene(GameScenes.SPACECENTER);
                    yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space centre");
                    yield return new WaitForSecondsRealtime(4);
                }
                yield return LoadBack("cyc");
                yield return Settled();
                Vector3 free = way * (float)(Planetarium.GetUniversalTime() - ut);
                if (turning) at += free;
                float one = (InRock(_craft) - at).magnitude, all = (InRock(_craft) - first).magnitude;
                Check(_craft.parts.Count == 4 && one < 0.05f && Fullest(_craft) < 0, _tag + " cycle " + (i + 1) + (scene ? " by the space centre" : " quickload") + (turning ? ", rock turning" : "") + (moved ? ", centre moved" : "") + ": " + (turning ? F(free.magnitude, "F4") + " m under way, off that by " : "") + F(one, "F4") + " m, since the first " + F(all, "F4") + " m");
                if (!turning) Check(all < 0.05f, _tag + " drift in all after " + (i + 1) + " cycles");
                Where("cycle " + (i + 1));
            }
            ModuleVolumetricAsteroid.TestCentre = null;
            yield return LoadBack("m4a");
            yield return Settled();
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
            Check(snap != null && snap.moduleValues.HasValue(ModuleVolumetricAsteroid.DigsKey), _tag + " unloaded rock keeps its data");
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

        private int _warnings, _errors;
        private string _warning;
        private void Listen(string s, string st, LogType type)
        {
            if (type == LogType.Warning && s.StartsWith("[VolumetricAsteroids]")) { _warnings++; _warning = s; }
            if (type == LogType.Exception) _errors++;
        }

        private IEnumerator Corrupt()
        {
            SaveAs("m4d");
            byte[] good = File.ReadAllBytes(DigDir + _m.DigsName);
            int had = _m.Field.EditedChunkCount, number = 0;
            foreach (string kind in new[] { "cut", "changed", "newer", "empty", "absent", "path", "shape" })
            {
                string name = "deadbeef-000000000000000" + (++number) + DigFolder.Extension;
                byte[] bad = (byte[])good.Clone();
                if (kind == "cut") bad = bad.Take(bad.Length / 2).ToArray();
                if (kind == "changed") bad[bad.Length / 3] ^= 8;
                if (kind == "newer") bad[3]++;
                if (kind == "empty") bad = new byte[0];
                if (kind == "shape") { bad[16] ^= 1; DigFile.FixChecksums(bad); }
                if (kind == "path") name = "../m4d.sfs";
                else if (kind != "absent") File.WriteAllBytes(DigDir + name, bad);
                EditSave("m4d", "m4e", m => m.SetValue(ModuleVolumetricAsteroid.DigsKey, name));
                _warnings = _errors = 0; _warning = "";
                Application.logMessageReceived += Listen;
                // no craft in the rock: an undug rock has no tunnel
                _craftId = _observerId;
                yield return LoadBack("m4e");
                yield return Settled();
                Application.logMessageReceived -= Listen;
                int edits = _m.Field.EditedChunkCount;
                SaveAs("m4f");
                string back = null;
                EditSave("m4f", "m4g", m => back = m.GetValue(ModuleVolumetricAsteroid.DigsKey));
                Check(_warnings == 1 && _errors == 0 && edits == (kind == "shape" ? had : 0) && back == name && !_m.HasFailed, _tag + " " + kind + ": " + _warnings + " warning, " + _errors + " exceptions, " + edits + " edited chunks, name kept " + (back == name) + ": " + _warning);
                if (kind != "changed") continue;
                int n = _m.Surface.Digs;
                _m.DigSphere(P(_chamber), 3);
                yield return Dug(n, 1); yield return Settled();
                SaveAs("m4f");
                string kept = null;
                EditSave("m4f", "m4g", m => { back = m.GetValue(ModuleVolumetricAsteroid.DigsKey); kept = m.GetValue(ModuleVolumetricAsteroid.UnreadableKey); });
                Check(_m.Field.EditedChunkCount > 0 && back == _m.DigsName && back != name && kept == name, _tag + " dug after that: " + back + ", kept " + kept);
            }
        }

        private IEnumerator Menu(string load)
        {
            _col = null; _field = null;
            HighLogic.LoadScene(GameScenes.MAINMENU);
            yield return Until(() => HighLogic.LoadedScene == GameScenes.MAINMENU, 120, "main menu");
            yield return new WaitForSecondsRealtime(5);
            yield return LoadBack(load);
            yield return Settled();
        }

        private IEnumerator DigMore(Vector3 at, string name)
        {
            int n = _m.Surface.Digs;
            _m.DigSphere(P(_chamber + at), 3);
            yield return Dug(n, 1); yield return Settled();
            SaveAs(name);
        }

        private IEnumerator Cleanup()
        {
            yield return Back();
            SaveAs("m4q"); string a = _m.DigsName, h = Hashes();
            yield return DigMore(new Vector3(0, 5, 0), "m4r"); string b = _m.DigsName, hb = Hashes();
            yield return DigMore(new Vector3(0, -5, 0), "m4s"); string c = _m.DigsName;
            File.Delete(SaveDir + "m4s.sfs");
            Func<string, bool> has = n => File.Exists(DigDir + n);
            File.WriteAllText(DigDir + "readme.txt", "not ours");
            Check(a != b && b != c && has(a) && has(b) && has(c), _tag + " three versions: " + a + " " + b + " " + c);
            yield return LoadBack("m4q"); yield return Settled();
            Check(has(c), _tag + " a quickload deletes nothing");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space centre");
            yield return new WaitForSecondsRealtime(5);
            yield return LoadBack("m4q"); yield return Settled();
            Check(has(c), _tag + " scene changes delete nothing");
            string line = "";
            Application.LogCallback log = (s, st, t) => { if (s.Contains("dig files")) line += s; };
            Application.logMessageReceived += log;
            File.WriteAllText(SaveDir + "broken.sfs", "GAME\n{\n");
            yield return Menu("m4q");
            Check(has(a) && has(b) && has(c) && line.Contains("kept all"), _tag + " a damaged save keeps all: " + line);
            File.Delete(SaveDir + "broken.sfs"); line = "";
            // the game's own saves and backups may name it too
            Func<string, string> naming = n => string.Join(" ", Directory.GetFiles(SaveDir, "*.sfs", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains(n)).Select(f => Path.GetFileName(f)).ToArray());
            Trace("NOTE saves that name the third version: " + naming(c));
            foreach (string f in Directory.GetFiles(SaveDir, "*.sfs", SearchOption.AllDirectories)) if (File.ReadAllText(f).Contains(c)) File.Delete(f);
            yield return Menu("m4r");
            Check(has(a) && has(b) && !has(c) && File.Exists(DigDir + "readme.txt") && Hashes() == hb, _tag + " unused one deleted: " + has(a) + has(b) + !has(c) + " " + hb + " -> " + Hashes() + ", still named by: " + naming(c) + "; " + line);
            yield return LoadBack("m4q"); yield return Settled();
            Check(Hashes() == h, _tag + " the older save still has its digs: " + Hashes());
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            File.Delete(SaveDir + "m4r.sfs"); line = "";
            yield return Menu("m4q");
            // the game's own backups of persistent.sfs may still name it
            bool named = Directory.GetFiles(SaveDir, "*.sfs", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains(b));
            Check(has(a) && has(b) == named && Hashes() == h, _tag + " after deleting a quicksave (still named by a backup: " + named + "): " + line);
            Application.logMessageReceived -= log;
            string copy = KSPUtil.ApplicationRootPath + "saves/va-copy";
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
            Directory.CreateDirectory(copy);
            File.Copy(SaveDir + "m4q.sfs", copy + "/persistent.sfs");
            _warnings = _errors = 0; _warning = "";
            Application.logMessageReceived += Listen;
            _craftId = _observerId;
            yield return LoadBack("persistent", "va-copy"); yield return Settled();
            Application.logMessageReceived -= Listen;
            var node = new ConfigNode("MODULE");
            _m.OnSave(node);
            Check(_warnings == 1 && _errors == 0 && _m.Field.EditedChunkCount == 0 && node.GetValue(ModuleVolumetricAsteroid.DigsKey) == a && !Directory.Exists(copy + "/" + DigFolder.Name), _tag + " save copied without its files: " + _warnings + " warning, " + _errors + " exceptions: " + _warning);
            yield return Back();
            Check(Hashes() == h, _tag + " and the first game is as it was: " + Hashes());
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
            Check(mass > 0 && _rock.mass == (float)mass && threshold() == ore && _m.Shown && _m.Field.EditedChunkCount == 0, _tag + " converted: mass " + mass + " -> " + _rock.mass + ", ore limit " + ore + " -> " + threshold() + ", edits " + _m.Field.EditedChunkCount);
            SaveAs("m4j");
            yield return LoadBack("m4j");
            Check(_m.DigsName == null && _m.SavedLength == 0 && _rock.mass == (float)mass, _tag + " and saved again");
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
            var packer = new DigPacker(_m.Field.Shape, _m.Field.VoxelSize);
            w.Restart(); DigBytes t = packer.Pack(_m.Edits); double write = w.Elapsed.TotalMilliseconds;
            w.Restart(); packer.Pack(_m.Edits); double again = w.Elapsed.TotalMilliseconds;
            w.Restart(); DigFile file = DigFile.FromBytes(t.ToArray()); double read = w.Elapsed.TotalMilliseconds;
            w.Restart(); packer.Unpack(file, out bool same); double on = w.Elapsed.TotalMilliseconds;
            Data("200 digs", t.Length + " bytes, hash " + t.Hash.ToString("X16") + ", packed in " + F(write, "F1") + " ms, again in " + F(again, "F1") + " ms, read in " + F(read, "F1") + " ms, put on the rock in " + F(on, "F1") + " ms, same rock " + same);
            var bare = new ConfigNode("MODULE");
            _m.OnSave(bare);
            Data("module in the save", bare.ToString().Length + " characters, dug");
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

        // A hole of 600 m in a rock of 2 km: frames, memory, saving, loading, and its wall as a craft meets it.
        private IEnumerator Huge()
        {
            yield return Adopt(true);
            Vector3 centre = _mouth - _outward * 350, side = Vector3.Cross(_outward, Vector3.right).normalized;
            _rockId = _ast.id; _craftId = _homeCraft = _craft.id; _observerId = _observer.id;
            GC.Collect();
            long memory = GC.GetTotalMemory(true);
            var frames = new List<float>();
            var w = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) { yield return null; frames.Add(Time.unscaledDeltaTime * 1000); }
            Data("huge frames before", "median " + F(frames.OrderBy(x => x).ElementAt(50), "F1") + " ms, worst " + F(frames.Max(), "F1"));
            frames.Clear(); w.Restart();
            int digs = _m.Surface.Digs;
            bool asked = _m.DigCapsule(P(centre), P(centre), 300) & _m.DigCapsule(P(centre), P(_mouth + _outward * 4), 6);
            for (int i = 0; i < 20000 && _m.Surface.Digs < digs + 2 && w.Elapsed.TotalSeconds < 120; i++) { yield return null; frames.Add(Time.unscaledDeltaTime * 1000); }
            EditTree e = _m.Field.Edits;
            Check(asked && _m.Surface.Digs >= digs + 2 && _m.Field.Evaluate(P(centre)) < 0, _tag + " huge dig shown after " + F(w.Elapsed.TotalSeconds, "F2") + " s: " + e.Leaves + " chunks with samples, " + F(e.Voids, "F0") + " gone, " + e.Nodes + " nodes, " + F(e.Bytes / 1e6, "F1") + " MB of edits");
            Data("huge frames digging", frames.Count + " frames, median " + F(frames.OrderBy(x => x).ElementAt(frames.Count / 2), "F1") + " ms, worst " + string.Join(" ", frames.OrderByDescending(x => x).Take(4).Select(x => F(x, "F1")).ToArray()));
            GC.Collect();
            Data("huge memory", F((GC.GetTotalMemory(true) - memory) / 1e6, "F1") + " MB of managed memory more");
            yield return Until(() => !_m.Surface.Busy && !_m.EncodePending, 60, "data");
            SaveAs("m4h");
            _chamber = centre + side * 290;
            Place(_craft, _chamber, _outward, Vector3.zero);
            yield return Steps(50); yield return Until(() => !_m.Surface.Busy, 60, "surface");
            _col.Ensure(P(_chamber), 24);
            yield return Steps(5);
            Wall(centre, side, "dug");
            yield return Bump(centre, side);
            Place(_craft, _chamber, _outward, Vector3.zero);
            yield return Steps(5);
            SaveAs("m4h");
            string h = FieldHash(); Vector3 at = InRock(_craft); double ut = Planetarium.GetUniversalTime();
            yield return LoadBack("m4h"); yield return Until(() => !_m.Surface.Busy, 60, "surface");
            _col.Ensure(P(_chamber), 24);
            yield return Steps(5);
            Vector3 moved = InRock(_craft) - at;
            double time = Planetarium.GetUniversalTime() - ut;
            // 1.7 km from the rock's centre it is on another orbit, so it drifts without a load too
            Place(_craft, _chamber, _outward, Vector3.zero);
            yield return Steps(5);
            at = InRock(_craft); ut = Planetarium.GetUniversalTime();
            yield return Until(() => Planetarium.GetUniversalTime() - ut >= time, 60, "the drift");
            Vector3 drift = InRock(_craft) - at;
            Check(h == FieldHash() && (moved - drift).magnitude < 0.1f, _tag + " huge load: field " + h + " -> " + FieldHash() + ", craft moved " + moved.ToString("F3") + " m in " + F(time, "F2") + " s, without a load " + drift.ToString("F3"));
            Wall(centre, side, "loaded");
            yield return Bump(centre, side);
            // once more inside the hole costs nothing
            EditTree before = _m.Field.Edits; digs = _m.Surface.Digs; w.Restart();
            _m.DigCapsule(P(centre), P(centre), 250);
            yield return Until(() => _m.Surface.Digs > digs && !_m.Surface.Busy, 60, "the dig in nothing");
            Check(_m.Field.Edits == before, _tag + " huge dig in the hole changes nothing, " + F(w.Elapsed.TotalMilliseconds, "F0") + " ms");
        }

        private void Wall(Vector3 centre, Vector3 side, string when)
        {
            int hits = 0, right = 0; float worst = 0;
            for (int a = -6; a <= 6; a++)
                for (int b = -6; b <= 6; b++)
                {
                    Vector3 dir = (side * 290 + _outward * a * 1.5f + Vector3.right * b * 1.5f).normalized;
                    RaycastHit hit;
                    if (!Physics.Raycast(World(centre + dir * 288), WorldDir(dir), out hit, 25, 1 << 15 | 1 << 0, QueryTriggerInteraction.Ignore)) continue;
                    Part p = hit.collider.GetComponentInParent<Part>();
                    if (p != null && p.vessel == _craft) { hits++; right++; continue; }
                    hits++;
                    float off = Mathf.Abs((_rock.transform.InverseTransformPoint(hit.point) - centre).magnitude - 300);
                    if (off < 0.5f) right++;
                    worst = Mathf.Max(worst, off);
                }
            int n = 0, wrong = 0;
            var nets = new SurfaceNets();
            foreach (ChunkCoord c in _col.Loaded.ToList()) { ChunkMesh x = nets.Build(_m.Field, c); n++; if (x == null || x.Hash() != _col.Surface(c).Hash()) wrong++; }
            Check(hits == 169 && right == 169 && n > 0 && wrong == 0, _tag + " huge wall, " + when + ": " + hits + " of 169 rays meet something, " + right + " where they should, furthest off " + F(worst, "F3") + " m; " + n + " colliders, " + wrong + " unlike the field");
        }

        private IEnumerator Bump(Vector3 centre, Vector3 side)
        {
            Place(_craft, _chamber, _outward, side * 3);
            float far = 0, fastest = 0;
            for (int i = 0; i < 300; i++)
            {
                yield return Steps(1);
                far = Mathf.Max(far, (InRock(_craft) - centre).magnitude);
                fastest = Vector3.Dot(_rock.transform.InverseTransformDirection((Vector3)(_craft.rootPart.rb.velocity - _rock.rb.GetPointVelocity(_craft.rootPart.rb.position))), side);
            }
            Check(far > 291 && far < 300.5f && fastest < 1 && _craft.parts.Count > 1, _tag + " huge wall stops a craft at 3 m/s: furthest " + F(far, "F2") + " m from the centre of a hole of 300, then " + F(fastest, "F2") + " m/s, " + _craft.parts.Count + " parts");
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
            _rock = ast.rootPart; _craft = craft; if (craft.rootPart != null && _rock.rb != null) Where("as loaded, packed " + _rock.vessel.packed);
            yield return Found(true);
            Where("unpacked");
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
            foreach (Part p in ship.parts) if (p.rb != null) { p.rb.velocity = _rock.rb.GetPointVelocity(p.transform.position); p.rb.angularVelocity = _rock.rb.angularVelocity; }
            yield return Steps(5);
            at = InRock(ship);
            _craft = ship;
            Where("docked, before saving");
            SaveAs("m4n");
            _craftId = ship.id;
            yield return LoadBack("m4n"); Where("docked, loaded"); yield return Settled();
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
            Check(_m.SyncEncodes > sync && cost.Count > 10, _tag + " " + (_m.SyncEncodes - sync) + " saves while digging, " + _m.Field.EditedChunkCount + " chunks, " + _m.SavedLength + " bytes");
            Data("saving while digging", "ms: " + string.Join(" ", cost.Select(c => F(c, "F1")).ToArray()));
            yield return LoadBack("m4a");
        }
    }
}
