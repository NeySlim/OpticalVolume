// Enregistrement du module, installation et retrait par sortie, désinstallation (DESIGN.md 4.2 à
// 4.4 et 8 ; DESIGN-V2 § 3.3, 3.5, 3.6 et 11.1). Le moteur ne copie ni ne supprime rien dans le
// dossier d'installation, sauf la purge des anciens modules (§ 3.5).
// Toutes les écritures registre et fichiers passent par OvContext, qui les redirige vers l'arbre
// simulé en mode /simulate (DESIGN.md 9.5).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security;
using System.Security.AccessControl;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OpticalVolume
{
    // Erreur porteuse d'un code de sortie (DESIGN-V2 § 3.3.2).
    sealed class OvException : Exception
    {
        public readonly int Code;
        public OvException(int code, string message) : base(message) { Code = code; }
    }

    // Accès au registre et aux dossiers, réels ou simulés, en écriture.
    sealed class OvContext : OvChemins
    {
        // Dossier d'installation : celui du moteur (réel), <simulation>\ProgramFiles\OpticalVolume sinon.
        public readonly string InstallDir;

        public OvContext(string simulationFolder) : base(simulationFolder)
        {
            InstallDir = Simulated ? DefaultInstallDir
                                   : Path.GetDirectoryName(Path.GetFullPath(Assembly.GetExecutingAssembly().Location));
        }

        public string ModuleRoot { get { return Path.Combine(InstallDir, RegistryNames.ModuleFolder); } }
        public string EnginePath { get { return Path.Combine(InstallDir, RegistryNames.EngineExeName); } }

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

        public void DeleteValue(string path, string name)
        {
            using (RegistryKey k = OpenWritable(path))
                if (k != null) k.DeleteValue(name, false);
        }

        // Crée ou ouvre Settings\{guid} et pose son ACL (§ 11.1). Les valeurs existantes restent.
        public void SecureSettingsKey(string guid)
        {
            string path = SettingsPath(guid);
            if (Simulated)
            {
                using (RegistryKey k = CreateKey(path)) Acl.SecureSettingsKey(this, k, guid);
                return;
            }
            RegistrySecurity sec = Acl.SettingsKeySecurity();
            using (RegistryKey hklm = RealHklm())
            {
                RegistryKey k = hklm.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
                    RegistryRights.ReadKey | RegistryRights.SetValue | RegistryRights.ChangePermissions | RegistryRights.TakeOwnership);
                if (k == null)
                {
                    // Clé neuve : créée directement avec son ACL.
                    using (hklm.CreateSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, sec)) { }
                    return;
                }
                using (k) k.SetAccessControl(sec);
            }
        }

        // Chemin pour reg.exe export.
        public string ExportPath(string path)
        {
            return Simulated ? "HKCU\\" + SimPath(path) : "HKLM\\" + path;
        }

        // FxProperties en écriture de valeurs seulement (DESIGN.md 8.4). Jamais de prise de
        // possession ni de modification d'ACL ; repli par REG_OPTION_BACKUP_RESTORE si l'ACL refuse.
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
    }

    static class Installer
    {
        public static string UtcStamp()
        {
            return DateTime.UtcNow.ToString(RegistryNames.UtcFormat, System.Globalization.CultureInfo.InvariantCulture);
        }

        static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Vrai si path est strictement sous dir.
        static bool IsUnder(string path, string dir)
        {
            string p = Path.GetFullPath(path);
            string d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }

        static List<string> CheckGuids(List<string> guids)
        {
            List<string> result = new List<string>();
            foreach (string g in guids)
            {
                if (!FxEmplacements.IsValidGuid(g))
                    throw new OvException(ExitCodes.EndpointNotFound, "identifiant de sortie invalide : " + g);
                string lower = g.ToLowerInvariant();
                if (!result.Contains(lower)) result.Add(lower);
            }
            return result;
        }

        // ---------------------------------------------------------------- /register

        public static void Register(OvContext ctx, string dllArgument, Resultat r)
        {
            // 0. Chemin : absolu, <InstallDir>\Module\<dossier>\OpticalVolumeApo.dll, fichier présent.
            string dll = CheckModulePath(ctx, dllArgument);

            // 1. Dossiers ProgramData et ACL (§ 3.6).
            Directory.CreateDirectory(ctx.ProgramDataDir);
            Acl.SecureStatusDirectory(ctx, ctx.StatusDir);
            Acl.SecureDirectory(ctx, ctx.JournalDir, false);
            Acl.SecureDirectory(ctx, ctx.RescueDataDir, false);
            Acl.SecureDirectory(ctx, ctx.BackupDir, false);
            Journal.Write("dossiers de données et ACL en place dans " + ctx.ProgramDataDir);

            // Ancien chemin du module : ModulePath (v2) ou, à défaut, InprocServer32 (v1).
            EtatProduit before = EtatProduit.Lire(ctx);
            string previous = !string.IsNullOrEmpty(before.ModulePath) ? before.ModulePath : before.InprocServerPath;

            // 2. Clés COM et AudioProcessingObjects (DESIGN.md 8.2).
            WriteComRegistration(ctx, dll);

            // 3. Clé produit.
            using (RegistryKey k = ctx.CreateKey(RegistryNames.ProductKey))
            {
                k.SetValue(RegistryNames.InstallDirValue, ctx.InstallDir, RegistryValueKind.String);
                k.SetValue(RegistryNames.VersionValue, Messages.EngineVersion, RegistryValueKind.String);
                k.SetValue(RegistryNames.ModulePathValue, dll, RegistryValueKind.String);
                // Une réinstallation repointe vers {app}\Module : Conserve n'a plus de raison d'être.
                k.DeleteValue(RegistryNames.ConserveValue, false);
            }
            Journal.Write("module enregistré : " + dll + (previous == null ? "" : " (avant : " + previous + ")"));

            // 4. Copie durable du script de secours.
            CopyRescue(ctx, r);

            // 5. Sorties déjà installées : changement de module en attente, Settings\{guid}, et
            //    AdapterKey/DeviceName pour le suivi (sorties installées par la v1).
            EtatProduit after = EtatProduit.Lire(ctx);
            if (after.Endpoints.Count > 0 && !SamePath(previous, dll))
            {
                WritePending(ctx, RegistryNames.PendingModule, RegistryNames.PendingModuleAction);
                r.RestartAudioRecommended = true;
                Journal.Write(after.Endpoints.Count + " sortie(s) installée(s) : nouveau module chargé au prochain redémarrage du son");
            }
            foreach (string g in after.Endpoints)
            {
                try
                {
                    ctx.SecureSettingsKey(g);
                    CompleteEndpointKey(ctx, g);
                }
                catch (Exception ex)
                {
                    r.Warn(g + " : Settings ou identification de l'adaptateur impossible : " + ex.Message);
                }
            }

            // 6. Tâche planifiée de suivi (§ 11.2).
            try
            {
                if (after.FollowEnabled) Suivi.CreateTask(ctx);
                else Suivi.DeleteTask(ctx);
            }
            catch (Exception ex)
            {
                r.Warn("tâche planifiée de suivi : " + ex.Message);
            }

            // 7. Purge des anciens modules (§ 3.5).
            Purge(ctx, r);
        }

        static string CheckModulePath(OvContext ctx, string arg)
        {
            if (string.IsNullOrEmpty(arg) || !Path.IsPathRooted(arg) || arg.StartsWith("\\\\"))
                throw new OvException(ExitCodes.InvalidArguments, "chemin du module non absolu : " + arg);
            string full;
            try
            {
                full = Path.GetFullPath(arg);
            }
            catch (Exception)
            {
                throw new OvException(ExitCodes.InvalidArguments, "chemin du module invalide : " + arg);
            }
            if (!string.Equals(Path.GetFileName(full), RegistryNames.DllName, StringComparison.OrdinalIgnoreCase))
                throw new OvException(ExitCodes.InvalidArguments, "nom du module inattendu : " + full);
            string folder = Path.GetDirectoryName(full);
            if (!SamePath(Path.GetDirectoryName(folder), ctx.ModuleRoot))
                throw new OvException(ExitCodes.InvalidArguments, "le module doit être dans " + ctx.ModuleRoot + "\\<version>\\ : " + full);
            if (!File.Exists(full))
                throw new OvException(ExitCodes.InvalidArguments, string.Format(Messages.ModuleFileMissingFormat, full));
            return full;
        }

        static void CopyRescue(OvContext ctx, Resultat r)
        {
            string source = Path.Combine(ctx.InstallDir, RegistryNames.RescueFolder);
            if (!Directory.Exists(source))
            {
                r.Warn("dossier de secours absent : " + source);
                return;
            }
            foreach (string f in Directory.GetFiles(source))
            {
                string dest = Path.Combine(ctx.RescueDataDir, Path.GetFileName(f));
                try
                {
                    File.Copy(f, dest, true);
                }
                catch (Exception ex)
                {
                    r.Warn("copie du script de secours impossible (" + Path.GetFileName(f) + ") : " + ex.Message);
                }
            }
            Journal.Write("script de secours copié dans " + ctx.RescueDataDir);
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

        // AdapterKey et DeviceName de Endpoints\{guid}, lus dans Properties s'ils manquent.
        static void CompleteEndpointKey(OvContext ctx, string guid)
        {
            using (RegistryKey ep = ctx.OpenWritable(OvChemins.EndpointPath(guid)))
            {
                if (ep == null) return;
                SortieNoms n = null;
                if (string.IsNullOrEmpty(ep.GetValue(RegistryNames.AdapterKeyValue) as string))
                {
                    n = FxEmplacements.LireNoms(ctx, guid);
                    if (!string.IsNullOrEmpty(n.AdapterKey))
                        ep.SetValue(RegistryNames.AdapterKeyValue, n.AdapterKey, RegistryValueKind.String);
                }
                if (string.IsNullOrEmpty(ep.GetValue(RegistryNames.DeviceNameValue) as string))
                {
                    if (n == null) n = FxEmplacements.LireNoms(ctx, guid);
                    if (!string.IsNullOrEmpty(n.Name))
                        ep.SetValue(RegistryNames.DeviceNameValue, n.Name, RegistryValueKind.String);
                }
            }
        }

        // ---------------------------------------------------------------- module enregistré

        // /install exige un module enregistré : ModulePath présent sur le disque et InprocServer32.
        public static void CheckModuleRegistered(OvContext ctx)
        {
            EtatProduit p = EtatProduit.Lire(ctx);
            if (string.IsNullOrEmpty(p.ModulePath) || !p.ComRegistered)
                throw new OvException(ExitCodes.ModuleNotRegistered, Messages.ModuleNotRegistered);
            if (!File.Exists(p.ModulePath))
                throw new OvException(ExitCodes.ModuleNotRegistered, string.Format(Messages.ModuleFileMissingFormat, p.ModulePath));
        }

        // ---------------------------------------------------------------- Pending

        public static void WritePending(OvContext ctx, string name, string action)
        {
            using (RegistryKey k = ctx.CreateKey(RegistryNames.PendingKey))
                k.SetValue(name, EntreeAttente.Format(action, DateTime.UtcNow), RegistryValueKind.String);
        }

        // ---------------------------------------------------------------- /install

        // Renvoie vrai si une sortie a été modifiée.
        public static bool Install(OvContext ctx, List<string> requested, bool replace, Resultat r)
        {
            CheckModuleRegistered(ctx);
            List<string> guids = CheckGuids(requested);

            // Vérification en lecture seule de chaque sortie avant toute écriture, pour qu'un refus
            // (codes 2, 3, 4) ne laisse rien derrière lui.
            foreach (string g in guids)
            {
                try
                {
                    using (RegistryKey fx = ctx.OpenFxRead(g))
                    {
                        if (fx == null)
                            throw new OvException(ExitCodes.EndpointNotFound, "sortie introuvable : " + g);
                        CheckSlot(ctx, fx, g, replace);
                    }
                }
                catch (OvException ex)
                {
                    MarkFailed(r, g, ex.Code, ex.Message);
                    throw;
                }
            }

            bool changed = false;
            foreach (string g in guids)
            {
                string outcome;
                try
                {
                    outcome = InstallEndpoint(ctx, g, replace);
                }
                catch (OvException ex)
                {
                    MarkFailed(r, g, ex.Code, ex.Message);
                    throw;
                }
                catch (Exception ex)
                {
                    MarkFailed(r, g, ExitCodes.Unexpected, ex.Message);
                    throw;
                }
                r.Sortie(g).Outcome = outcome;
                if (outcome != Resultat.AlreadyInstalled)
                {
                    WritePending(ctx, g, RegistryNames.PendingInstall);
                    changed = true;
                }
            }
            return changed;
        }

        static void MarkFailed(Resultat r, string guid, int code, string message)
        {
            ResultatSortie s = r.Sortie(guid);
            s.Outcome = Resultat.Failed;
            s.ExitCode = code;
            s.Message = message;
        }

        static void CheckSlot(OvContext ctx, RegistryKey fx, string guid, bool replace)
        {
            if (fx.GetValue(RegistryNames.FxCompositeEndpoint) != null)
                throw new OvException(ExitCodes.CompositeKey, "clé composite EFX présente sur " + guid);
            string current = FxEmplacements.ReadClsid(fx, RegistryNames.FxEndpoint);
            if (!string.IsNullOrEmpty(current) && !FxEmplacements.IsOurClsid(current) && !replace)
                throw new OvException(ExitCodes.SlotOccupied, "emplacement EFX de " + guid + " occupé par " + current
                    + " (" + FxEmplacements.ApoName(ctx, current) + ")");
        }

        // Installe sur une sortie. Renvoie installed, alreadyInstalled ou replaced.
        public static string InstallEndpoint(OvContext ctx, string guid, bool replace)
        {
            string key = guid.ToLowerInvariant();
            string epPath = OvChemins.EndpointPath(key);
            string outcome;
            using (RegistryKey fx = ctx.OpenFxWritable(key))
            {
                CheckSlot(ctx, fx, key, replace);
                string current = FxEmplacements.ReadClsid(fx, RegistryNames.FxEndpoint);
                bool ours = FxEmplacements.IsOurClsid(current);
                string[] modes = fx.GetValue(RegistryNames.FxEndpointModes) as string[];
                bool modesOk = modes != null && modes.Length == 1 && string.Equals(modes[0], RegistryNames.ModeDefault, StringComparison.OrdinalIgnoreCase);

                bool hasEndpointKey;
                using (RegistryKey ep = ctx.OpenRead(epPath)) hasEndpointKey = ep != null;

                if (ours && modesOk && hasEndpointKey)
                {
                    Journal.Write(key + " : déjà installé, rien à écrire");
                    outcome = Resultat.AlreadyInstalled;
                }
                else
                {
                    string export = Backup.ExportFx(ctx, key);
                    Journal.Write(key + " : FxProperties exporté dans " + export);

                    // Notre clé existe mais ,7 n'est plus à nous (mise à jour de pilote, autre
                    // logiciel) : la sauvegarde décrit un état disparu. On la jette et on refait
                    // Endpoints\{guid} et Backup depuis l'état courant.
                    if (!ours && hasEndpointKey)
                    {
                        Journal.Write(key + " : avertissement, sauvegarde périmée (l'emplacement EFX ne contient plus OpticalVolume) ; elle est refaite depuis l'état actuel");
                        ctx.DeleteKeyTree(epPath);
                        hasEndpointKey = false;
                    }

                    if (!hasEndpointKey)
                    {
                        SortieNoms n = FxEmplacements.LireNoms(ctx, key);
                        using (RegistryKey ep = ctx.CreateKey(epPath))
                        {
                            ep.SetValue("FormatVersion", 1, RegistryValueKind.DWord);
                            ep.SetValue("InstalledUtc", UtcStamp(), RegistryValueKind.String);
                            ep.SetValue(RegistryNames.DeviceNameValue, n.Name ?? "", RegistryValueKind.String);
                            ep.SetValue("DeviceDesc", n.DeviceDesc ?? "", RegistryValueKind.String);
                            ep.SetValue("Slot", RegistryNames.SlotEfx, RegistryValueKind.String);
                            ep.SetValue("ReplacedClsid", (ours || string.IsNullOrEmpty(current)) ? "" : current, RegistryValueKind.String);
                            ep.SetValue("RegExportFile", export, RegistryValueKind.String);
                            ep.SetValue(RegistryNames.AdapterKeyValue, n.AdapterKey ?? "", RegistryValueKind.String);
                        }
                    }
                    Backup.SaveOnce(ctx, epPath, fx);

                    // La sortie n'est pointée vers notre CLSID qu'en tout dernier (8.5).
                    if (!modesOk)
                        fx.SetValue(RegistryNames.FxEndpointModes, new string[] { RegistryNames.ModeDefault }, RegistryValueKind.MultiString);
                    if (!ours)
                        fx.SetValue(RegistryNames.FxEndpoint, RegistryNames.OurClsid, RegistryValueKind.String);
                    bool replaced = !ours && !string.IsNullOrEmpty(current);
                    outcome = replaced ? Resultat.Replaced : Resultat.Installed;
                    Journal.Write(key + " : installé" + (replaced ? " (remplace " + current + ")" : ""));
                }
            }
            // Plafond (§ 11.1) et identification de l'adaptateur (§ 11.2).
            ctx.SecureSettingsKey(key);
            CompleteEndpointKey(ctx, key);
            return outcome;
        }

        // ---------------------------------------------------------------- /remove

        public static bool Remove(OvContext ctx, List<string> requested, Resultat r)
        {
            List<string> guids = CheckGuids(requested);
            foreach (string g in guids)
            {
                bool known;
                using (RegistryKey ep = ctx.OpenRead(OvChemins.EndpointPath(g))) known = ep != null;
                if (!ctx.EndpointExists(g) && !known)
                {
                    MarkFailed(r, g, ExitCodes.EndpointNotFound, "sortie introuvable : " + g);
                    throw new OvException(ExitCodes.EndpointNotFound, "sortie introuvable : " + g);
                }
            }
            bool changed = false;
            foreach (string g in guids)
            {
                bool fxChanged;
                string outcome;
                try
                {
                    outcome = RemoveEndpoint(ctx, g, out fxChanged);
                }
                catch (OvException ex)
                {
                    MarkFailed(r, g, ex.Code, ex.Message);
                    throw;
                }
                catch (Exception ex)
                {
                    MarkFailed(r, g, ExitCodes.Unexpected, ex.Message);
                    throw;
                }
                r.Sortie(g).Outcome = outcome;
                if (fxChanged)
                {
                    WritePending(ctx, g, RegistryNames.PendingRemove);
                    changed = true;
                }
            }
            return changed;
        }

        // Retire d'une sortie. Renvoie removed ou notInstalled ; fxChanged : FxProperties modifié.
        static string RemoveEndpoint(OvContext ctx, string guid, out bool fxChanged)
        {
            fxChanged = false;
            string epPath = OvChemins.EndpointPath(guid);
            bool known;
            using (RegistryKey ep = ctx.OpenRead(epPath)) known = ep != null;
            string outcome = known ? Resultat.Removed : Resultat.NotInstalled;
            if (ctx.EndpointExists(guid))
            {
                bool ours;
                using (RegistryKey fx = ctx.OpenFxRead(guid)) ours = FxEmplacements.IsOurClsid(FxEmplacements.ReadClsid(fx, RegistryNames.FxEndpoint));
                if (ours)
                {
                    // OpenFxWritable d'abord : en simulation, c'est lui qui copie la vraie clé
                    // dans l'arbre simulé, que l'export lit ensuite.
                    using (RegistryKey fx = ctx.OpenFxWritable(guid))
                    {
                        ExportBeforeCleanup(ctx, guid, " : FxProperties exporté dans ");
                        Backup.Restore(ctx, epPath, fx);
                    }
                    fxChanged = true;
                    outcome = Resultat.Removed;
                    Journal.Write(guid + " : retiré, valeurs d'origine restaurées");
                }
                else if (known)
                {
                    Journal.Write(guid + " : avertissement, l'emplacement EFX ne contient plus OpticalVolume ; FxProperties laissé tel quel");
                    outcome = Resultat.NotInstalled;
                }
                else
                    Journal.Write(guid + " : OpticalVolume n'est pas installé sur cette sortie");
            }
            else
            {
                Journal.Write(guid + " : avertissement, la sortie n'existe plus ; seule notre clé est supprimée");
            }
            ctx.DeleteKeyTree(epPath);
            ctx.DeleteKeyTree(OvChemins.SettingsPath(guid));
            Acl.DeleteSimulatedSettingsSddl(ctx, guid);
            return outcome;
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

        // ---------------------------------------------------------------- /restart-audio

        // Redémarre le son. En cas de succès : Pending vidé, LastAudioRestartUtc écrit, purge des
        // anciens modules (sauf withPurge faux).
        public static bool RestartAudio(OvContext ctx, Resultat r, bool withPurge)
        {
            bool ok = AudioService.Restart(ctx);
            r.AudioRestarted = ok;
            if (!ok) return false;
            r.RestartAudioRecommended = false;
            ctx.DeleteKeyTree(RegistryNames.PendingKey);
            using (RegistryKey k = ctx.OpenWritable(RegistryNames.ProductKey))
                if (k != null) k.SetValue(RegistryNames.LastAudioRestartValue, UtcStamp(), RegistryValueKind.String);
            if (withPurge) Purge(ctx, r);
            return true;
        }

        // ---------------------------------------------------------------- /set-trace

        public static bool SetTrace(OvContext ctx, int level, Resultat r)
        {
            using (RegistryKey k = ctx.OpenWritable(RegistryNames.ProductKey))
            {
                if (k == null) throw new OvException(ExitCodes.ModuleNotRegistered, Messages.ModuleNotRegistered);
                int current = EtatProduit.BorneTrace(k.GetValue(RegistryNames.TraceLevelValue));
                bool present = k.GetValue(RegistryNames.TraceLevelValue) != null;
                if (level == 0) k.DeleteValue(RegistryNames.TraceLevelValue, false);
                else k.SetValue(RegistryNames.TraceLevelValue, level, RegistryValueKind.DWord);
                Journal.Write("journal de diagnostic du module : " + level + " (avant : " + current + ")");
                if (current == level && (level != 0 || !present)) return false;
            }
            WritePending(ctx, RegistryNames.PendingTrace, RegistryNames.PendingTraceAction);
            return true;
        }

        // ---------------------------------------------------------------- /uninstall

        public static int Uninstall(OvContext ctx, Resultat r)
        {
            // 0. La tâche de suivi d'abord : elle ne doit pas remettre le module pendant le retrait.
            try
            {
                Suivi.DeleteTask(ctx);
            }
            catch (Exception ex)
            {
                r.Warn("suppression de la tâche planifiée de suivi impossible : " + ex.Message);
            }

            // 1. Retrait de chaque sortie connue, puis balayage de toutes les sorties.
            List<string> failed = new List<string>();
            List<string> known = new List<string>();
            using (RegistryKey eps = ctx.OpenRead(RegistryNames.EndpointsKey))
                if (eps != null)
                    foreach (string g in eps.GetSubKeyNames()) known.Add(g.ToLowerInvariant());
            foreach (string g in known)
            {
                try
                {
                    bool fxChanged;
                    r.Sortie(g).Outcome = RemoveEndpoint(ctx, g, out fxChanged);
                }
                catch (Exception ex)
                {
                    Journal.Write(g + " : échec du retrait : " + ex.Message);
                    if (!failed.Contains(g)) failed.Add(g);
                    r.Sortie(g).Message = ex.Message;
                }
            }
            foreach (string g in SweepCandidates(ctx))
            {
                try
                {
                    if (SweepEndpoint(ctx, g) && !known.Contains(g)) r.Sortie(g).Outcome = Resultat.Removed;
                }
                catch (Exception ex)
                {
                    Journal.Write(g + " : échec du balayage : " + ex.Message);
                    if (!failed.Contains(g)) failed.Add(g);
                    r.Sortie(g).Message = ex.Message;
                }
            }

            if (failed.Count > 0) return KeepModule(ctx, failed, r);

            // 2. Redémarrage du service audio (décharge la DLL).
            int result = ExitCodes.Success;
            if (!RestartAudio(ctx, r, false)) result = ExitCodes.AudioRestartFailed;

            // 3. Clés COM et clé produit (Endpoints, Settings, Pending compris). Aucun fichier
            //    supprimé, aucune entrée Désinstaller : c'est le travail d'Inno.
            ctx.DeleteKeyTree(RegistryNames.ClsidKey);
            ctx.DeleteKeyTree(RegistryNames.ApoKey);
            ctx.DeleteKeyTree(RegistryNames.ProductKey);
            Journal.Write("clés de registre supprimées ; données conservées dans " + ctx.ProgramDataDir);
            return result;
        }

        static List<string> SweepCandidates(OvContext ctx)
        {
            List<string> result = new List<string>();
            foreach (string g in ctx.RenderGuids())
            {
                if (!ctx.Simulated) { result.Add(g); continue; }
                // En simulation, une sortie réelle qui contient notre CLSID est d'abord copiée
                // (assainie) dans l'arbre simulé ; seules les copies simulées sont balayées.
                using (RegistryKey fx = ctx.OpenFxRead(g)) { }
                using (RegistryKey sim = SimFxExists(ctx, g)) if (sim != null) result.Add(g);
            }
            return result;
        }

        static RegistryKey SimFxExists(OvContext ctx, string guid)
        {
            using (RegistryKey hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                return hkcu.OpenSubKey(OvChemins.SimPath(OvChemins.FxPath(guid)), false);
        }

        // Renvoie vrai si notre CLSID a été retiré d'une valeur.
        static bool SweepEndpoint(OvContext ctx, string guid)
        {
            bool found;
            using (RegistryKey fx = ctx.OpenFxRead(guid)) found = fx != null && FxEmplacements.ContainsOurClsid(fx);
            if (!found) return false;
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
                        foreach (string e in m) if (!FxEmplacements.IsOurClsid(e)) kept.Add(e);
                        if (kept.Count == m.Length) continue;
                        if (kept.Count == 0) fx.DeleteValue(name, false);
                        else fx.SetValue(name, kept.ToArray(), RegistryValueKind.MultiString);
                        Journal.Write(guid + " : CLSID retiré de la liste " + name);
                    }
                }
            }
            return true;
        }

        // Désinstallation partielle (§ 3.5) : aucune sortie ne doit pointer vers une DLL qu'Inno
        // va supprimer. Le module est copié dans Conserve et InprocServer32 repointé.
        static int KeepModule(OvContext ctx, List<string> failed, Resultat r)
        {
            EtatProduit p = EtatProduit.Lire(ctx);
            string source = !string.IsNullOrEmpty(p.ModulePath) ? p.ModulePath : p.InprocServerPath;
            string dest = Path.Combine(ctx.ConserveDir, RegistryNames.DllName);

            Acl.SecureConserveDirectory(ctx, ctx.ConserveDir);
            if (!SamePath(source, dest))
            {
                if (string.IsNullOrEmpty(source) || !File.Exists(source))
                    throw new OvException(ExitCodes.Unexpected, "désinstallation partielle : module introuvable (" + source + "), rien à conserver");
                if (File.Exists(dest)) File.SetAttributes(dest, FileAttributes.Normal);
                File.Copy(source, dest, true);
            }
            WriteComRegistration(ctx, dest);
            using (RegistryKey k = ctx.CreateKey(RegistryNames.ProductKey))
            {
                k.SetValue(RegistryNames.ModulePathValue, dest, RegistryValueKind.String);
                k.SetValue(RegistryNames.ConserveValue, 1, RegistryValueKind.DWord);
            }
            foreach (string g in failed)
            {
                ResultatSortie s = r.Sortie(g);
                s.Outcome = Resultat.Kept;
                s.ExitCode = ExitCodes.PartialUninstall;
            }
            string msg = string.Format(Messages.PartialUninstallFormat, failed.Count, ctx.ConserveDir);
            Journal.Write(msg);
            r.Message = msg;

            // Les sorties rétablies prennent effet, et audiodg recharge le module depuis Conserve :
            // Inno peut alors supprimer {app}\Module sans fichier verrouillé.
            if (!RestartAudio(ctx, r, false))
                r.Warn("le son n'a pas pu être redémarré après la désinstallation partielle");
            return ExitCodes.PartialUninstall;
        }

        // ---------------------------------------------------------------- purge (§ 3.5)

        // Ne rend jamais d'erreur : chaque échec est journalisé et ajouté aux avertissements.
        public static void Purge(OvContext ctx, Resultat r)
        {
            try
            {
                string modulePath = EtatProduit.Lire(ctx).ModulePath;
                if (string.IsNullOrEmpty(modulePath))
                {
                    Journal.Write("purge ignorée : ModulePath absent");
                    return;
                }
                string moduleDir = Path.GetDirectoryName(Path.GetFullPath(modulePath));
                List<string> dirs = new List<string>();

                // Anciens dossiers Module\*.
                if (Directory.Exists(ctx.ModuleRoot))
                    foreach (string d in Directory.GetDirectories(ctx.ModuleRoot))
                    {
                        if (SamePath(d, moduleDir)) continue;
                        PurgeTree(ctx, d, r);
                        dirs.Add(d);
                    }

                // Ancienne DLL de la v1 et restes *.old-* / *.new-* de la v1.
                string v1Dll = Path.Combine(ctx.InstallDir, RegistryNames.DllName);
                if (File.Exists(v1Dll) && !SamePath(v1Dll, modulePath)) DeleteOrSchedule(ctx, v1Dll, r);
                foreach (string folder in new string[] { ctx.InstallDir, Path.Combine(ctx.InstallDir, RegistryNames.RescueFolder) })
                {
                    if (!Directory.Exists(folder)) continue;
                    foreach (string pattern in new string[] { "*.old-*", "*.new-*" })
                        foreach (string f in Directory.GetFiles(folder, pattern))
                            DeleteOrSchedule(ctx, f, r);
                }

                // Conserve, si le module n'y est plus.
                if (Directory.Exists(ctx.ConserveDir) && !IsUnder(modulePath, ctx.ConserveDir))
                {
                    PurgeTree(ctx, ctx.ConserveDir, r);
                    dirs.Add(ctx.ConserveDir);
                }

                foreach (string d in dirs) RemoveEmptyDirectories(ctx, d);
                if (Directory.Exists(ctx.ModuleRoot) && Directory.GetFileSystemEntries(ctx.ModuleRoot).Length == 0)
                    TryDeleteDirectory(ctx, ctx.ModuleRoot);
            }
            catch (Exception ex)
            {
                r.Warn("purge des anciens modules incomplète : " + ex.Message);
            }
        }

        static void PurgeTree(OvContext ctx, string dir, Resultat r)
        {
            // Un lien vers un autre dossier n'est jamais parcouru : seul le lien est retiré.
            if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0) return;
            foreach (string f in Directory.GetFiles(dir)) DeleteOrSchedule(ctx, f, r);
            foreach (string d in Directory.GetDirectories(dir)) PurgeTree(ctx, d, r);
        }

        static void RemoveEmptyDirectories(OvContext ctx, string dir)
        {
            if (!Directory.Exists(dir)) return;
            if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) == 0)
                foreach (string d in Directory.GetDirectories(dir)) RemoveEmptyDirectories(ctx, d);
            TryDeleteDirectory(ctx, dir);
        }

        static void TryDeleteDirectory(OvContext ctx, string dir)
        {
            try
            {
                Directory.Delete(dir, false);
                Journal.Write("dossier supprimé : " + dir);
            }
            catch (Exception)
            {
                // Dossier encore occupé (fichier verrouillé) : supprimé au redémarrage, après ses fichiers.
                if (!ctx.Simulated) NativeMethods.MoveFileEx(dir, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);
            }
        }

        // Supprime un fichier ; s'il est verrouillé, programme sa suppression au redémarrage
        // (hors simulation : MOVEFILE_DELAY_UNTIL_REBOOT demande les droits administrateur).
        static void DeleteOrSchedule(OvContext ctx, string path, Resultat r)
        {
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                Journal.Write("ancien fichier supprimé : " + path);
                return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (ctx.Simulated)
            {
                r.Warn("fichier verrouillé laissé en place (simulation) : " + path);
                return;
            }
            if (NativeMethods.MoveFileEx(path, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT))
                Journal.Write("fichier verrouillé, suppression programmée au redémarrage : " + path);
            else
                r.Warn("impossible de supprimer ou de programmer la suppression de " + path);
        }
    }
}
