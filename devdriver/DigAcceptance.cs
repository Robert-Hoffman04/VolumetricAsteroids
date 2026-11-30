using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // M3's done-condition and the dig cases around it, all on the asteroid's own module.
    // Arms: T tunnel on class F, U tunnel on the 2 km recipe, E edges, X forced failure, C claw.
    public sealed partial class PhysicsSpike
    {
        private ModuleVolumetricAsteroid _m;
        private static Double3 P(Vector3 v) => AsteroidCollision.D(v);

        private IEnumerator Adopt(bool large)
        {
            _keepModule = true;
            Throttle(0);
            yield return WholeCraft();
            if (large)
            {
                yield return SpawnRock(UntrackedObjectClass.H, Seed, 3500);
            }
            else yield return SpawnRock(UntrackedObjectClass.F, Seed, 120);
            _m = _rock.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => _m.HasFailed || _m.Collision != null && _m.Collision.Active, 120, "the module to take over");
            if (!Check(!_m.HasFailed && StockOn() == 0 && _m.Collision.Active, _tag + " module took over, recipe " + _m.RecipeName + ", reaches " + F(_m.Extent, "F0") + " m, voxel " + F(_m.Field.VoxelSize, "F2") + " m")) throw new Exception(_m.Error);
            _col = _m.Collision;
            Locate(_m.Field.Shape, large ? 1500 : 10, large ? 2500 : 80);
            _parking = _outward * (_mouth.magnitude + 90);
            _field = _m.Field;
            StillRock();
            if (large)
            {
                _ast.SetPosition(_ast.transform.position + _craft.transform.position - World(_mouth + _outward * 60));
                _rock.rb.position = _rock.transform.position;
                Physics.SyncTransforms();
                StillRock();
                Place(_observer, _outward * (_mouth.magnitude + 300), Vector3.up, Vector3.zero, 20);
            }
            else Park(_observer, 80);
            Park(_impactor, 40);
            Park(_craft, 0);
            yield return Steps(50);
            if (_view != null) Destroy(_view);
            _view = new GameObject("view");
            _view.transform.SetParent(_rock.transform, false);
        }

        private IEnumerator Drop()
        {
            if (_m != null && _m.Surface != null) _m.Surface.Swapped = null;
            foreach (Vessel v in new[] { _craft, _impactor, _observer })
                if (v != null && v.rootPart != null) Move(v, v.rootPart.transform.position, Quaternion.identity, Vector3.zero);
            _col = null; _field = null; _keepModule = false; _m = null;
            yield return null;
        }

        private IEnumerator Dug(int from, int n, float max = 60)
        {
            ModuleVolumetricAsteroid m = _m;
            yield return Until(() => m.HasFailed || m.Surface.Digs >= from + n && !m.Surface.Busy, max, n + " digs");
        }

        private IEnumerator Cave()
        {
            int n = _m.Surface.Digs;
            bool ok = _m.DigCapsule(P(_chamber - new Vector3(5, 0, 0)), P(_chamber + new Vector3(5, 0, 0)), 5) & _m.DigCapsule(P(_chamber), P(_chamber + _outward * 32), 4);
            yield return Dug(n, 2);
            if (!ok) throw new Exception("the cave was refused");
        }

        /// <summary>Every chunk near the place: the collider is there exactly if the field has a surface, and is that surface.</summary>
        private bool Same(string what, Vector3 at, float reach = 20)
        {
            var nets = new SurfaceNets();
            int bad = 0, all = 0, empty = 0;
            ChunkCoord c = _m.Field.ChunkAt(P(at));
            int n = (int)(reach / _m.Field.ChunkSize);
            var loaded = new HashSet<ChunkCoord>(_col.Loaded);
            for (int z = -n; z <= n; z++) for (int y = -n; y <= n; y++) for (int x = -n; x <= n; x++)
            {
                var k = new ChunkCoord(c.X + x, c.Y + y, c.Z + z);
                ChunkMesh want = _m.Field.MayHaveSurface(k) ? nets.Build(_m.Field, k) : null;
                all++;
                if (want == null) { empty++; if (loaded.Contains(k)) bad++; }
                else if (!loaded.Contains(k) || _col.Surface(k).Hash() != want.Hash()) bad++;
            }
            return Check(bad == 0 && all > empty && !_m.HasFailed && StockOn() == 0, _tag + " " + what + ": " + (all - empty) + " chunks with surface and " + empty + " without around it, " + bad + " colliders differ from the field, given up " + _m.HasFailed);
        }

        // ---- flights ----

        private sealed class Frames
        {
            public readonly List<double> Ms = new List<double>();
            public double Upload, Swap, Step;
            public int Gcs;
            /// <summary>The mod's worst upload, swap and three physics steps, as if all came in one frame.</summary>
            public double Mod => Upload + Swap + 3 * Step;
            public int Over => Ms.Count(x => x > 33);
            public string Sum
            {
                get
                {
                    if (Ms.Count == 0) return "no frames";
                    var s = Ms.OrderBy(x => x).ToList();
                    return s.Count + " frames, median " + F(s[s.Count / 2], "F1") + ", 99% " + F(s[(int)(s.Count * 0.99)], "F1") + ", worst " + F(s[s.Count - 1], "F1") + " ms, over 33 ms: " + Ms.Count(x => x > 33)
                        + ", worst of the mod: upload " + F(Upload, "F2") + ", dig swap " + F(Swap, "F2") + ", physics step " + F(Step, "F2") + " ms, all in one frame " + F(Mod, "F2") + " ms, garbage collections " + Gcs;
                }
            }
        }

        private bool _recording;
        private IEnumerator Record(Frames f)
        {
            FrameBudget.Worst = 0; _m.Surface.WorstDigSwapMs = 0; _col.StreamMsMax = 0;
            f.Gcs = GC.CollectionCount(0);
            yield return null;
            _recording = true;
            while (_recording)
            {
                yield return null;
                f.Ms.Add(Time.unscaledDeltaTime * 1000);
            }
            f.Gcs = GC.CollectionCount(0) - f.Gcs;
            f.Upload = FrameBudget.Worst; f.Swap = _m.Surface.WorstDigSwapMs; f.Step = _col.StreamMsMax;
        }

        private IEnumerator Fly(string name, Frames f, Action<float> on)
        {
            StillRock();
            Place(_craft, _mouth + _outward * 14, -_outward, Vector3.zero, 5);
            _craft.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            yield return Steps(150);
            Tracker t = Tracker.On(_craft, _rock, _field);
            double outside = Fullest(_craft, true), worst = -999;
            int late = _col.Late, i = 0, contacts = 0;
            StartCoroutine(Record(f));
            Throttle(1);
            float way = 0;
            var shells = new HashSet<Rigidbody>();
            for (; i < 3000; i++)
            {
                yield return Steps(1);
                if (_craft == null || _craft.parts.Count != 4) break;
                if (t.Velocity.magnitude > 4) Throttle(0);
                way = Vector3.Dot(_mouth - t.LastLocal, _outward);
                if (Shell != null) shells.Add(Shell);
                if (i % 10 == 0) worst = Math.Max(worst, Fullest(_craft));
                on?.Invoke(way);
                if (way > 44 && t.Steps > 10) break;
            }
            Throttle(0);
            _recording = false;
            contacts = t.ContactSteps;
            yield return null; yield return null;
            Check(outside < -5 && t.Real(i) && i > 100 && way > 44 && worst < 0 && _craft.parts.Count == 4 && _col.Late == late && f.Ms.Count > 100,
                _tag + " " + name + ": from outside (field " + F(outside, "F1") + ") to " + F(way, "F1") + " m inside in " + F(i * 0.02, "F1") + " s, fullest collider point " + F(worst, "F2") + ", contact steps " + contacts + ", walls late " + (_col.Late - late)
                + ", bodies used " + shells.Count + "; " + t.Sum);
            Data(name + " frames", f.Sum);
            Destroy(t.gameObject);
        }

        /// <summary>Sits in the tunnel's end, and flies back out coasting.</summary>
        private IEnumerator FlyOut()
        {
            Place(_craft, _mouth - _outward * 42, _outward, _outward * 4);
            yield return Steps(2);
            Tracker t = Tracker.On(_craft, _rock, _field);
            float way = 0; int i = 0; double worst = -999;
            for (; i < 1500 && way > -14 || i < 5; i++)
            {
                yield return Steps(1);
                way = Vector3.Dot(_mouth - t.LastLocal, _outward);
                if (i % 10 == 0) worst = Math.Max(worst, Fullest(_craft));
            }
            Check(t.Real(i) && way < -13 && worst < 0 && _craft.parts.Count == 4, _tag + " flies back out of the tunnel, ends " + F(-way, "F1") + " m outside, fullest " + F(worst, "F2") + "; " + t.Sum);
            Destroy(t.gameObject);
        }

        private IEnumerator Tunnel(bool large)
        {
            yield return Adopt(large);
            Place(_craft, _mouth + _outward * 14, -_outward, Vector3.zero, 5);
            yield return Steps(150);
            var quiet = new Frames(); StartCoroutine(Record(quiet));
            for (int i = 0; i < 300; i++) yield return null;
            _recording = false; yield return null; yield return null;
            Data("quiet frames", quiet.Sum);
            var dig = new Frames(); StartCoroutine(Record(dig));
            int n = _m.Surface.Digs;
            bool ok = _m.DigCapsule(P(_mouth + _outward * 6), P(_mouth - _outward * 46), 4); // the round end makes it 50 m
            for (int i = 0; i < 120 || (_m.Surface.Digs == n && i < 3000); i++) yield return null;
            _recording = false; yield return null; yield return null;
            Check(ok && _m.Surface.Digs == n + 1 && _m.Field.Evaluate(P(_mouth - _outward * 49)) < 0 && _m.Field.Evaluate(P(_mouth - _outward * 51.5f)) > 0,
                _tag + " 50 m tunnel dug in one call, in " + F(_m.Surface.LastDigMs, "F0") + " ms");
            Data("one 50 m dig frames", dig.Sum);
            var still = new Frames(); var busy = new Frames(); var again = new Frames();
            yield return Fly("flight with no digging", still, null);
            int next = 0, before = _m.Surface.Digs;
            yield return Fly("same flight while 10 digs widen the tunnel", busy, way =>
            {
                if (next < 10 && way > next * 5 - 15 && _m.DigCapsule(P(_mouth - _outward * (next * 4.5f)), P(_mouth - _outward * (next * 4.5f + 4.5f)), 5)) next++;
            });
            yield return Shot("tunnel-end");
            yield return Dug(before, next);
            yield return Fly("the flight again with no digging", again, null);
            _chamber = _mouth - _outward * 42;
            yield return Steps(5);
            yield return Shot("tunnel-flown");
            Check(next == 10 && dig.Ms.Count > 60 && busy.Ms.Count > 100 && dig.Upload > 0 && dig.Swap > 0 && busy.Upload > 0 && busy.Swap > 0 && busy.Step > 0 && Math.Max(dig.Mod, busy.Mod) < 33 && busy.Over <= Math.Max(still.Over, again.Over),
                _tag + " no frame over 33 ms from the mod: its worst upload, swap and 3 steps together " + F(dig.Mod, "F2") + " ms at the 50 m dig, " + F(busy.Mod, "F2") + " in the dig flight; frames over 33 ms " + dig.Over + " at the dig, " + busy.Over + " in the dig flight, " + still.Over + " and " + again.Over + " without digging");
            double limit = Math.Max(33, Math.Max(still.Ms.Max(), again.Ms.Max()));
            Check(next == 10 && busy.Ms.Max() <= 33 && dig.Ms.Max() <= 33, _tag + " no frame over 33 ms while digging: worst " + F(dig.Ms.Max(), "F1") + " ms at the 50 m dig, " + F(busy.Ms.Max(), "F1") + " in the dig flight; without digging "
                + F(still.Ms.Max(), "F1") + " and " + F(again.Ms.Max(), "F1") + (limit > 33 ? " (the game itself is over)" : ""));
            yield return FlyOut();
            _chamber = _mouth - _outward * 22;
            Same("after the tunnel", _mouth + _outward * 10);
            yield return Drop();
        }

        // ---- edges ----

        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        private IEnumerator Edges()
        {
            yield return Adopt(false);
            yield return Cave();
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(100);
            if (Want("cells")) yield return Guarded(Cells(), "cells");
            if (Want("warp")) yield return Guarded(WarpDigs(), "physics warp");
            if (Want("key")) yield return Guarded(Key(), "debug key");
            if (Want("fast")) yield return Guarded(FastFlight(), "50 m/s");
            if (Want("digs")) yield return Guarded(DigCases(), "dig cases"); // after the others: its ball opens the cave to the outside
            if (Want("through")) yield return Guarded(Through(), "far side");
            yield return Drop();
        }

        private IEnumerator DigCases()
        {
            StillRock();
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(100);
            int n = _m.Surface.Digs, chunks = _m.Field.EditedChunkCount, shifts = 0;
            bool ok = _m.DigSphere(P(_mouth + _outward * 40), 3);
            yield return Dug(n, 1);
            Check(ok && _m.Surface.Digs == n + 1 && _m.Field.EditedChunkCount == chunks, _tag + " dig outside the rock: edited chunks " + chunks + " -> " + _m.Field.EditedChunkCount + ", commits " + _col.Commits);
            Same("after a dig outside", _chamber);

            n = _m.Surface.Digs;
            Tracker t = Tracker.On(_craft, _rock, _field);
            var f = new Frames(); StartCoroutine(Record(f));
            Vector3 wall = Wall(Vector3.up);
            double solid = _m.Field.Evaluate(P(wall + Vector3.up * 0.3f));
            for (int i = 0; i < 200; i++) { ok &= _m.DigSphere(P(wall + new Vector3(i % 20 * 0.1f - 1, 0.3f * (i / 100f), i / 20 * 0.2f - 1)), 0.3); yield return null; }
            _recording = false;
            yield return Dug(n, 200);
            Check(ok && t.Real(60) && solid > 0 && _m.Field.Evaluate(P(wall + Vector3.up * 0.3f)) < 0 && _m.Surface.Digs == n + 200 && t.Kinematic == 0 && t.MaxDv < 0.05, _tag + " 200 digs of 0.3 m, one a frame: " + t.Sum);
            Data("200 tiny digs frames", f.Sum);
            Same("after 200 tiny digs", _chamber);

            n = _m.Surface.Digs;
            Vector3 w1 = Wall(Vector3.down), w2 = Wall(Vector3.right + Vector3.up);
            ok = _m.DigSphere(P(w1), 2) & _m.DigSphere(P(w2), 2);
            yield return Dug(n, 2);
            Check(ok && _m.Field.Evaluate(P(w1 + Vector3.down)) < 0 && _m.Field.Evaluate(P(w2 + new Vector3(0.7f, 0.7f, 0))) < 0, _tag + " two digs in one frame, both done");
            Same("after two digs in one frame", _chamber);

            n = _m.Surface.Digs;
            t.Clear();
            for (int i = 0; i < 12; i++)
            {
                _m.DigSphere(P(w1 + new Vector3(i * 0.4f - 2, -1, 0)), 1.5);
                if (i % 3 == 1) { yield return new WaitForFixedUpdate(); Vector3 was = _craft.transform.position; FloatingOrigin.SetOffset(was + new Vector3(300, -200, 100)); if ((_craft.transform.position - was).magnitude > 100) shifts++; }
                yield return null;
            }
            yield return Dug(n, 12);
            yield return Steps(50);
            Check(shifts == 4 && _m.Surface.Digs == n + 12 && t.Real(50) && t.MaxDv < 0.05 && t.MaxStep < 0.02, _tag + " 12 digs during " + shifts + " origin shifts: " + t.Sum);
            Same("after digs during shifts", _chamber);

            n = _m.Surface.Digs;
            t.Clear();
            _m.DigSphere(P(_chamber + new Vector3(9, 0, 0)), 14);
            yield return Dug(n, 1);
            yield return Steps(50);
            ChunkCoord mid = _m.Field.ChunkAt(P(_chamber + new Vector3(9, 0, 0)));
            Check(!_col.Loaded.Contains(mid) && _m.Surface.Digs == n + 1 && _m.Field.Evaluate(P(_chamber + new Vector3(21, 0, 0))) < 0 && new SurfaceNets().Build(_m.Field, mid) == null && t.Real(40) && t.MaxDv < 0.05, _tag + " a 14 m ball dug away around the craft: middle chunk has a collider " + _col.Loaded.Contains(mid) + "; " + t.Sum);
            Same("after whole chunks became empty", _chamber);
            Destroy(t.gameObject);
        }

        private IEnumerator Cells()
        {
            // one craft pressing in the cave, another on the outside on the far side
            StillRock();
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(60);
            NoseAt(_craft, Vector3.zero, 0.3f);
            Free(); Throttle(1);
            Tracker t = Tracker.On(_craft, _rock, _field);
            yield return Steps(400);
            float r = 90;
            while (_m.Field.Shape.Evaluate(P(-_outward * r)) < -2.5) r -= 0.1f;
            Place(_impactor, -_outward * r, Vector3.right, _outward * 0.5f);
            Tracker u = Tracker.On(_impactor, _rock, _field);
            t.Clear();
            yield return Steps(600);
            Rigidbody a = Shell, b = _col.ShellAt(P(u.LastLocal));
            Check(a != null && b != null && a != b && t.Real(600) && u.Real(600) && t.ContactSteps > 570 && u.ContactSteps > 0 && t.MaxDv < 0.1 && u.MaxSpeed < 0.6 && u.MaxField < 0.05,
                _tag + " two craft in different cells, " + _col.Shells + " bodies: pressing " + t.Sum + "; other " + u.Sum + ", deepest " + F(u.MaxField, "F2"));
            Throttle(0);
            Destroy(t.gameObject); Destroy(u.gameObject);
            Place(_craft, _mouth + _outward * 14, -_outward, Vector3.zero, 5);
            // the plane x = 0 runs along the cave: bounce and slide over it
            var side = Vector3.Cross(Vector3.right, _outward);
            Place(_impactor, _chamber + new Vector3(-2, 0, 0), _outward, side * 1.2f + Vector3.right * 0.5f);
            u = Tracker.On(_impactor, _rock, _field);
            var shells = new HashSet<Rigidbody>();
            double lo = 9, hi = -9;
            for (int i = 0; i < 1000; i++)
            {
                yield return Steps(1);
                if (i < 3) continue;
                foreach (Part p in _impactor.parts) { Vector3 l = _rock.transform.InverseTransformPoint(p.transform.position); lo = Math.Min(lo, l.x); hi = Math.Max(hi, l.x); }
                Rigidbody s = _col.ShellAt(P(u.LastLocal)); if (s != null) shells.Add(s);
            }
            Check(u.Real(990) && u.ContactSteps > 0 && lo < -0.3 && hi > 0.3 && shells.Count > 1 && u.MaxSpeed < 1.45 && u.MaxField < 0, _tag + " a part crosses a cell boundary along the wall, x " + F(lo, "F1") + " to " + F(hi, "F1") + ", bodies " + shells.Count + ": " + u.Sum);
            Destroy(u.gameObject);
            Park(_impactor, 40);
        }

        private IEnumerator WarpDigs()
        {
            for (int rate = 1; rate <= 3; rate++)
                for (int arm = 0; arm < 2; arm++)
                {
                    StillRock();
                    Vector3 off = new Vector3(0, 0, 0);
                    Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
                    yield return Steps(60);
                    NoseAt(_craft, off, 0.3f);
                    Free(); Throttle(1);
                    Tracker t = Tracker.On(_craft, _rock, _field);
                    yield return Steps(400);
                    TimeWarp.fetch.Mode = TimeWarp.Modes.LOW;
                    TimeWarp.SetRate(rate, true);
                    yield return Steps(100);
                    t.Clear(); yield return Steps(100);
                    bool rested = t.Real(100) && t.ContactSteps > 90 && t.MaxSpeed < 0.3;
                    string quiet = F(t.MaxDv) + " m/s, contact " + t.ContactSteps;
                    float was = TimeWarp.CurrentRate, dt = Time.fixedDeltaTime;
                    double a = Thrust() / _craft.GetTotalMass();
                    int digs = _m.Surface.Digs;
                    t.Clear();
                    Vector3 wall = Wall(Vector3.right);
                    _m.DigSphere(P(arm == 0 ? wall : wall + new Vector3(0, 2.2f, 0)), 1.5);
                    yield return Dug(digs, 1);
                    yield return Steps(200);
                    double limit = arm == 0 ? Math.Sqrt(2 * a * 2.2) + 0.2 : 0.3;
                    Check(rested && _m.Surface.Digs == digs + 1 && (arm == 1 || t.MaxSpeed > 0.3) && was > rate + 0.9f && t.Real(190) && t.MaxSpeed < limit && t.MaxField < 0 && _craft.parts.Count == 4 && TimeWarp.CurrentRate == was,
                        _tag + " dig " + (arm == 0 ? "under" : "beside") + " the contact at physics warp " + F(was, "F0") + ", step " + F(dt, "F3") + " s, limit " + F(limit, "F2") + " m/s, noise before " + quiet + ": " + t.Sum + ", deepest " + F(t.MaxField, "F2"));
                    TimeWarp.SetRate(0, true);
                    Throttle(0);
                    Destroy(t.gameObject);
                    yield return Steps(50);
                    yield return WholeCraft();
                }
        }

        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

        private IEnumerator Key()
        {
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(100);
            FlightCamera.fetch.SetDistanceImmediate(3);
            yield return new WaitForSecondsRealtime(1);
            bool seen = false, was = Settings.DebugDig;
            int n = _m.Surface.Digs, chunks = _m.Field.EditedChunkCount;
            mouse_event(1, 200, 150, 0, UIntPtr.Zero); // off the craft in the middle
            yield return new WaitForSecondsRealtime(0.5f);
            bool onRock = Physics.Raycast(FlightCamera.fetch.mainCamera.ScreenPointToRay(Input.mousePosition), out RaycastHit over, 1000) && over.collider.GetComponentInParent<ModuleVolumetricAsteroid>() == _m;
            if (!onRock) Trace("NOTE debug key NOT TESTED: the mouse isn't over rock, at " + Input.mousePosition.ToString("F0") + ", over " + (over.collider == null ? "nothing" : over.collider.name));
            else for (int on = 0; on < 2; on++)
            {
                Settings.DebugDig = on == 1;
                yield return null;
                int downs = 0;
                keybd_event(0xDC, 0x2B, 0, UIntPtr.Zero);
                for (int i = 0; i < 10; i++) { seen |= Input.GetKey(KeyCode.Backslash); if (Input.GetKeyDown(KeyCode.Backslash)) downs++; yield return null; }
                keybd_event(0xDC, 0x2B, 2, UIntPtr.Zero);
                yield return new WaitForSecondsRealtime(1);
                if (!seen) { Trace("NOTE debug key NOT TESTED: the key event doesn't reach the game, focused " + Application.isFocused); break; }
                Ray now = FlightCamera.fetch.mainCamera.ScreenPointToRay(Input.mousePosition);
                bool hits = Physics.Raycast(now, out RaycastHit hit, 1000);
                Trace("NOTE key " + on + ": downs " + downs + ", key setting " + Settings.DebugDigKey + ", map " + MapView.MapIsEnabled + ", listeners " + FindObjectsOfType<DebugDig>().Length + ", ray hits " + (hits ? hit.collider.name + " of " + hit.collider.GetComponentInParent<Part>() + " at " + F(hit.distance, "F1") : "nothing") + ", digs " + (_m.Surface.Digs - n));
                onRock = hits && hit.collider.GetComponentInParent<ModuleVolumetricAsteroid>() == _m;
                if (!onRock) { Trace("NOTE debug key NOT TESTED: the key arrives, but the mouse points at something else"); break; }
                if (on == 0) Check(_m.Surface.Digs == n, _tag + " debug key does nothing while its setting is off");
            }
            Settings.DebugDig = was;
            if (seen && onRock) Check(_m.Surface.Digs == n + 1 && !_m.HasFailed, _tag + " debug dig key, real key event: key seen " + seen + ", focused " + Application.isFocused + ", digs " + (_m.Surface.Digs - n) + ", mouse " + Input.mousePosition.ToString("F0"));
            n = _m.Surface.Digs;
            Ray ray = new Ray(World(_chamber), WorldDir(Vector3.down));
            bool ok = DebugDig.At(ray, Settings.DebugDigRadius);
            yield return Dug(n, 1);
            Check(ok && _m.Surface.Digs == n + 1, _tag + " the key's dig along a ray");
        }

        private IEnumerator FastFlight()
        {
            // a narrower tunnel of its own for a part that withstands 80 m/s
            int n = _m.Surface.Digs;
            _m.DigCapsule(P(_mouth + _outward * 6), P(_mouth - _outward * 46), 4);
            yield return Dug(n, 1);
            Place(_craft, _parking + new Vector3(60, 0, 0), Vector3.up, Vector3.zero, 20); // off the flight's line
            var side = Vector3.Cross(Vector3.right, _outward);
            for (int arm = 0; arm < 3; arm++)
            {
                StillRock();
                Place(_impactor, _mouth + _outward * (arm == 2 ? 120 : 55), Vector3.right, Vector3.zero, 20);
                yield return Steps(50);
                int late = _col.Late, sync = _col.SyncBuilds;
                Vector3 dir = arm == 1 ? (-_outward + side * 0.06f).normalized : -_outward; // the second hits the side wall
                Place(_impactor, _mouth + _outward * (arm == 2 ? 120 : 55), Vector3.right, dir * 50, 20);
                Tracker t = Tracker.On(_impactor, _rock, _field);
                _col.StreamMsMax = 0;
                double deep = 0, worst = -99, fast = 0;
                for (int i = 0; i < 250 && _impactor != null && _impactor.parts.Count == 1; i++)
                {
                    yield return Steps(1);
                    if (_impactor == null || _impactor.rootPart == null) break;
                    deep = Math.Max(deep, Vector3.Dot(_mouth - t.LastLocal, _outward));
                    worst = Math.Max(worst, t.MaxField);
                    if (i > 3) fast = Math.Max(fast, t.Velocity.magnitude);
                    }
                bool alive = _impactor != null && _impactor.parts.Count == 1;
                Check(alive && t.Real(200) && worst < 0.05 && t.ContactSteps > 0 && deep > 20 && deep < 50.5 && t.MaxSpeed > 49 && _col.Late == late,
                    _tag + " 50 m/s " + (arm == 1 ? "into the tunnel's side wall" : arm == 2 ? "from 120 m outside" : "to the tunnel's end") + ": reached " + F(deep, "F1") + " m inside, centre's field at most " + F(worst, "F2") + ", walls late " + (_col.Late - late) + ", made at once " + (_col.SyncBuilds - sync)
                    + ", worst step " + F(_col.StreamMsMax, "F1") + " ms; " + t.Sum);
                Destroy(t.gameObject);
                if (!alive) yield return Spawn("impactor", VesselType.Probe, -100, Stack("trussPiece1x"), v => _impactor = v);
            }
            Park(_impactor, 40);
        }

        private IEnumerator Through()
        {
            float far = 100;
            while (_m.Field.Shape.Evaluate(P(-_outward * far)) < 0) far -= 0.1f;
            int n = _m.Surface.Digs;
            _m.DigCapsule(P(_mouth + _outward * 6), P(-_outward * (far + 8)), 5);
            yield return Dug(n, 1);
            double full = -99;
            for (float r = -far; r < _mouth.magnitude; r += 1) full = Math.Max(full, _m.Field.Evaluate(P(_outward * r)));
            Place(_craft, _mouth + _outward * 14, -_outward, -_outward * 5, 5);
            _craft.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            yield return Steps(2);
            Tracker t = Tracker.On(_craft, _rock, _field);
            double way = 0, worst = -99; int i = 0, late = _col.Late;
            var shells = new HashSet<Rigidbody>();
            for (; i < 3000 && way < far + 10; i++)
            {
                yield return Steps(1);
                way = -Vector3.Dot(t.LastLocal, _outward);
                if (Shell != null) shells.Add(Shell);
                if (i % 10 == 0) worst = Math.Max(worst, Fullest(_craft));
            }
            Check(full < 0 && t.Real(i) && way >= far + 10 && worst < 0 && _craft.parts.Count == 4 && _col.Late == late, _tag + " dug through, " + F(far + _mouth.magnitude, "F0") + " m, and flown out of the far side: bodies on the way " + shells.Count + ", fullest " + F(worst, "F2") + "; " + t.Sum);
            Same("at the far side", -_outward * far);
            Destroy(t.gameObject);
        }

        // ---- failure ----

        private IEnumerator Failure()
        {
            int logged = 0;
            Application.LogCallback listen = (c, s, type) => { if (c.StartsWith("[VolumetricAsteroids]") && c.Contains("forced failure")) logged++; };
            Application.logMessageReceived += listen;
            yield return Adopt(false);
            yield return Cave();
            yield return FlyIn(_craft, true);
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(60);
            NoseAt(_craft, Vector3.zero, 0.3f);
            Free(); Throttle(1);
            Tracker t = Tracker.On(_craft, _rock, _field);
            yield return Steps(400);
            t.Clear(); yield return Steps(50);
            bool rested = t.Real(50) && t.ContactSteps > 45;
            t.Clear();
            _m.DigSphere(P(_chamber + Vector3.up * 5), 2); // one underway
            ModuleVolumetricAsteroid m = _m;
            AsteroidCollision col = _col;
            Vector3 half = _chamber + Vector3.up * 6.5f;
            int editedBefore = m.Field.EditedChunkCount, digsBefore = m.Surface.Digs;
            double undug = m.Field.Evaluate(P(half));
            for (int i = 0; i < 300 && m.Field.Evaluate(P(half)) >= 0 && m.Surface.Digs == digsBefore; i++) yield return null;
            bool halfway = m.Field.Evaluate(P(half)) < 0 && m.Surface.Digs == digsBefore;
            col.Failed(new InvalidOperationException("forced failure"));
            Check(undug > 0 && halfway && m.Field.Evaluate(P(half)) == undug && m.Field.EditedChunkCount == editedBefore, _tag + " failure halfway through a dig takes it back: dug before the failure " + halfway + ", field there " + F(undug, "F2") + " -> " + F(m.Field.Evaluate(P(half)), "F2"));
            col.Failed(new InvalidOperationException("forced failure again"));
            yield return Steps(500);
            Check(rested && t.Real(490) && t.ContactSteps > 480 && t.MaxDv < 0.1 && t.MaxMove < 0.05 && _craft.parts.Count == 4 && StockOn() == 0 && col.Active && m.Surface != null && !m.StockRenderer.enabled && !m.DigSphere(P(_chamber), 1),
                _tag + " failure with a craft pressing inside: stock colliders on " + StockOn() + ", digs refused; " + t.Sum);
            Same("after a failure halfway through a dig", _chamber);
            Throttle(0);
            // out on its own, and back towards the rock's outside: still ours
            Place(_craft, _chamber + _outward * 2, _outward, _outward * 4);
            t.Clear();
            yield return Steps(500);
            double off = t.LastLocal.magnitude;
            Check(t.Real(490) && off > _mouth.magnitude && t.MaxDv < 0.5 && _craft.parts.Count == 4, _tag + " flies out after the failure, now " + F(off, "F0") + " m from the centre (surface at " + F(_mouth.magnitude, "F0") + "); " + t.Sum);
            Place(_craft, _mouth + _outward * 10, Vector3.right, Vector3.zero, 5);
            yield return Steps(100);
            Check(StockOn() == 0, _tag + " still our colliders 10 m outside the mouth: stock " + StockOn());
            Place(_craft, _outward * ((float)m.Extent + 60), Vector3.right, Vector3.zero, 20);
            yield return Steps(100);
            Check(m.HasFailed && StockOn() > 0 && m.StockRenderer.enabled && m.Collision == null && logged == 1, _tag + " stock is back when all are away: colliders on " + StockOn() + ", renderer " + m.StockRenderer.enabled + ", warnings logged " + logged);
            Destroy(t.gameObject);
            _ast.Die();
            yield return Drop();
            yield return Steps(100);

            logged = 0;
            yield return Adopt(false);
            m = _m;
            foreach (Vessel v in FlightGlobals.VesselsLoaded) if (v != _ast) NoteSpawn(v, "before the failure with none near", 10);
            bool near = _col.AnyWithin(m.Extent + 30);
            _col.Failed(new InvalidOperationException("forced failure"));
            int on = StockOn();
            yield return Steps(10);
            Check(!near && m.HasFailed && on > 0 && m.StockRenderer.enabled && m.Collision == null && logged == 1, _tag + " failure with none near gives stock back at once: colliders on " + on + ", warnings logged " + logged + ", any near " + near);
            Application.logMessageReceived -= listen;
            yield return Drop();
        }

        // ---- claw ----

        private Func<Part[], Part, IEnumerator> _whileClawed;

        private IEnumerator ClawDigs()
        {
            yield return Adopt(false);
            yield return Cave();
            _whileClawed = DigAtClaw;
            yield return Bounded(Claw(), "claw", 400);
            _whileClawed = null;
            yield return Drop();
        }

        private IEnumerator DigAtClaw(Part[] ship, Part core)
        {
            Double3[] grips = _m.Grips();
            if (!Check(grips.Length == 1, _tag + " grips known: " + grips.Length)) yield break;
            Tracker t = new GameObject("tracker").AddComponent<Tracker>();
            t.Vessel = _rock.vessel; t.Part = core; t.Rock = _rock; t.Field = null;
            Vector3 g = AsteroidCollision.V(grips[0]);
            t.Clear();
            int n = _m.Surface.Digs;
            double held = _m.Field.Evaluate(P(g + Vector3.right * 1)), beside = _m.Field.Evaluate(P(g + new Vector3(1, 2.6f, 0)));
            _m.DigSphere(grips[0], 4);
            yield return Dug(n, 1);
            yield return Steps(200);
            double held2 = _m.Field.Evaluate(P(g + Vector3.right * 1)), beside2 = _m.Field.Evaluate(P(g + new Vector3(1, 2.6f, 0)));
            // the kept ball of 1.5 m: solid to 1.5 m, so half a metre deep at 1 m, and dug behind that
            double edge = _m.Field.Evaluate(P(g + Vector3.right * 1.3f)), behind = _m.Field.Evaluate(P(g + Vector3.right * 1.9f));
            Check(held > 0 && Math.Abs(held2 - 0.5) < 0.1 && edge > 0 && behind < 0 && beside > 0 && beside2 < 0 && ship.All(p => p != null && p.vessel == _rock.vessel) && t.Real(200) && t.MaxMove < 0.02 && t.MaxDv < 0.05,
                _tag + " 4 m dig centred on the grip: rock 1 m behind the grip " + F(held, "F2") + " -> " + F(held2, "F2") + " m (edge of the kept ball 0.5 m away), at 1.3 m " + F(edge, "F2") + ", at 1.9 m " + F(behind, "F2") + ", 2.6 m beside it " + F(beside, "F2") + " -> " + F(beside2, "F2") + "; " + t.Sum);
            n = _m.Surface.Digs; t.Clear();
            Vector3 under = Wall(Vector3.left);
            _m.DigSphere(P(under), 2.5);
            _m.DigSphere(P(_chamber + new Vector3(0, 5, 0)), 3);
            yield return Dug(n, 2);
            yield return Steps(300);
            Check(ship.All(p => p != null && p.vessel == _rock.vessel) && t.Real(300) && t.MaxMove < 0.02 && t.MaxDv < 0.05 && _m.Field.Evaluate(P(under + Vector3.left)) < 0, _tag + " digs elsewhere under the claw ship: " + t.Sum);
            Same("under the claw ship", _chamber);
            Destroy(t.gameObject);
        }
    }
}
