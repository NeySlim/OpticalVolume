using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.AccessControl;
using Microsoft.Win32;
using OpticalVolume.Modele;

namespace OpticalVolume.Tests;

// Tests de la logique pure (DESIGN-V2 § 8.1) : une entrée par ligne du tableau 4.5,
// ComputeTargetGain porté en C# comparé aux valeurs de l'oracle du banc C++, StatusFile avec les
// clés nouvelles et inconnues, Pending antérieur au démarrage de Windows ignoré, regroupement par
// adaptateur ; plafond lu et écrit par le code de l'appli sous l'ACL que pose le moteur (clé de
// l'arbre simulé HKCU). Code de sortie : nombre d'échecs.
internal static class Program
{
    private static int verifications;
    private static int echecs;

    private const string Module = @"C:\Program Files\OpticalVolume\Module\2.0.0-1a2b3c4d\OpticalVolumeApo.dll";
    private static readonly DateTime Demarrage = new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc);

    private static int Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        Section("ComputeTargetGain (DESIGN.md § 6.1, valeurs de l'oracle du banc)");
        TestsGain();
        Section("StatusFile (clés modulePath, moduleVersion, ceilingDb, clés inconnues)");
        TestsFichierEtat();
        Section("Pending (§ 3.3.1)");
        TestsAttente();
        Section("CalculEtat : tableau 4.5, une entrée par ligne");
        TestsTableau();
        Section("CalculEtat : ligne de niveau et plafond (§ 4.5, § 11.1)");
        TestsNiveau();
        Section("CalculEtat : regroupement par adaptateur (§ 4.4)");
        TestsGroupes();
        Section("CalculEtat : InfoBars et À propos (§ 4.6, § 4.8)");
        TestsGlobaux();
        Section("Langue de l'interface (--lang, langue d'affichage de Windows)");
        TestsLangue();
        Section("Ressources : en-US et fr-FR (mêmes clés, mêmes paramètres de format)");
        TestsRessources();
        Section("Plafond : lecture et écriture par l'appli sous l'ACL réelle de Settings (§ 11.1)");
        TestsAclPlafond();

        Console.WriteLine();
        Console.WriteLine(echecs == 0
            ? "Tous les tests passent : " + verifications + " vérifications."
            : echecs + " échec(s) sur " + verifications + " vérifications.");
        return echecs;
    }

    // ------------------------------------------------------------------ outils

    private static void Section(string titre)
    {
        Console.WriteLine();
        Console.WriteLine("== " + titre);
    }

    private static void Verifier(bool condition, string libelle, string? detail = null)
    {
        verifications++;
        if (condition)
        {
            Console.WriteLine("  OK     " + libelle);
            return;
        }
        echecs++;
        Console.WriteLine("  ÉCHEC  " + libelle + (detail != null ? " — " + detail : string.Empty));
    }

    private static void Egal<T>(T attendu, T obtenu, string libelle)
    {
        Verifier(EqualityComparer<T>.Default.Equals(attendu, obtenu), libelle, "attendu " + attendu + ", obtenu " + obtenu);
    }

    /// <summary>Tolérance du banc (13.1) : 1e-6 relatif, plancher absolu 1e-9.</summary>
    private static void Proche(float attendu, float obtenu, string libelle)
    {
        bool ok = attendu == obtenu;
        if (!ok && !float.IsNaN(attendu) && !float.IsNaN(obtenu))
        {
            float d = MathF.Abs(attendu - obtenu);
            float m = MathF.Max(MathF.Abs(attendu), MathF.Abs(obtenu));
            ok = d <= 1e-6f * m || d <= 1e-9f;
        }
        Verifier(ok, libelle, "attendu " + attendu.ToString("R", CultureInfo.InvariantCulture) + ", obtenu "
            + obtenu.ToString("R", CultureInfo.InvariantCulture));
    }

    private static void ProcheDb(double attendu, double obtenu, string libelle)
    {
        Verifier(Math.Abs(attendu - obtenu) < 0.01, libelle, "attendu " + attendu + " dB, obtenu " + obtenu + " dB");
    }

    private static string Guid(int n) => "{00000000-0000-0000-0000-" + n.ToString("x12", CultureInfo.InvariantCulture) + "}";

    private static EntreeSortie Sortie(int n, string nom = "Haut-parleurs", int etat = 1, bool installee = false,
                                       bool materiel = true, string? adaptateur = null)
    {
        var s = new EntreeSortie
        {
            Guid = Guid(n),
            IdComplet = "{0.0.0.00000000}." + Guid(n),
            EtatAppareil = etat,
            Nom = nom,
            Appareil = "USB AUDIO  CODEC",
            AdapterKey = adaptateur,
            FormFactor = 1,
            Fx = new FxEtat { HasFxKey = true, FxEndpoint = installee ? RegistryNames.OurClsid : null },
        };
        if (etat == 1)
        {
            s.Volume = new VolumeLu { SupportConnu = true, Materiel = materiel, NiveauConnu = true, MasterDb = -23.5f, MaxDb = 0f, Scalaire = 0.45f };
        }
        return s;
    }

    private static StatusFile Fichier(string volumeSource = "notification2", string? modulePath = Module, string? cible = null)
    {
        string texte = "format=1\r\npid=0\r\nlocked=1\r\nvolumeSource=" + volumeSource + "\r\nupdatedUtc="
            + DateTime.UtcNow.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture) + "\r\n"
            + (modulePath != null ? "modulePath=" + modulePath + "\r\n" : string.Empty)
            + (cible != null ? "targetGainDb=" + cible + "\r\n" : string.Empty);
        return StatusFile.Parse(texte);
    }

    private static EntreeEtat Etat(params EntreeSortie[] sorties)
    {
        var e = new EntreeEtat
        {
            Produit = new EtatProduit { ProductKeyPresent = true, ModulePath = Module, Version = "2.0.0", ComRegistered = true },
            ModuleFichierPresent = true,
            DemarrageWindowsUtc = Demarrage,
            VersionAppli = "2.0.0",
            CheminSecours = @"C:\ProgramData\OpticalVolume\Secours\Retirer-OpticalVolume.cmd",
            DossierEtat = @"C:\ProgramData\OpticalVolume\Etat",
            DossierDonnees = @"C:\ProgramData\OpticalVolume",
            DossierConserve = @"C:\ProgramData\OpticalVolume\Conserve",
            CheminJournalMoteur = @"C:\ProgramData\OpticalVolume\Journal\opticalvolume.log",
        };
        e.Sorties.AddRange(sorties);
        foreach (EntreeSortie s in sorties)
        {
            if (s.Fx.Installed) e.Produit.Endpoints.Add(s.Guid);
        }
        return e;
    }

    private static InstantaneEtat Calculer(EntreeEtat e) => new CalculEtat(cle => cle).Calculer(e);

    private static DonneesCarte Seule(EntreeEtat e)
    {
        InstantaneEtat r = Calculer(e);
        Verifier(r.Cartes.Count == 1, "  (une seule carte)", r.Cartes.Count + " cartes");
        return r.Cartes[0];
    }

    // ------------------------------------------------------------------ gain

    private static void TestsGain()
    {
        float nan = float.NaN;
        Proche(1.0f, CalculNiveau.ComputeTargetGain(false, 1.0f, 0f, 0f), "100 % = 0 dB → gain 1");
        Proche(0.501187f, CalculNiveau.ComputeTargetGain(false, 0.5f, -6f, 0f), "−6 dB → 0,501187");
        Proche(0.501187f, CalculNiveau.ComputeTargetGain(false, 0.5f, 0f, 6f), "0 dB avec maximum +6 dB → 0,501187 (banc)");
        Proche(1.0f, CalculNiveau.ComputeTargetGain(false, 0.5f, 6f, 6f), "+6 dB avec maximum +6 dB → 1 (banc)");
        Proche(1.0f, CalculNiveau.ComputeTargetGain(false, 0.5f, 3f, 0f), "au-dessus de 0 dB : jamais d'amplification");
        Proche(0.0f, CalculNiveau.ComputeTargetGain(false, 0.5f, -130f, 0f), "−130 dB → silence (banc)");
        Proche(0.0f, CalculNiveau.ComputeTargetGain(false, 0.5f, -120f, 0f), "−120 dB → silence (kSilenceDb)");
        Verifier(CalculNiveau.ComputeTargetGain(false, 0.5f, -119.9f, 0f) > 0f, "−119,9 dB → gain non nul");
        Proche(0.0f, CalculNiveau.ComputeTargetGain(false, 0.5f, nan, 0f), "masterDb NaN → silence (banc)");
        Proche(0.1f, CalculNiveau.ComputeTargetGain(false, 0.5f, -20f, float.PositiveInfinity), "maxDb infini ignoré → −20 dB");
        Proche(0.0f, CalculNiveau.ComputeTargetGain(true, 1.0f, 0f, 0f), "sourdine → 0");
        Proche(0.0f, CalculNiveau.ComputeTargetGain(false, 0.004f, -10f, 0f), "scalaire 0,004 < kScalarZero → 0");
        Proche(0.0f, CalculNiveau.ComputeTargetGain(false, nan, -10f, 0f), "scalaire NaN → 0");
        Proche(MathF.Pow(10f, -63f / 20f), CalculNiveau.ComputeTargetGain(false, 0.01f, -63f, 0f), "scalaire 0,01, −63 dB (banc T-scalaire)");
        Proche(MathF.Pow(10f, -23.5f / 20f), CalculNiveau.ComputeTargetGain(false, 0.45f, -23.5f, 0f), "−23,5 dB");
        Proche(1.0f, CalculNiveau.GainPlafond(0), "plafond 0 → gain 1");
        Proche(0.501187f, CalculNiveau.GainPlafond(60), "plafond 6,0 dB → 0,501187");
        Proche(0.01f, CalculNiveau.GainPlafond(400), "plafond 40,0 dB → 0,01");
        Proche(1.0f, CalculNiveau.GainPlafond(401), "plafond hors bornes → 1 (comme le module)");
    }

    // ------------------------------------------------------------------ fichier d'état

    private static void TestsFichierEtat()
    {
        string texte = "format=1\r\npid=4242\r\nloadedUtc=2026-12-09T10:35:02Z\r\nupdatedUtc=2026-12-09T10:41:17Z\r\n"
            + "volumeSource=fallback\r\nmasterDb=-23.0\r\ntargetGainDb=-29.0\r\nceilingDb=-6.0\r\nlocked=1\r\n"
            + "modulePath=C:\\Program Files\\OpticalVolume\\Module\\2.0.0-1a2b3c4d\\OpticalVolumeApo.dll\r\n"
            + "moduleVersion=2.0.0\r\nnouvelleCle=valeur inconnue\r\nligne sans égal\r\n";
        StatusFile f = StatusFile.Parse(texte);
        Egal("fallback", f.VolumeSource, "volumeSource lu");
        Egal(true, f.Locked, "locked=1");
        Egal(4242, f.Pid, "pid lu");
        Egal("2.0.0", f.ModuleVersion, "moduleVersion lu");
        Egal("-6.0", f.Get("ceilingDb"), "ceilingDb lu");
        Egal("valeur inconnue", f.Get("nouvelleCle"), "clé inconnue conservée sans erreur");
        Egal(new DateTime(2026, 12, 9, 10, 41, 17, DateTimeKind.Utc), f.UpdatedUtc, "updatedUtc en UTC");
        Verifier(f.IsFromModule(Module.ToUpperInvariant()), "modulePath comparé sans tenir compte de la casse");
        Verifier(!f.IsFromModule(@"C:\autre\OpticalVolumeApo.dll"), "modulePath différent → autre module");
        Verifier(f.TryGetFloat("targetGainDb", out float cible) && cible == -29.0f, "targetGainDb en nombre");

        StatusFile minimal = StatusFile.Parse("format=1\nlocked=1\nupdatedUtc=2026-12-09T10:41:17Z\n");
        Verifier(minimal.ModulePath == null && minimal.ModuleVersion == null, "fichier minimal : modulePath et moduleVersion absents");
        Verifier(!minimal.IsFromModule(Module), "fichier minimal : IsFromModule faux");
        Egal("none", minimal.VolumeSource, "volumeSource absent → none");

        StatusFile frais = Fichier();
        Verifier(frais.IsActive, "verrouillé, sans pid, mis à jour à l'instant → actif");
        StatusFile ancien = StatusFile.Parse("locked=1\npid=0\nupdatedUtc=2026-12-09T00:00:00Z\n");
        Verifier(!ancien.IsActive || DateTime.UtcNow < new DateTime(2026, 12, 9, 0, 10, 0, DateTimeKind.Utc),
            "mis à jour il y a plus de 10 min → inactif");
        StatusFile deverrouille = StatusFile.Parse("locked=0\npid=0\nupdatedUtc="
            + DateTime.UtcNow.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture) + "\n");
        Verifier(!deverrouille.IsActive, "locked=0 → inactif");
        StatusFile autreProcessus = StatusFile.Parse("locked=1\npid=" + Environment.ProcessId + "\nupdatedUtc="
            + DateTime.UtcNow.ToString(RegistryNames.UtcFormat, CultureInfo.InvariantCulture) + "\n");
        Verifier(!autreProcessus.IsActive, "pid vivant mais pas audiodg → inactif");
    }

    // ------------------------------------------------------------------ Pending

    private static void TestsAttente()
    {
        EntreeAttente? a = EntreeAttente.Parse("{x}", "install;2026-12-09T10:00:00Z");
        Verifier(a != null && a.Action == "install" && a.DateUtc == new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc), "« install;date » analysé");
        Verifier(a != null && a.EstAJour(Demarrage), "postérieur au démarrage → à jour");
        EntreeAttente? vieux = EntreeAttente.Parse("{x}", "remove;2026-12-08T10:00:00Z");
        Verifier(vieux != null && !vieux.EstAJour(Demarrage), "antérieur au démarrage → ignoré");
        EntreeAttente? sansDate = EntreeAttente.Parse("Trace", "trace");
        Verifier(sansDate != null && !sansDate.EstAJour(Demarrage), "date absente ou illisible → ignoré");
        Verifier(EntreeAttente.Parse("{x}", "") == null, "valeur vide → inutilisable");
        Egal("module;2026-12-09T10:00:00Z", EntreeAttente.Format("module", new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc)), "format écrit par le moteur");

        // Une sortie en attente : état 5 seulement si l'entrée suit le démarrage de Windows.
        EntreeSortie s = Sortie(1, installee: true);
        EntreeEtat e = Etat(s);
        e.Produit.Pending.Add(EntreeAttente.Parse(s.Guid, "install;2026-12-09T09:00:00Z")!);
        Egal(EtatSortie.AttenteActivation, Seule(e).Etat, "Pending install récent → état 5 (activation)");
        Verifier(Calculer(e).AttenteRedemarrage, "Pending récent → IbAttente");
        e.Produit.Pending.Clear();
        e.Produit.Pending.Add(EntreeAttente.Parse(s.Guid, "install;2026-12-08T09:00:00Z")!);
        Egal(EtatSortie.Veille, Seule(e).Etat, "Pending antérieur au démarrage → ignoré (état 9)");
        Verifier(!Calculer(e).AttenteRedemarrage, "Pending antérieur au démarrage → pas d'IbAttente");
        e.Produit.Pending.Add(EntreeAttente.Parse(RegistryNames.PendingTrace, "trace;2026-12-09T09:30:00Z")!);
        Verifier(Calculer(e).AttenteRedemarrage, "Pending\\Trace récent → IbAttente");
    }

    // ------------------------------------------------------------------ tableau 4.5

    private static void Ligne(int numero, EtatSortie attendu, EntreeEtat e, bool activee, bool basculable, bool autres)
    {
        DonneesCarte c = Seule(e);
        Egal(attendu, c.Etat, "ligne " + numero + " : " + attendu);
        Egal(activee, c.EstActivee, "ligne " + numero + " : interrupteur " + (activee ? "Activé" : "Désactivé"));
        Egal(basculable, c.PeutBasculer, "ligne " + numero + " : interrupteur " + (basculable ? "actif" : "grisé"));
        Egal(autres, c.DansAutresSorties, "ligne " + numero + " : " + (autres ? "dans « Autres sorties »" : "dans « Sorties »"));
    }

    private static void TestsTableau()
    {
        // 1 Effacée par Windows : Endpoints\{guid} présent, CLSID absent de FxProperties.
        EntreeSortie s1 = Sortie(1);
        EntreeEtat e1 = Etat(s1);
        e1.Produit.Endpoints.Add(s1.Guid);
        Ligne(1, EtatSortie.Effacee, e1, false, true, false);
        Verifier(Calculer(e1).CartesEffacees.Count == 1, "ligne 1 : IbEfface");
        Verifier(Seule(e1).IdsCibles.Count == 1 && Seule(e1).IdsCibles[0] == s1.Guid, "ligne 1 : « Réactiver » vise la sortie");

        // 2 Clé composite.
        EntreeSortie s2 = Sortie(2);
        s2.Fx.HasCompositeEndpoint = true;
        Ligne(2, EtatSortie.Composite, Etat(s2), false, false, false);

        // 3 Améliorations désactivées.
        EntreeSortie s3 = Sortie(3);
        s3.AmeliorationsDesactivees = true;
        Ligne(3, EtatSortie.AmeliorationsDesactivees, Etat(s3), false, true, false);
        EntreeSortie s3b = Sortie(31, installee: true);
        s3b.AmeliorationsDesactivees = true;
        Ligne(3, EtatSortie.AmeliorationsDesactivees, Etat(s3b), true, true, false);

        // 4 Emplacement occupé, non installée.
        EntreeSortie s4 = Sortie(4);
        s4.Fx.FxEndpoint = "{11111111-2222-3333-4444-555555555555}";
        s4.Occupant = "Sonic Studio Virtual Mixer";
        DonneesCarte c4 = Seule(Etat(s4));
        Ligne(4, EtatSortie.EmplacementOccupe, Etat(s4), false, true, false);
        Egal("Sonic Studio Virtual Mixer", c4.Occupant, "ligne 4 : nom de l'occupant");
        Verifier(c4.IdsCibles.Count == 1, "ligne 4 : la sortie occupée est la cible (avec /replace)");

        // 5 En attente du redémarrage du son (activation puis retrait).
        EntreeSortie s5 = Sortie(5, installee: true);
        EntreeEtat e5 = Etat(s5);
        e5.Produit.Pending.Add(EntreeAttente.Parse(s5.Guid, "install;2026-12-09T09:00:00Z")!);
        Ligne(5, EtatSortie.AttenteActivation, e5, true, true, false);
        Verifier(Seule(e5).PlafondDisponible, "ligne 5 (activation) : « Niveau maximal » disponible");
        EntreeSortie s5b = Sortie(51);
        EntreeEtat e5b = Etat(s5b);
        e5b.Produit.Pending.Add(EntreeAttente.Parse(s5b.Guid, "remove;2026-12-09T09:00:00Z")!);
        Ligne(5, EtatSortie.AttenteRetrait, e5b, false, true, false);
        Verifier(!Seule(e5b).PlafondDisponible, "ligne 5 (retrait) : pas de « Niveau maximal »");

        // 6 Gain de secours.
        EntreeSortie s6 = Sortie(6, installee: true);
        s6.Fichier = Fichier("fallback");
        s6.FichierActif = true;
        Ligne(6, EtatSortie.Secours, Etat(s6), true, true, false);

        // 7 Active (modulePath = ModulePath).
        EntreeSortie s7 = Sortie(7, installee: true);
        s7.Fichier = Fichier();
        s7.FichierActif = true;
        Ligne(7, EtatSortie.Active, Etat(s7), true, true, false);
        Verifier(Seule(Etat(s7)).PlafondDisponible, "ligne 7 : « Niveau maximal » disponible");

        // 8 Ancienne version chargée (modulePath ≠ ModulePath, ou absent).
        EntreeSortie s8 = Sortie(8, installee: true);
        s8.Fichier = Fichier(modulePath: @"C:\Program Files\OpticalVolume\Module\1.9.9-deadbeef\OpticalVolumeApo.dll");
        s8.FichierActif = true;
        EntreeEtat e8 = Etat(s8);
        Ligne(8, EtatSortie.AncienneVersion, e8, true, true, false);
        Verifier(Calculer(e8).AttenteRedemarrage, "ligne 8 : IbAttente « Redémarrer le son »");
        EntreeSortie s8b = Sortie(81, installee: true);
        s8b.Fichier = Fichier(modulePath: null);
        s8b.FichierActif = true;
        Egal(EtatSortie.AncienneVersion, Seule(Etat(s8b)).Etat, "ligne 8 : fichier d'état sans modulePath");
        EntreeEtat e8c = Etat(s8b);
        e8c.Produit.ModulePath = null;
        Egal(EtatSortie.Active, Seule(e8c).Etat, "ligne 7 : clé produit sans ModulePath → pas de comparaison");

        // 9 En veille : installée, active, pas de fichier d'état frais.
        EntreeSortie s9 = Sortie(9, installee: true);
        s9.Fichier = Fichier();
        s9.FichierActif = false;
        Ligne(9, EtatSortie.Veille, Etat(s9), true, true, false);

        // 10 Débranchée (installée).
        Ligne(10, EtatSortie.DebrancheeActivee, Etat(Sortie(10, etat: 8, installee: true)), true, true, false);
        Verifier(!Seule(Etat(Sortie(10, etat: 8, installee: true))).PlafondDisponible, "ligne 10 : pas de « Niveau maximal »");

        // 11 Non installée, éligible (volume matériel, ou inconnu).
        Ligne(11, EtatSortie.NonInstallee, Etat(Sortie(11)), false, true, false);
        EntreeSortie s11b = Sortie(111);
        s11b.Volume = null;
        Ligne(11, EtatSortie.NonInstallee, Etat(s11b), false, true, false);

        // 12 Non éligible (volume logiciel).
        Ligne(12, EtatSortie.VolumeLogiciel, Etat(Sortie(12, materiel: false)), false, false, true);
        EntreeSortie s12b = Sortie(121, materiel: false);
        s12b.Fx.HasCompositeEndpoint = true;
        Egal(EtatSortie.VolumeLogiciel, Seule(Etat(s12b)).Etat, "ligne 12 : volume logiciel avant clé composite (jamais touchée)");

        // 13 Absente ou désactivée, non installée.
        Ligne(13, EtatSortie.Debranchee, Etat(Sortie(13, etat: 8)), false, false, true);
        Ligne(13, EtatSortie.Desactivee, Etat(Sortie(14, etat: 2)), false, false, true);
        Ligne(13, EtatSortie.Absente, Etat(Sortie(15, etat: 4)), false, false, true);
    }

    // ------------------------------------------------------------------ niveau

    private static void TestsNiveau()
    {
        EntreeSortie s = Sortie(1, installee: true);
        s.Fichier = Fichier();
        s.FichierActif = true;
        DonneesCarte c = Seule(Etat(s));
        Egal(TypeNiveau.Valeur, c.Niveau, "−23,5 dB : ligne « Niveau appliqué : {0} dB »");
        ProcheDb(-23.5, c.NiveauDb, "−23,5 dB appliqués");

        s.PlafondDixiemes = 60;
        c = Seule(Etat(s));
        ProcheDb(-29.5, c.NiveauDb, "plafond 6,0 dB : −29,5 dB appliqués");
        Egal(6.0, c.PlafondDb, "plafond 6,0 dB affiché");

        s.PlafondDixiemes = 0;
        s.Volume!.Muet = true;
        Egal(TypeNiveau.Sourdine, Seule(Etat(s)).Niveau, "sourdine : « silence (sourdine) »");
        s.Volume.Muet = false;
        s.Volume.Scalaire = 0.0f;
        Egal(TypeNiveau.Sourdine, Seule(Etat(s)).Niveau, "curseur à 0 % : silence");
        s.Volume.Scalaire = 1.0f;
        s.Volume.MasterDb = 0f;
        Egal(TypeNiveau.Maximum, Seule(Etat(s)).Niveau, "100 % sans plafond : « 0 dB (maximum) »");
        s.PlafondDixiemes = 100;
        c = Seule(Etat(s));
        Egal(TypeNiveau.Valeur, c.Niveau, "100 % avec plafond 10 dB : valeur");
        ProcheDb(-10.0, c.NiveauDb, "100 % avec plafond 10 dB : −10 dB");

        EntreeSortie secours = Sortie(2, installee: true);
        secours.Fichier = Fichier("fallback");
        secours.FichierActif = true;
        secours.PlafondDixiemes = 60;
        ProcheDb(-36.0, Seule(Etat(secours)).NiveauDb, "gain de secours plafonné : −36 dB");
        secours.Fichier = Fichier("fallback", cible: "-31.5");
        ProcheDb(-31.5, Seule(Etat(secours)).NiveauDb, "gain de secours : valeur publiée par le module");

        EntreeSortie sansVolume = Sortie(3, installee: true);
        sansVolume.Volume = null;
        sansVolume.Fichier = Fichier(cible: "-12.0");
        sansVolume.FichierActif = true;
        ProcheDb(-12.0, Seule(Etat(sansVolume)).NiveauDb, "volume illisible : targetGainDb du fichier d'état");
        sansVolume.Fichier = Fichier(cible: "-inf");
        Egal(TypeNiveau.Sourdine, Seule(Etat(sansVolume)).Niveau, "targetGainDb=-inf : silence");

        EntreeSortie veille = Sortie(4, installee: true);
        Egal(TypeNiveau.Masque, Seule(Etat(veille)).Niveau, "en veille : pas de ligne de niveau");
    }

    // ------------------------------------------------------------------ groupes

    private static void TestsGroupes()
    {
        const string adaptateur = "VID_08BB&PID_29C3";
        EntreeSortie hp = Sortie(1, "Haut-parleurs", installee: true, adaptateur: adaptateur);
        hp.Fichier = Fichier();
        hp.FichierActif = true;
        hp.ParDefaut = true;
        EntreeSortie spdif = Sortie(2, "S/PDIF", installee: true, adaptateur: adaptateur);
        EntreeSortie casque = Sortie(3, "Casque", etat: 8, adaptateur: adaptateur);
        EntreeSortie autre = Sortie(4, "Écran", adaptateur: "VID_1111&PID_2222");
        EntreeSortie seule = Sortie(5, "Optique");
        InstantaneEtat r = Calculer(Etat(spdif, casque, autre, hp, seule));
        Egal(3, r.Cartes.Count, "trois cartes : un groupe de 3 sorties, deux sorties isolées");
        DonneesCarte g = r.Cartes[0];
        Egal("Haut-parleurs", g.Nom, "titre du groupe = sortie par défaut, carte en tête");
        Egal(EtatSortie.Active, g.Etat, "état du groupe = état de la sortie principale");
        Egal(2, g.AutresMembres.Count, "« Comprend aussi » : deux autres sorties");
        Verifier(g.AutresMembres.Count == 2 && g.AutresMembres[0].Nom == "Casque" && g.AutresMembres[0].Precision == CalculEtat.ClePrecisionDebranche
            && g.AutresMembres[1].Nom == "S/PDIF" && g.AutresMembres[1].Precision == null, "précision « débranché » pour la sortie absente seulement");
        Verifier(g.EstActivee && g.IdsCibles.Count == 2, "groupe entièrement activé : /remove sur les deux sorties activées");
        Egal(2, g.MembresEligibles, "deux sorties présentes éligibles");
        Egal(2, g.MembresActives, "deux sorties activées");

        // Couverture partielle : interrupteur sur Désactivé, /install sur toutes les sorties éligibles.
        spdif.Fx.FxEndpoint = null;
        r = Calculer(Etat(spdif, casque, autre, hp, seule));
        g = r.Cartes[0];
        Verifier(!g.EstActivee, "couverture partielle : interrupteur sur Désactivé");
        Verifier(g.MembresActives == 1 && g.MembresEligibles == 2, "couverture partielle : 1 des 2 sorties");
        Verifier(g.IdsCibles.Count == 2 && g.IdsCibles.Contains(hp.Guid) && g.IdsCibles.Contains(spdif.Guid),
            "couverture partielle : /install {g1} {g2} en un seul appel");
        Verifier(!g.PlafondDisponible, "couverture partielle : pas de « Niveau maximal »");

        // Aucune activée : /install sur les éligibles, jamais sur la sortie absente.
        hp.Fx.FxEndpoint = null;
        hp.Fichier = null;
        g = Calculer(Etat(spdif, casque, hp)).Cartes[0];
        Verifier(!g.EstActivee && g.IdsCibles.Count == 2 && !g.IdsCibles.Contains(casque.Guid), "groupe non activé : la sortie débranchée n'est pas visée");
        Egal(EtatSortie.NonInstallee, g.Etat, "groupe non activé : état 11");

        // Sans sortie par défaut dans le groupe : la première sortie présente activée.
        hp.ParDefaut = false;
        spdif.Fx.FxEndpoint = RegistryNames.OurClsid;
        g = Calculer(Etat(hp, spdif, casque)).Cartes[0];
        Egal("S/PDIF", g.Nom, "sans sortie par défaut : la première sortie présente activée");

        // Groupe entièrement absent et jamais touché : rangé dans « Autres sorties ».
        DonneesCarte absent = Seule(Etat(Sortie(11, "A", etat: 4, adaptateur: "VID_2222&PID_3333"),
                                         Sortie(12, "B", etat: 4, adaptateur: "VID_2222&PID_3333")));
        Verifier(absent.DansAutresSorties && !absent.PeutBasculer, "groupe absent : « Autres sorties », interrupteur grisé");

        // Clé stable : la carte d'un groupe garde sa clé quand la sortie principale change.
        string cle1 = Calculer(Etat(hp, spdif)).Cartes[0].Cle;
        hp.ParDefaut = true;
        string cle2 = Calculer(Etat(hp, spdif)).Cartes[0].Cle;
        Egal(cle1, cle2, "clé de carte stable d'une lecture à l'autre");
    }

    // ------------------------------------------------------------------ InfoBars et À propos

    private static void TestsGlobaux()
    {
        EntreeEtat e = Etat(Sortie(1));
        InstantaneEtat r = Calculer(e);
        Verifier(!r.ModuleAbsent && !r.AttenteRedemarrage && r.DossierConserve == null,
            "état nominal : aucune InfoBar");
        Egal("2.0.0", r.VersionModule, "À propos : version du module enregistré");
        Verifier(r.SuiviActive && r.NiveauJournal == 0, "réglages par défaut : suivi activé, journal désactivé");

        e.ModuleFichierPresent = false;
        Verifier(Calculer(e).ModuleAbsent, "fichier du module introuvable → IbModuleAbsent");
        e.Produit.Conserve = true;
        Egal(@"C:\ProgramData\OpticalVolume\Conserve", Calculer(e).DossierConserve, "Conserve=1 → IbConserve");
        e.Produit.FollowEnabled = false;
        e.Produit.TraceLevel = 2;
        r = Calculer(e);
        Verifier(!r.SuiviActive && r.NiveauJournal == 2, "FollowEnabled=0 et TraceLevel=2 repris");

        e.Produit = new EtatProduit();
        Verifier(Calculer(e).VersionModule == null, "clé produit absente : « Module audio : non enregistré »");
    }

    // ------------------------------------------------------------------ langue

    private static void TestsLangue()
    {
        foreach (string nom in new[] { "fr-FR", "fr-CA", "fr-BE", "fr-CH", "fr", "FR-fr" })
        {
            Egal(Langue.Francais, Langue.Choisir(null, nom), "Windows en " + nom + " → français");
        }
        foreach (string nom in new[] { "en-US", "en-GB", "de-DE", "es-ES", "fy-NL", "fur-IT", "", "frx" })
        {
            Egal(Langue.Anglais, Langue.Choisir(null, nom), "Windows en « " + nom + " » → anglais");
        }
        Egal(Langue.Anglais, Langue.Choisir(null, null), "langue inconnue → anglais");
        Egal(Langue.Anglais, Langue.Choisir("en", "fr-FR"), "--lang en sur un Windows français → anglais");
        Egal(Langue.Francais, Langue.Choisir("fr", "en-US"), "--lang fr sur un Windows anglais → français");
        Egal("−6,0", Db(-6.0, Langue.Francais), "nombres en français : « −6,0 »");
        Egal("−6.0", Db(-6.0, Langue.Anglais), "nombres en anglais : « −6.0 »");
        Egal("23,5", Db(23.5, Langue.Francais), "virgule décimale en français");
        Egal("23.5", Db(23.5, Langue.Anglais), "point décimal en anglais");
    }

    /// <summary>Même mise en forme que Textes.Decibels (N1 et vrai signe moins) dans une culture donnée.</summary>
    private static string Db(double db, string langue)
    {
        double arrondi = Math.Round(db, 1, MidpointRounding.AwayFromZero);
        string absolu = Math.Abs(arrondi).ToString("N1", CultureInfo.GetCultureInfo(langue));
        return arrondi < 0 ? "−" + absolu : absolu;
    }

    // ------------------------------------------------------------------ ressources

    private static void TestsRessources()
    {
        string? dossier = DossierChaines();
        Verifier(dossier != null, "src\\app\\Strings trouvé depuis " + AppContext.BaseDirectory);
        if (dossier == null)
        {
            return;
        }
        var langues = System.IO.Directory.GetDirectories(dossier).Select(System.IO.Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Verifier(langues.SequenceEqual(new[] { "en-US", "fr-FR" }), "deux langues : en-US et fr-FR", string.Join(", ", langues));
        Dictionary<string, string>? en = LireResw(System.IO.Path.Combine(dossier, "en-US", "Resources.resw"));
        Dictionary<string, string>? fr = LireResw(System.IO.Path.Combine(dossier, "fr-FR", "Resources.resw"));
        if (en == null || fr == null)
        {
            return;
        }
        var manquantesEn = fr.Keys.Except(en.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var manquantesFr = en.Keys.Except(fr.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Verifier(manquantesEn.Count == 0, "toutes les clés fr-FR existent en en-US (" + fr.Count + " clés)", string.Join(", ", manquantesEn));
        Verifier(manquantesFr.Count == 0, "toutes les clés en-US existent en fr-FR (" + en.Count + " clés)", string.Join(", ", manquantesFr));

        var parametres = new List<string>();
        var vides = new List<string>();
        foreach (string cle in en.Keys.Intersect(fr.Keys))
        {
            if (Parametres(en[cle]) != Parametres(fr[cle]))
            {
                parametres.Add(cle + " (en " + Parametres(en[cle]) + ", fr " + Parametres(fr[cle]) + ")");
            }
            if (en[cle].Trim().Length == 0 || fr[cle].Trim().Length == 0)
            {
                vides.Add(cle);
            }
        }
        Verifier(parametres.Count == 0, "mêmes paramètres {0}, {1}… dans les deux langues", string.Join(" ; ", parametres));
        Verifier(vides.Count == 0, "aucune valeur vide", string.Join(", ", vides));
        Verifier(en.Keys.All(k => k.EndsWith("Format", StringComparison.Ordinal) == (Parametres(en[k]).Length > 0)
                                  || k.Contains('.')),
            "une clé de code a des paramètres si et seulement si son nom finit par « Format »",
            string.Join(", ", en.Keys.Where(k => !k.Contains('.') && k.EndsWith("Format", StringComparison.Ordinal) != (Parametres(en[k]).Length > 0))));

        // Format sans exception avec autant d'arguments que de paramètres (accolades équilibrées).
        var invalides = new List<string>();
        foreach (var (langue, table) in new[] { ("en-US", en), ("fr-FR", fr) })
        {
            foreach (KeyValuePair<string, string> paire in table)
            {
                if (!paire.Key.EndsWith("Format", StringComparison.Ordinal))
                {
                    continue;
                }
                try
                {
                    string.Format(CultureInfo.InvariantCulture, paire.Value, new object[] { "a", "b", "c", "d", "e" });
                }
                catch (FormatException)
                {
                    invalides.Add(langue + "/" + paire.Key);
                }
            }
        }
        Verifier(invalides.Count == 0, "chaque *Format se met en forme sans erreur", string.Join(", ", invalides));

        // L'anglais ne contient aucun caractère propre au français (oubli de traduction).
        var accents = en.Where(p => p.Value.IndexOfAny("àâçéèêëîïôûùüÿœÀÂÇÉÈÊËÎÏÔÛÙÜ«»".ToCharArray()) >= 0).Select(p => p.Key).ToList();
        Verifier(accents.Count == 0, "en-US : aucun accent ni guillemet français", string.Join(", ", accents));
    }

    /// <summary>Paramètres de format d'une chaîne, triés et dédoublonnés : « {0}{1} ».</summary>
    private static string Parametres(string valeur)
    {
        var numeros = System.Text.RegularExpressions.Regex.Matches(valeur, @"\{(\d+)(?:[,:][^}]*)?\}")
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().OrderBy(n => n);
        return string.Concat(numeros.Select(n => "{" + n + "}"));
    }

    /// <summary>Clé → valeur des éléments data d'un .resw, ou null s'il est illisible (vérification en échec).</summary>
    private static Dictionary<string, string>? LireResw(string chemin)
    {
        try
        {
            var doc = System.Xml.Linq.XDocument.Load(chemin);
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            var doublons = new List<string>();
            foreach (System.Xml.Linq.XElement data in doc.Root!.Elements("data"))
            {
                string cle = (string?)data.Attribute("name") ?? string.Empty;
                if (!table.TryAdd(cle, (string?)data.Element("value") ?? string.Empty))
                {
                    doublons.Add(cle);
                }
            }
            Verifier(doublons.Count == 0, chemin.Substring(chemin.Length - "xx-XX\\Resources.resw".Length) + " : XML valide, aucune clé en double",
                string.Join(", ", doublons));
            return table;
        }
        catch (Exception ex)
        {
            Verifier(false, chemin + " lisible", ex.Message);
            return null;
        }
    }

    /// <summary>src\app\Strings, retrouvé en remontant depuis le dossier de l'exe (build\bin\logique\…).</summary>
    private static string? DossierChaines()
    {
        var dossier = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dossier != null)
        {
            string candidat = System.IO.Path.Combine(dossier.FullName, "src", "app", "Strings");
            if (System.IO.Directory.Exists(candidat))
            {
                return candidat;
            }
            dossier = dossier.Parent;
        }
        return null;
    }

    // ------------------------------------------------------------------ ACL du plafond

    /// <summary>
    /// § 11.1 : les ACL que pose le moteur (Acl.SettingsParentKeySecurity et SettingsKeySecurity,
    /// compilées depuis src\moteur\AclRegistre.cs) sont réellement posées sur Settings et
    /// Settings\{guid} de l'arbre simulé, puis l'appli y lit et y écrit le plafond avec son propre
    /// code. Seule la DACL est posée : sans élévation, Administrateurs ne peut pas devenir
    /// propriétaire ; l'utilisateur reste propriétaire, ce qui permet de tout remettre à la fin.
    /// </summary>
    private static void TestsAclPlafond()
    {
        const string guid = "{0000aceb-0000-0000-0000-000000000011}";
        var chemins = new OvChemins(System.IO.Path.GetTempPath());
        string parent = OvChemins.SimPath(RegistryNames.SettingsKey);
        string cle = OvChemins.SimPath(OvChemins.SettingsPath(guid));
        using RegistryKey hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        // Restes d'un essai interrompu : droits hérités remis, clé supprimée.
        RemettreHeritage(hkcu, parent);
        Retirer(hkcu, cle);
        // Plus haute clé du chemin absente avant le test : supprimée à la fin, rien ne reste.
        string creee = cle;
        string[] parties = cle.Split('\\');
        for (int i = 1; i <= parties.Length; i++)
        {
            string c = string.Join("\\", parties, 0, i);
            using RegistryKey? k = hkcu.OpenSubKey(c);
            if (k == null)
            {
                creee = c;
                break;
            }
        }
        try
        {
            using (RegistryKey k = hkcu.CreateSubKey(cle))
            {
                k.SetValue(RegistryNames.CeilingValue, 60, RegistryValueKind.DWord);
            }
            PoserDacl(hkcu, parent, Acl.SettingsParentKeySecurity());
            PoserDacl(hkcu, cle, Acl.SettingsKeySecurity());

            // Lectures, écritures et refus vérifiés comme un utilisateur standard, même si le test
            // tourne élevé (runner de l'intégration continue) : voir UtilisateurStandard.
            if (UtilisateurStandard.ProcessusEleve())
                Console.WriteLine("  (processus élevé : accès vérifiés sous un jeton restreint, Administrateurs en refus seul)");
            UtilisateurStandard.Executer(() =>
            {
                Egal(60, EtatProduit.LirePlafondDixiemes(chemins, guid), "appli : plafond lu (6,0 dB)");
                Egal(0, EcriturePlafond.Ecrire(chemins, guid, 0), "appli : plafond retiré (écriture de 0, ERROR_SUCCESS)");
                Egal(0, EtatProduit.LirePlafondDixiemes(chemins, guid), "appli : relu « Aucune limite »");
                Egal(0, EcriturePlafond.Ecrire(chemins, guid, 125), "appli : plafond 12,5 dB écrit");
                Egal(125, EtatProduit.LirePlafondDixiemes(chemins, guid), "appli : relu 12,5 dB");
                using (RegistryKey? p = chemins.OpenRead(RegistryNames.SettingsKey))
                {
                    Verifier(p != null && p.GetSubKeyNames().Contains(guid, StringComparer.OrdinalIgnoreCase),
                        "Settings lisible par les Utilisateurs (sous-clés énumérées)");
                }
                Verifier(Refuse(hkcu, cle, RegistryRights.CreateSubKey), "Settings\\{guid} : création de sous-clé refusée");
                Verifier(Refuse(hkcu, cle, RegistryRights.CreateLink), "Settings\\{guid} : création de lien refusée");
                Verifier(Refuse(hkcu, cle, RegistryRights.Delete), "Settings\\{guid} : suppression refusée");
                Verifier(Refuse(hkcu, parent, RegistryRights.SetValue), "Settings : écriture refusée");
            });

            // ACL de la 2.0.0 (avant que /register ne la remette) : l'appli lit quand même, car
            // elle n'ouvre plus qu'avec KEY_QUERY_VALUE.
            var ancienne = new RegistrySecurity();
            ancienne.SetAccessRuleProtection(true, false);
            ancienne.AddAccessRule(new RegistryAccessRule(new System.Security.Principal.SecurityIdentifier(RegistryNames.SidUsers),
                RegistryRights.QueryValues | RegistryRights.SetValue | RegistryRights.Notify | RegistryRights.ReadPermissions,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            PoserDacl(hkcu, cle, ancienne);
            UtilisateurStandard.Executer(() =>
            {
                Egal(125, EtatProduit.LirePlafondDixiemes(chemins, guid), "ACL de la 2.0.0 : plafond lu quand même");
                Egal(0, EcriturePlafond.Ecrire(chemins, guid, 60), "ACL de la 2.0.0 : plafond écrit");
            });
        }
        catch (Exception ex)
        {
            Verifier(false, "ACL posées sur l'arbre simulé", ex.GetType().Name + " : " + ex.Message);
        }
        finally
        {
            RemettreHeritage(hkcu, parent);
            Retirer(hkcu, cle);
            hkcu.DeleteSubKeyTree(creee, false);
        }
    }

    /// <summary>Pose la DACL de <paramref name="sec"/> (protection comprise), sans le propriétaire.</summary>
    private static void PoserDacl(RegistryKey hkcu, string chemin, RegistrySecurity sec)
    {
        var dacl = new RegistrySecurity();
        dacl.SetSecurityDescriptorSddlForm(sec.GetSecurityDescriptorSddlForm(AccessControlSections.Access), AccessControlSections.Access);
        using RegistryKey k = hkcu.OpenSubKey(chemin, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions)
            ?? throw new InvalidOperationException("clé absente : " + chemin);
        k.SetAccessControl(dacl);
    }

    /// <summary>DACL vide et non protégée : la clé reprend les droits hérités (le propriétaire garde WRITE_DAC).</summary>
    private static void RemettreHeritage(RegistryKey hkcu, string chemin)
    {
        var herite = new RegistrySecurity();
        herite.SetAccessRuleProtection(false, false);
        using RegistryKey? k = hkcu.OpenSubKey(chemin, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions);
        k?.SetAccessControl(herite);
    }

    private static void Retirer(RegistryKey hkcu, string chemin)
    {
        RemettreHeritage(hkcu, chemin);
        hkcu.DeleteSubKeyTree(chemin, false);
    }

    private static bool Refuse(RegistryKey hkcu, string chemin, RegistryRights droits)
    {
        try
        {
            using RegistryKey? k = hkcu.OpenSubKey(chemin, RegistryKeyPermissionCheck.ReadWriteSubTree, droits);
            return false;
        }
        catch (System.Security.SecurityException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }
}
