using System;
using System.IO;
using System.Threading;

namespace OpticalVolume.Services;

/// <summary>
/// Signaux de relecture (§ 3.4), regroupés : un premier signal programme une relecture, les
/// suivants jusqu'à son échéance n'en ajoutent pas. Sources : fichiers d'état (Etat\*.txt) et
/// résultats (Journal\*.json), clé produit (changements faits par /follow ou un autre moteur),
/// rappels Core Audio. Aucune minuterie permanente.
/// </summary>
internal sealed class Surveillance : IDisposable
{
    /// <summary>Regroupement des signaux de fichiers et de registre.</summary>
    public static readonly TimeSpan DelaiFichiers = TimeSpan.FromMilliseconds(300);
    /// <summary>Regroupement des rappels de volume : la ligne de niveau suit le curseur sans à-coups.</summary>
    public static readonly TimeSpan DelaiVolume = TimeSpan.FromMilliseconds(100);

    private readonly OvChemins chemins;
    private readonly Action relire;
    private readonly Timer minuterie;
    private int programmee;
    private FileSystemWatcher? observateur;
    private Thread? filRegistre;
    private readonly ManualResetEvent arret = new(false);

    public Surveillance(OvChemins chemins, Action relire)
    {
        this.chemins = chemins;
        this.relire = relire;
        minuterie = new Timer(_ =>
        {
            Interlocked.Exchange(ref programmee, 0);
            relire();
        });
    }

    /// <summary>Programme une relecture après <paramref name="delai"/>, sauf si une est déjà programmée.</summary>
    public void Signaler(TimeSpan delai)
    {
        if (Interlocked.Exchange(ref programmee, 1) == 0)
        {
            minuterie.Change(delai, Timeout.InfiniteTimeSpan);
        }
    }

    public void Demarrer()
    {
        DemarrerFichiers();
        filRegistre = new Thread(SurveillerRegistre) { IsBackground = true, Name = "OpticalVolume.Registre" };
        filRegistre.Start();
    }

    private void DemarrerFichiers()
    {
        string dossier = chemins.ProgramDataDir;
        if (!Directory.Exists(dossier))
        {
            return;
        }
        try
        {
            observateur = new FileSystemWatcher(dossier)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName,
            };
            observateur.Changed += Fichier;
            observateur.Created += Fichier;
            observateur.Deleted += Fichier;
            observateur.Renamed += Fichier;
            observateur.EnableRaisingEvents = true;
        }
        catch (Exception)
        {
            observateur?.Dispose();
            observateur = null;
        }
    }

    private void Fichier(object sender, FileSystemEventArgs e)
    {
        // Etat\{guid}.txt (module) et Journal\resultat-*.json (moteur) ; le reste est ignoré.
        string? dossier = Path.GetFileName(Path.GetDirectoryName(e.FullPath));
        string extension = Path.GetExtension(e.FullPath);
        bool etat = string.Equals(dossier, RegistryNames.StatusFolder, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase);
        bool resultat = string.Equals(dossier, RegistryNames.JournalFolder, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(extension, RegistryNames.ResultExtension, StringComparison.OrdinalIgnoreCase);
        if (etat || resultat || e.ChangeType == WatcherChangeTypes.Renamed)
        {
            Signaler(DelaiFichiers);
        }
    }

    /// <summary>
    /// Attend les changements de la clé produit (sous-clés comprises), en lecture seule
    /// (KEY_NOTIFY). Si la clé n'existe pas encore, nouvel essai toutes les 10 s.
    /// </summary>
    private void SurveillerRegistre()
    {
        nint racine = chemins.Simulated ? Natif.HKEY_CURRENT_USER : Natif.HKEY_LOCAL_MACHINE;
        string chemin = chemins.Simulated ? OvChemins.SimPath(RegistryNames.ProductKey) : RegistryNames.ProductKey;
        using var evenement = new AutoResetEvent(false);
        nint evenementNatif = evenement.SafeWaitHandle.DangerousGetHandle();
        while (!arret.WaitOne(0))
        {
            if (Natif.RegOpenKeyEx(racine, chemin, 0, Natif.KEY_NOTIFY | Natif.KEY_WOW64_64KEY, out nint cle) != Natif.ERROR_SUCCESS)
            {
                if (arret.WaitOne(TimeSpan.FromSeconds(10)))
                {
                    return;
                }
                continue;
            }
            try
            {
                while (true)
                {
                    int erreur = Natif.RegNotifyChangeKeyValue(cle, true,
                        Natif.REG_NOTIFY_CHANGE_NAME | Natif.REG_NOTIFY_CHANGE_LAST_SET, evenementNatif, true);
                    if (erreur != Natif.ERROR_SUCCESS)
                    {
                        break;
                    }
                    int signal = WaitHandle.WaitAny(new WaitHandle[] { arret, evenement });
                    if (signal == 0)
                    {
                        return;
                    }
                    Signaler(DelaiFichiers);
                    // Clé supprimée (désinstallation, simulation remise à zéro) : on la rouvre.
                    if (Natif.RegOpenKeyEx(racine, chemin, 0, Natif.KEY_NOTIFY | Natif.KEY_WOW64_64KEY, out nint verification) != Natif.ERROR_SUCCESS)
                    {
                        break;
                    }
                    Natif.RegCloseKey(verification);
                }
            }
            finally
            {
                Natif.RegCloseKey(cle);
            }
            if (arret.WaitOne(TimeSpan.FromSeconds(1)))
            {
                return;
            }
        }
    }

    public void Dispose()
    {
        arret.Set();
        observateur?.Dispose();
        minuterie.Dispose();
    }
}
