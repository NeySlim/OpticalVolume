// Chemins et clés de registre, réels ou simulés (DESIGN.md 9.5, DESIGN-V2 § 6.1 et § 11.3).
// Partie « lecture » de l'ancien OvContext : le moteur l'étend pour les écritures, l'appli
// s'en sert telle quelle (--simulate).
// Fichier de src/commun : C# 5, compilé par csc (moteur) et par le SDK .NET 10 (appli).
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using Microsoft.Win32;

namespace OpticalVolume
{
    class OvChemins
    {
        public readonly bool Simulated;
        public readonly string SimulationFolder;

        public OvChemins(string simulationFolder)
        {
            Simulated = simulationFolder != null;
            SimulationFolder = simulationFolder;
        }

        // ------------------------------------------------------------------ dossiers

        // %ProgramData%\OpticalVolume, ou <simulation>\ProgramData\OpticalVolume.
        public string ProgramDataDir
        {
            get
            {
                string root = Simulated ? Path.Combine(SimulationFolder, "ProgramData")
                                        : Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                return Path.Combine(root, RegistryNames.ProductFolder);
            }
        }

        // Dossier d'installation par défaut : %ProgramFiles%\OpticalVolume, ou
        // <simulation>\ProgramFiles\OpticalVolume. (Le moteur réel utilise son propre dossier.)
        public string DefaultInstallDir
        {
            get
            {
                string root = Simulated ? Path.Combine(SimulationFolder, "ProgramFiles")
                                        : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                return Path.Combine(root, RegistryNames.ProductFolder);
            }
        }

        public string StatusDir { get { return Path.Combine(ProgramDataDir, RegistryNames.StatusFolder); } }
        public string JournalDir { get { return Path.Combine(ProgramDataDir, RegistryNames.JournalFolder); } }
        public string BackupDir { get { return Path.Combine(ProgramDataDir, RegistryNames.BackupFolder); } }
        public string RescueDataDir { get { return Path.Combine(ProgramDataDir, RegistryNames.RescueFolder); } }
        public string ConserveDir { get { return Path.Combine(ProgramDataDir, RegistryNames.ConserveFolder); } }
        public string JournalPath { get { return Path.Combine(JournalDir, RegistryNames.JournalFile); } }

        // Fichier résultat du moteur pour un identifiant de 32 caractères hexadécimaux (§ 3.3.3).
        public string ResultPath(string id)
        {
            return Path.Combine(JournalDir, RegistryNames.ResultPrefix + id + RegistryNames.ResultExtension);
        }

        // Refuse une racine de lecteur et tout dossier dont les sous-dossiers ProgramData ou
        // ProgramFiles seraient les vrais dossiers de Windows (la simulation écrirait alors dans
        // les vrais dossiers d'OpticalVolume).
        public static bool IsSafeSimulationFolder(string full)
        {
            string trimmed = full.TrimEnd('\\', '/');
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(trimmed) || root == null
                || string.Equals(trimmed, root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return false;
            string[,] pairs = {
                { "ProgramData", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) },
                { "ProgramFiles", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }
            };
            for (int p = 0; p < pairs.GetLength(0); p++)
            {
                string real = pairs[p, 1];
                if (string.IsNullOrEmpty(real)) continue;
                string sim = Path.GetFullPath(Path.Combine(full, pairs[p, 0]));
                if (string.Equals(sim.TrimEnd('\\'), Path.GetFullPath(real).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ registre

        public static RegistryKey RealHklm()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        }

        protected static RegistryKey SimHkcu()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        }

        // Chemin sous HKCU de la copie simulée de HKLM\<hklmPath>.
        public static string SimPath(string hklmPath)
        {
            return RegistryNames.SimulationHklm + "\\" + hklmPath;
        }

        public static string FxPath(string guid)
        {
            return RegistryNames.RenderKey + "\\" + guid + "\\FxProperties";
        }

        public static string PropertiesPath(string guid)
        {
            return RegistryNames.RenderKey + "\\" + guid + "\\Properties";
        }

        public static string EndpointPath(string guid)
        {
            return RegistryNames.EndpointsKey + "\\" + guid.ToLowerInvariant();
        }

        public static string SettingsPath(string guid)
        {
            return RegistryNames.SettingsKey + "\\" + guid.ToLowerInvariant();
        }

        // Lecture dans le vrai HKLM, toujours (noms des sorties, effets tiers…).
        public static RegistryKey OpenRealRead(string path)
        {
            using (RegistryKey hklm = RealHklm()) return hklm.OpenSubKey(path, false);
        }

        // Lecture d'une clé qu'OpticalVolume écrit : vrai HKLM, ou uniquement l'arbre simulé.
        public RegistryKey OpenRead(string path)
        {
            if (!Simulated) return OpenRealRead(path);
            using (RegistryKey hkcu = SimHkcu()) return hkcu.OpenSubKey(SimPath(path), false);
        }

        // Comme OpenRead, avec KEY_QUERY_VALUE seul (lecture des valeurs, sans énumération des
        // sous-clés) : le strict nécessaire pour lire Settings\{guid} (§ 11.1).
        public RegistryKey OpenReadValues(string path)
        {
            using (RegistryKey racine = Simulated ? SimHkcu() : RealHklm())
                return racine.OpenSubKey(Simulated ? SimPath(path) : path, RegistryKeyPermissionCheck.ReadSubTree,
                    RegistryRights.QueryValues);
        }

        RegistryKey OpenSimRead(string path)
        {
            using (RegistryKey hkcu = SimHkcu()) return hkcu.OpenSubKey(SimPath(path), false);
        }

        // FxProperties en lecture. En simulation : la copie simulée si elle existe ; sinon, si la
        // vraie clé contient notre CLSID (OpticalVolume réellement installé), une copie assainie
        // est d'abord créée (§ 11.3) ; sinon la vraie clé.
        public RegistryKey OpenFxRead(string guid)
        {
            if (Simulated)
            {
                RegistryKey sim = OpenSimRead(FxPath(guid));
                if (sim != null) return sim;
                bool ours;
                using (RegistryKey real = OpenRealRead(FxPath(guid)))
                {
                    if (real == null) return null;
                    ours = FxEmplacements.ContainsOurClsid(real);
                }
                if (ours)
                {
                    CopyRealFxToSimulation(guid);
                    sim = OpenSimRead(FxPath(guid));
                    if (sim != null) return sim;
                }
            }
            return OpenRealRead(FxPath(guid));
        }

        public bool EndpointExists(string guid)
        {
            using (RegistryKey k = OpenFxRead(guid)) return k != null;
        }

        // Properties d'une sortie : en simulation, la copie simulée d'abord (sortie fictive des
        // tests), puis la vraie clé.
        public RegistryKey OpenPropertiesRead(string guid)
        {
            if (Simulated)
            {
                RegistryKey sim = OpenSimRead(PropertiesPath(guid));
                if (sim != null) return sim;
            }
            return OpenRealRead(PropertiesPath(guid));
        }

        // DeviceState lu dans le registre (Render\{guid}), -1 si inconnu. Les 4 bits de poids
        // faible portent l'état DEVICE_STATE_* ; les autres sont des drapeaux internes.
        public int ReadDeviceStateFromRegistry(string guid)
        {
            string path = RegistryNames.RenderKey + "\\" + guid;
            RegistryKey k = Simulated ? OpenSimRead(path) : null;
            if (k == null) k = OpenRealRead(path);
            if (k == null) return -1;
            using (k)
            {
                object v = k.GetValue(RegistryNames.DeviceStateValue);
                if (v is int) return ((int)v) & 0xF;
                return -1;
            }
        }

        // GUID des sorties de rendu présentes dans le registre (en simulation : réelles et fictives).
        public List<string> RenderGuids()
        {
            List<string> result = new List<string>();
            using (RegistryKey render = OpenRealRead(RegistryNames.RenderKey))
            {
                if (render != null)
                    foreach (string g in render.GetSubKeyNames())
                        if (FxEmplacements.IsValidGuid(g)) result.Add(g.ToLowerInvariant());
            }
            if (Simulated)
            {
                using (RegistryKey render = OpenSimRead(RegistryNames.RenderKey))
                {
                    if (render != null)
                        foreach (string g in render.GetSubKeyNames())
                        {
                            string lower = g.ToLowerInvariant();
                            if (FxEmplacements.IsValidGuid(g) && !result.Contains(lower)) result.Add(lower);
                        }
                }
            }
            return result;
        }

        // Vrai si la sortie n'existe que dans l'arbre simulé (sortie fictive des tests).
        public bool IsSimulationOnlyEndpoint(string guid)
        {
            if (!Simulated) return false;
            using (RegistryKey real = OpenRealRead(RegistryNames.RenderKey + "\\" + guid))
            {
                if (real != null) return false;
            }
            using (RegistryKey sim = OpenSimRead(RegistryNames.RenderKey + "\\" + guid)) return sim != null;
        }

        // 9.5 et § 11.3 : copie des vraies valeurs de FxProperties dans l'arbre simulé, une seule
        // fois. Si la vraie clé contient notre CLSID, la copie est assainie : les deux valeurs
        // gérées reprennent l'état de la vraie sauvegarde (lue seulement), et notre CLSID est
        // retiré de toute autre valeur d'effet. Renvoie faux si la vraie clé n'existe pas.
        public bool CopyRealFxToSimulation(string guid)
        {
            if (!Simulated) return false;
            string path = FxPath(guid);
            using (RegistryKey existing = OpenSimRead(path))
            {
                if (existing != null) return true;
            }
            using (RegistryKey real = OpenRealRead(path))
            {
                if (real == null) return false;
                using (RegistryKey hkcu = SimHkcu())
                using (RegistryKey sim = hkcu.CreateSubKey(SimPath(path), RegistryKeyPermissionCheck.ReadWriteSubTree))
                {
                    foreach (string name in real.GetValueNames())
                        CopyValue(real, sim, name, name);
                    if (FxEmplacements.ContainsOurClsid(real)) Sanitize(guid, sim);
                }
            }
            return true;
        }

        static void Sanitize(string guid, RegistryKey sim)
        {
            if (FxEmplacements.IsOurClsid(FxEmplacements.ReadClsid(sim, RegistryNames.FxEndpoint)))
            {
                using (RegistryKey backup = OpenRealRead(EndpointPath(guid) + "\\" + RegistryNames.BackupSubKey))
                {
                    if (backup == null)
                        sim.DeleteValue(RegistryNames.FxEndpoint, false);
                    else
                    {
                        string[] absent = backup.GetValue(RegistryNames.AbsentValuesName) as string[];
                        if (absent == null) absent = new string[0];
                        foreach (string name in RegistryNames.ManagedValues)
                        {
                            bool isAbsent = false;
                            foreach (string a in absent)
                                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) isAbsent = true;
                            if (isAbsent) sim.DeleteValue(name, false);
                            else if (HasValue(backup, name)) CopyValue(backup, sim, name, name);
                            else if (name == RegistryNames.FxEndpoint) sim.DeleteValue(name, false);
                        }
                    }
                }
            }
            // Toute autre valeur d'effet qui contiendrait encore notre CLSID.
            foreach (string name in sim.GetValueNames())
            {
                if (!name.StartsWith(RegistryNames.FxPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                object v = sim.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                string s = v as string;
                string[] m = v as string[];
                if (s != null && s.IndexOf(RegistryNames.OurClsid, StringComparison.OrdinalIgnoreCase) >= 0)
                    sim.DeleteValue(name, false);
                else if (m != null)
                {
                    List<string> kept = new List<string>();
                    foreach (string e in m) if (!FxEmplacements.IsOurClsid(e)) kept.Add(e);
                    if (kept.Count == m.Length) continue;
                    if (kept.Count == 0) sim.DeleteValue(name, false);
                    else sim.SetValue(name, kept.ToArray(), RegistryValueKind.MultiString);
                }
            }
        }

        // ------------------------------------------------------------------ outils

        // Copie une valeur avec son type exact (sans expansion des variables d'environnement).
        public static void CopyValue(RegistryKey from, RegistryKey to, string fromName, string toName)
        {
            RegistryValueKind kind = from.GetValueKind(fromName);
            object data = from.GetValue(fromName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (data == null) return;
            if (kind == RegistryValueKind.Unknown) kind = RegistryValueKind.None;
            to.SetValue(toName, data, kind);
        }

        public static bool HasValue(RegistryKey key, string name)
        {
            foreach (string n in key.GetValueNames())
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
