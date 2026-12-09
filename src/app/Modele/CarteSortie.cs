using System;
using System.Collections.Generic;
using System.Text;

namespace OpticalVolume.Modele;

/// <summary>Gravité visuelle d'un état : choisit la pastille et sa couleur (le texte porte le sens).</summary>
public enum Severite
{
    Neutre,
    Succes,
    Information,
    Avertissement,
    Critique,
}

/// <summary>
/// Modèle de vue d'une carte de sortie (§ 4.4, § 4.5, § 11.1). Construit à partir de
/// <see cref="DonneesCarte"/> ; mis à jour en place à chaque lecture pour garder le focus clavier.
/// </summary>
public sealed partial class CarteSortie : Notifiant
{
    private readonly VuePrincipale vue;
    private DonneesCarte donnees;
    private bool occupee;
    private double plafondAffiche;

    public CarteSortie(VuePrincipale vue, DonneesCarte donnees)
    {
        this.vue = vue;
        this.donnees = donnees;
        plafondAffiche = donnees.PlafondDb;
    }

    public DonneesCarte Donnees => donnees;
    public string Cle => donnees.Cle;
    public VuePrincipale Vue => vue;

    /// <summary>Remplace les données et notifie tout (appelé après chaque lecture).</summary>
    public void Actualiser(DonneesCarte nouvelles)
    {
        donnees = nouvelles;
        // Une relecture (fichier d'état, volume…) ne doit pas ramener le curseur en arrière
        // pendant que l'utilisateur le règle : la valeur lue ne s'applique qu'une fois écrite.
        if (!EditionPlafond)
        {
            plafondAffiche = nouvelles.PlafondDb;
        }
        Signaler(string.Empty);
    }

    /// <summary>Le curseur « Niveau maximal » est en cours de réglage (valeur pas encore écrite).</summary>
    public bool EditionPlafond { get; set; }

    /// <summary>Signale un changement d'état global (une action en cours ailleurs).</summary>
    internal void SignalerDisponibilite()
    {
        Signaler(nameof(PeutBasculer));
    }

    // ---- En-tête de la carte ----

    public string Nom => donnees.Nom;
    public string Appareil => donnees.Appareil;

    public string Glyphe => donnees.Forme switch
    {
        FormeAppareil.Casque => "\uE7F6",
        FormeAppareil.Ecran => "\uE7F4",
        FormeAppareil.Numerique => "\uE767",
        FormeAppareil.Autre => "\uE767",
        _ => "\uE7F5",
    };

    public bool EstActivee => donnees.EstActivee;
    public bool PeutBasculer => donnees.PeutBasculer && !vue.ActionEnCours;
    public bool DansAutresSorties => donnees.DansAutresSorties;

    public string LibelleInterrupteur => Textes.Get(donnees.EstActivee ? "LibelleActive" : "LibelleDesactive");
    public string NomAccessible => Textes.Format("NomAccessibleFormat", donnees.Nom);

    /// <summary>Action en cours sur cette carte : ProgressRing à la place de l'interrupteur.</summary>
    public bool Occupee
    {
        get => occupee;
        set
        {
            if (Definir(ref occupee, value))
            {
                Signaler(nameof(PasOccupee));
            }
        }
    }

    public bool PasOccupee => !occupee;

    // ---- Ligne d'état ----

    private bool CouverturePartielle =>
        donnees.MembresEligibles > 1 && donnees.MembresActives > 0 && donnees.MembresActives < donnees.MembresEligibles
        && !donnees.EstActivee;

    public string TexteEtat
    {
        get
        {
            if (CouverturePartielle)
            {
                return Textes.Format("CouverturePartielleFormat", donnees.MembresActives, donnees.MembresEligibles);
            }
            return donnees.Etat switch
            {
                EtatSortie.Effacee => Textes.Get("EtatEfface"),
                EtatSortie.Composite => Textes.Get("EtatComposite"),
                EtatSortie.AmeliorationsDesactivees => Textes.Get("EtatAmeliorationsDesactivees"),
                EtatSortie.EmplacementOccupe => Textes.Format("EtatOccupeFormat", donnees.Occupant ?? string.Empty),
                EtatSortie.AttenteActivation => Textes.Get("EtatAttenteActivation"),
                EtatSortie.AttenteRetrait => Textes.Get("EtatAttenteRetrait"),
                EtatSortie.Secours => Textes.Get("EtatSecours"),
                EtatSortie.Active => Textes.Get("EtatActif"),
                EtatSortie.AncienneVersion => Textes.Get("EtatAncienneVersion"),
                EtatSortie.Veille => Textes.Get("EtatVeille"),
                EtatSortie.DebrancheeActivee => Textes.Get("EtatDebrancheeActivee"),
                EtatSortie.NonInstallee => Textes.Get("EtatNonInstalle"),
                EtatSortie.VolumeLogiciel => Textes.Get("EtatVolumeLogiciel"),
                EtatSortie.Debranchee => Textes.Get("EtatDebranchee"),
                EtatSortie.Desactivee => Textes.Get("EtatDesactivee"),
                EtatSortie.Absente => Textes.Get("EtatAbsente"),
                _ => string.Empty,
            };
        }
    }

    public Severite Severite
    {
        get
        {
            if (CouverturePartielle)
            {
                return Severite.Information;
            }
            return donnees.Etat switch
            {
                EtatSortie.Effacee or EtatSortie.AmeliorationsDesactivees or EtatSortie.Secours => Severite.Avertissement,
                EtatSortie.EmplacementOccupe or EtatSortie.AttenteActivation or EtatSortie.AttenteRetrait
                    or EtatSortie.AncienneVersion => Severite.Information,
                EtatSortie.Active => Severite.Succes,
                _ => Severite.Neutre,
            };
        }
    }

    /// <summary>Glyphe intérieur de la pastille d'état (Segoe Fluent Icons, famille StatusCircle).</summary>
    public string GlypheEtat
    {
        get
        {
            if (CouverturePartielle)
            {
                return "\uF13F";
            }
            return donnees.Etat switch
            {
                EtatSortie.Effacee or EtatSortie.AmeliorationsDesactivees or EtatSortie.Secours => "\uF13C",
                EtatSortie.Composite => "\uF140",
                EtatSortie.EmplacementOccupe or EtatSortie.VolumeLogiciel => "\uF13F",
                EtatSortie.AttenteActivation or EtatSortie.AttenteRetrait or EtatSortie.AncienneVersion => "\uF143",
                EtatSortie.Active or EtatSortie.Veille or EtatSortie.DebrancheeActivee => "\uF13E",
                _ => "\uF141",
            };
        }
    }

    // ---- Lignes facultatives ----

    private bool NiveauApplicable =>
        donnees.Etat is EtatSortie.Secours or EtatSortie.Active or EtatSortie.AncienneVersion
        && donnees.Niveau != TypeNiveau.Masque;

    public bool NiveauVisible => NiveauApplicable;

    public string TexteNiveau
    {
        get
        {
            if (!NiveauApplicable)
            {
                return string.Empty;
            }
            if (donnees.Niveau == TypeNiveau.Sourdine)
            {
                return Textes.Get("NiveauSourdine");
            }
            if (donnees.PlafondDb > 0)
            {
                return Textes.Format("NiveauPlafondFormat", Textes.Decibels(donnees.NiveauDb), Textes.Decibels(-donnees.PlafondDb));
            }
            if (donnees.Niveau == TypeNiveau.Maximum)
            {
                return Textes.Get("NiveauMaximum");
            }
            return Textes.Format("NiveauFormat", Textes.Decibels(donnees.NiveauDb));
        }
    }

    public bool LienVisible => donnees.Etat == EtatSortie.AmeliorationsDesactivees && donnees.IdComplet != null;
    public string TexteLien => Textes.Get("LienProprietes");

    public bool ComprendAussiVisible => donnees.AutresMembres.Count > 0;

    public string TexteComprendAussi
    {
        get
        {
            if (donnees.AutresMembres.Count == 0)
            {
                return string.Empty;
            }
            var liste = new StringBuilder();
            foreach (MembreGroupe membre in donnees.AutresMembres)
            {
                if (liste.Length > 0)
                {
                    liste.Append(", ");
                }
                liste.Append(membre.Nom);
                if (!string.IsNullOrEmpty(membre.Precision))
                {
                    liste.Append(" (").Append(membre.Precision).Append(')');
                }
            }
            return Textes.Format("ComprendAussiFormat", liste.ToString());
        }
    }

    /// <summary>Noms des autres sorties éligibles du groupe (paragraphe du dialogue Activer).</summary>
    public IReadOnlyList<string> NomsAutresMembres
    {
        get
        {
            var noms = new List<string>();
            foreach (MembreGroupe membre in donnees.AutresMembres)
            {
                foreach (string id in donnees.IdsCibles)
                {
                    if (string.Equals(id, membre.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        noms.Add(membre.Nom);
                        break;
                    }
                }
            }
            return noms;
        }
    }

    // ---- Niveau maximal (§ 11.1) ----

    public bool PlafondVisible => donnees.PlafondDisponible;

    /// <summary>Valeur du curseur : de −40 à 0 (dB) ; suit la valeur lue, sauf pendant un réglage.</summary>
    public double ValeurCurseur => -plafondAffiche;

    /// <summary>Plafond en cours de réglage (suit le curseur avant l'écriture).</summary>
    public double PlafondAffiche
    {
        get => plafondAffiche;
        set
        {
            if (Definir(ref plafondAffiche, value))
            {
                Signaler(nameof(TextePlafond));
                Signaler(nameof(DescriptionPlafond));
            }
        }
    }

    public string TextePlafond => plafondAffiche <= 0
        ? Textes.Get("PlafondAucun")
        : Textes.Format("PlafondValeurFormat", Textes.Decibels(-plafondAffiche));

    public string DescriptionPlafond => Textes.Format("PlafondDescriptionFormat", Textes.Decibels(plafondAffiche));

    public string TitrePlafond => Textes.Get("PlafondTitre");
}
