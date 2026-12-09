// Textes du moteur (journal et résultat ; le moteur n'a pas d'interface) et version.
using System;
using System.Reflection;

namespace OpticalVolume
{
    static class Messages
    {
        public const string Usage = "Usage : OpticalVolumeMoteur.exe [/simulate <dossier>] [/result-id <32 hex>] "
            + "/register \"<chemin de OpticalVolumeApo.dll>\" | /install {guid}… [/replace] [/restart-audio] "
            + "| /remove {guid}… [/restart-audio] | /restart-audio | /set-trace 0|1|2 [/restart-audio] "
            + "| /set-follow 0|1 | /follow | /uninstall [/quiet]";

        public const string NotElevated = "refusé : processus non élevé";
        public const string Busy = "une autre opération du moteur est en cours depuis plus de 30 s";
        public const string ModuleNotRegistered = "module non enregistré (ModulePath ou InprocServer32 absent)";
        public const string ModuleFileMissingFormat = "fichier du module absent : {0}";
        public const string PartialUninstallFormat = "désinstallation partielle : {0} sortie(s) non rétablie(s), module conservé dans {1}";

        // Version du moteur : AssemblyInformationalVersion (MoteurVersion.cs généré), sinon
        // AssemblyVersion sur trois nombres.
        public static string EngineVersion
        {
            get
            {
                Assembly a = Assembly.GetExecutingAssembly();
                object[] attrs = a.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                if (attrs.Length > 0)
                {
                    string v = ((AssemblyInformationalVersionAttribute)attrs[0]).InformationalVersion;
                    if (!string.IsNullOrEmpty(v)) return v;
                }
                Version n = a.GetName().Version;
                return n.Major + "." + n.Minor + "." + n.Build;
            }
        }
    }
}
