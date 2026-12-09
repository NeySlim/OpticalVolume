// Lecture du fichier d'état écrit par le module dans audiodg (DESIGN.md 6.6 ; DESIGN-V2 § 5.2
// et § 11.1 : clés modulePath, moduleVersion et ceilingDb). Les clés inconnues sont ignorées.
// Fichier de src/commun : C# 5, compilé par csc (moteur) et par le SDK .NET 10 (appli).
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
        public string ModulePath;        // null si absent (module v1)
        public string ModuleVersion;     // null si absent (module v1)
        public string RawText = "";      // contenu brut (rapport de diagnostic)

        // Délai au-delà duquel un fichier dont le processus ne peut être vérifié est jugé périmé.
        static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

        public static string PathFor(OvChemins chemins, string guid)
        {
            return Path.Combine(chemins.StatusDir, guid.ToLowerInvariant() + ".txt");
        }

        // Renvoie null si le fichier est absent ou illisible.
        public static StatusFile Read(OvChemins chemins, string guid)
        {
            string path = PathFor(chemins, guid);
            try
            {
                if (!File.Exists(path)) return null;
                return Parse(File.ReadAllText(path));
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Analyse le texte « clé=valeur » (une par ligne).
        public static StatusFile Parse(string text)
        {
            StatusFile s = new StatusFile();
            s.RawText = text ?? "";
            foreach (string raw in s.RawText.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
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
            s.ModulePath = s.Get("modulePath");
            s.ModuleVersion = s.Get("moduleVersion");
            return s;
        }

        public string Get(string key)
        {
            string v;
            return Values.TryGetValue(key, out v) ? v : null;
        }

        public static DateTime ParseUtc(string s)
        {
            DateTime d;
            if (s != null && DateTime.TryParseExact(s, RegistryNames.UtcFormat, CultureInfo.InvariantCulture,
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

        // Vrai si le module qui a écrit ce fichier est celui de ModulePath (comparaison de chemins
        // insensible à la casse) ; faux si l'une des deux valeurs manque.
        public bool IsFromModule(string modulePath)
        {
            if (string.IsNullOrEmpty(ModulePath) || string.IsNullOrEmpty(modulePath)) return false;
            return string.Equals(ModulePath.Trim(), modulePath.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public bool TryGetFloat(string key, out float value)
        {
            string s = Get(key);
            value = 0;
            return s != null && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
