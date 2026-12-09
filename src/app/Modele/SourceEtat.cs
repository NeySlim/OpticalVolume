using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OpticalVolume.Modele;

// Contrat entre la vue et la source des données (DESIGN-V2 § 3.4, § 8.2).
// La vue (FenetrePrincipale, VuePrincipale, CarteSortie) ne connaît que ces types.
// Deux mises en œuvre : SourceDemo (--demo, données fictives) et, au lot 5, la source réelle
// (LecteurEtat + CalculEtat + appel du moteur), éventuellement en mode --simulate.

/// <summary>État affiché d'une sortie : une valeur par ligne du tableau 4.5 (états 5 et 13 détaillés).</summary>
public enum EtatSortie
{
    Effacee = 1,                 // 1  Effacée par Windows
    Composite,                   // 2  Clé composite
    AmeliorationsDesactivees,    // 3  Améliorations désactivées
    EmplacementOccupe,           // 4  Emplacement occupé (non installée)
    AttenteActivation,           // 5  En attente du redémarrage du son (activation demandée)
    AttenteRetrait,              // 5  En attente du redémarrage du son (retrait demandé)
    Secours,                     // 6  Gain de secours
    Active,                      // 7  Active
    AncienneVersion,             // 8  Ancienne version chargée
    Veille,                      // 9  En veille
    DebrancheeActivee,           // 10 Débranchée (installée)
    NonInstallee,                // 11 Non installée, éligible
    VolumeLogiciel,              // 12 Non éligible (volume logiciel)
    Debranchee,                  // 13 Débranchée, non installée
    Desactivee,                  // 13 Désactivée, non installée
    Absente,                     // 13 Absente, non installée
}

/// <summary>Forme de l'appareil : ne sert qu'à choisir l'icône de la carte.</summary>
public enum FormeAppareil
{
    HautParleurs,
    Casque,
    Ecran,
    Numerique,
    Autre,
}

/// <summary>Niveau réellement appliqué par le module (ligne de niveau, états 6 à 8).</summary>
public enum TypeNiveau
{
    Masque,     // pas de ligne de niveau
    Valeur,     // « Niveau appliqué : −23,5 dB »
    Sourdine,   // « Niveau appliqué : silence (sourdine) »
    Maximum,    // « Niveau appliqué : 0 dB (maximum) »
}

/// <summary>Une autre sortie d'un groupe d'adaptateur (ligne « Comprend aussi : … »).</summary>
public sealed class MembreGroupe
{
    public required string Id { get; init; }
    public required string Nom { get; init; }
    /// <summary>Précision entre parenthèses, déjà traduite (« débranché »), ou null.</summary>
    public string? Precision { get; init; }
}

/// <summary>
/// Une carte de sortie, déjà calculée (CalculEtat) : une sortie isolée ou un groupe d'adaptateur.
/// La clé <see cref="Cle"/> est stable d'une lecture à l'autre (GUID de la première sortie du
/// groupe, par exemple) : la vue met à jour la carte existante au lieu de la recréer.
/// </summary>
public sealed class DonneesCarte
{
    public required string Cle { get; init; }
    /// <summary>Nom affiché (sortie par défaut du groupe, sinon première sortie active).</summary>
    public required string Nom { get; init; }
    /// <summary>Seconde ligne : « Realtek USB Audio · Optique ».</summary>
    public required string Appareil { get; init; }
    public FormeAppareil Forme { get; init; }
    public required EtatSortie Etat { get; init; }

    /// <summary>Position réelle de l'interrupteur (installée, ou activation en attente).</summary>
    public bool EstActivee { get; init; }
    /// <summary>L'utilisateur peut-il basculer cette carte ? (faux pour les états 2, 12, 13)</summary>
    public bool PeutBasculer { get; init; }
    /// <summary>Carte rangée dans l'Expander « Autres sorties ».</summary>
    public bool DansAutresSorties { get; init; }

    /// <summary>Sorties éligibles visées par l'interrupteur (un seul appel /install {g1} {g2}…).</summary>
    public required IReadOnlyList<string> IdsCibles { get; init; }
    /// <summary>Identifiant complet de la sortie principale ({0.0.0.00000000}.{guid}), pour le lien Propriétés.</summary>
    public string? IdComplet { get; init; }
    /// <summary>Effet qui occupe l'emplacement (état 4), sinon null.</summary>
    public string? Occupant { get; init; }

    /// <summary>Autres sorties du groupe (vide pour une sortie isolée).</summary>
    public IReadOnlyList<MembreGroupe> AutresMembres { get; init; } = Array.Empty<MembreGroupe>();
    /// <summary>Couverture partielle : sorties du groupe activées / éligibles (0/0 si sans objet).</summary>
    public int MembresActives { get; init; }
    public int MembresEligibles { get; init; }

    public TypeNiveau Niveau { get; init; }
    /// <summary>Niveau appliqué en dB (négatif ou nul), plafond compris (§ 11.1).</summary>
    public double NiveauDb { get; init; }

    /// <summary>Ligne « Niveau maximal » disponible (sortie activée et présente, § 11.1).</summary>
    public bool PlafondDisponible { get; init; }
    /// <summary>Atténuation du plafond en dB, de 0 (aucune limite) à 40, par pas de 0,5.</summary>
    public double PlafondDb { get; init; }
}

/// <summary>Une lecture complète de l'état, prête à afficher.</summary>
public sealed class InstantaneEtat
{
    public required IReadOnlyList<DonneesCarte> Cartes { get; init; }

    // InfoBars globales (§ 4.6)
    public bool AttenteRedemarrage { get; init; }          // IbAttente
    public bool ModuleAbsent { get; init; }                // IbModuleAbsent
    /// <summary>Noms des sorties où le prototype agit encore (IbPrototype), vide sinon.</summary>
    public IReadOnlyList<string> SortiesPrototype { get; init; } = Array.Empty<string>();
    /// <summary>Cartes dont le réglage a été effacé par Windows (IbEfface).</summary>
    public IReadOnlyList<DonneesCarte> CartesEffacees { get; init; } = Array.Empty<DonneesCarte>();
    /// <summary>Dossier Conserve si une désinstallation partielle a eu lieu (IbConserve), sinon null.</summary>
    public string? DossierConserve { get; init; }

    // Réglages et Diagnostic (§ 4.8, § 11.2)
    public bool SuiviActive { get; init; }
    public int NiveauJournal { get; init; }

    // À propos (§ 4.8)
    public required string VersionAppli { get; init; }
    /// <summary>Version du module enregistré, ou null (« non enregistré »).</summary>
    public string? VersionModule { get; init; }
    public required string CheminSecours { get; init; }
    public required string DossierEtat { get; init; }
    public required string DossierDonnees { get; init; }
    public required string CheminJournalMoteur { get; init; }
}

/// <summary>Résultat d'une action confiée au moteur (ou simulée).</summary>
public sealed class ResultatAction
{
    public static readonly ResultatAction Reussi = new() { Code = 0 };
    public static readonly ResultatAction Annule = new() { Code = 0, Annulee = true };

    /// <summary>Code de sortie du moteur (DESIGN-V2 § 3.3.2) ; 0 = succès.</summary>
    public int Code { get; init; }
    /// <summary>UAC refusé (Win32Exception 1223) : InfoBar « Action annulée ».</summary>
    public bool Annulee { get; init; }
    /// <summary>Texte technique (message du moteur, exception) pour « Copier les détails ».</summary>
    public string? Details { get; init; }
    public bool EstReussi => Code == 0 && !Annulee;
}

/// <summary>Où lire l'état et comment agir. Toutes les méthodes sont appelées sur le fil de l'interface.</summary>
public interface ISourceEtat
{
    /// <summary>Sous-titre de la barre de titre (« Démonstration », « Simulation ») ou null.</summary>
    string? SousTitre { get; }

    /// <summary>Signalé quand l'état a pu changer (rappels COM, fichiers, volume). Peut être levé sur n'importe quel fil.</summary>
    event EventHandler? EtatChange;

    /// <summary>Lecture complète (au démarrage, après chaque action, sur F5, au retour au premier plan).</summary>
    Task<InstantaneEtat> LireAsync();

    /// <summary>/install {ids} [/replace] [/restart-audio]</summary>
    Task<ResultatAction> ActiverAsync(IReadOnlyList<string> ids, bool remplacer, bool redemarrerSon);
    /// <summary>/remove {ids} [/restart-audio]</summary>
    Task<ResultatAction> DesactiverAsync(IReadOnlyList<string> ids, bool redemarrerSon);
    /// <summary>/restart-audio</summary>
    Task<ResultatAction> RedemarrerSonAsync();
    /// <summary>/set-trace 0|1 [/restart-audio]</summary>
    Task<ResultatAction> ReglerJournalAsync(int niveau, bool redemarrerSon);
    /// <summary>/set-follow 0|1 (élévation)</summary>
    Task<ResultatAction> ReglerSuiviAsync(bool active);
    /// <summary>Écrit Settings\{guid}\CeilingTenthsDb sans élévation (§ 11.1), pour chaque id.</summary>
    Task<ResultatAction> EcrirePlafondAsync(IReadOnlyList<string> ids, double plafondDb);
    /// <summary>Texte brut du rapport de diagnostic (§ 4.8).</summary>
    Task<string> RapportDiagnosticAsync();
    /// <summary>Lance UninstallString. Renvoie vrai si l'appli doit se fermer ensuite.</summary>
    Task<bool> LancerDesinstallationAsync();
}
