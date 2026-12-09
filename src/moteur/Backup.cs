// Sauvegarde et restauration des valeurs FxProperties gérées (DESIGN.md 8.3), export .reg par reg.exe.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace OpticalVolume
{
    static class Backup
    {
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
                    bool present = OvChemins.HasValue(fx, name);
                    // Si notre CLSID occupe déjà l'emplacement (trace d'une installation antérieure),
                    // il ne doit pas devenir « la valeur d'origine » : on la considère absente.
                    if (present && name == RegistryNames.FxEndpoint && FxEmplacements.IsOurClsid(FxEmplacements.ReadClsid(fx, name)))
                        present = false;
                    if (present) OvChemins.CopyValue(fx, backup, name, name);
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
                    else if (OvChemins.HasValue(backup, name))
                    {
                        string saved = name == RegistryNames.FxEndpoint ? FxEmplacements.ReadClsid(backup, name) : null;
                        if (!string.IsNullOrEmpty(saved) && !IsClsidRegistered(saved))
                        {
                            // L'effet d'origine a été désinstallé depuis : ne jamais pointer la sortie
                            // vers un CLSID non enregistré (8.5).
                            fx.DeleteValue(name, false);
                            Journal.Write("valeur d'origine " + saved + " non restaurée (CLSID plus enregistré) : "
                                + name + " supprimée");
                        }
                        else
                            OvChemins.CopyValue(backup, fx, name, name);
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
            if (!FxEmplacements.IsValidGuid(clsid)) return false;
            using (RegistryKey k = OvChemins.OpenRealRead(@"SOFTWARE\Classes\CLSID\" + clsid + @"\InprocServer32"))
                return k != null;
        }

        // Export intégral de FxProperties par reg.exe avant chaque modification. Renvoie le fichier.
        public static string ExportFx(OvContext ctx, string guid)
        {
            string dir = ctx.BackupDir;
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, guid.ToLowerInvariant() + "_" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".reg");
            string regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
            ProcessStartInfo psi = new ProcessStartInfo(regExe,
                "export " + Quote(ctx.ExportPath(OvChemins.FxPath(guid))) + " " + Quote(file) + " /y");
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

        // Met une chaîne entre guillemets selon les règles de CommandLineToArgvW.
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return arg;
            StringBuilder sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') sb.Append('\\', backslashes * 2 + 1);
                else sb.Append('\\', backslashes);
                backslashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
