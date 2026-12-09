using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using OpticalVolume.Services;

namespace OpticalVolume.Modele;

/// <summary>
/// Source réelle (§ 3.4) : LecteurEtat + CalculEtat, actions par le moteur (§ 3.3.3), plafond
/// écrit directement sans élévation (§ 11.1). Avec --simulate, la même sur l'arbre simulé
/// (HKCU\Software\OpticalVolumeSimulation\HKLM et le dossier donné), moteur lancé avec /simulate.
/// </summary>
internal sealed class SourceReelle : ISourceEtat, IDisposable
{
    private readonly OvChemins chemins;
    private readonly FilCom fil = new();
    private readonly CoreAudio coreAudio;
    private readonly LecteurEtat lecteur;
    private readonly CalculEtat calcul = new(Textes.Get);
    private readonly Moteur moteur;
    private readonly Surveillance surveillance;
    private EntreeEtat? derniere;

    public SourceReelle(OvChemins chemins)
    {
        this.chemins = chemins;
        surveillance = new Surveillance(chemins, () => EtatChange?.Invoke(this, EventArgs.Empty));
        coreAudio = new CoreAudio(() => surveillance.Signaler(Surveillance.DelaiVolume),
                                  () => surveillance.Signaler(Surveillance.DelaiFichiers));
        lecteur = new LecteurEtat(chemins, coreAudio);
        moteur = new Moteur(chemins);
        surveillance.Demarrer();
    }

    public string? SousTitre => chemins.Simulated ? Textes.Get("SousTitreSimulation") : null;

    public event EventHandler? EtatChange;

    public async Task<InstantaneEtat> LireAsync()
    {
        string version = SourceDemo.VersionAppli();
        EntreeEtat entree = await fil.ExecuterAsync(() => lecteur.Lire(version));
        derniere = entree;
        return calcul.Calculer(entree);
    }

    // ---- Actions confiées au moteur (une UAC chacune, hors simulation) ----

    public Task<ResultatAction> ActiverAsync(IReadOnlyList<string> ids, bool remplacer, bool redemarrerSon)
    {
        var arguments = new List<string> { "/install" };
        arguments.AddRange(ids);
        if (remplacer) arguments.Add("/replace");
        if (redemarrerSon) arguments.Add("/restart-audio");
        return moteur.ExecuterAsync(arguments.ToArray());
    }

    public Task<ResultatAction> DesactiverAsync(IReadOnlyList<string> ids, bool redemarrerSon)
    {
        var arguments = new List<string> { "/remove" };
        arguments.AddRange(ids);
        if (redemarrerSon) arguments.Add("/restart-audio");
        return moteur.ExecuterAsync(arguments.ToArray());
    }

    public Task<ResultatAction> RedemarrerSonAsync() => moteur.ExecuterAsync("/restart-audio");

    public Task<ResultatAction> ReglerJournalAsync(int niveau, bool redemarrerSon)
    {
        string n = niveau.ToString(CultureInfo.InvariantCulture);
        return redemarrerSon ? moteur.ExecuterAsync("/set-trace", n, "/restart-audio") : moteur.ExecuterAsync("/set-trace", n);
    }

    public Task<ResultatAction> ReglerSuiviAsync(bool active) => moteur.ExecuterAsync("/set-follow", active ? "1" : "0");

    // ---- Plafond (§ 11.1) : écrit par l'appli, sans élévation ----

    public Task<ResultatAction> EcrirePlafondAsync(IReadOnlyList<string> ids, double plafondDb)
    {
        uint dixiemes = (uint)Math.Clamp(Math.Round(plafondDb * 10.0, MidpointRounding.AwayFromZero), 0, RegistryNames.CeilingMaxTenthsDb);
        var erreurs = new StringBuilder();
        int code = ExitCodes.Success;
        foreach (string id in ids)
        {
            int erreur = EcrirePlafond(id, dixiemes);
            if (erreur == Natif.ERROR_SUCCESS)
            {
                continue;
            }
            // Clé absente : le moteur ne l'a pas créée (module à enregistrer de nouveau) ; ACL : accès refusé.
            int codeSortie = erreur == Natif.ERROR_FILE_NOT_FOUND ? ExitCodes.ModuleNotRegistered
                           : erreur == Natif.ERROR_ACCESS_DENIED ? ExitCodes.AccessDenied
                           : ExitCodes.Unexpected;
            if (code == ExitCodes.Success) code = codeSortie;
            erreurs.Append(CheminSettings(id)).Append('\\').Append(RegistryNames.CeilingValue)
                   .Append(" : erreur Win32 ").Append(erreur).Append(" (").Append(new System.ComponentModel.Win32Exception(erreur).Message)
                   .AppendLine(")");
        }
        return Task.FromResult(new ResultatAction { Code = code, Details = erreurs.Length > 0 ? erreurs.ToString().TrimEnd() : null });
    }

    private string CheminSettings(string guid)
    {
        string chemin = OvChemins.SettingsPath(guid);
        return chemins.Simulated ? @"HKEY_CURRENT_USER\" + OvChemins.SimPath(chemin) : @"HKEY_LOCAL_MACHINE\" + chemin;
    }

    /// <summary>Ouvre Settings\{guid} existante (jamais créée par l'appli) avec SetValue seul, puis écrit le DWORD.</summary>
    private int EcrirePlafond(string guid, uint dixiemes)
    {
        nint racine = chemins.Simulated ? Natif.HKEY_CURRENT_USER : Natif.HKEY_LOCAL_MACHINE;
        string chemin = chemins.Simulated ? OvChemins.SimPath(OvChemins.SettingsPath(guid)) : OvChemins.SettingsPath(guid);
        int erreur = Natif.RegOpenKeyEx(racine, chemin, 0, Natif.KEY_SET_VALUE | Natif.KEY_WOW64_64KEY, out nint cle);
        if (erreur != Natif.ERROR_SUCCESS)
        {
            return erreur;
        }
        try
        {
            return Natif.RegSetValueEx(cle, RegistryNames.CeilingValue, 0, Natif.REG_DWORD, dixiemes, sizeof(uint));
        }
        finally
        {
            Natif.RegCloseKey(cle);
        }
    }

    // ---- Rapport de diagnostic (§ 4.8) ----

    public async Task<string> RapportDiagnosticAsync()
    {
        EntreeEtat e = derniere ?? await fil.ExecuterAsync(() => lecteur.Lire(SourceDemo.VersionAppli()));
        return await Task.Run(() => Rapport(e));
    }

    private string Rapport(EntreeEtat e)
    {
        var t = new StringBuilder();
        EtatProduit p = e.Produit;
        t.AppendLine("Rapport de diagnostic OpticalVolume — " + DateTime.UtcNow.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture));
        t.AppendLine("Appli : " + e.VersionAppli + (chemins.Simulated ? " (simulation : " + chemins.SimulationFolder + ")" : string.Empty));
        t.AppendLine("Windows : " + Environment.OSVersion.VersionString);
        t.AppendLine("Clé produit : " + (p.ProductKeyPresent ? "présente" : "absente"));
        t.AppendLine("Version (module enregistré) : " + (p.Version ?? "—"));
        t.AppendLine("InstallDir : " + (p.InstallDir ?? "—"));
        t.AppendLine("ModulePath : " + (p.ModulePath ?? "—") + (e.ModuleFichierPresent ? "" : " (fichier introuvable)"));
        t.AppendLine("InprocServer32 : " + (p.InprocServerPath ?? "—"));
        t.AppendLine("TraceLevel : " + p.TraceLevel);
        t.AppendLine("FollowEnabled : " + (p.FollowEnabled ? 1 : 0));
        t.AppendLine("Conserve : " + (p.Conserve ? 1 : 0));
        t.AppendLine("LastAudioRestartUtc : " + (p.LastAudioRestartUtc == DateTime.MinValue ? "—"
            : p.LastAudioRestartUtc.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture)));
        t.AppendLine("Démarrage de Windows : " + e.DemarrageWindowsUtc.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture));
        t.AppendLine("Pending :" + (p.Pending.Count == 0 ? " —" : string.Empty));
        foreach (EntreeAttente a in p.Pending)
        {
            t.AppendLine("  " + a.Nom + " = " + a.Action + ";" + (a.DateUtc == DateTime.MinValue ? "?"
                : a.DateUtc.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture))
                + (a.EstAJour(e.DemarrageWindowsUtc) ? string.Empty : " (antérieur au démarrage : ignoré)"));
        }
        t.AppendLine("OPTICALVOLUME_TRACE (environnement système) : " + (VariableTraceSysteme() ?? "absente"));
        t.AppendLine("VolumeOptique.exe : " + (LecteurEtat.PrototypeEnCours() ? "en cours d'exécution" : "non"));
        if (lecteur.ErreurCoreAudio != null)
        {
            t.AppendLine("Core Audio : " + lecteur.ErreurCoreAudio);
        }
        foreach (EntreeSortie s in e.Sorties)
        {
            t.AppendLine();
            t.AppendLine("Sortie " + s.Guid + " — " + (s.Nom ?? "?") + " (" + (s.Appareil ?? "?") + ")");
            t.AppendLine("  DeviceState : " + s.EtatAppareil + (s.ParDefaut ? " (par défaut)" : string.Empty)
                + " ; AdapterKey : " + (s.AdapterKey ?? "—") + " ; FormFactor : " + s.FormFactor);
            t.AppendLine("  FxProperties ,5 : " + (s.Fx.FxStream ?? "—") + " ; ,6 : " + (s.Fx.FxMode ?? "—")
                + " ; ,7 : " + (s.Fx.FxEndpoint ?? "—") + (s.Fx.HasCompositeEndpoint ? " ; ,15 présente" : string.Empty)
                + (s.Fx.HasFxKey ? string.Empty : " (clé absente)"));
            t.AppendLine("  Améliorations désactivées : " + (s.AmeliorationsDesactivees ? "oui" : "non")
                + " ; Endpoints : " + (s.Enregistree ? "oui" : "non") + " ; plafond : " + s.PlafondDixiemes + " dixièmes de dB");
            if (s.Volume != null)
            {
                t.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  Volume : matériel={0} ; masterDb={1:0.0} ; maxDb={2:0.0} ; scalaire={3:0.0000} ; sourdine={4}",
                    s.Volume.SupportConnu ? (s.Volume.Materiel ? "oui" : "non") : "?", s.Volume.MasterDb, s.Volume.MaxDb,
                    s.Volume.Scalaire, s.Volume.Muet ? 1 : 0));
            }
            if (s.Fichier != null)
            {
                t.AppendLine("  Fichier d'état (" + (s.FichierActif ? "actif" : "inactif") + ") :");
                foreach (string ligne in s.Fichier.RawText.Split('\n'))
                {
                    string l = ligne.TrimEnd('\r');
                    if (l.Length > 0)
                    {
                        t.AppendLine("    " + l);
                    }
                }
            }
        }
        return t.ToString();
    }

    /// <summary>§ 5.1 : présence d'OPTICALVOLUME_TRACE dans l'environnement système (lecture seule).</summary>
    private static string? VariableTraceSysteme()
    {
        try
        {
            using RegistryKey? env = OvChemins.OpenRealRead(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
            return env?.GetValue("OPTICALVOLUME_TRACE") is string v ? "« " + v + " »" : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- Désinstallation (§ 4.7) ----

    public Task<bool> LancerDesinstallationAsync()
    {
        if (chemins.Simulated)
        {
            // La simulation ne lance jamais le vrai programme de désinstallation.
            throw new InvalidOperationException("Simulation : le programme de désinstallation n'est pas lancé.");
        }
        using RegistryKey? cle = OvChemins.OpenRealRead(RegistryNames.UninstallKeyInno);
        string? commande = cle?.GetValue("UninstallString") as string;
        if (string.IsNullOrWhiteSpace(commande))
        {
            throw new InvalidOperationException("UninstallString introuvable : HKEY_LOCAL_MACHINE\\" + RegistryNames.UninstallKeyInno);
        }
        SeparerCommande(commande, out string exe, out string arguments);
        // Le désinstalleur demande lui-même l'élévation (PrivilegesRequired=admin).
        Process.Start(new ProcessStartInfo(exe) { Arguments = arguments, UseShellExecute = true })?.Dispose();
        return Task.FromResult(true);
    }

    /// <summary>« "C:\…\unins000.exe" /arg » → exécutable et arguments.</summary>
    public static void SeparerCommande(string commande, out string exe, out string arguments)
    {
        commande = commande.Trim();
        if (commande.StartsWith('"'))
        {
            int fin = commande.IndexOf('"', 1);
            if (fin > 0)
            {
                exe = commande.Substring(1, fin - 1);
                arguments = commande.Substring(fin + 1).Trim();
                return;
            }
        }
        int espace = commande.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (espace > 0)
        {
            exe = commande.Substring(0, espace + 4);
            arguments = commande.Substring(espace + 4).Trim();
            return;
        }
        exe = commande;
        arguments = string.Empty;
    }

    public void Dispose()
    {
        surveillance.Dispose();
        fil.ExecuterAsync(() =>
        {
            coreAudio.Fermer();
            return 0;
        }).Wait(TimeSpan.FromSeconds(2));
        fil.Dispose();
    }
}
