// Résultat lisible par machine (DESIGN-V2 § 3.3.3) : JSON compact, UTF-8 sans BOM, écrit dans
// Journal\resultat-<id>.json (d'abord en .tmp, puis renommé). Clés anglaises.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpticalVolume
{
    sealed class ResultatSortie
    {
        public string Id;
        public string Outcome = Resultat.Failed;
        public int ExitCode;
        public string Message = "";
    }

    sealed class Resultat
    {
        // Valeurs de « outcome ».
        public const string Installed = "installed";
        public const string AlreadyInstalled = "alreadyInstalled";
        public const string Replaced = "replaced";
        public const string Removed = "removed";
        public const string NotInstalled = "notInstalled";
        public const string Failed = "failed";
        public const string Kept = "kept";

        public const int Format = 1;
        static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

        public string Verb = "";
        public int ExitCode;
        public string Message = "";
        public string EngineVersion = "";
        public List<ResultatSortie> Endpoints = new List<ResultatSortie>();
        public bool AudioRestarted;
        public bool RestartAudioRecommended;
        public List<string> Warnings = new List<string>();

        // Entrée d'une sortie (créée au premier appel).
        public ResultatSortie Sortie(string guid)
        {
            string id = guid.ToLowerInvariant();
            foreach (ResultatSortie s in Endpoints)
                if (s.Id == id) return s;
            ResultatSortie n = new ResultatSortie();
            n.Id = id;
            Endpoints.Add(n);
            return n;
        }

        public void Warn(string text)
        {
            Warnings.Add(text);
            Journal.Write("avertissement : " + text);
        }

        public string ToJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('{');
            sb.Append("\"format\":").Append(Format.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"verb\":").Append(Quote(Verb));
            sb.Append(",\"exitCode\":").Append(ExitCode.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"message\":").Append(Quote(Message));
            sb.Append(",\"engineVersion\":").Append(Quote(EngineVersion));
            sb.Append(",\"endpoints\":[");
            for (int i = 0; i < Endpoints.Count; i++)
            {
                ResultatSortie s = Endpoints[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":").Append(Quote(s.Id));
                sb.Append(",\"outcome\":").Append(Quote(s.Outcome));
                sb.Append(",\"exitCode\":").Append(s.ExitCode.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"message\":").Append(Quote(s.Message));
                sb.Append('}');
            }
            sb.Append(']');
            sb.Append(",\"audioRestarted\":").Append(AudioRestarted ? "true" : "false");
            sb.Append(",\"restartAudioRecommended\":").Append(RestartAudioRecommended ? "true" : "false");
            sb.Append(",\"warnings\":[");
            for (int i = 0; i < Warnings.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Quote(Warnings[i]));
            }
            sb.Append("]}");
            return sb.ToString();
        }

        // Chaîne JSON : échappement de « " », « \ » et des caractères de contrôle.
        public static string Quote(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        // U+2028 et U+2029 écrits par leur code (le compilateur C# 5 les lit comme
                        // des fins de ligne dans un littéral).
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        // Écrit le résultat. Le dossier Journal est protégé (§ 3.6) ; un fichier homonyme est
        // supprimé et le fichier temporaire créé avec FileMode.CreateNew.
        public void Write(OvChemins chemins, string id)
        {
            string path = chemins.ResultPath(id);
            string tmp = path + ".tmp";
            Directory.CreateDirectory(chemins.JournalDir);
            if (File.Exists(tmp)) File.Delete(tmp);
            byte[] data = new UTF8Encoding(false).GetBytes(ToJson());
            using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                fs.Write(data, 0, data.Length);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        // Supprime les resultat-*.json de plus de 24 h (et leurs .tmp abandonnés).
        public static void PurgeOld(OvChemins chemins)
        {
            try
            {
                if (!Directory.Exists(chemins.JournalDir)) return;
                DateTime limit = DateTime.UtcNow - MaxAge;
                foreach (string f in Directory.GetFiles(chemins.JournalDir, RegistryNames.ResultPrefix + "*"))
                {
                    string name = Path.GetFileName(f);
                    if (!name.EndsWith(RegistryNames.ResultExtension, StringComparison.OrdinalIgnoreCase)
                        && !name.EndsWith(RegistryNames.ResultExtension + ".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        if (File.GetLastWriteTimeUtc(f) < limit)
                        {
                            File.Delete(f);
                            Journal.Write("ancien résultat supprimé : " + name);
                        }
                    }
                    catch (Exception ex)
                    {
                        Journal.Write("ancien résultat non supprimé (" + name + ") : " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Journal.Write("purge des anciens résultats impossible : " + ex.Message);
            }
        }
    }
}
