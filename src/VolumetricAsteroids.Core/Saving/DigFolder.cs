using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VolumetricAsteroids.Core
{
    /// <summary>The folder of dig files inside a game's save folder. A file never changes once written.</summary>
    public sealed class DigFolder
    {
        public const string Name = "VolumetricAsteroids", Extension = ".vad";
        private static readonly Regex NameForm = new Regex("^[0-9a-f]{8}-[0-9a-f]{16}\\.vad$", RegexOptions.CultureInvariant);
        private static readonly Regex OwnForm = new Regex("^[0-9a-f]{8}-[0-9a-f]{16}\\.vad(\\.tmp)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Pointer = new Regex("[0-9a-f]{8}-[0-9a-f]{16}\\.vad", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private readonly string _save, _dir;

        private DigFolder(string save) { _save = save; _dir = Path.Combine(save, Name); }

        /// <summary>Null if the game's name for its save folder leads outside of the saves.</summary>
        public static DigFolder Of(string saves, string saveFolder)
        {
            if (string.IsNullOrEmpty(saveFolder) || saveFolder.IndexOf(':') >= 0 || saveFolder.IndexOf('\0') >= 0) return null;
            foreach (string part in saveFolder.Split('/', '\\')) // missions are in folders of their own
                if (part.Trim().Length == 0 || part.Trim().Trim('.').Length == 0) return null;
            return new DigFolder(Path.Combine(saves, saveFolder));
        }

        public static bool IsName(string name) => name != null && NameForm.IsMatch(name);

        public static string NameOf(uint asteroid, byte[] data) =>
            asteroid.ToString("x8", CultureInfo.InvariantCulture) + "-" + DigFile.Hash(data).ToString("x16", CultureInfo.InvariantCulture) + Extension;

        public bool Has(string name) => File.Exists(Path.Combine(_dir, name));

        /// <summary>Null if there is none.</summary>
        public byte[] Read(string name)
        {
            string path = Path.Combine(_dir, name);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        /// <summary>Writes a file unless it is there with these bytes. True if it wrote.</summary>
        public bool Write(string name, byte[] data)
        {
            if (!IsName(name)) throw new ArgumentException("name");
            string path = Path.Combine(_dir, name), temp = path + ".tmp";
            if (File.Exists(path) && Equal(File.ReadAllBytes(path), data)) return false;
            Directory.CreateDirectory(_dir);
            File.WriteAllBytes(temp, data);
            if (File.Exists(path)) File.Delete(path); // damaged
            File.Move(temp, path);
            return true;
        }

        private static bool Equal(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>
        /// Deletes the files no save of this game names, and unfinished ones. One line about it, or null if there are no files.
        /// Deletes nothing if any save can't be read. Never throws.
        /// </summary>
        public string Clean()
        {
            try
            {
                if (!Directory.Exists(_dir)) return null;
                var own = new List<string>();
                int others = 0;
                foreach (string f in Directory.GetFiles(_dir)) if (OwnForm.IsMatch(Path.GetFileName(f))) own.Add(f); else others++;
                if (own.Count == 0) return null;
                var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int saves = 0;
                try
                {
                    foreach (string f in Directory.GetFiles(_save, "*", SearchOption.AllDirectories))
                    {
                        if (!f.EndsWith(".sfs", StringComparison.OrdinalIgnoreCase)) continue;
                        Names(f, named);
                        saves++;
                    }
                }
                catch (Exception e) { return "kept all " + own.Count + " dig files: a save can't be read (" + e.Message + ")"; }
                int deleted = 0, failed = 0;
                long bytes = 0;
                foreach (string f in own)
                {
                    string name = Path.GetFileName(f);
                    if (named.Contains(name)) continue;
                    try { long n = new FileInfo(f).Length; File.Delete(f); deleted++; bytes += n; } catch (Exception) { failed++; }
                }
                return "dig files: " + (own.Count - deleted) + " kept, " + deleted + " deleted (" + bytes + " bytes) that none of " + saves + " saves uses"
                    + (failed > 0 ? ", " + failed + " couldn't be deleted" : "") + (others > 0 ? ", " + others + " other files left alone" : "");
            }
            catch (Exception e) { return "dig files weren't checked: " + e.Message; }
        }

        // Throws if it doesn't look like a whole save.
        private static void Names(string file, HashSet<string> named)
        {
            string last = null;
            bool game = false;
            using (var r = new StreamReader(file, Encoding.UTF8))
                for (string l; (l = r.ReadLine()) != null;)
                {
                    if (l.IndexOf(Extension, StringComparison.OrdinalIgnoreCase) >= 0)
                        foreach (Match m in Pointer.Matches(l)) named.Add(m.Value);
                    if (l.Length == 0) continue;
                    if (!game && l.Trim().StartsWith("GAME", StringComparison.Ordinal)) game = true;
                    if (l.Trim().Length > 0) last = l;
                }
            if (!game || last == null || last.Trim() != "}") throw new IOException(Path.GetFileName(file) + " isn't a whole save");
        }
    }
}
