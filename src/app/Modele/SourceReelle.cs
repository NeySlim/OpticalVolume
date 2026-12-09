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
            erreurs.AppendLine(Textes.Format("ErreurWin32Format", CheminSettings(id) + "\\" + RegistryNames.CeilingValue,
                   erreur, new System.ComponentModel.Win32Exception(erreur).Message));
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
        // Libellés et ponctuation selon la langue (« Clé : valeur » / « Key: value ») ; les nombres,
        // les dates et les noms techniques (InstallDir, FxProperties…) restent invariants.
        static string L(string libelle, object valeur) => Textes.Format("RapportLigneFormat", libelle, valeur);
        static string Utc(DateTime d) => d.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture);
        string sep = Textes.Get("RapportSeparateur");
        string oui = Textes.Get("RapportOui");
        string non = Textes.Get("RapportNon");

        t.AppendLine(Textes.Format("RapportTitreFormat", Utc(DateTime.UtcNow)));
        t.AppendLine(L(Textes.Get("RapportAppli"), e.VersionAppli
            + (chemins.Simulated ? " " + Textes.Format("RapportSimulationFormat", chemins.SimulationFolder) : string.Empty)));
        t.AppendLine(L("Windows", Environment.OSVersion.VersionString));
        t.AppendLine(L(Textes.Get("RapportCleProduit"), Textes.Get(p.ProductKeyPresent ? "RapportPresente" : "RapportAbsente")));
        t.AppendLine(L(Textes.Get("RapportVersionModule"), p.Version ?? "—"));
        t.AppendLine(L("InstallDir", p.InstallDir ?? "—"));
        t.AppendLine(L("ModulePath", (p.ModulePath ?? "—") + (e.ModuleFichierPresent ? "" : " " + Textes.Get("RapportFichierIntrouvable"))));
        t.AppendLine(L("InprocServer32", p.InprocServerPath ?? "—"));
        t.AppendLine(L("TraceLevel", p.TraceLevel));
        t.AppendLine(L("FollowEnabled", p.FollowEnabled ? 1 : 0));
        t.AppendLine(L("Conserve", p.Conserve ? 1 : 0));
        t.AppendLine(L("LastAudioRestartUtc", p.LastAudioRestartUtc == DateTime.MinValue ? "—" : Utc(p.LastAudioRestartUtc)));
        t.AppendLine(L(Textes.Get("RapportDemarrageWindows"), Utc(e.DemarrageWindowsUtc)));
        t.AppendLine(p.Pending.Count == 0 ? L("Pending", "—") : Textes.Format("RapportEnTeteFormat", "Pending"));
        foreach (EntreeAttente a in p.Pending)
        {
            t.AppendLine("  " + a.Nom + " = " + a.Action + ";" + (a.DateUtc == DateTime.MinValue ? "?" : Utc(a.DateUtc))
                + (a.EstAJour(e.DemarrageWindowsUtc) ? string.Empty : " " + Textes.Get("RapportPendingIgnore")));
        }
        string? variable = VariableTraceSysteme();
        t.AppendLine(L(Textes.Get("RapportVariableTrace"),
            variable != null ? Textes.Format("RapportGuillemetsFormat", variable) : Textes.Get("RapportAbsente")));
        if (lecteur.ErreurCoreAudio != null)
        {
            t.AppendLine(L("Core Audio", lecteur.ErreurCoreAudio));
        }
        foreach (EntreeSortie s in e.Sorties)
        {
            t.AppendLine();
            t.AppendLine(Textes.Format("RapportSortieFormat", s.Guid, s.Nom ?? "?", s.Appareil ?? "?"));
            t.AppendLine("  " + L("DeviceState", s.EtatAppareil + (s.ParDefaut ? " " + Textes.Get("RapportParDefaut") : string.Empty))
                + sep + L("AdapterKey", s.AdapterKey ?? "—") + sep + L("FormFactor", s.FormFactor));
            t.AppendLine("  " + L("FxProperties ,5", s.Fx.FxStream ?? "—") + sep + L(",6", s.Fx.FxMode ?? "—")
                + sep + L(",7", s.Fx.FxEndpoint ?? "—") + (s.Fx.HasCompositeEndpoint ? sep + Textes.Get("RapportCompositePresente") : string.Empty)
                + (s.Fx.HasFxKey ? string.Empty : " " + Textes.Get("RapportCleAbsente")));
            t.AppendLine("  " + L(Textes.Get("RapportAmeliorations"), s.AmeliorationsDesactivees ? oui : non)
                + sep + L("Endpoints", s.Enregistree ? oui : non) + sep + Textes.Format("RapportPlafondFormat", s.PlafondDixiemes));
            if (s.Volume != null)
            {
                t.AppendLine("  " + Textes.Format("RapportVolumeFormat",
                    s.Volume.SupportConnu ? (s.Volume.Materiel ? oui : non) : "?",
                    s.Volume.MasterDb.ToString("0.0", CultureInfo.InvariantCulture),
                    s.Volume.MaxDb.ToString("0.0", CultureInfo.InvariantCulture),
                    s.Volume.Scalaire.ToString("0.0000", CultureInfo.InvariantCulture),
                    s.Volume.Muet ? 1 : 0));
            }
            if (s.Fichier != null)
            {
                t.AppendLine("  " + Textes.Format("RapportFichierEtatFormat", Textes.Get(s.FichierActif ? "RapportActif" : "RapportInactif")));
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
            return env?.GetValue("OPTICALVOLUME_TRACE") is string v ? v : null;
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
            throw new InvalidOperationException(Textes.Get("ErreurSimulationDesinstallation"));
        }
        using RegistryKey? cle = OvChemins.OpenRealRead(RegistryNames.UninstallKeyInno);
        string? commande = cle?.GetValue("UninstallString") as string;
        if (string.IsNullOrWhiteSpace(commande))
        {
            throw new InvalidOperationException(Textes.Format("ErreurUninstallStringFormat", "HKEY_LOCAL_MACHINE\\" + RegistryNames.UninstallKeyInno));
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
