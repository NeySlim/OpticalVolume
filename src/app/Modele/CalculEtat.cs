using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpticalVolume.Modele;

// Logique pure de l'état affiché (DESIGN-V2 § 3.4, § 4.4, § 4.5, § 11.1) : entrées lues par
// LecteurEtat → cartes et InfoBars. Aucune dépendance WinUI, aucun accès au système : ce
// fichier est compilé aussi par tests/Logique.

/// <summary>Volume d'une sortie active lu par Core Audio.</summary>
internal sealed class VolumeLu
{
    /// <summary>QueryHardwareSupport a répondu.</summary>
    public bool SupportConnu;
    /// <summary>Bit ENDPOINT_HARDWARE_SUPPORT_VOLUME.</summary>
    public bool Materiel;
    /// <summary>GetMasterVolumeLevel, GetMasterVolumeLevelScalar et GetMute ont répondu.</summary>
    public bool NiveauConnu;
    public float MasterDb;
    public float MaxDb;
    public float Scalaire;
    public bool Muet;
}

/// <summary>Tout ce qui est lu pour une sortie de rendu.</summary>
internal sealed class EntreeSortie
{
    /// <summary>GUID en minuscules, entre accolades.</summary>
    public string Guid = string.Empty;
    /// <summary>Identifiant MMDevice complet ({0.0.0.00000000}.{guid}).</summary>
    public string? IdComplet;
    /// <summary>DEVICE_STATE_* (1 actif, 2 désactivé, 4 absent, 8 débranché), 0 si inconnu.</summary>
    public int EtatAppareil;
    public string? Nom;
    public string? Appareil;
    public string? AdapterKey;
    /// <summary>PKEY_AudioEndpoint_FormFactor, -1 si inconnu.</summary>
    public int FormFactor = -1;
    public bool AmeliorationsDesactivees;
    public FxEtat Fx = new FxEtat();
    /// <summary>Nom de l'effet qui occupe l'emplacement ,7 (état 4).</summary>
    public string? Occupant;
    /// <summary>Endpoints\{guid} présent dans la clé produit (renseigné par CalculEtat.Calculer).</summary>
    public bool Enregistree;
    public VolumeLu? Volume;
    public StatusFile? Fichier;
    /// <summary>StatusFile.IsActive, calculé par le lecteur (il interroge les processus).</summary>
    public bool FichierActif;
    /// <summary>Plafond lu dans Settings\{guid} (dixièmes de dB, 0 à 400).</summary>
    public int PlafondDixiemes;
    public bool ParDefaut;
    /// <summary>Equalizer APO et VolumeOptique agissent encore sur cette sortie (§ 4.6, IbPrototype).</summary>
    public bool Prototype;

    public bool Presente => EtatAppareil == 1;
}

/// <summary>Une lecture complète, avant calcul.</summary>
internal sealed class EntreeEtat
{
    public List<EntreeSortie> Sorties = new List<EntreeSortie>();
    public EtatProduit Produit = new EtatProduit();
    /// <summary>Le fichier du module (ModulePath, ou InprocServer32 à défaut) existe.</summary>
    public bool ModuleFichierPresent;
    /// <summary>Démarrage de Windows : un Pending antérieur est ignoré (§ 3.3.1).</summary>
    public DateTime DemarrageWindowsUtc;

    public string VersionAppli = string.Empty;
    public string CheminSecours = string.Empty;
    public string DossierEtat = string.Empty;
    public string DossierDonnees = string.Empty;
    public string DossierConserve = string.Empty;
    public string CheminJournalMoteur = string.Empty;
}

/// <summary>Conversion volume → gain, portage exact de ComputeTargetGain (src/apo/VolumeShared.cpp).</summary>
internal static class CalculNiveau
{
    /// <summary>kScalarZero (OpticalVolumeShared.h).</summary>
    public const float ScalaireZero = 0.005f;
    /// <summary>kSilenceDb (OpticalVolumeShared.h).</summary>
    public const float SilenceDb = -120.0f;
    /// <summary>Atténuation de secours (DESIGN.md § 5.3).</summary>
    public const float SecoursDb = -30.0f;

    /// <summary>Même calcul, en float, que la fonction figée du module (DESIGN.md § 6.1).</summary>
    public static float ComputeTargetGain(bool muted, float scalar, float masterDb, float maxDb)
    {
        if (muted) return 0.0f;                                         // sourdine
        if (!(scalar >= ScalaireZero)) return 0.0f;                     // curseur à 0 % (et NaN)
        float db = masterDb - (float.IsFinite(maxDb) ? maxDb : 0.0f);   // 100 % = 0 dB
        if (!float.IsFinite(db)) return 0.0f;
        if (db > 0.0f) db = 0.0f;                                       // plafond 0 dB, jamais d'amplification
        if (db <= SilenceDb) return 0.0f;                               // -120 dB et moins = silence
        return MathF.Pow(10.0f, db / 20.0f);
    }

    /// <summary>Gain linéaire du plafond, comme VolumeShared::SetCeiling.</summary>
    public static float GainPlafond(int dixiemes)
    {
        if (dixiemes <= 0 || dixiemes > RegistryNames.CeilingMaxTenthsDb) return 1.0f;
        return MathF.Pow(10.0f, -(float)dixiemes / 200.0f);
    }

    /// <summary>Gain linéaire → dB (−∞ pour 0).</summary>
    public static double EnDb(float gain)
    {
        return gain <= 0.0f ? double.NegativeInfinity : 20.0 * Math.Log10(gain);
    }
}

/// <summary>Entrées → état d'affichage (tableau 4.5, regroupement par adaptateur, InfoBars).</summary>
internal sealed class CalculEtat
{
    private const int DEVICE_STATE_DISABLED = 0x2;
    private const int DEVICE_STATE_UNPLUGGED = 0x8;

    // Clés resw des précisions de la ligne « Comprend aussi : … » (le texte vient de l'appelant).
    public const string ClePrecisionDebranche = "PrecisionDebranche";
    public const string ClePrecisionDesactive = "PrecisionDesactive";
    public const string ClePrecisionAbsent = "PrecisionAbsent";

    private readonly Func<string, string> texte;

    /// <param name="texte">Texte d'une clé resw (précisions des membres d'un groupe).</param>
    public CalculEtat(Func<string, string> texte)
    {
        this.texte = texte;
    }

    /// <summary>Action en attente valide (« install », « remove »…) pour un nom de Pending, ou null.</summary>
    public static string? AttenteValide(EntreeEtat e, string nom)
    {
        EntreeAttente? a = e.Produit.Attente(nom);
        return a != null && a.EstAJour(e.DemarrageWindowsUtc) ? a.Action : null;
    }

    /// <summary>Un changement attend le redémarrage du son (sorties, module, journal), Pending à jour seulement.</summary>
    public static bool AttenteGlobale(EntreeEtat e)
    {
        foreach (EntreeAttente a in e.Produit.Pending)
        {
            if (a.EstAJour(e.DemarrageWindowsUtc))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>État d'une sortie isolée, par priorité décroissante (tableau 4.5).</summary>
    public static EtatSortie EtatIndividuel(EntreeSortie s, string? attente, string? modulePath)
    {
        bool installee = s.Fx.Installed;
        bool liee = installee || s.Enregistree || attente != null;

        // Sortie qu'OpticalVolume n'a jamais touchée : absente (13) ou à volume logiciel (12)
        // avant tout le reste, pour qu'elle reste dans « Autres sorties ».
        if (!liee)
        {
            if (!s.Presente) return EtatAbsence(s.EtatAppareil);
            if (VolumeLogiciel(s)) return EtatSortie.VolumeLogiciel;
        }

        if (s.Enregistree && s.Fx.HasFxKey && !installee && attente != RegistryNames.PendingRemove)
            return EtatSortie.Effacee;                                                   // 1
        if (!installee && s.Fx.HasCompositeEndpoint) return EtatSortie.Composite;        // 2
        if (s.AmeliorationsDesactivees) return EtatSortie.AmeliorationsDesactivees;      // 3
        if (s.Fx.Occupied) return EtatSortie.EmplacementOccupe;                          // 4
        if (attente == RegistryNames.PendingInstall && installee) return EtatSortie.AttenteActivation;   // 5
        if (attente == RegistryNames.PendingRemove && !installee) return EtatSortie.AttenteRetrait;      // 5
        if (installee)
        {
            if (!s.Presente) return EtatSortie.DebrancheeActivee;                        // 10
            if (s.FichierActif && s.Fichier != null)
            {
                if (string.Equals(s.Fichier.VolumeSource, "fallback", StringComparison.OrdinalIgnoreCase))
                    return EtatSortie.Secours;                                           // 6
                if (!string.IsNullOrEmpty(modulePath) && !s.Fichier.IsFromModule(modulePath))
                    return EtatSortie.AncienneVersion;                                   // 8
                return EtatSortie.Active;                                                // 7
            }
            return EtatSortie.Veille;                                                    // 9
        }
        if (!s.Presente) return EtatAbsence(s.EtatAppareil);                             // 13
        if (VolumeLogiciel(s)) return EtatSortie.VolumeLogiciel;                         // 12
        return EtatSortie.NonInstallee;                                                  // 11
    }

    private static bool VolumeLogiciel(EntreeSortie s)
    {
        // Volume matériel ou inconnu : éligible (§ 4.5, ligne 11).
        return s.Volume != null && s.Volume.SupportConnu && !s.Volume.Materiel;
    }

    private static EtatSortie EtatAbsence(int etatAppareil)
    {
        return etatAppareil switch
        {
            DEVICE_STATE_UNPLUGGED => EtatSortie.Debranchee,
            DEVICE_STATE_DISABLED => EtatSortie.Desactivee,
            _ => EtatSortie.Absente,
        };
    }

    private static bool EtatGrise(EtatSortie etat)
    {
        return etat is EtatSortie.Composite or EtatSortie.VolumeLogiciel or EtatSortie.Debranchee
            or EtatSortie.Desactivee or EtatSortie.Absente;
    }

    /// <summary>Le module agit (ou agira) sur cette sortie et elle est présente : ligne « Niveau maximal » (§ 11.1).</summary>
    private static bool PlafondPossible(EtatSortie etat)
    {
        return etat is EtatSortie.AttenteActivation or EtatSortie.Secours or EtatSortie.Active
            or EtatSortie.AncienneVersion or EtatSortie.Veille;
    }

    /// <summary>Ligne de niveau (états 6 à 8) : gain recalculé depuis le volume de Windows, plafond compris.</summary>
    public static void Niveau(EntreeSortie s, EtatSortie etat, out TypeNiveau type, out double db)
    {
        type = TypeNiveau.Masque;
        db = 0;
        if (etat is not (EtatSortie.Secours or EtatSortie.Active or EtatSortie.AncienneVersion))
        {
            return;
        }
        float plafond = CalculNiveau.GainPlafond(s.PlafondDixiemes);
        if (etat == EtatSortie.Secours)
        {
            // Gain de secours : celui que le module a publié, sinon −30 dB plafond compris.
            if (!LireCibleFichier(s, out db))
            {
                db = CalculNiveau.SecoursDb - s.PlafondDixiemes / 10.0;
            }
        }
        else if (s.Volume != null && s.Volume.NiveauConnu)
        {
            float brut = CalculNiveau.ComputeTargetGain(s.Volume.Muet, s.Volume.Scalaire, s.Volume.MasterDb, s.Volume.MaxDb);
            if (brut >= 1.0f && s.PlafondDixiemes == 0)
            {
                type = TypeNiveau.Maximum;
                db = 0;
                return;
            }
            db = CalculNiveau.EnDb(brut * plafond);
        }
        else if (!LireCibleFichier(s, out db))
        {
            // Ni volume lu ni fichier d'état exploitable : pas de ligne de niveau.
            return;
        }
        if (double.IsNegativeInfinity(db) || db <= CalculNiveau.SilenceDb)
        {
            type = TypeNiveau.Sourdine;
            db = double.NegativeInfinity;
            return;
        }
        type = TypeNiveau.Valeur;
    }

    private static bool LireCibleFichier(EntreeSortie s, out double db)
    {
        db = 0;
        string? texte = s.Fichier?.Get("targetGainDb");
        if (texte == null)
        {
            return false;
        }
        if (texte == "-inf")
        {
            db = double.NegativeInfinity;
            return true;
        }
        return double.TryParse(texte, NumberStyles.Float, CultureInfo.InvariantCulture, out db) && !double.IsNaN(db);
    }

    private static FormeAppareil Forme(int formFactor)
    {
        // EndpointFormFactor (mmdeviceapi.h).
        return formFactor switch
        {
            1 or 2 => FormeAppareil.HautParleurs,        // Speakers, LineLevel
            3 or 5 => FormeAppareil.Casque,              // Headphones, Headset
            9 => FormeAppareil.Ecran,                    // DigitalAudioDisplayDevice
            7 or 8 => FormeAppareil.Numerique,           // UnknownDigitalPassthrough, SPDIF
            _ => FormeAppareil.Autre,
        };
    }

    private sealed class Membre
    {
        public required EntreeSortie Sortie;
        public required EtatSortie Etat;
        public string? Attente;
        public bool Installee => Sortie.Fx.Installed;
        /// <summary>Activée ou activation demandée (cible d'un /remove).</summary>
        public bool Liee => Sortie.Fx.Installed || Sortie.Enregistree || Attente == RegistryNames.PendingInstall;
        /// <summary>Présente et éligible : cible d'un /install.</summary>
        public bool Eligible => Sortie.Presente && !EtatGrise(Etat) && Etat != EtatSortie.EmplacementOccupe;
    }

    /// <summary>Calcul complet : une carte par sortie isolée ou par groupe d'adaptateur (§ 4.4).</summary>
    public InstantaneEtat Calculer(EntreeEtat e)
    {
        string? modulePath = e.Produit.ModulePath;

        // Regroupement par clé d'adaptateur (VID/PID), absentes comprises ; sans clé : carte seule.
        var groupes = new List<List<Membre>>();
        var parCle = new Dictionary<string, List<Membre>>(StringComparer.OrdinalIgnoreCase);
        foreach (EntreeSortie s in e.Sorties)
        {
            s.Enregistree = e.Produit.Endpoints.Contains(s.Guid);
            string? attente = AttenteValide(e, s.Guid);
            var membre = new Membre { Sortie = s, Etat = EtatIndividuel(s, attente, modulePath), Attente = attente };
            if (string.IsNullOrEmpty(s.AdapterKey))
            {
                groupes.Add(new List<Membre> { membre });
            }
            else if (parCle.TryGetValue(s.AdapterKey, out List<Membre>? groupe))
            {
                groupe.Add(membre);
            }
            else
            {
                groupe = new List<Membre> { membre };
                parCle[s.AdapterKey] = groupe;
                groupes.Add(groupe);
            }
        }

        var cartes = new List<(DonneesCarte Carte, bool ParDefaut)>();
        var prototypes = new List<string>();
        bool ancienneVersion = false;
        foreach (List<Membre> groupe in groupes)
        {
            DonneesCarte carte = Carte(groupe, out bool parDefaut);
            cartes.Add((carte, parDefaut));
            ancienneVersion |= carte.Etat == EtatSortie.AncienneVersion;
            foreach (Membre m in groupe)
            {
                if (m.Sortie.Prototype)
                {
                    prototypes.Add(m.Sortie.Nom ?? m.Sortie.Guid);
                }
            }
        }

        // Ordre stable : sortie par défaut en tête, puis par nom (et clé, pour départager).
        cartes.Sort((a, b) =>
        {
            int c = b.ParDefaut.CompareTo(a.ParDefaut);
            if (c == 0) c = string.Compare(a.Carte.Nom, b.Carte.Nom, StringComparison.CurrentCultureIgnoreCase);
            if (c == 0) c = string.CompareOrdinal(a.Carte.Cle, b.Carte.Cle);
            return c;
        });
        var liste = new List<DonneesCarte>();
        var effacees = new List<DonneesCarte>();
        foreach ((DonneesCarte carte, bool _) in cartes)
        {
            liste.Add(carte);
            if (carte.Etat == EtatSortie.Effacee)
            {
                effacees.Add(carte);
            }
        }

        return new InstantaneEtat
        {
            Cartes = liste,
            AttenteRedemarrage = AttenteGlobale(e) || ancienneVersion,
            ModuleAbsent = !e.ModuleFichierPresent,
            SortiesPrototype = prototypes,
            CartesEffacees = effacees,
            DossierConserve = e.Produit.Conserve ? e.DossierConserve : null,
            SuiviActive = e.Produit.FollowEnabled,
            NiveauJournal = e.Produit.TraceLevel,
            VersionAppli = e.VersionAppli,
            VersionModule = e.Produit.ProductKeyPresent && (e.Produit.ComRegistered || modulePath != null)
                ? e.Produit.Version : null,
            CheminSecours = e.CheminSecours,
            DossierEtat = e.DossierEtat,
            DossierDonnees = e.DossierDonnees,
            CheminJournalMoteur = e.CheminJournalMoteur,
        };
    }

    /// <summary>
    /// Sortie qui donne son nom et son état à la carte : la sortie par défaut du groupe, sinon la
    /// première présente activée, sinon la première présente, sinon la première liée à OpticalVolume.
    /// </summary>
    private static Membre Principal(List<Membre> groupe)
    {
        foreach (Membre m in groupe) if (m.Sortie.ParDefaut && m.Sortie.Presente) return m;
        foreach (Membre m in groupe) if (m.Sortie.Presente && m.Installee) return m;
        foreach (Membre m in groupe) if (m.Sortie.Presente) return m;
        foreach (Membre m in groupe) if (m.Liee) return m;
        return groupe[0];
    }

    private DonneesCarte Carte(List<Membre> groupe, out bool parDefaut)
    {
        // Ordre des membres stable d'une lecture à l'autre : par nom puis GUID.
        groupe.Sort((a, b) =>
        {
            int c = string.Compare(a.Sortie.Nom, b.Sortie.Nom, StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a.Sortie.Guid, b.Sortie.Guid);
        });
        Membre principal = Principal(groupe);
        EntreeSortie p = principal.Sortie;
        parDefaut = false;
        foreach (Membre m in groupe) parDefaut |= m.Sortie.ParDefaut;

        // Couverture : sorties présentes éligibles ou activées, et combien sont activées.
        int eligibles = 0;
        int activees = 0;
        foreach (Membre m in groupe)
        {
            if (m.Sortie.Presente && (m.Eligible || m.Installee))
            {
                eligibles++;
                if (m.Installee) activees++;
            }
        }
        bool partielle = eligibles > 1 && activees > 0 && activees < eligibles;
        bool activee = principal.Installee && !partielle;

        // Cibles de l'interrupteur : /remove sur les sorties liées, /install sur les éligibles.
        var cibles = new List<string>();
        if (activee)
        {
            foreach (Membre m in groupe) if (m.Liee) cibles.Add(m.Sortie.Guid);
        }
        else
        {
            if (!principal.Eligible) cibles.Add(p.Guid);   // emplacement occupé, effacée absente…
            foreach (Membre m in groupe) if (m.Eligible) cibles.Add(m.Sortie.Guid);
        }

        var autres = new List<MembreGroupe>();
        foreach (Membre m in groupe)
        {
            if (ReferenceEquals(m, principal)) continue;
            autres.Add(new MembreGroupe
            {
                Id = m.Sortie.Guid,
                Nom = m.Sortie.Nom ?? m.Sortie.Guid,
                Precision = m.Sortie.Presente ? null : texte(m.Sortie.EtatAppareil switch
                {
                    DEVICE_STATE_UNPLUGGED => ClePrecisionDebranche,
                    DEVICE_STATE_DISABLED => ClePrecisionDesactive,
                    _ => ClePrecisionAbsent,
                }),
            });
        }

        Niveau(p, principal.Etat, out TypeNiveau type, out double db);
        string cle = string.IsNullOrEmpty(p.AdapterKey) ? p.Guid : "adaptateur:" + p.AdapterKey!.ToUpperInvariant();
        return new DonneesCarte
        {
            Cle = cle,
            Nom = p.Nom ?? p.Guid,
            Appareil = p.Appareil ?? string.Empty,
            Forme = Forme(p.FormFactor),
            Etat = principal.Etat,
            EstActivee = activee,
            PeutBasculer = !EtatGrise(principal.Etat) && cibles.Count > 0,
            DansAutresSorties = EtatGrise(principal.Etat) && principal.Etat != EtatSortie.Composite,
            IdsCibles = cibles,
            IdComplet = p.IdComplet ?? "{0.0.0.00000000}." + p.Guid,
            Occupant = principal.Etat == EtatSortie.EmplacementOccupe ? p.Occupant ?? p.Fx.FxEndpoint : null,
            AutresMembres = autres,
            MembresActives = activees,
            MembresEligibles = eligibles,
            Niveau = type,
            NiveauDb = db,
            PlafondDisponible = activee && PlafondPossible(principal.Etat),
            PlafondDb = p.PlafondDixiemes / 10.0,
        };
    }
}
