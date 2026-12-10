using System;
using System.Collections.Generic;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Digs in a replaced body's ground: what the drill removes goes into the body's field, the drawn pieces and the colliders
    /// of the dug chunks are swapped in with the pictures (the same path as an asteroid's), and height queries see the hole. Saved like an asteroid's: the dug chunks are packed into a
    /// file of the save's VolumetricAsteroids folder and the .sfs only names it (one BODY node per dug body in this scenario).
    /// </summary>
    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.FLIGHT, GameScenes.TRACKSTATION, GameScenes.SPACECENTER)]
    public class PlanetDigs : ScenarioModule
    {
        private sealed class Body
        {
            public string File;          // the file a save names, null until packed
            public DigBytes Bytes;       // its content
            public EditTree Edits;       // what is dug now, null if only the file is known
            public bool Stale;           // Edits newer than File
            public DigPacker Packer;
        }

        private static readonly Dictionary<string, Body> Bodies = new Dictionary<string, Body>();
        private static string _folder;
        /// <summary>For tests: digs asked for, files written, last load's outcome.</summary>
        public static int Digs, Written;
        public static string LastLoad;

        private static DigFolder Folder(string save) => DigFolder.Of(KSPUtil.ApplicationRootPath + "saves", save);

        /// <summary>A stable 32-bit id for a body's file name.</summary>
        private static uint Id(string body)
        {
            uint h = 2166136261;
            foreach (char c in "planet:" + body) { h ^= c; h *= 16777619; }
            return h;
        }

        public override void OnLoad(ConfigNode node)
        {
            Bodies.Clear();
            _folder = HighLogic.SaveFolder;
            foreach (ConfigNode n in node.GetNodes("BODY"))
            {
                string name = n.GetValue("name"), file = n.GetValue("digs");
                if (!string.IsNullOrEmpty(name) && DigFolder.IsName(file)) Bodies[name] = new Body { File = file };
            }
            // the terrain may be built already (scene start): give it its digs
            PlanetTerrain t = PlanetTerrain.Instance;
            if (t != null && t.Body != null && t.Field != null && t.Field.Edits.IsEmpty) Attach(t);
        }

        public override void OnSave(ConfigNode node)
        {
            PlanetTerrain t = PlanetTerrain.Instance;
            if (t != null && t.Body != null && t.Field != null && Bodies.TryGetValue(t.Body.bodyName, out Body live) && live.Edits != t.Field.Edits)
            { live.Edits = t.Field.Edits; live.Stale = true; }
            foreach (var kv in Bodies)
            {
                Body b = kv.Value;
                try
                {
                    if (b.Stale && b.Edits != null && b.Packer != null)
                    {
                        DigBytes bytes = b.Packer.Pack(b.Edits);
                        b.Stale = false;
                        if (bytes != null) { b.Bytes = bytes; b.File = DigFolder.NameOf(Id(kv.Key), bytes); }
                    }
                    if (b.File == null) continue;
                    if (b.Bytes != null)
                    {
                        DigFolder f = Folder(HighLogic.SaveFolder) ?? throw new InvalidOperationException("strange save folder name");
                        if (f.Write(b.File, b.Bytes)) Written++;
                    }
                    ConfigNode n = node.AddNode("BODY");
                    n.AddValue("name", kv.Key);
                    n.AddValue("digs", b.File);
                }
                catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] digs in " + kv.Key + " couldn't be saved: " + e.Message); }
            }
        }

        /// <summary>A body's terrain was built: its saved digs go into the field before anything is meshed.</summary>
        public static void Attach(PlanetTerrain t)
        {
            string name = t.Body.bodyName;
            if (!Bodies.TryGetValue(name, out Body b)) Bodies[name] = b = new Body();
            if (b.Packer == null) b.Packer = new DigPacker(t.Field.Shape, t.Field.VoxelSize);
            if (b.Edits == null && b.File != null)
            {
                try
                {
                    DigFile file;
                    using (System.IO.Stream s = Folder(_folder ?? HighLogic.SaveFolder)?.Open(b.File))
                        file = DigFile.Read(s ?? throw new SaveException("the file isn't there"));
                    b.Edits = b.Packer.Unpack(file, out _);
                    b.Bytes = file.Bytes;
                    LastLoad = name + ": " + b.File;
                }
                catch (Exception e) { LastLoad = name + ": unreadable, " + e.Message; Debug.LogWarning("[VolumetricAsteroids] digs in " + name + " couldn't be read: " + e.Message); }
            }
            if (b.Edits != null) t.Field.Edits = b.Edits;
            Debug.Log("[VolumetricAsteroids] planet " + name + " digs " + (b.Edits == null || b.Edits.IsEmpty ? "none" : "loaded from " + b.File));
        }

        /// <summary>The terrain goes (another body, scene end): keep what was dug for the save.</summary>
        public static void Detach(PlanetTerrain t)
        {
            if (t.Body == null || t.Field == null || !Bodies.TryGetValue(t.Body.bodyName, out Body b)) return;
            if (b.Edits != t.Field.Edits && !t.Field.Edits.IsEmpty) { b.Edits = t.Field.Edits; b.Stale = true; }
        }

        /// <summary>Whether the current save has any digs (loaded or on disk) for this body.</summary>
        public static bool HasDigs(string body) => !string.IsNullOrEmpty(body) && Bodies.TryGetValue(body, out Body b) && (b.File != null || b.Edits != null && !b.Edits.IsEmpty);

        /// <summary>The replaced body this vessel is on, with ground that can be dug now.</summary>
        public static bool Ground(Vessel v, out PlanetTerrain t)
        {
            t = PlanetTerrain.Instance;
            return t != null && v != null && t.Body != null && t.Body == v.mainBody && t.Field != null && t.Surface != null && t.Surface.Ready && t.Collision != null;
        }

        /// <summary>Removes a capsule of ground (the field's frame), exactly as <see cref="ModuleVolumetricAsteroid.DigCapsule"/> does an
        /// asteroid's rock: the surface takes the dig and swaps its pictures and the colliders of the dug chunks together.</summary>
        public static bool DigCapsule(Double3 from, Double3 to, double radius)
        {
            PlanetTerrain t = PlanetTerrain.Instance;
            if (t == null || t.Surface == null || !t.Surface.Ready || t.Collision == null || !(radius > 0)) return false;
            IDigShape dig = new DigCapsule(from, to, radius);
            if (!t.Field.CanDig(dig)) return false;
            t.Surface.Dig(dig);
            Digs++;
            return true;
        }

        /// <summary>The surface showed digs: the save has them to write, and scatter around the dig refreshes.</summary>
        public static void Dug(PlanetTerrain t, EditTree edits)
        {
            if (t.Body != null && Bodies.TryGetValue(t.Body.bodyName, out Body b)) { b.Edits = edits; b.Stale = true; }
            t.Scatter?.OnDug();
        }

        /// <summary>The ground's height under a dug place: from the undug height down to the first rock along the radius.</summary>
        public static double Lower(DensityField f, Double3 dir, double h)
        {
            if (f == null || f.Edits.IsEmpty) return h;
            Double3 u = dir.Normalized;
            double step = f.VoxelSize * 0.5;
            if (f.Evaluate(u * (h - step)) > 0) return h;
            for (double d = h - step; d > h - 300; d -= step)
                if (f.Evaluate(u * d) > 0) return d;
            return h;
        }
    }
}
