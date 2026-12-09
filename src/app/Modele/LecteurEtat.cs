using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using OpticalVolume.Services;

namespace OpticalVolume.Modele;

/// <summary>
/// Lecture de l'état sans élévation (§ 3.4) : Core Audio, registre MMDevices, clé produit,
/// fichiers d'état. Ne fait que lire, sauf en simulation, où OvChemins copie au besoin les
/// FxProperties réelles (assainies) dans l'arbre simulé de HKCU (§ 11.3).
/// Appelé uniquement sur le <see cref="FilCom"/>.
/// </summary>
internal sealed class LecteurEtat
{
    /// <summary>PKEY_AudioEndpoint_FormFactor.</summary>
    private const string ProprieteFormFactor = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},0";

    private readonly OvChemins chemins;
    private readonly CoreAudio coreAudio;
    /// <summary>Sorties dont le volume est suivi par rappel (activées et présentes à la dernière lecture).</summary>
    private readonly HashSet<string> suivies = new(StringComparer.OrdinalIgnoreCase);

    public LecteurEtat(OvChemins chemins, CoreAudio coreAudio)
    {
        this.chemins = chemins;
        this.coreAudio = coreAudio;
    }

    /// <summary>Message de la dernière erreur Core Audio (rapport de diagnostic), ou null.</summary>
    public string? ErreurCoreAudio { get; private set; }

    public EntreeEtat Lire(string versionAppli)
    {
        var e = new EntreeEtat
        {
            Produit = EtatProduit.Lire(chemins),
            DemarrageWindowsUtc = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64),
            VersionAppli = versionAppli,
            CheminSecours = Path.Combine(chemins.RescueDataDir, RegistryNames.RescueCmd),
            DossierEtat = chemins.StatusDir,
            DossierDonnees = chemins.ProgramDataDir,
            DossierConserve = chemins.ConserveDir,
            CheminJournalMoteur = chemins.JournalPath,
        };
        string? module = !string.IsNullOrEmpty(e.Produit.ModulePath) ? e.Produit.ModulePath : e.Produit.InprocServerPath;
        e.ModuleFichierPresent = !string.IsNullOrEmpty(module) && File.Exists(Environment.ExpandEnvironmentVariables(module));

        // 1. Core Audio : toutes les sorties de rendu, volume des actives, sortie par défaut.
        var vues = new List<(string Guid, string? Id, int Etat, SortieCoreAudio? Audio)>();
        var dejaVues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? defaut = null;
        bool coreAudioOk = false;
        try
        {
            foreach (SortieCoreAudio a in coreAudio.Enumerer(suivies))
            {
                string? guid = FxEmplacements.GuidOfId(a.Id);
                if (guid == null || !FxEmplacements.IsValidGuid(guid) || !dejaVues.Add(guid))
                {
                    continue;
                }
                vues.Add((guid, a.Id, (int)a.Etat, a));
            }
            defaut = FxEmplacements.GuidOfId(coreAudio.IdParDefaut());
            coreAudioOk = true;
            ErreurCoreAudio = null;
        }
        catch (Exception ex)
        {
            ErreurCoreAudio = ex.Message;
        }

        // 2. Sorties du registre que Core Audio ne liste pas : sorties fictives de la simulation,
        //    ou toutes si Core Audio a échoué (état lu dans le registre).
        foreach (string guid in chemins.RenderGuids())
        {
            if (dejaVues.Contains(guid) || (coreAudioOk && !chemins.IsSimulationOnlyEndpoint(guid)))
            {
                continue;
            }
            dejaVues.Add(guid);
            int etat = chemins.ReadDeviceStateFromRegistry(guid);
            vues.Add((guid, null, etat < 0 ? 0 : etat, null));
        }

        // 3. Registre MMDevices, clé produit et fichiers d'état, sortie par sortie.
        HashSet<string> prototypes = SortiesPrototype();
        var aSuivre = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string guid, string? id, int etat, SortieCoreAudio? audio) in vues)
        {
            var s = new EntreeSortie
            {
                Guid = guid,
                IdComplet = id,
                EtatAppareil = etat,
                ParDefaut = string.Equals(guid, defaut, StringComparison.OrdinalIgnoreCase),
                Prototype = prototypes.Contains(guid),
            };
            try
            {
                SortieNoms noms = FxEmplacements.LireNoms(chemins, guid);
                s.Nom = noms.Name;
                s.Appareil = noms.DeviceDesc;
                s.AdapterKey = noms.AdapterKey;
                s.AmeliorationsDesactivees = noms.EnhancementsDisabled;
                s.FormFactor = LireFormFactor(guid);
                s.Fx = FxEmplacements.Lire(chemins, guid);
                if (s.Fx.Occupied)
                {
                    s.Occupant = FxEmplacements.ApoName(chemins, s.Fx.FxEndpoint);
                }
            }
            catch (Exception)
            {
                // Clé illisible : la sortie reste affichée avec ce qui a pu être lu.
            }
            s.PlafondDixiemes = EtatProduit.LirePlafondDixiemes(chemins, guid);
            if (s.Fx.Installed || e.Produit.Endpoints.Contains(guid))
            {
                s.Fichier = StatusFile.Read(chemins, guid);
                s.FichierActif = s.Fichier != null && s.Fichier.IsActive;
            }
            if (audio != null && audio.Etat == CoreAudio.DEVICE_STATE_ACTIVE)
            {
                s.Volume = new VolumeLu
                {
                    SupportConnu = audio.SupportConnu,
                    Materiel = audio.Materiel,
                    NiveauConnu = audio.NiveauConnu,
                    MasterDb = audio.MasterDb,
                    MaxDb = audio.MaxDb,
                    Scalaire = audio.Scalaire,
                    Muet = audio.Muet,
                };
            }
            if (s.Fx.Installed && s.Presente)
            {
                aSuivre.Add(guid);
            }
            e.Sorties.Add(s);
        }

        // Rappels de volume pour les sorties activées : pris en compte à la prochaine énumération,
        // donc tout de suite si l'ensemble a changé (une seconde énumération, rare).
        if (coreAudioOk && !aSuivre.SetEquals(suivies))
        {
            suivies.Clear();
            suivies.UnionWith(aSuivre);
            try
            {
                coreAudio.Enumerer(suivies);
            }
            catch (Exception ex)
            {
                ErreurCoreAudio = ex.Message;
            }
        }
        return e;
    }

    private int LireFormFactor(string guid)
    {
        using RegistryKey? k = chemins.OpenPropertiesRead(guid);
        object? v = k?.GetValue(ProprieteFormFactor);
        if (v is int n)
        {
            return n;
        }
        // PROPVARIANT sérialisé : type sur 2 octets, 6 octets de remplissage, puis la donnée.
        if (v is byte[] b && b.Length >= 12)
        {
            return BitConverter.ToInt32(b, 8);
        }
        return -1;
    }

    /// <summary>
    /// Ancien prototype (DESIGN.md § 4.4) : sorties qui ont une clé
    /// HKLM\SOFTWARE\EqualizerAPO\Child APOs\{guid} (toujours lue dans le vrai HKLM).
    /// </summary>
    private static HashSet<string> SortiesPrototype()
    {
        var resultat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using RegistryKey? enfants = OvChemins.OpenRealRead(RegistryNames.EqualizerApoChildKey);
            if (enfants == null)
            {
                return resultat;
            }
            foreach (string nom in enfants.GetSubKeyNames())
            {
                string? guid = FxEmplacements.GuidOfId(nom);
                if (guid != null && FxEmplacements.IsValidGuid(guid))
                {
                    resultat.Add(guid);
                }
            }
        }
        catch (Exception)
        {
        }
        return resultat;
    }

    /// <summary>VolumeOptique.exe tourne (rapport de diagnostic).</summary>
    public static bool PrototypeEnCours()
    {
        Process[] processus = Process.GetProcessesByName(RegistryNames.PrototypeProcessName);
        foreach (Process p in processus)
        {
            p.Dispose();
        }
        return processus.Length > 0;
    }
}
