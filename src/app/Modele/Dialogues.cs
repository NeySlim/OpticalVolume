using System.Collections.Generic;

namespace OpticalVolume.Modele;

/// <summary>Bouton choisi dans un dialogue.</summary>
public enum ChoixDialogue
{
    Annuler,
    Principal,
    Secondaire,
}

/// <summary>Contenu d'un dialogue (§ 4.7) : le même objet sert au ContentDialog et au rendu en ligne (--dialog).</summary>
public sealed class DefinitionDialogue
{
    public required string Titre { get; init; }
    public required IReadOnlyList<string> Paragraphes { get; init; }
    public required string TextePrincipal { get; init; }
    /// <summary>Bouton secondaire (« … sans redémarrer »), ou null.</summary>
    public string? TexteSecondaire { get; init; }
    public required string TexteFermer { get; init; }
}

/// <summary>Fabrique des dialogues, textes exacts du § 4.7.</summary>
public static class Dialogues
{
    public static DefinitionDialogue Activer(string nom, string? occupant, IReadOnlyList<string> autresSorties)
    {
        var paragraphes = new List<string> { Textes.Get("DlgActiverCorps") };
        if (!string.IsNullOrEmpty(occupant))
        {
            paragraphes.Add(Textes.Format("DlgActiverOccupeFormat", occupant));
        }
        if (autresSorties.Count > 0)
        {
            paragraphes.Add(Textes.Format("DlgActiverGroupeFormat", string.Join(", ", autresSorties)));
        }
        return new DefinitionDialogue
        {
            Titre = Textes.Format("DlgActiverTitreFormat", nom),
            Paragraphes = paragraphes,
            TextePrincipal = Textes.Get("DlgActiverPrincipal"),
            TexteSecondaire = Textes.Get("DlgActiverSecondaire"),
            TexteFermer = Textes.Get("DlgAnnuler"),
        };
    }

    public static DefinitionDialogue Desactiver(string nom)
    {
        return new DefinitionDialogue
        {
            Titre = Textes.Format("DlgDesactiverTitreFormat", nom),
            Paragraphes = new[] { Textes.Get("DlgDesactiverCorps") },
            TextePrincipal = Textes.Get("DlgDesactiverPrincipal"),
            TexteSecondaire = Textes.Get("DlgDesactiverSecondaire"),
            TexteFermer = Textes.Get("DlgAnnuler"),
        };
    }

    public static DefinitionDialogue Redemarrer()
    {
        return new DefinitionDialogue
        {
            Titre = Textes.Get("DlgRedemarrerTitre"),
            Paragraphes = new[] { Textes.Get("DlgRedemarrerCorps") },
            TextePrincipal = Textes.Get("DlgRedemarrerPrincipal"),
            TexteFermer = Textes.Get("DlgAnnuler"),
        };
    }

    public static DefinitionDialogue Desinstaller()
    {
        return new DefinitionDialogue
        {
            Titre = Textes.Get("DlgDesinstallerTitre"),
            Paragraphes = new[] { Textes.Get("DlgDesinstallerCorps") },
            TextePrincipal = Textes.Get("DlgDesinstallerPrincipal"),
            TexteFermer = Textes.Get("DlgAnnuler"),
        };
    }

    /// <summary>Journal de diagnostic (§ 4.8) : même choix que l'activation d'une sortie.</summary>
    public static DefinitionDialogue Journal(bool activer)
    {
        if (activer)
        {
            return new DefinitionDialogue
            {
                Titre = Textes.Get("DlgJournalActiverTitre"),
                Paragraphes = new[] { Textes.Get("DlgJournalCorps") },
                TextePrincipal = Textes.Get("DlgActiverPrincipal"),
                TexteSecondaire = Textes.Get("DlgActiverSecondaire"),
                TexteFermer = Textes.Get("DlgAnnuler"),
            };
        }
        return new DefinitionDialogue
        {
            Titre = Textes.Get("DlgJournalDesactiverTitre"),
            Paragraphes = new[] { Textes.Get("DlgJournalCorps") },
            TextePrincipal = Textes.Get("DlgDesactiverPrincipal"),
            TexteSecondaire = Textes.Get("DlgDesactiverSecondaire"),
            TexteFermer = Textes.Get("DlgAnnuler"),
        };
    }
}
