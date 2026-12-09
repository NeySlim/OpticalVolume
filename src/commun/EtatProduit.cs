// Lecture de la clé produit HKLM\SOFTWARE\OpticalVolume (ou de sa copie simulée) et calculs
// associés : changements en attente, plafond, réglages (DESIGN-V2 § 3.3.1, 3.4, 11.1 et 11.2).
// Fichier de src/commun : C# 5, compilé par csc (moteur) et par le SDK .NET 10 (appli).
using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Win32;

namespace OpticalVolume
{
    // Une valeur de Pending : nom ({guid}, Module ou Trace), action et date UTC.
    sealed class EntreeAttente
    {
        public string Nom;
        public string Action;            // install, remove, module ou trace
        public DateTime DateUtc;         // DateTime.MinValue si illisible

        // Analyse « action;aaaa-mm-jjThh:mm:ssZ ». Renvoie null si la valeur est inutilisable.
        public static EntreeAttente Parse(string nom, string valeur)
        {
            if (string.IsNullOrEmpty(nom) || string.IsNullOrEmpty(valeur)) return null;
            int sep = valeur.IndexOf(';');
            EntreeAttente e = new EntreeAttente();
            e.Nom = nom;
            e.Action = (sep < 0 ? valeur : valeur.Substring(0, sep)).Trim().ToLowerInvariant();
            e.DateUtc = sep < 0 ? DateTime.MinValue : StatusFile.ParseUtc(valeur.Substring(sep + 1).Trim());
            return e.Action.Length == 0 ? null : e;
        }

        // Texte écrit par le moteur.
        public static string Format(string action, DateTime utc)
        {
            return action + ";" + utc.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture);
        }

        // Un changement en attente n'a plus de sens s'il précède le dernier démarrage de Windows
        // (un démarrage applique tout). Une date illisible est ignorée.
        public bool EstAJour(DateTime demarrageWindowsUtc)
        {
            return DateUtc != DateTime.MinValue && DateUtc >= demarrageWindowsUtc;
        }
    }

    sealed class EtatProduit
    {
        public bool ProductKeyPresent;
        public string InstallDir;
        public string Version;
        public string ModulePath;
        public int TraceLevel;                    // 0, 1 ou 2 (toute autre valeur : 0)
        public bool FollowEnabled = true;         // FollowEnabled absent = 1
        public bool Conserve;
        public DateTime LastAudioRestartUtc = DateTime.MinValue;
        public List<EntreeAttente> Pending = new List<EntreeAttente>();
        public List<string> Endpoints = new List<string>();   // GUID en minuscules
        public bool ComRegistered;                // InprocServer32 présent
        public string InprocServerPath;           // (défaut) de InprocServer32

        public static EtatProduit Lire(OvChemins chemins)
        {
            EtatProduit e = new EtatProduit();
            using (RegistryKey k = chemins.OpenRead(RegistryNames.ProductKey))
            {
                if (k != null)
                {
                    e.ProductKeyPresent = true;
                    e.InstallDir = k.GetValue(RegistryNames.InstallDirValue) as string;
                    e.Version = k.GetValue(RegistryNames.VersionValue) as string;
                    e.ModulePath = k.GetValue(RegistryNames.ModulePathValue) as string;
                    e.TraceLevel = BorneTrace(k.GetValue(RegistryNames.TraceLevelValue));
                    object f = k.GetValue(RegistryNames.FollowEnabledValue);
                    e.FollowEnabled = !(f is int) || (int)f != 0;
                    object c = k.GetValue(RegistryNames.ConserveValue);
                    e.Conserve = c is int && (int)c == 1;
                    e.LastAudioRestartUtc = StatusFile.ParseUtc(k.GetValue(RegistryNames.LastAudioRestartValue) as string);
                }
            }
            using (RegistryKey p = chemins.OpenRead(RegistryNames.PendingKey))
            {
                if (p != null)
                    foreach (string n in p.GetValueNames())
                    {
                        EntreeAttente a = EntreeAttente.Parse(n, p.GetValue(n) as string);
                        if (a != null) e.Pending.Add(a);
                    }
            }
            using (RegistryKey eps = chemins.OpenRead(RegistryNames.EndpointsKey))
            {
                if (eps != null)
                    foreach (string g in eps.GetSubKeyNames()) e.Endpoints.Add(g.ToLowerInvariant());
            }
            using (RegistryKey inproc = chemins.OpenRead(RegistryNames.InprocKey))
            {
                if (inproc != null)
                {
                    e.ComRegistered = true;
                    e.InprocServerPath = inproc.GetValue("") as string;
                }
            }
            return e;
        }

        // TraceLevel : 1 (complet) ou 2 (fichier seul) ; toute autre valeur ou un autre type : 0.
        public static int BorneTrace(object v)
        {
            if (!(v is int)) return 0;
            int n = (int)v;
            return (n == 1 || n == 2) ? n : 0;
        }

        // Plafond d'une sortie en dixièmes de dB (§ 11.1) : REG_DWORD exigé, borné à 0–400,
        // toute erreur = 0 (même règle que le module). Clé ouverte avec KEY_QUERY_VALUE seul, le
        // strict nécessaire (l'appli n'est pas élevée).
        public static int LirePlafondDixiemes(OvChemins chemins, string guid)
        {
            try
            {
                using (RegistryKey k = chemins.OpenReadValues(OvChemins.SettingsPath(guid)))
                {
                    if (k == null) return 0;
                    if (!OvChemins.HasValue(k, RegistryNames.CeilingValue)) return 0;
                    if (k.GetValueKind(RegistryNames.CeilingValue) != RegistryValueKind.DWord) return 0;
                    object v = k.GetValue(RegistryNames.CeilingValue);
                    if (!(v is int)) return 0;
                    int n = (int)v;
                    return (n < 0 || n > RegistryNames.CeilingMaxTenthsDb) ? 0 : n;
                }
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // Entrée Pending d'un nom donné ({guid}, Module, Trace), ou null.
        public EntreeAttente Attente(string nom)
        {
            foreach (EntreeAttente a in Pending)
                if (string.Equals(a.Nom, nom, StringComparison.OrdinalIgnoreCase)) return a;
            return null;
        }
    }
}
