using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using OpticalVolume.Modele;

namespace OpticalVolume.Services;

/// <summary>
/// Appel du moteur (DESIGN-V2 § 3.3.3) : lancement élevé (runas, un UAC par action), attente
/// asynchrone, lecture du résultat JSON. En simulation : /simulate &lt;dossier&gt;, sans élévation.
/// </summary>
internal sealed class Moteur
{
    /// <summary>ERROR_CANCELLED : l'utilisateur a refusé l'UAC.</summary>
    private const int ErreurAnnule = 1223;

    private readonly OvChemins chemins;

    public Moteur(OvChemins chemins)
    {
        this.chemins = chemins;
    }

    /// <summary>
    /// Chemin de OpticalVolumeMoteur.exe : à côté de l'appli (§ 3.1), sinon dans InstallDir. En
    /// simulation, le dossier d'installation simulé (&lt;dossier&gt;\ProgramFiles\OpticalVolume) d'abord.
    /// </summary>
    public string? Chemin()
    {
        var candidats = new List<string>();
        if (chemins.Simulated)
        {
            candidats.Add(chemins.DefaultInstallDir);
        }
        candidats.Add(AppContext.BaseDirectory);
        string? installDir = EtatProduit.Lire(chemins).InstallDir;
        if (!string.IsNullOrEmpty(installDir))
        {
            candidats.Add(installDir);
        }
        foreach (string dossier in candidats)
        {
            string exe = Path.Combine(dossier, RegistryNames.EngineExeName);
            if (File.Exists(exe))
            {
                return exe;
            }
        }
        return null;
    }

    /// <summary>Lance le moteur avec ces arguments (verbe compris) et attend son résultat.</summary>
    public async Task<ResultatAction> ExecuterAsync(params string[] arguments)
    {
        string? exe = Chemin();
        if (exe == null)
        {
            return new ResultatAction
            {
                Code = ExitCodes.Unexpected,
                Details = Textes.Format("MoteurIntrouvableFormat", RegistryNames.EngineExeName, AppContext.BaseDirectory),
            };
        }

        string id = Guid.NewGuid().ToString("N");
        var tous = new List<string>();
        if (chemins.Simulated)
        {
            tous.Add("/simulate");
            tous.Add(chemins.SimulationFolder);
        }
        tous.Add("/result-id");
        tous.Add(id);
        tous.AddRange(arguments);

        var demarrage = new ProcessStartInfo(exe) { Arguments = Joindre(tous) };
        if (chemins.Simulated)
        {
            demarrage.UseShellExecute = false;
            demarrage.CreateNoWindow = true;
        }
        else
        {
            demarrage.UseShellExecute = true;
            demarrage.Verb = "runas";
            demarrage.WindowStyle = ProcessWindowStyle.Hidden;
        }

        int code;
        try
        {
            using Process? processus = Process.Start(demarrage);
            if (processus == null)
            {
                return new ResultatAction { Code = ExitCodes.Unexpected, Details = Textes.Get("MoteurAucunProcessus") };
            }
            await processus.WaitForExitAsync();
            code = processus.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErreurAnnule)
        {
            return ResultatAction.Annule;
        }
        catch (Win32Exception ex)
        {
            return new ResultatAction { Code = ExitCodes.Unexpected, Details = Textes.Format("RapportLigneFormat", exe, ex.Message) };
        }

        // Le fichier manque (moteur non élevé, arguments refusés…) : le code de sortie suffit.
        ResultatMoteur? resultat = LireResultat(id);
        return new ResultatAction { Code = code, Details = Details(tous, code, resultat) };
    }

    private ResultatMoteur? LireResultat(string id)
    {
        string fichier = chemins.ResultPath(id);
        try
        {
            if (!File.Exists(fichier))
            {
                return null;
            }
            byte[] octets = File.ReadAllBytes(fichier);
            ResultatMoteur? resultat = JsonSerializer.Deserialize(octets, ContexteJsonMoteur.Default.ResultatMoteur);
            try
            {
                File.Delete(fichier);
            }
            catch (Exception)
            {
                // Journal protégé (Utilisateurs : lecture seule, § 3.6) : le moteur purge après 24 h.
            }
            return resultat;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Texte technique pour « Copier les détails » : commande, code, messages du moteur.</summary>
    private static string Details(List<string> arguments, int code, ResultatMoteur? r)
    {
        var texte = new StringBuilder();
        texte.Append(RegistryNames.EngineExeName).Append(' ').Append(Joindre(arguments))
             .Append(" → code ").Append(code).AppendLine();
        if (r == null)
        {
            texte.AppendLine(Textes.Get("MoteurSansResultat"));
            return texte.ToString().TrimEnd();
        }
        // Messages du moteur (r.Message, s.Message, avertissements) : dans la langue du moteur.
        if (!string.IsNullOrEmpty(r.Message))
        {
            texte.AppendLine(r.Message);
        }
        foreach (ResultatSortieMoteur s in r.Endpoints)
        {
            texte.Append(Textes.Format("RapportLigneFormat", s.Id, s.Outcome)).Append(" (").Append(s.ExitCode).Append(')');
            if (!string.IsNullOrEmpty(s.Message))
            {
                texte.Append(" — ").Append(s.Message);
            }
            texte.AppendLine();
        }
        foreach (string avertissement in r.Warnings)
        {
            texte.AppendLine(Textes.Format("MoteurAvertissementFormat", avertissement));
        }
        texte.Append(Textes.Format("MoteurVersionFormat", r.EngineVersion));
        return texte.ToString();
    }

    /// <summary>Ligne de commande selon les règles de CommandLineToArgvW (guillemets et barres obliques inverses).</summary>
    public static string Joindre(IEnumerable<string> arguments)
    {
        var ligne = new StringBuilder();
        foreach (string argument in arguments)
        {
            if (ligne.Length > 0)
            {
                ligne.Append(' ');
            }
            if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
            {
                ligne.Append(argument);
                continue;
            }
            ligne.Append('"');
            int barres = 0;
            foreach (char c in argument)
            {
                if (c == '\\')
                {
                    barres++;
                    continue;
                }
                if (c == '"')
                {
                    ligne.Append('\\', barres * 2 + 1);
                }
                else
                {
                    ligne.Append('\\', barres);
                }
                barres = 0;
                ligne.Append(c);
            }
            ligne.Append('\\', barres * 2);
            ligne.Append('"');
        }
        return ligne.ToString();
    }
}
