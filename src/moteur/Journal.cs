// Journal du moteur : une ligne « aaaa-mm-jjThh:mm:ssZ [verbe] message », UTF-8 (DESIGN.md 9.3,
// DESIGN-V2 § 3.3.4). Au-delà de 1 Mo, le fichier devient opticalvolume.1.log (une génération).
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpticalVolume
{
    static class Journal
    {
        const long MaxBytes = 1024 * 1024;

        static string s_path;
        static string s_verb = "moteur";
        static bool s_canCreateFolder;

        // canCreateFolder : faux pour un processus non élevé hors simulation, qui n'écrit que si
        // le dossier existe déjà (un processus utilisateur ne crée pas l'arborescence de ProgramData).
        public static void Configure(string journalPath, string verb, bool canCreateFolder)
        {
            s_path = journalPath;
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
                Rotate();
                string line = DateTime.UtcNow.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture)
                    + " [" + verb + "] " + (message ?? "").Replace("\r", " ").Replace("\n", " ") + "\r\n";
                File.AppendAllText(s_path, line, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // Le journal ne doit jamais faire échouer une opération.
            }
        }

        static void Rotate()
        {
            FileInfo fi = new FileInfo(s_path);
            if (!fi.Exists) return;
            // Un lien préparé à la place du journal (dossier encore ouvert en écriture, v1) est retiré.
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                File.Delete(s_path);
                return;
            }
            if (fi.Length <= MaxBytes) return;
            string old = Path.Combine(Path.GetDirectoryName(s_path), RegistryNames.JournalFileOld);
            if (File.Exists(old)) File.Delete(old);
            File.Move(s_path, old);
        }
    }
}
