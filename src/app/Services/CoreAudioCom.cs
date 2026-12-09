using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using System.Threading.Tasks;

namespace OpticalVolume.Services;

// Core Audio par COM généré par les sources (DESIGN-V2 § 6.2) : Native AOT n'a pas de COM
// intégré ([ComImport] indisponible). Ordre des méthodes = ordre des vtables de mmdeviceapi.h et
// endpointvolume.h (SDK 10.0.26100.0), comme src/moteur/CoreAudio.cs. Les BOOL sont des int.

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
internal partial interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection? devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    [PreserveSig] int GetDevice(string id, out IMMDevice? device);
    [PreserveSig] int RegisterEndpointNotificationCallback(nint client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(nint client);
}

[GeneratedComInterface]
[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
internal partial interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice? device);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
internal partial interface IMMDevice
{
    [PreserveSig] int Activate(in Guid iid, uint clsCtx, nint activationParams, out nint instance);
    [PreserveSig] int OpenPropertyStore(uint access, out nint store);
    [PreserveSig] int GetId(out string? id);
    [PreserveSig] int GetState(out uint state);
}

[GeneratedComInterface]
[Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
internal partial interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(nint notify);
    [PreserveSig] int UnregisterControlChangeNotify(nint notify);
    [PreserveSig] int GetChannelCount(out uint count);
    [PreserveSig] int SetMasterVolumeLevel(float levelDb, in Guid context);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, in Guid context);
    [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, in Guid context);
    [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, in Guid context);
    [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
    [PreserveSig] int SetMute(int mute, in Guid context);
    [PreserveSig] int GetMute(out int mute);
    [PreserveSig] int GetVolumeStepInfo(out uint step, out uint stepCount);
    [PreserveSig] int VolumeStepUp(in Guid context);
    [PreserveSig] int VolumeStepDown(in Guid context);
    [PreserveSig] int QueryHardwareSupport(out uint hardwareSupportMask);
    [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
}

[GeneratedComInterface]
[Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
internal partial interface IAudioEndpointVolumeCallback
{
    // AUDIO_VOLUME_NOTIFICATION_DATA n'est pas décodé : le rappel ne sert qu'à déclencher une relecture (§ 4.5).
    [PreserveSig] int OnNotify(nint notify);
}

/// <summary>PROPERTYKEY (passé par valeur à OnPropertyValueChanged).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ClePropriete
{
    public Guid Format;
    public uint Id;
}

[GeneratedComInterface]
[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
internal partial interface IMMNotificationClient
{
    // Identifiants reçus en LPCWSTR : non lus (nint), chaque signal provoque une relecture complète.
    [PreserveSig] int OnDeviceStateChanged(nint deviceId, uint newState);
    [PreserveSig] int OnDeviceAdded(nint deviceId);
    [PreserveSig] int OnDeviceRemoved(nint deviceId);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, nint defaultDeviceId);
    [PreserveSig] int OnPropertyValueChanged(nint deviceId, ClePropriete key);
}

/// <summary>Rappel de volume d'une sortie : signale un changement, sans rien décoder.</summary>
[GeneratedComClass]
internal sealed partial class RappelVolume : IAudioEndpointVolumeCallback
{
    private readonly Action signal;

    public RappelVolume(Action signal)
    {
        this.signal = signal;
    }

    public int OnNotify(nint notify)
    {
        signal();
        return 0;
    }
}

/// <summary>Rappel d'ajout, de retrait, d'état et de sortie par défaut.</summary>
[GeneratedComClass]
internal sealed partial class RappelSorties : IMMNotificationClient
{
    private readonly Action signal;

    public RappelSorties(Action signal)
    {
        this.signal = signal;
    }

    public int OnDeviceStateChanged(nint deviceId, uint newState)
    {
        signal();
        return 0;
    }

    public int OnDeviceAdded(nint deviceId)
    {
        signal();
        return 0;
    }

    public int OnDeviceRemoved(nint deviceId)
    {
        signal();
        return 0;
    }

    public int OnDefaultDeviceChanged(int flow, int role, nint defaultDeviceId)
    {
        // Sorties de rendu seulement (eRender = 0).
        if (flow == 0)
        {
            signal();
        }
        return 0;
    }

    // Les propriétés changent souvent (et pas seulement les nôtres) : ignorées.
    public int OnPropertyValueChanged(nint deviceId, ClePropriete key) => 0;
}

/// <summary>Une sortie vue par Core Audio, avec son volume lu au moment de l'énumération.</summary>
internal sealed class SortieCoreAudio
{
    public required string Id { get; init; }
    public uint Etat { get; init; }
    /// <summary>QueryHardwareSupport a répondu.</summary>
    public bool SupportConnu { get; set; }
    /// <summary>Bit ENDPOINT_HARDWARE_SUPPORT_VOLUME.</summary>
    public bool Materiel { get; set; }
    public bool NiveauConnu { get; set; }
    public float MinDb { get; set; }
    public float MaxDb { get; set; }
    public float MasterDb { get; set; }
    public float Scalaire { get; set; }
    public bool Muet { get; set; }
}

/// <summary>
/// Fil MTA dédié à Core Audio : énumération, lecture du volume, inscription des rappels.
/// Tous les objets COM sont créés et utilisés sur ce seul fil ; les rappels arrivent sur des
/// fils MTA du système et ne font que signaler.
/// </summary>
internal sealed class FilCom : IDisposable
{
    private readonly BlockingCollection<Action> travaux = new();
    private readonly Thread fil;

    public FilCom()
    {
        fil = new Thread(Boucle) { IsBackground = true, Name = "OpticalVolume.CoreAudio" };
        fil.SetApartmentState(ApartmentState.MTA);
        fil.Start();
    }

    private void Boucle()
    {
        // COINIT_MULTITHREADED ; S_FALSE ou RPC_E_CHANGED_MODE sont sans conséquence ici.
        Natif.CoInitializeEx(0, 0);
        foreach (Action travail in travaux.GetConsumingEnumerable())
        {
            travail();
        }
    }

    public Task<T> ExecuterAsync<T>(Func<T> travail)
    {
        var fin = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        travaux.Add(() =>
        {
            try
            {
                fin.SetResult(travail());
            }
            catch (Exception ex)
            {
                fin.SetException(ex);
            }
        });
        return fin.Task;
    }

    public void Dispose()
    {
        travaux.CompleteAdding();
    }
}

/// <summary>Accès à Core Audio. Toutes les méthodes doivent être appelées sur le <see cref="FilCom"/>.</summary>
internal sealed class CoreAudio
{
    public const uint DEVICE_STATE_ACTIVE = 0x1;
    public const uint DEVICE_STATEMASK_ALL = 0xF;
    private const int eRender = 0;
    private const int eConsole = 0;
    private const uint CLSCTX_ALL = 0x17;
    private const uint ENDPOINT_HARDWARE_SUPPORT_VOLUME = 0x1;

    private static readonly Guid ClsidEnumerateur = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidEnumerateur = typeof(IMMDeviceEnumerator).GUID;
    private static readonly Guid IidVolume = typeof(IAudioEndpointVolume).GUID;
    private static readonly Guid IidRappelVolume = typeof(IAudioEndpointVolumeCallback).GUID;
    private static readonly Guid IidRappelSorties = typeof(IMMNotificationClient).GUID;

    private static readonly StrategyBasedComWrappers Com = new();

    private sealed class Abonnement
    {
        public required IAudioEndpointVolume Volume;
        public nint Rappel;
    }

    private readonly Action signalVolume;
    private readonly Action signalSorties;
    private IMMDeviceEnumerator? enumerateur;
    private nint rappelSorties;
    private RappelSorties? objetRappelSorties;
    private readonly Dictionary<string, Abonnement> abonnements = new(StringComparer.OrdinalIgnoreCase);

    public CoreAudio(Action signalVolume, Action signalSorties)
    {
        this.signalVolume = signalVolume;
        this.signalSorties = signalSorties;
    }

    private IMMDeviceEnumerator Enumerateur()
    {
        if (enumerateur != null)
        {
            return enumerateur;
        }
        int hr = Natif.CoCreateInstance(ClsidEnumerateur, 0, CLSCTX_ALL, IidEnumerateur, out nint pointeur);
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            enumerateur = (IMMDeviceEnumerator)Com.GetOrCreateObjectForComInstance(pointeur, CreateObjectFlags.None);
        }
        finally
        {
            Marshal.Release(pointeur);
        }

        // Rappel d'ajout, de retrait et de sortie par défaut (§ 3.4), inscrit une seule fois.
        objetRappelSorties = new RappelSorties(signalSorties);
        rappelSorties = PointeurInterface(objetRappelSorties, IidRappelSorties);
        if (enumerateur.RegisterEndpointNotificationCallback(rappelSorties) != 0)
        {
            Marshal.Release(rappelSorties);
            rappelSorties = 0;
        }
        return enumerateur;
    }

    private static nint PointeurInterface(object objet, Guid iid)
    {
        nint inconnu = Com.GetOrCreateComInterfaceForObject(objet, CreateComInterfaceFlags.None);
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(inconnu, iid, out nint interfaceCom));
            return interfaceCom;
        }
        finally
        {
            Marshal.Release(inconnu);
        }
    }

    private static void Liberer(object? objet)
    {
        if (objet is ComObject com)
        {
            com.FinalRelease();
        }
    }

    /// <summary>Identifiant complet de la sortie par défaut (rôle Console), ou null.</summary>
    public string? IdParDefaut()
    {
        if (Enumerateur().GetDefaultAudioEndpoint(eRender, eConsole, out IMMDevice? sortie) != 0 || sortie == null)
        {
            return null;
        }
        try
        {
            return sortie.GetId(out string? id) == 0 ? id : null;
        }
        finally
        {
            Liberer(sortie);
        }
    }

    /// <summary>
    /// Toutes les sorties de rendu (tous états). Le volume est lu pour les sorties actives, et un
    /// rappel de volume est inscrit pour celles de <paramref name="aSuivre"/> (GUID), retiré des autres.
    /// </summary>
    public List<SortieCoreAudio> Enumerer(ISet<string> aSuivre)
    {
        var liste = new List<SortieCoreAudio>();
        var vues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Marshal.ThrowExceptionForHR(Enumerateur().EnumAudioEndpoints(eRender, DEVICE_STATEMASK_ALL, out IMMDeviceCollection? collection));
        if (collection == null)
        {
            return liste;
        }
        try
        {
            Marshal.ThrowExceptionForHR(collection.GetCount(out uint nombre));
            for (uint i = 0; i < nombre; i++)
            {
                if (collection.Item(i, out IMMDevice? appareil) != 0 || appareil == null)
                {
                    continue;
                }
                try
                {
                    if (appareil.GetId(out string? id) != 0 || id == null)
                    {
                        continue;
                    }
                    if (appareil.GetState(out uint etat) != 0)
                    {
                        etat = 0;
                    }
                    var sortie = new SortieCoreAudio { Id = id, Etat = etat };
                    if (etat == DEVICE_STATE_ACTIVE)
                    {
                        string? guid = FxEmplacements.GuidOfId(id);
                        bool suivre = guid != null && aSuivre.Contains(guid);
                        LireVolume(appareil, sortie, suivre ? guid : null);
                        if (suivre)
                        {
                            vues.Add(guid!);
                        }
                    }
                    liste.Add(sortie);
                }
                finally
                {
                    Liberer(appareil);
                }
            }
        }
        finally
        {
            Liberer(collection);
        }

        // Rappels des sorties qui ne sont plus suivies (désactivées, débranchées).
        var anciens = new List<string>();
        foreach (string guid in abonnements.Keys)
        {
            if (!vues.Contains(guid))
            {
                anciens.Add(guid);
            }
        }
        foreach (string guid in anciens)
        {
            Desabonner(guid);
        }
        return liste;
    }

    private void LireVolume(IMMDevice appareil, SortieCoreAudio sortie, string? guidSuivi)
    {
        IAudioEndpointVolume? volume = null;
        bool garder = false;
        if (guidSuivi != null && abonnements.TryGetValue(guidSuivi, out Abonnement? abonnement))
        {
            volume = abonnement.Volume;
            garder = true;
        }
        else
        {
            if (appareil.Activate(IidVolume, CLSCTX_ALL, 0, out nint pointeur) != 0 || pointeur == 0)
            {
                return;
            }
            try
            {
                volume = (IAudioEndpointVolume)Com.GetOrCreateObjectForComInstance(pointeur, CreateObjectFlags.UniqueInstance);
            }
            finally
            {
                Marshal.Release(pointeur);
            }
        }
        try
        {
            if (volume.QueryHardwareSupport(out uint masque) == 0)
            {
                sortie.SupportConnu = true;
                sortie.Materiel = (masque & ENDPOINT_HARDWARE_SUPPORT_VOLUME) != 0;
            }
            if (volume.GetVolumeRange(out float min, out float max, out _) == 0)
            {
                sortie.MinDb = min;
                sortie.MaxDb = max;
            }
            if (volume.GetMasterVolumeLevel(out float db) == 0 && volume.GetMasterVolumeLevelScalar(out float scalaire) == 0
                && volume.GetMute(out int muet) == 0)
            {
                sortie.NiveauConnu = true;
                sortie.MasterDb = db;
                sortie.Scalaire = scalaire;
                sortie.Muet = muet != 0;
            }
            if (guidSuivi != null && !garder)
            {
                // Rappel de volume : la ligne de niveau suit le curseur de Windows en direct (§ 4.5).
                nint rappel = PointeurInterface(new RappelVolume(signalVolume), IidRappelVolume);
                if (volume.RegisterControlChangeNotify(rappel) == 0)
                {
                    abonnements[guidSuivi] = new Abonnement { Volume = volume, Rappel = rappel };
                    garder = true;
                }
                else
                {
                    Marshal.Release(rappel);
                }
            }
        }
        finally
        {
            if (!garder)
            {
                Liberer(volume);
            }
        }
    }

    private void Desabonner(string guid)
    {
        if (!abonnements.Remove(guid, out Abonnement? abonnement))
        {
            return;
        }
        abonnement.Volume.UnregisterControlChangeNotify(abonnement.Rappel);
        Marshal.Release(abonnement.Rappel);
        Liberer(abonnement.Volume);
    }

    /// <summary>Retire tous les rappels (fermeture de l'appli).</summary>
    public void Fermer()
    {
        foreach (string guid in new List<string>(abonnements.Keys))
        {
            Desabonner(guid);
        }
        if (enumerateur != null && rappelSorties != 0)
        {
            enumerateur.UnregisterEndpointNotificationCallback(rappelSorties);
            Marshal.Release(rappelSorties);
            rappelSorties = 0;
        }
        GC.KeepAlive(objetRappelSorties);
        Liberer(enumerateur);
        enumerateur = null;
    }
}
