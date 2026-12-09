// Journal de l'appli : une ligne « aaaa-mm-jjThh:mm:ssZ [verbe] message », UTF-8 (9.3).
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpticalVolume
{
    static class Journal
    {
        static string s_path;
        static string s_verb = "interface";
        static bool s_canCreateFolder;

        // canCreateFolder : faux pour l'interface non élevée, qui n'écrit que si le dossier existe déjà
        // (on évite qu'un processus utilisateur crée l'arborescence de ProgramData à la place de l'installation).
        public static void Configure(string programDataDir, string verb, bool canCreateFolder)
        {
            s_path = Path.Combine(Path.Combine(programDataDir, RegistryNames.JournalFolder), RegistryNames.JournalFile);
            s_verb = verb;
            s_canCreateFolder = canCreateFolder;
        }

        public static string FilePath { get { return s_path; } }

        public static void Write(string message)
        {
            Write(s_verb, message);
        }

        public static void Write(string verb, string message)
        {
            if (s_path == null) return;
            try
            {
                string dir = Path.GetDirectoryName(s_path);
                if (!Directory.Exists(dir))
                {
                    if (!s_canCreateFolder) return;
                    Directory.CreateDirectory(dir);
                }
                string line = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                    + " [" + verb + "] " + (message ?? "").Replace("\r", " ").Replace("\n", " ") + "\r\n";
                File.AppendAllText(s_path, line, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // Le journal ne doit jamais faire échouer une opération.
            }
        }
    }
}
