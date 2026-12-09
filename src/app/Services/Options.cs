using System;
using System.Globalization;

namespace OpticalVolume.Services;

/// <summary>Options de ligne de commande (§ 8.2), lues dans Program.Main.</summary>
public sealed class Options
{
    public bool Demo { get; private set; }
    public string? DossierSimulation { get; private set; }
    public string? FichierCapture { get; private set; }
    /// <summary>« light », « dark » ou null (thème du système).</summary>
    public string? Theme { get; private set; }
    /// <summary>Taille de la fenêtre en epx (défaut 880 × 760, § 4.1).</summary>
    public int Largeur { get; private set; } = 880;
    public int Hauteur { get; private set; } = 760;
    public bool TailleImposee { get; private set; }
    /// <summary>« diagnostic » ou « autres ».</summary>
    public string? Deplier { get; private set; }
    /// <summary>« activer », « desactiver », « redemarrer » ou « desinstaller ».</summary>
    public string? Dialogue { get; private set; }
    /// <summary>Sans effet : ne sert qu'à nommer le fichier de capture.</summary>
    public double EchelleTexte { get; private set; } = 1.0;
    /// <summary>Revue visuelle : capture toute la page (contenu défilant) au lieu de la fenêtre.</summary>
    public bool PageEntiere { get; private set; }
    /// <summary>« fr » ou « en » (--lang), ou null : langue d'affichage de Windows.</summary>
    public string? Langue { get; private set; }
    /// <summary>L'erreur de <see cref="Lire"/> est une option inconnue (sinon : la syntaxe attendue).</summary>
    public static bool ErreurOptionInconnue { get; private set; }

    public bool Capture => FichierCapture != null;

    /// <summary>Lit les arguments ; renvoie null et un message si l'un d'eux est invalide.</summary>
    public static Options? Lire(string[] arguments, out string? erreur)
    {
        var options = new Options();
        erreur = null;
        for (int i = 0; i < arguments.Length; i++)
        {
            string argument = arguments[i];
            string? Suivant()
            {
                if (i + 1 >= arguments.Length)
                {
                    return null;
                }
                i++;
                return arguments[i];
            }

            switch (argument.ToLowerInvariant())
            {
                case "--demo":
                    options.Demo = true;
                    break;
                case "--simulate":
                {
                    // Mêmes règles que le moteur : chemin absolu, ni racine de lecteur ni dossier
                    // dont ProgramData ou ProgramFiles seraient les vrais dossiers de Windows.
                    string? dossier = Suivant();
                    string? complet = null;
                    try
                    {
                        complet = string.IsNullOrWhiteSpace(dossier) ? null : System.IO.Path.GetFullPath(dossier).TrimEnd('\\');
                    }
                    catch (Exception)
                    {
                        complet = null;
                    }
                    if (complet == null || !OvChemins.IsSafeSimulationFolder(complet))
                    {
                        erreur = "--simulate <dossier>";
                        return null;
                    }
                    options.DossierSimulation = complet;
                    break;
                }
                case "--capture":
                    options.FichierCapture = Suivant();
                    if (options.FichierCapture == null) { erreur = "--capture <fichier.png>"; return null; }
                    break;
                case "--theme":
                    options.Theme = Suivant()?.ToLowerInvariant();
                    if (options.Theme is not ("light" or "dark")) { erreur = "--theme light|dark"; return null; }
                    break;
                case "--size":
                {
                    string? taille = Suivant();
                    string[] parties = (taille ?? string.Empty).ToLowerInvariant().Split('x');
                    if (parties.Length != 2
                        || !int.TryParse(parties[0], NumberStyles.None, CultureInfo.InvariantCulture, out int l)
                        || !int.TryParse(parties[1], NumberStyles.None, CultureInfo.InvariantCulture, out int h)
                        || l < 200 || h < 200 || l > 8000 || h > 8000)
                    {
                        erreur = "--size <L>x<H>";
                        return null;
                    }
                    options.Largeur = l;
                    options.Hauteur = h;
                    options.TailleImposee = true;
                    break;
                }
                case "--expand":
                    options.Deplier = Suivant()?.ToLowerInvariant();
                    if (options.Deplier is not ("diagnostic" or "autres")) { erreur = "--expand diagnostic|autres"; return null; }
                    break;
                case "--dialog":
                    options.Dialogue = Suivant()?.ToLowerInvariant();
                    if (options.Dialogue is not ("activer" or "desactiver" or "redemarrer" or "desinstaller"))
                    {
                        erreur = "--dialog activer|desactiver|redemarrer|desinstaller";
                        return null;
                    }
                    break;
                case "--text-scale":
                {
                    string? echelle = Suivant();
                    if (!double.TryParse(echelle, NumberStyles.Float, CultureInfo.InvariantCulture, out double e) || e < 1.0 || e > 2.25)
                    {
                        erreur = "--text-scale <1.0-2.25>";
                        return null;
                    }
                    options.EchelleTexte = e;
                    break;
                }
                case "--lang":
                    options.Langue = Suivant()?.ToLowerInvariant();
                    if (options.Langue is not ("fr" or "en")) { erreur = "--lang fr|en"; return null; }
                    break;
                case "--full-page":
                    options.PageEntiere = true;
                    break;
                default:
                    // Arguments inconnus ignorés (activation redirigée, raccourcis…), sauf en capture.
                    if (argument.StartsWith("--", StringComparison.Ordinal))
                    {
                        erreur = argument;
                        ErreurOptionInconnue = true;
                        return null;
                    }
                    break;
            }
        }
        return options;
    }
}
