// Sauvegarde et restauration des valeurs FxProperties gérées (8.3), export .reg par reg.exe.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace OpticalVolume
{
    static class Backup
    {
        // Copie une valeur avec son type exact (sans expansion des variables d'environnement).
        public static void CopyValue(RegistryKey from, RegistryKey to, string fromName, string toName)
        {
            RegistryValueKind kind = from.GetValueKind(fromName);
            object data = from.GetValue(fromName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (data == null) return;
            if (kind == RegistryValueKind.Unknown) kind = RegistryValueKind.None;
            to.SetValue(toName, data, kind);
        }

        static bool HasValue(RegistryKey key, string name)
        {
            foreach (string n in key.GetValueNames())
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Crée la clé Backup une seule fois (première installation sur la sortie).
        public static void SaveOnce(OvContext ctx, string endpointKeyPath, RegistryKey fx)
        {
            string path = endpointKeyPath + "\\" + RegistryNames.BackupSubKey;
            using (RegistryKey existing = ctx.OpenRead(path))
            {
                if (existing != null) return;
            }
            List<string> absent = new List<string>();
            using (RegistryKey backup = ctx.CreateKey(path))
            {
                foreach (string name in RegistryNames.ManagedValues)
                {
                    bool present = HasValue(fx, name);
                    // Si notre CLSID occupe déjà l'emplacement (trace d'une installation antérieure),
                    // il ne doit pas devenir « la valeur d'origine » : on la considère absente.
                    if (present && name == RegistryNames.FxEndpoint && Installer.IsOurClsid(Installer.ReadClsid(fx, name)))
                        present = false;
                    if (present) CopyValue(fx, backup, name, name);
                    else absent.Add(name);
                }
                backup.SetValue(RegistryNames.AbsentValuesName, absent.ToArray(), RegistryValueKind.MultiString);
            }
        }

        // Restaure les deux valeurs gérées depuis Backup ; sans Backup, supprime seulement ,7.
        public static void Restore(OvContext ctx, string endpointKeyPath, RegistryKey fx)
        {
            string path = endpointKeyPath + "\\" + RegistryNames.BackupSubKey;
            using (RegistryKey backup = ctx.OpenRead(path))
            {
                if (backup == null)
                {
                    fx.DeleteValue(RegistryNames.FxEndpoint, false);
                    Journal.Write("sauvegarde absente : seule la valeur " + RegistryNames.FxEndpoint + " est supprimée");
                    return;
                }
                string[] absent = backup.GetValue(RegistryNames.AbsentValuesName) as string[];
                if (absent == null) absent = new string[0];
                foreach (string name in RegistryNames.ManagedValues)
                {
                    bool isAbsent = false;
                    foreach (string a in absent)
                        if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) isAbsent = true;
                    if (isAbsent)
                        fx.DeleteValue(name, false);
                    else if (HasValue(backup, name))
                    {
                        string saved = name == RegistryNames.FxEndpoint ? Installer.ReadClsid(backup, name) : null;
                        if (!string.IsNullOrEmpty(saved) && !IsClsidRegistered(saved))
                        {
                            // L'effet d'origine a été désinstallé depuis : ne jamais pointer la sortie
                            // vers un CLSID non enregistré (8.5).
                            fx.DeleteValue(name, false);
                            Journal.Write("valeur d'origine " + saved + " non restaurée (CLSID plus enregistré) : "
                                + name + " supprimée");
                        }
                        else
                            CopyValue(backup, fx, name, name);
                    }
                    else if (name == RegistryNames.FxEndpoint)
                        fx.DeleteValue(name, false); // sauvegarde incohérente : ne jamais laisser notre CLSID
                }
            }
        }

        // Vrai si le CLSID a une clé InprocServer32 dans le vrai HKLM (vue 64 bits, lecture seule ;
        // aussi en simulation, car les effets tiers ne sont enregistrés que là).
        public static bool IsClsidRegistered(string clsid)
        {
            if (!Installer.IsValidGuid(clsid)) return false;
            using (RegistryKey k = OvContext.OpenRealRead(@"SOFTWARE\Classes\CLSID\" + clsid + @"\InprocServer32"))
                return k != null;
        }

        // Export intégral de FxProperties par reg.exe avant chaque modification. Renvoie le fichier.
        public static string ExportFx(OvContext ctx, string guid)
        {
            string dir = Path.Combine(ctx.ProgramDataDir, RegistryNames.BackupFolder);
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, guid.ToLowerInvariant() + "_" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".reg");
            string regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
            ProcessStartInfo psi = new ProcessStartInfo(regExe,
                "export " + Elevation.Quote(ctx.ExportPath(OvContext.FxPath(guid))) + " " + Elevation.Quote(file) + " /y");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(30000))
                {
                    try { p.Kill(); } catch (Exception) { }
                    throw new OvException(ExitCodes.Unexpected, "reg.exe export ne répond pas");
                }
                if (p.ExitCode != 0 || !File.Exists(file))
                    throw new OvException(ExitCodes.Unexpected, "échec de reg.exe export (" + p.ExitCode + ") : " + err.Trim());
            }
            return file;
        }
    }
}
