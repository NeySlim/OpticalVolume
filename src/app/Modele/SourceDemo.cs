using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace OpticalVolume.Modele;

/// <summary>
/// Source fictive (--demo, § 8.2) : une sortie par état du tableau 4.5, deux groupes d'adaptateur,
/// l'InfoBar IbAttente. Les actions attendent 1,5 s puis réussissent, sans
/// moteur, sans UAC, sans rien lire ni écrire sur le système.
/// </summary>
public sealed class SourceDemo : ISourceEtat
{
    private static readonly TimeSpan Attente = TimeSpan.FromSeconds(1.5);

    private sealed class SortieDemo
    {
        public required string Cle;
        public required string Nom;
        public required string Appareil;
        public FormeAppareil Forme;
        public EtatSortie Etat;
        public string? Occupant;
        public TypeNiveau Niveau = TypeNiveau.Masque;
        public double NiveauDb;
        public double PlafondDb;
        public MembreGroupe[] Membres = Array.Empty<MembreGroupe>();
        public int MembresActives;
        public int MembresEligibles;
        public bool Autres;
    }

    private readonly List<SortieDemo> sorties = new();
    private bool attente = true;
    private bool suivi = true;
    private int journal;

    /// <summary>Noms fictifs dans la langue de l'interface, comme Windows les afficherait.</summary>
    private static string T(string cle) => Textes.Get(cle);

    public SourceDemo()
    {
        // Sortie active, groupe de trois sorties du même adaptateur.
        sorties.Add(new SortieDemo
        {
            Cle = "{191b9fd5-2f91-459e-876f-d086ded8fe5f}", Nom = T("DemoHautParleurs"), Appareil = "Realtek USB Audio · " + T("DemoOptique"),
            Forme = FormeAppareil.HautParleurs, Etat = EtatSortie.Active, Niveau = TypeNiveau.Valeur, NiveauDb = -23.5,
            Membres = new[]
            {
                new MembreGroupe { Id = "{a1000000-0000-0000-0000-000000000001}", Nom = "S/PDIF" },
                new MembreGroupe { Id = "{a1000000-0000-0000-0000-000000000002}", Nom = T("DemoCasque"), Precision = T("PrecisionDebranche") },
            },
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000006}", Nom = T("DemoAmpli"), Appareil = "NVIDIA High Definition Audio · HDMI",
            Forme = FormeAppareil.Ecran, Etat = EtatSortie.AncienneVersion, Niveau = TypeNiveau.Valeur, NiveauDb = -18.0, PlafondDb = 6.0,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000005}", Nom = T("DemoSortieNumerique"), Appareil = "Creative Sound Blaster X4 · " + T("DemoOptique"),
            Forme = FormeAppareil.Numerique, Etat = EtatSortie.Secours, Niveau = TypeNiveau.Valeur, NiveauDb = -30.0,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000007}", Nom = T("DemoEnceintesBureau"), Appareil = "Focusrite Scarlett 2i2 · USB",
            Forme = FormeAppareil.HautParleurs, Etat = EtatSortie.Veille,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000004}", Nom = T("DemoEnceintesTv"), Appareil = "Intel Display Audio · HDMI",
            Forme = FormeAppareil.Ecran, Etat = EtatSortie.AttenteActivation,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000014}", Nom = T("DemoMoniteur"), Appareil = "Intel Display Audio · DisplayPort",
            Forme = FormeAppareil.Ecran, Etat = EtatSortie.AttenteRetrait,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000001}", Nom = T("DemoRecepteur"), Appareil = "Realtek High Definition Audio · " + T("DemoOptique"),
            Forme = FormeAppareil.Numerique, Etat = EtatSortie.Effacee,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000003}", Nom = T("DemoDac"), Appareil = "Topping D10s · USB",
            Forme = FormeAppareil.Numerique, Etat = EtatSortie.AmeliorationsDesactivees,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000008}", Nom = T("DemoCasqueJeu"), Appareil = "SteelSeries Arctis Nova · USB",
            Forme = FormeAppareil.Casque, Etat = EtatSortie.EmplacementOccupe, Occupant = "Sonic Studio Virtual Mixer",
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000002}", Nom = T("DemoBarreSon"), Appareil = "Samsung HW-Q600 · HDMI",
            Forme = FormeAppareil.HautParleurs, Etat = EtatSortie.Composite,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000010}", Nom = T("DemoHautParleursDock"), Appareil = "Dell WD19 · USB",
            Forme = FormeAppareil.HautParleurs, Etat = EtatSortie.DebrancheeActivee,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000011}", Nom = T("DemoSortieOptique"), Appareil = "Realtek High Definition Audio · " + T("DemoOptique"),
            Forme = FormeAppareil.Numerique, Etat = EtatSortie.NonInstallee,
        });
        // Groupe couvert en partie : activé sur 1 des 2 sorties de l'appareil.
        sorties.Add(new SortieDemo
        {
            Cle = "{b2000000-0000-0000-0000-000000000015}", Nom = T("DemoHautParleurs"), Appareil = "Behringer UMC204HD · USB",
            Forme = FormeAppareil.HautParleurs, Etat = EtatSortie.NonInstallee, MembresActives = 1, MembresEligibles = 2,
            Membres = new[] { new MembreGroupe { Id = "{b2000000-0000-0000-0000-000000000016}", Nom = T("DemoSortieLigne") } },
        });

        // Autres sorties : non éligibles, désactivées ou absentes.
        sorties.Add(new SortieDemo
        {
            Cle = "{c3000000-0000-0000-0000-000000000012}", Nom = T("DemoHautParleursPortable"), Appareil = "Realtek(R) Audio · " + T("DemoHautParleursInternes"),
            Forme = FormeAppareil.HautParleurs, Etat = EtatSortie.VolumeLogiciel, Autres = true,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{c3000000-0000-0000-0000-000000000013}", Nom = T("DemoCasqueBluetooth"), Appareil = "WH-1000XM4 · Bluetooth",
            Forme = FormeAppareil.Casque, Etat = EtatSortie.Debranchee, Autres = true,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{c3000000-0000-0000-0000-000000000014}", Nom = T("DemoSortieHdmi2"), Appareil = "NVIDIA High Definition Audio · HDMI",
            Forme = FormeAppareil.Ecran, Etat = EtatSortie.Desactivee, Autres = true,
        });
        sorties.Add(new SortieDemo
        {
            Cle = "{c3000000-0000-0000-0000-000000000015}", Nom = T("DemoAncienneCarte"), Appareil = "USB Audio Device · USB",
            Forme = FormeAppareil.Autre, Etat = EtatSortie.Absente, Autres = true,
        });
    }

    public string? SousTitre => Textes.Get("SousTitreDemo");

    // La démonstration ne change jamais d'elle-même.
    public event EventHandler? EtatChange
    {
        add { }
        remove { }
    }

    public Task<InstantaneEtat> LireAsync()
    {
        var cartes = new List<DonneesCarte>();
        foreach (SortieDemo s in sorties)
        {
            cartes.Add(Construire(s));
        }
        return Task.FromResult(new InstantaneEtat
        {
            Cartes = cartes,
            AttenteRedemarrage = attente,
            SuiviActive = suivi,
            NiveauJournal = journal,
            VersionAppli = VersionAppli(),
            VersionModule = VersionAppli(),
            CheminSecours = @"C:\ProgramData\OpticalVolume\Secours\Retirer-OpticalVolume.cmd",
            DossierEtat = @"C:\ProgramData\OpticalVolume\Etat",
            DossierDonnees = @"C:\ProgramData\OpticalVolume",
            CheminJournalMoteur = @"C:\ProgramData\OpticalVolume\Journal\opticalvolume.log",
        });
    }

    /// <summary>Version de l'exe (InformationalVersion, alimentée par version.txt).</summary>
    public static string VersionAppli()
    {
        var attribut = (System.Reflection.AssemblyInformationalVersionAttribute?)Attribute.GetCustomAttribute(
            typeof(SourceDemo).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
        return attribut?.InformationalVersion ?? "0.0.0";
    }

    private static bool EstActivee(EtatSortie etat) => etat is EtatSortie.AttenteActivation or EtatSortie.Secours
        or EtatSortie.Active or EtatSortie.AncienneVersion or EtatSortie.Veille or EtatSortie.DebrancheeActivee;

    private static DonneesCarte Construire(SortieDemo s)
    {
        bool activee = EstActivee(s.Etat);
        var cibles = new List<string> { s.Cle };
        foreach (MembreGroupe membre in s.Membres)
        {
            if (membre.Precision == null)
            {
                cibles.Add(membre.Id);
            }
        }
        return new DonneesCarte
        {
            Cle = s.Cle,
            Nom = s.Nom,
            Appareil = s.Appareil,
            Forme = s.Forme,
            Etat = s.Etat,
            EstActivee = activee,
            PeutBasculer = s.Etat is not (EtatSortie.Composite or EtatSortie.VolumeLogiciel or EtatSortie.Debranchee
                or EtatSortie.Desactivee or EtatSortie.Absente),
            DansAutresSorties = s.Autres,
            IdsCibles = cibles,
            IdComplet = "{0.0.0.00000000}." + s.Cle,
            Occupant = s.Occupant,
            AutresMembres = s.Membres,
            MembresActives = s.MembresActives,
            MembresEligibles = s.MembresEligibles,
            Niveau = s.Niveau,
            NiveauDb = s.NiveauDb,
            PlafondDisponible = activee && s.Etat != EtatSortie.DebrancheeActivee,
            PlafondDb = s.PlafondDb,
        };
    }

    private SortieDemo? Trouver(IReadOnlyList<string> ids)
    {
        foreach (SortieDemo s in sorties)
        {
            foreach (string id in ids)
            {
                if (string.Equals(s.Cle, id, StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
        }
        return null;
    }

    public async Task<ResultatAction> ActiverAsync(IReadOnlyList<string> ids, bool remplacer, bool redemarrerSon)
    {
        await Task.Delay(Attente);
        SortieDemo? s = Trouver(ids);
        if (s != null)
        {
            s.Occupant = null;
            s.MembresActives = s.MembresEligibles;
            if (redemarrerSon)
            {
                s.Etat = EtatSortie.Active;
                s.Niveau = TypeNiveau.Valeur;
                s.NiveauDb = -20.0 - s.PlafondDb;
            }
            else
            {
                s.Etat = EtatSortie.AttenteActivation;
                attente = true;
            }
        }
        return ResultatAction.Reussi;
    }

    public async Task<ResultatAction> DesactiverAsync(IReadOnlyList<string> ids, bool redemarrerSon)
    {
        await Task.Delay(Attente);
        SortieDemo? s = Trouver(ids);
        if (s != null)
        {
            s.MembresActives = 0;
            s.Niveau = TypeNiveau.Masque;
            s.Etat = redemarrerSon ? EtatSortie.NonInstallee : EtatSortie.AttenteRetrait;
            attente |= !redemarrerSon;
        }
        return ResultatAction.Reussi;
    }

    public async Task<ResultatAction> RedemarrerSonAsync()
    {
        await Task.Delay(Attente);
        foreach (SortieDemo s in sorties)
        {
            if (s.Etat is EtatSortie.AttenteActivation or EtatSortie.AncienneVersion)
            {
                s.Etat = EtatSortie.Active;
                s.Niveau = TypeNiveau.Valeur;
                s.NiveauDb = -20.0 - s.PlafondDb;
            }
            else if (s.Etat == EtatSortie.AttenteRetrait)
            {
                s.Etat = EtatSortie.NonInstallee;
            }
        }
        attente = false;
        return ResultatAction.Reussi;
    }

    public async Task<ResultatAction> ReglerJournalAsync(int niveau, bool redemarrerSon)
    {
        await Task.Delay(Attente);
        journal = niveau;
        attente = !redemarrerSon || attente;
        return ResultatAction.Reussi;
    }

    public async Task<ResultatAction> ReglerSuiviAsync(bool active)
    {
        await Task.Delay(Attente);
        suivi = active;
        return ResultatAction.Reussi;
    }

    public Task<ResultatAction> EcrirePlafondAsync(IReadOnlyList<string> ids, double plafondDb)
    {
        SortieDemo? s = Trouver(ids);
        if (s != null)
        {
            // Le niveau appliqué suit le plafond, comme le ferait le module.
            if (s.Niveau == TypeNiveau.Valeur)
            {
                s.NiveauDb = s.NiveauDb + s.PlafondDb - plafondDb;
            }
            s.PlafondDb = plafondDb;
        }
        return Task.FromResult(ResultatAction.Reussi);
    }

    public Task<string> RapportDiagnosticAsync()
    {
        var texte = new StringBuilder();
        texte.AppendLine(Textes.Format("DemoRapportFormat", VersionAppli()));
        texte.AppendLine(Textes.Format("AProposModuleFormat", VersionAppli()));
        texte.AppendLine(Textes.Format("RapportLigneFormat", "TraceLevel", journal));
        foreach (SortieDemo s in sorties)
        {
            texte.AppendLine(s.Cle + "  " + s.Nom + "  " + s.Etat);
        }
        return Task.FromResult(texte.ToString());
    }

    public async Task<bool> LancerDesinstallationAsync()
    {
        // Démonstration : rien n'est lancé, l'appli reste ouverte.
        await Task.Delay(Attente);
        return false;
    }
}
