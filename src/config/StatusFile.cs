// Lecture du fichier d'état écrit par le module dans audiodg (6.6).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace OpticalVolume
{
    sealed class StatusFile
    {
        public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public DateTime LoadedUtc = DateTime.MinValue;
        public DateTime UpdatedUtc = DateTime.MinValue;
        public bool Locked;
        public int Pid;
        public string VolumeSource = "none";

        // Délai au-delà duquel un fichier dont le processus ne peut être vérifié est jugé périmé.
        static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

        public static string PathFor(OvContext ctx, string guid)
        {
            return Path.Combine(Path.Combine(ctx.ProgramDataDir, RegistryNames.StatusFolder), guid.ToLowerInvariant() + ".txt");
        }

        // Renvoie null si le fichier est absent ou illisible.
        public static StatusFile Read(OvContext ctx, string guid)
        {
            string path = PathFor(ctx, guid);
            try
            {
                if (!File.Exists(path)) return null;
                StatusFile s = new StatusFile();
                foreach (string line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    s.Values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                s.LoadedUtc = ParseUtc(s.Get("loadedUtc"));
                s.UpdatedUtc = ParseUtc(s.Get("updatedUtc"));
                s.Locked = s.Get("locked") == "1";
                int.TryParse(s.Get("pid"), NumberStyles.Integer, CultureInfo.InvariantCulture, out s.Pid);
                string src = s.Get("volumeSource");
                if (!string.IsNullOrEmpty(src)) s.VolumeSource = src;
                return s;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public string Get(string key)
        {
            string v;
            return Values.TryGetValue(key, out v) ? v : null;
        }

        static DateTime ParseUtc(string s)
        {
            DateTime d;
            if (s != null && DateTime.TryParseExact(s, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d))
                return d;
            return DateTime.MinValue;
        }

        // « Actif » : instance verrouillée et fichier récent. Le fichier n'étant réécrit que sur
        // changement, « récent » = le processus audiodg qui l'a écrit tourne encore ; à défaut de
        // pouvoir le vérifier, mise à jour de moins de 10 minutes.
        public bool IsActive
        {
            get
            {
                if (!Locked) return false;
                if (Pid > 0)
                {
                    try
                    {
                        using (Process p = Process.GetProcessById(Pid))
                        {
                            return string.Equals(p.ProcessName, "audiodg", StringComparison.OrdinalIgnoreCase);
                        }
                    }
                    catch (ArgumentException)
                    {
                        return false; // processus disparu : audiodg a été relancé depuis
                    }
                    catch (Exception)
                    {
                    }
                }
                return UpdatedUtc != DateTime.MinValue && DateTime.UtcNow - UpdatedUtc < StaleAfter;
            }
        }

        public bool TryGetFloat(string key, out float value)
        {
            string s = Get(key);
            value = 0;
            return s != null && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
