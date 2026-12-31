using System;
using System.IO;

namespace PairDesk {
    // Chooses where LocalData lives and non-destructively migrates an old program-folder LocalData.
    public static class DataHome {
        public static string DefaultDir() {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PairDesk");
        }
        public static string LegacyDir(string baseDir) {
            return Path.Combine(Path.GetFullPath(baseDir), "LocalData");
        }
        public static string Resolve(string baseDir) {
            baseDir = Path.GetFullPath(baseDir);
            string env = Environment.GetEnvironmentVariable("PAIRDESK_DATA_DIR");
            if (String.IsNullOrWhiteSpace(env)) env = Environment.GetEnvironmentVariable("PAIRDEDSK_DATA_DIR");
            if (!String.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
            if (File.Exists(Path.Combine(baseDir, "PairDesk.portable"))) return LegacyDir(baseDir);
            string target = DefaultDir();
            Migrate(LegacyDir(baseDir), target);
            return target;
        }
        public static void Migrate(string legacy, string target) {
            legacy = Path.GetFullPath(legacy); target = Path.GetFullPath(target);
            if (legacy.Equals(target, StringComparison.OrdinalIgnoreCase)) return;
            if (!Directory.Exists(legacy) || Util.Linked(legacy)) return;
            // Only migrate once per install: skip when the target profile is already initialized.
            if (File.Exists(Path.Combine(target, "settings.json"))) return;
            Directory.CreateDirectory(target);
            bool clean = CopyTree(legacy, target);
            if (clean) {
                string backup = legacy + ".migrated-backup";
                for (int i = 1; Directory.Exists(backup) && i < 100; i++)
                    backup = legacy + ".migrated-backup-" + i;
                try { Directory.Move(legacy, backup); } catch { /* Keep source folder if locked. */ }
            }
        }
        static bool CopyTree(string source, string target) {
            bool clean = true;
            foreach (string dir in Directory.GetDirectories(source)) {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                string dest = Path.Combine(target, Path.GetFileName(dir));
                if (!Directory.Exists(dest)) Directory.CreateDirectory(dest);
                if (!CopyTree(dir, dest)) clean = false;
            }
            foreach (string file in Directory.GetFiles(source)) {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                string dest = Path.Combine(target, Path.GetFileName(file));
                if (File.Exists(dest)) continue;
                try {
                    File.Copy(file, dest);
                } catch (IOException) { clean = false; }
                  catch (UnauthorizedAccessException) { clean = false; }
            }
            return clean;
        }
    }
}
