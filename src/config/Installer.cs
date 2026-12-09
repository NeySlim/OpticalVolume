// Installation, retrait et désinstallation (docs/DESIGN.md, sections 4.2 à 4.4 et 8).
// Toutes les écritures registre et fichiers passent par OvContext, qui les redirige vers
// l'arbre simulé en mode /simulate (9.5).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OpticalVolume
{
    // Erreur porteuse d'un code de sortie de 9.3.
    sealed class OvException : Exception
    {
        public readonly int Code;
        public OvException(int code, string message) : base(message) { Code = code; }
    }

    // Accès au registre et aux dossiers, réels ou simulés.
    sealed class OvContext
    {
        public readonly bool Simulated;
        public readonly string SimulationFolder;

        public OvContext(string simulationFolder)
        {
            Simulated = simulationFolder != null;
            SimulationFolder = simulationFolder;
        }

        public string ProgramFilesDir
        {
            get
            {
                string root = Simulated ? Path.Combine(SimulationFolder, "ProgramFiles")
                                        : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                return Path.Combine(root, RegistryNames.ProductFolder);
            }
        }

        public string ProgramDataDir
        {
            get
            {
                string root = Simulated ? Path.Combine(SimulationFolder, "ProgramData")
                                        : Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                return Path.Combine(root, RegistryNames.ProductFolder);
            }
        }

        public static RegistryKey RealHklm()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        }

        static RegistryKey SimHkcu()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        }

        static string SimPath(string hklmPath)
        {
            return RegistryNames.SimulationHklm + "\\" + hklmPath;
        }

        public static string FxPath(string guid)
        {
            return RegistryNames.RenderKey + "\\" + guid + "\\FxProperties";
        }

        // Lecture dans le vrai HKLM, toujours (noms des sorties, effets tiers…).
        public static RegistryKey OpenRealRead(string path)
        {
            using (RegistryKey hklm = RealHklm()) return hklm.OpenSubKey(path, false);
        }

        // Lecture d'une clé que l'appli écrit : vrai HKLM, ou uniquement l'arbre simulé.
        public RegistryKey OpenRead(string path)
        {
            if (!Simulated) return OpenRealRead(path);
            using (RegistryKey hkcu = SimHkcu()) return hkcu.OpenSubKey(SimPath(path), false);
        }

        public RegistryKey OpenWritable(string path)
        {
            if (!Simulated)
            {
                using (RegistryKey hklm = RealHklm()) return hklm.OpenSubKey(path, true);
            }
            using (RegistryKey hkcu = SimHkcu()) return hkcu.OpenSubKey(SimPath(path), true);
        }

        public RegistryKey CreateKey(string path)
        {
            if (!Simulated)
            {
                using (RegistryKey hklm = RealHklm()) return hklm.CreateSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree);
            }
            using (RegistryKey hkcu = SimHkcu()) return hkcu.CreateSubKey(SimPath(path), RegistryKeyPermissionCheck.ReadWriteSubTree);
        }

        public void DeleteKeyTree(string path)
        {
            if (!Simulated)
            {
                using (RegistryKey hklm = RealHklm()) hklm.DeleteSubKeyTree(path, false);
                return;
            }
            using (RegistryKey hkcu = SimHkcu()) hkcu.DeleteSubKeyTree(SimPath(path), false);
        }

        // Chemin pour reg.exe export.
        public string ExportPath(string path)
        {
            return Simulated ? "HKCU\\" + SimPath(path) : "HKLM\\" + path;
        }

        // FxProperties en lecture : en simulation, la copie simulée si elle existe, sinon la vraie clé.
        public RegistryKey OpenFxRead(string guid)
        {
            if (Simulated)
            {
                using (RegistryKey hkcu = SimHkcu())
                {
                    RegistryKey sim = hkcu.OpenSubKey(SimPath(FxPath(guid)), false);
                    if (sim != null) return sim;
                }
            }
            return OpenRealRead(FxPath(guid));
        }

        public bool EndpointExists(string guid)
        {
            using (RegistryKey k = OpenFxRead(guid)) return k != null;
        }

        // FxProperties en écriture de valeurs seulement (8.4). Jamais de prise de possession ni
        // de modification d'ACL ; repli par REG_OPTION_BACKUP_RESTORE si l'ACL refuse.
        public RegistryKey OpenFxWritable(string guid)
        {
            string path = FxPath(guid);
            if (Simulated)
            {
                CopyRealFxToSimulation(guid);
                using (RegistryKey hkcu = SimHkcu())
                {
                    RegistryKey k = hkcu.OpenSubKey(SimPath(path), true);
                    if (k == null) throw new OvException(ExitCodes.EndpointNotFound, "FxProperties introuvable pour " + guid);
                    return k;
                }
            }
            try
            {
                using (RegistryKey hklm = RealHklm())
                {
                    RegistryKey k = hklm.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
                        RegistryRights.QueryValues | RegistryRights.SetValue);
                    if (k == null) throw new OvException(ExitCodes.EndpointNotFound, "FxProperties introuvable pour " + guid);
                    return k;
                }
            }
            catch (SecurityException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            Journal.Write("accès refusé à FxProperties de " + guid + " : tentative avec SeBackupPrivilege/SeRestorePrivilege");
            NativeMethods.EnablePrivilege("SeBackupPrivilege");
            NativeMethods.EnablePrivilege("SeRestorePrivilege");
            SafeRegistryHandle handle;
            int disposition;
            int err = NativeMethods.RegCreateKeyEx(NativeMethods.HKEY_LOCAL_MACHINE, path, 0, null,
                NativeMethods.REG_OPTION_BACKUP_RESTORE,
                NativeMethods.KEY_QUERY_VALUE | NativeMethods.KEY_SET_VALUE | NativeMethods.KEY_WOW64_64KEY,
                IntPtr.Zero, out handle, out disposition);
            if (err != 0)
                throw new OvException(ExitCodes.AccessDenied, "ouverture de FxProperties impossible (" + guid + "), erreur " + err);
            if (disposition != NativeMethods.REG_OPENED_EXISTING_KEY)
            {
                // Ne doit pas arriver (existence vérifiée avant) : on ne crée jamais de clé sous Render.
                handle.Dispose();
                throw new OvException(ExitCodes.EndpointNotFound, "FxProperties introuvable pour " + guid);
            }
            return RegistryKey.FromHandle(handle, RegistryView.Registry64);
        }

        // 9.5 : copie des vraies valeurs de FxProperties dans l'arbre simulé, une seule fois.
        void CopyRealFxToSimulation(string guid)
        {
            string path = FxPath(guid);
            using (RegistryKey hkcu = SimHkcu())
            using (RegistryKey existing = hkcu.OpenSubKey(SimPath(path), false))
            {
                if (existing != null) return;
            }
            using (RegistryKey real = OpenRealRead(path))
            {
                if (real == null) return;
                using (RegistryKey hkcu = SimHkcu())
                using (RegistryKey sim = hkcu.CreateSubKey(SimPath(path), RegistryKeyPermissionCheck.ReadWriteSubTree))
                {
                    foreach (string name in real.GetValueNames())
                        Backup.CopyValue(real, sim, name, name);
                }
            }
        }

        // Sorties à examiner pour le balayage de désinstallation.
        public List<string> RenderGuidsForSweep()
        {
            List<string> result = new List<string>();
            using (RegistryKey render = OpenRealRead(RegistryNames.RenderKey))
            {
                if (render != null)
                {
                    foreach (string g in render.GetSubKeyNames())
                        if (!Simulated) result.Add(g);
                        else
                        {
                            // En simulation, une sortie réelle qui contiendrait notre CLSID est d'abord
                            // copiée dans l'arbre simulé, puis traitée comme les autres.
                            bool ours;
                            using (RegistryKey fx = render.OpenSubKey(g + "\\FxProperties", false))
                                ours = fx != null && Installer.ContainsOurClsid(fx);
                            if (ours) CopyRealFxToSimulation(g);
                        }
                }
            }
            if (Simulated)
            {
                using (RegistryKey hkcu = SimHkcu())
                using (RegistryKey render = hkcu.OpenSubKey(SimPath(RegistryNames.RenderKey), false))
                {
                    if (render != null) result.AddRange(render.GetSubKeyNames());
                }
            }
            return result;
        }
    }

    static class Installer
    {
        public static bool IsValidGuid(string s)
        {
            return s != null && Regex.IsMatch(s, RegistryNames.GuidPattern);
        }

        public static bool IsOurClsid(string s)
        {
            return s != null && string.Equals(s.Trim(), RegistryNames.OurClsid, StringComparison.OrdinalIgnoreCase);
        }

        // Valeur d'emplacement lue en chaîne (REG_SZ attendu ; première chaîne d'un REG_MULTI_SZ toléré).
        public static string ReadClsid(RegistryKey fx, string name)
        {
            object v = fx.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string s = v as string;
            if (s != null) return s.Trim();
            string[] m = v as string[];
            if (m != null && m.Length > 0) return m[0].Trim();
            return null;
        }

        public static bool ContainsOurClsid(RegistryKey fx)
        {
            foreach (string name in fx.GetValueNames())
            {
                if (!name.StartsWith(RegistryNames.FxPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                object v = fx.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                string s = v as string;
                if (s != null && s.IndexOf(RegistryNames.OurClsid, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                string[] m = v as string[];
                if (m != null)
                    foreach (string e in m)
                        if (IsOurClsid(e)) return true;
            }
            return false;
        }

        static void CheckGuids(List<string> guids)
        {
            foreach (string g in guids)
            {
                if (!IsValidGuid(g))
                    throw new OvException(ExitCodes.EndpointNotFound, "identifiant de sortie invalide : " + g);
            }
        }

        // ---------------------------------------------------------------- /install

        public static int Install(OvContext ctx, List<string> guids, bool replace)
        {
            // 1. Validation, et vérification en lecture seule de chaque sortie avant toute
            //    écriture, pour qu'un refus (codes 2, 3, 4) ne laisse rien derrière lui.
            CheckGuids(guids);
            foreach (string g in guids)
            {
                using (RegistryKey fx = ctx.OpenFxRead(g))
                {
                    if (fx == null)
                        throw new OvException(ExitCodes.EndpointNotFound, "sortie introuvable : " + g);
                    CheckSlot(fx, g, replace);
                }
            }

            byte[] dll = ReadResource(RegistryNames.ResourceDll);
            byte[] ps1 = ReadResource(RegistryNames.ResourcePs1);
            byte[] cmd = ReadResource(RegistryNames.ResourceCmd);

            // 2. Dossiers et fichiers.
            string pf = ctx.ProgramFilesDir;
            string pd = ctx.ProgramDataDir;
            string rescueDir = Path.Combine(pf, RegistryNames.RescueFolder);
            string statusDir = Path.Combine(pd, RegistryNames.StatusFolder);
            Directory.CreateDirectory(pf);
            Directory.CreateDirectory(rescueDir);
            Directory.CreateDirectory(statusDir);
            Directory.CreateDirectory(Path.Combine(pd, RegistryNames.BackupFolder));
            Directory.CreateDirectory(Path.Combine(pd, RegistryNames.JournalFolder));

            string dllPath = Path.Combine(pf, RegistryNames.DllName);
            string exePath = Path.Combine(pf, RegistryNames.ExeName);
            ReplaceFile(ctx, dllPath, dll);
            string self = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase))
                ReplaceFile(ctx, exePath, File.ReadAllBytes(self));
            ReplaceFile(ctx, Path.Combine(rescueDir, RegistryNames.RescuePs1), ps1);
            ReplaceFile(ctx, Path.Combine(rescueDir, RegistryNames.RescueCmd), cmd);
            if (!ctx.Simulated) SetStatusFolderAcl(statusDir);
            Journal.Write("fichiers en place dans " + pf);

            // 3. Enregistrement COM / APO (8.2), clé produit et entrée Uninstall (8.3).
            WriteComRegistration(ctx, dllPath);
            using (RegistryKey k = ctx.CreateKey(RegistryNames.ProductKey))
            {
                k.SetValue("InstallDir", pf, RegistryValueKind.String);
                k.SetValue("Version", RegistryNames.Version, RegistryValueKind.String);
            }
            using (RegistryKey k = ctx.CreateKey(RegistryNames.UninstallKey))
            {
                k.SetValue("DisplayName", "OpticalVolume", RegistryValueKind.String);
                k.SetValue("DisplayVersion", RegistryNames.Version, RegistryValueKind.String);
                k.SetValue("Publisher", "OpticalVolume", RegistryValueKind.String);
                k.SetValue("InstallLocation", pf, RegistryValueKind.String);
                k.SetValue("DisplayIcon", exePath, RegistryValueKind.String);
                k.SetValue("UninstallString", "\"" + exePath + "\" /uninstall", RegistryValueKind.String);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            Journal.Write("enregistrement COM et APO écrit");

            // 4. Chaque sortie, en dernier.
            foreach (string g in guids) InstallEndpoint(ctx, g, replace);
            return ExitCodes.Success;
        }

        static void CheckSlot(RegistryKey fx, string guid, bool replace)
        {
            if (fx.GetValue(RegistryNames.FxCompositeEndpoint) != null)
                throw new OvException(ExitCodes.CompositeKey, "clé composite EFX présente sur " + guid);
            string current = ReadClsid(fx, RegistryNames.FxEndpoint);
            if (!string.IsNullOrEmpty(current) && !IsOurClsid(current) && !replace)
                throw new OvException(ExitCodes.SlotOccupied, "emplacement EFX de " + guid + " occupé par " + current
                    + " (" + Endpoints.ApoName(null, current) + ")");
        }

        static void InstallEndpoint(OvContext ctx, string guid, bool replace)
        {
            string key = guid.ToLowerInvariant();
            string epPath = RegistryNames.EndpointsKey + "\\" + key;
            using (RegistryKey fx = ctx.OpenFxWritable(guid))
            {
                CheckSlot(fx, guid, replace);
                string current = ReadClsid(fx, RegistryNames.FxEndpoint);
                bool ours = IsOurClsid(current);
                string[] modes = fx.GetValue(RegistryNames.FxEndpointModes) as string[];
                bool modesOk = modes != null && modes.Length == 1 && string.Equals(modes[0], RegistryNames.ModeDefault, StringComparison.OrdinalIgnoreCase);

                bool hasEndpointKey;
                using (RegistryKey ep = ctx.OpenRead(epPath)) hasEndpointKey = ep != null;

                if (ours && modesOk && hasEndpointKey)
                {
                    Journal.Write(guid + " : déjà installé, rien à écrire");
                    return;
                }

                string export = Backup.ExportFx(ctx, guid);
                Journal.Write(guid + " : FxProperties exporté dans " + export);

                // Notre clé existe mais ,7 n'est plus à nous (mise à jour de pilote, autre
                // logiciel) : la sauvegarde décrit un état disparu. On la jette et on refait
                // Endpoints\{guid} et Backup depuis l'état courant.
                if (!ours && hasEndpointKey)
                {
                    Journal.Write(guid + " : avertissement, sauvegarde périmée (l'emplacement EFX ne contient plus OpticalVolume) ; elle est refaite depuis l'état actuel");
                    ctx.DeleteKeyTree(epPath);
                    hasEndpointKey = false;
                }

                if (!hasEndpointKey)
                {
                    string name, desc, hwid;
                    Endpoints.ReadNames(guid, out name, out desc, out hwid);
                    using (RegistryKey ep = ctx.CreateKey(epPath))
                    {
                        ep.SetValue("FormatVersion", 1, RegistryValueKind.DWord);
                        ep.SetValue("InstalledUtc", UtcStamp(), RegistryValueKind.String);
                        ep.SetValue("DeviceName", name ?? "", RegistryValueKind.String);
                        ep.SetValue("DeviceDesc", desc ?? "", RegistryValueKind.String);
                        ep.SetValue("Slot", RegistryNames.SlotEfx, RegistryValueKind.String);
                        ep.SetValue("ReplacedClsid", (ours || string.IsNullOrEmpty(current)) ? "" : current, RegistryValueKind.String);
                        ep.SetValue("RegExportFile", export, RegistryValueKind.String);
                    }
                }
                Backup.SaveOnce(ctx, epPath, fx);

                // La sortie n'est pointée vers notre CLSID qu'en tout dernier (8.5).
                if (!modesOk)
                    fx.SetValue(RegistryNames.FxEndpointModes, new string[] { RegistryNames.ModeDefault }, RegistryValueKind.MultiString);
                if (!ours)
                    fx.SetValue(RegistryNames.FxEndpoint, RegistryNames.OurClsid, RegistryValueKind.String);
                Journal.Write(guid + " : installé" + (ours || string.IsNullOrEmpty(current) ? "" : " (remplace " + current + ")"));
            }
        }

        static void WriteComRegistration(OvContext ctx, string dllPath)
        {
            using (RegistryKey k = ctx.CreateKey(RegistryNames.ClsidKey))
                k.SetValue("", RegistryNames.ComDefaultName, RegistryValueKind.String);
            using (RegistryKey k = ctx.CreateKey(RegistryNames.InprocKey))
            {
                k.SetValue("", dllPath, RegistryValueKind.String);
                k.SetValue("ThreadingModel", "Both", RegistryValueKind.String);
            }
            using (RegistryKey k = ctx.CreateKey(RegistryNames.ApoKey))
            {
                k.SetValue("FriendlyName", RegistryNames.ApoFriendlyName, RegistryValueKind.String);
                k.SetValue("Copyright", "OpticalVolume", RegistryValueKind.String);
                k.SetValue("MajorVersion", RegistryNames.VersionMajor, RegistryValueKind.DWord);
                k.SetValue("MinorVersion", RegistryNames.VersionMinor, RegistryValueKind.DWord);
                k.SetValue("Flags", RegistryNames.ApoFlags, RegistryValueKind.DWord);
                k.SetValue("MinInputConnections", 1, RegistryValueKind.DWord);
                k.SetValue("MaxInputConnections", 1, RegistryValueKind.DWord);
                k.SetValue("MinOutputConnections", 1, RegistryValueKind.DWord);
                k.SetValue("MaxOutputConnections", 1, RegistryValueKind.DWord);
                k.SetValue("MaxInstances", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
                k.SetValue("NumAPOInterfaces", 1, RegistryValueKind.DWord);
                k.SetValue("APOInterface0", RegistryNames.IidAudioProcessingObject, RegistryValueKind.String);
            }
        }

        // Ressource embarquée ; une ressource absente ou vide arrête l'installation avant toute écriture.
        public static byte[] ReadResource(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null)
                    throw new OvException(ExitCodes.Unexpected, string.Format(Texts.MissingResourceFormat, name));
                if (s.Length == 0)
                {
                    if (name == RegistryNames.ResourceDll) throw new OvException(ExitCodes.Unexpected, Texts.EmptyDllResource);
                    throw new OvException(ExitCodes.Unexpected, string.Format(Texts.MissingResourceFormat, name));
                }
                byte[] data = new byte[s.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = s.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return data;
            }
        }

        // Remplacement d'un fichier éventuellement chargé (8.1). La nouvelle version est d'abord
        // écrite sous un nom temporaire : l'ancienne n'est déplacée qu'une fois la copie réussie,
        // et remise en place si le renommage final échoue.
        static void ReplaceFile(OvContext ctx, string path, byte[] data)
        {
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path, data);
                return;
            }
            byte[] old = File.ReadAllBytes(path);
            if (SameBytes(old, data)) return;
            string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            string temp = path + ".new-" + stamp;
            string renamed = path + ".old-" + stamp;
            try
            {
                File.WriteAllBytes(temp, data);
            }
            catch (Exception)
            {
                try { File.Delete(temp); } catch (Exception) { }
                throw;
            }
            try
            {
                File.Move(path, renamed);
            }
            catch (Exception)
            {
                try { File.Delete(temp); } catch (Exception) { }
                throw;
            }
            try
            {
                File.Move(temp, path);
            }
            catch (Exception)
            {
                try { File.Move(renamed, path); }
                catch (Exception ex) { Journal.Write("impossible de remettre " + path + " en place : " + ex.Message); }
                try { File.Delete(temp); } catch (Exception) { }
                throw;
            }
            DeleteOrSchedule(ctx, renamed);
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // Supprime un fichier ; s'il est verrouillé, programme sa suppression au redémarrage
        // (hors simulation : MOVEFILE_DELAY_UNTIL_REBOOT demande les droits administrateur).
        static void DeleteOrSchedule(OvContext ctx, string path)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (ctx.Simulated)
            {
                Journal.Write("fichier verrouillé laissé en place (simulation) : " + path);
                return;
            }
            if (NativeMethods.MoveFileEx(path, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT))
                Journal.Write("suppression programmée au redémarrage : " + path);
            else
                Journal.Write("impossible de programmer la suppression de " + path);
        }

        // 6.6 : « Modifier » pour LOCAL SERVICE et NT SERVICE\Audiosrv, hérité par les fichiers.
        static void SetStatusFolderAcl(string dir)
        {
            DirectorySecurity sec = Directory.GetAccessControl(dir);
            foreach (string sid in new string[] { RegistryNames.SidLocalService, RegistryNames.SidAudiosrv })
            {
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                    AccessControlType.Allow));
            }
            Directory.SetAccessControl(dir, sec);
        }

        public static string UtcStamp()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        // ---------------------------------------------------------------- /remove

        public static int Remove(OvContext ctx, List<string> guids)
        {
            CheckGuids(guids);
            foreach (string g in guids)
            {
                bool known;
                using (RegistryKey ep = ctx.OpenRead(RegistryNames.EndpointsKey + "\\" + g.ToLowerInvariant())) known = ep != null;
                if (!ctx.EndpointExists(g) && !known)
                    throw new OvException(ExitCodes.EndpointNotFound, "sortie introuvable : " + g);
            }
            foreach (string g in guids) RemoveEndpoint(ctx, g);
            return ExitCodes.Success;
        }

        static void RemoveEndpoint(OvContext ctx, string guid)
        {
            string epPath = RegistryNames.EndpointsKey + "\\" + guid.ToLowerInvariant();
            if (ctx.EndpointExists(guid))
            {
                bool ours;
                using (RegistryKey fx = ctx.OpenFxRead(guid)) ours = IsOurClsid(ReadClsid(fx, RegistryNames.FxEndpoint));
                if (ours)
                {
                    // OpenFxWritable d'abord : en simulation, c'est lui qui copie la vraie clé
                    // dans l'arbre simulé, que l'export lit ensuite.
                    using (RegistryKey fx = ctx.OpenFxWritable(guid))
                    {
                        ExportBeforeCleanup(ctx, guid, " : FxProperties exporté dans ");
                        Backup.Restore(ctx, epPath, fx);
                    }
                    Journal.Write(guid + " : retiré, valeurs d'origine restaurées");
                }
                else
                {
                    bool known;
                    using (RegistryKey ep = ctx.OpenRead(epPath)) known = ep != null;
                    if (known)
                        Journal.Write(guid + " : avertissement, l'emplacement EFX ne contient plus OpticalVolume ; FxProperties laissé tel quel");
                    else
                        Journal.Write(guid + " : OpticalVolume n'est pas installé sur cette sortie");
                }
            }
            else
            {
                Journal.Write(guid + " : avertissement, la sortie n'existe plus ; seule notre clé est supprimée");
            }
            ctx.DeleteKeyTree(epPath);
        }

        // ---------------------------------------------------------------- /uninstall

        public static int Uninstall(OvContext ctx)
        {
            int result = ExitCodes.Success;

            // 1. Retrait de chaque sortie connue, puis balayage de toutes les sorties.
            List<string> known = new List<string>();
            using (RegistryKey eps = ctx.OpenRead(RegistryNames.EndpointsKey))
                if (eps != null) known.AddRange(eps.GetSubKeyNames());
            foreach (string g in known)
            {
                try
                {
                    RemoveEndpoint(ctx, g);
                }
                catch (Exception ex)
                {
                    Journal.Write(g + " : échec du retrait : " + ex.Message);
                    result = ExitCodes.Unexpected;
                }
            }
            foreach (string g in ctx.RenderGuidsForSweep())
            {
                try
                {
                    SweepEndpoint(ctx, g);
                }
                catch (Exception ex)
                {
                    Journal.Write(g + " : échec du balayage : " + ex.Message);
                    result = ExitCodes.Unexpected;
                }
            }
            // Si une sortie pointe encore vers nous, on garde l'enregistrement COM (8.5 : FxProperties d'abord).
            if (result != ExitCodes.Success)
            {
                Journal.Write("désinstallation interrompue : une sortie n'a pas pu être nettoyée, l'enregistrement COM est conservé");
                return result;
            }

            // 2. Redémarrage du service audio (décharge la DLL).
            if (!AudioService.Restart(ctx)) result = ExitCodes.AudioRestartFailed;

            // 3. Clés 8.2 et 8.3.
            ctx.DeleteKeyTree(RegistryNames.ClsidKey);
            ctx.DeleteKeyTree(RegistryNames.ApoKey);
            ctx.DeleteKeyTree(RegistryNames.ProductKey);
            ctx.DeleteKeyTree(RegistryNames.UninstallKey);
            Journal.Write("clés de registre supprimées");

            // 4. Fichiers de Program Files ; Sauvegardes et Journal sont conservés.
            DeleteProgramFiles(ctx);
            Journal.Write("désinstallation terminée ; sauvegardes et journal conservés dans " + ctx.ProgramDataDir);
            return result;
        }

        // Export .reg avant un retrait ou un balayage : utile mais non bloquant. La restauration
        // s'appuie sur la clé Backup ; un échec de l'export (disque plein, reg.exe bloqué) ne doit
        // pas laisser le module sur la sortie.
        static void ExportBeforeCleanup(OvContext ctx, string guid, string successText)
        {
            try
            {
                string export = Backup.ExportFx(ctx, guid);
                Journal.Write(guid + successText + export);
            }
            catch (Exception ex)
            {
                Journal.Write(guid + " : avertissement, export .reg impossible (" + ex.Message + ") ; retrait poursuivi");
            }
        }

        static void SweepEndpoint(OvContext ctx, string guid)
        {
            bool found;
            using (RegistryKey fx = ctx.OpenFxRead(guid)) found = fx != null && ContainsOurClsid(fx);
            if (!found) return;
            using (RegistryKey fx = ctx.OpenFxWritable(guid))
            {
                ExportBeforeCleanup(ctx, guid, " : CLSID résiduel trouvé, FxProperties exporté dans ");
                foreach (string name in fx.GetValueNames())
                {
                    if (!name.StartsWith(RegistryNames.FxPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    object v = fx.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    string s = v as string;
                    string[] m = v as string[];
                    if (s != null && s.IndexOf(RegistryNames.OurClsid, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        fx.DeleteValue(name, false);
                        Journal.Write(guid + " : valeur " + name + " supprimée");
                    }
                    else if (m != null)
                    {
                        List<string> kept = new List<string>();
                        foreach (string e in m) if (!IsOurClsid(e)) kept.Add(e);
                        if (kept.Count == m.Length) continue;
                        if (kept.Count == 0) fx.DeleteValue(name, false);
                        else fx.SetValue(name, kept.ToArray(), RegistryValueKind.MultiString);
                        Journal.Write(guid + " : CLSID retiré de la liste " + name);
                    }
                }
            }
        }

        static void DeleteProgramFiles(OvContext ctx)
        {
            string pf = ctx.ProgramFilesDir;
            if (!Directory.Exists(pf)) return;
            string self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            foreach (string file in Directory.GetFiles(pf, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(Path.GetFullPath(file), self, StringComparison.OrdinalIgnoreCase))
                {
                    // L'exe en cours d'exécution se renomme puis programme la suppression du fichier
                    // renommé au redémarrage : une réinstallation avant ce redémarrage ne sera pas
                    // effacée. Si le renommage échoue, l'exe reste en place (sans danger).
                    if (ctx.Simulated) continue;
                    string renamedSelf = file + ".old-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                    try
                    {
                        File.Move(file, renamedSelf);
                    }
                    catch (Exception ex)
                    {
                        Journal.Write("exe en cours d'exécution laissé en place (" + ex.Message + ") : " + file);
                        continue;
                    }
                    if (NativeMethods.MoveFileEx(renamedSelf, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT))
                        Journal.Write("suppression programmée au redémarrage : " + renamedSelf);
                    else
                        Journal.Write("impossible de programmer la suppression de " + renamedSelf);
                    continue;
                }
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch (Exception)
                {
                    // DLL encore chargée : renommer puis supprimer au redémarrage.
                    string target = file;
                    try
                    {
                        target = file + ".old-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                        File.Move(file, target);
                    }
                    catch (Exception)
                    {
                        target = file;
                    }
                    DeleteOrSchedule(ctx, target);
                }
            }
            string[] dirs = Directory.GetDirectories(pf, "*", SearchOption.AllDirectories);
            Array.Sort(dirs);
            Array.Reverse(dirs); // les plus profonds d'abord
            List<string> all = new List<string>(dirs);
            all.Add(pf);
            foreach (string d in all)
            {
                try
                {
                    Directory.Delete(d, false);
                }
                catch (Exception)
                {
                    if (!ctx.Simulated) NativeMethods.MoveFileEx(d, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);
                }
            }
        }
    }
}
