// Interop COM minimal avec MMDevAPI : énumération des sorties, volume du point de terminaison et
// crête-mètre (règle du redémarrage du son de /follow, DESIGN-V2 § 11.2).
// Ordre des méthodes = ordre des vtables de mmdeviceapi.h et endpointvolume.h (SDK 10.0.26100.0).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpticalVolume
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorClass { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        [PreserveSig] int GetVolumeStepInfo(out int step, out int stepCount);
        [PreserveSig] int VolumeStepUp(ref Guid context);
        [PreserveSig] int VolumeStepDown(ref Guid context);
        [PreserveSig] int QueryHardwareSupport(out int hardwareSupportMask);
        [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
    }

    // Crête-mètre de la sortie : signal mélangé de tous les flux, quels que soient la session
    // Windows et le processus qui jouent.
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out int count);
        [PreserveSig] int GetChannelsPeakValues(int count, IntPtr peaks);
        [PreserveSig] int QueryHardwareSupport(out int hardwareSupportMask);
    }

    // Une sortie vue par MMDevAPI, avec son volume lu au moment de l'énumération.
    sealed class CoreAudioDevice
    {
        public string Id;
        public int State;
        public bool VolumeKnown;          // vrai si IAudioEndpointVolume a répondu
        public bool HardwareVolume;       // bit ENDPOINT_HARDWARE_SUPPORT_VOLUME
        public float MinDb, MaxDb;
        public bool LevelKnown;
        public float MasterDb;
        public bool Muted;
    }

    // Bilan des crête-mètres des sorties de rendu actives.
    sealed class BilanCretes
    {
        public int Sorties;               // sorties actives examinées
        public float CreteMax;            // crête la plus haute relevée, toutes sorties confondues
        public bool NaN;                  // au moins un relevé NaN
        public bool Erreur;               // au moins une activation ou une lecture a échoué
        public List<string> Details = new List<string>();
    }

    static class CoreAudio
    {
        public const int eRender = 0;
        public const int DEVICE_STATE_ACTIVE = 0x1;
        public const int DEVICE_STATE_DISABLED = 0x2;
        public const int DEVICE_STATE_NOTPRESENT = 0x4;
        public const int DEVICE_STATE_UNPLUGGED = 0x8;
        public const int DEVICE_STATEMASK_ALL = 0xF;
        const int CLSCTX_ALL = 23;
        const int ENDPOINT_HARDWARE_SUPPORT_VOLUME = 0x1;

        // Énumère les sorties de rendu (stateMask : DEVICE_STATE_*). Le volume n'est lu que pour
        // les sorties actives, et seulement si readVolume est vrai.
        public static List<CoreAudioDevice> EnumerateRender(int stateMask, bool readVolume)
        {
            List<CoreAudioDevice> list = new List<CoreAudioDevice>();
            ForEachDevice(stateMask, delegate(IMMDevice device, string id, int state)
            {
                CoreAudioDevice d = new CoreAudioDevice();
                d.Id = id;
                d.State = state;
                if (readVolume && d.State == DEVICE_STATE_ACTIVE) ReadVolume(device, d);
                list.Add(d);
            });
            return list;
        }

        delegate void DeviceAction(IMMDevice device, string id, int state);

        static void ForEachDevice(int stateMask, DeviceAction action)
        {
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            try
            {
                IMMDeviceCollection devices;
                int hr = enumerator.EnumAudioEndpoints(eRender, stateMask, out devices);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                try
                {
                    int count;
                    hr = devices.GetCount(out count);
                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                    for (int i = 0; i < count; i++)
                    {
                        IMMDevice device;
                        if (devices.Item(i, out device) != 0 || device == null) continue;
                        try
                        {
                            string id;
                            if (device.GetId(out id) != 0 || id == null) continue;
                            int state;
                            if (device.GetState(out state) != 0) state = 0;
                            action(device, id, state);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(device);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(devices);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }

        static void ReadVolume(IMMDevice device, CoreAudioDevice d)
        {
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            object instance;
            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out instance) != 0 || instance == null) return;
            IAudioEndpointVolume volume = (IAudioEndpointVolume)instance;
            try
            {
                int mask;
                if (volume.QueryHardwareSupport(out mask) == 0)
                {
                    d.VolumeKnown = true;
                    d.HardwareVolume = (mask & ENDPOINT_HARDWARE_SUPPORT_VOLUME) != 0;
                }
                float min, max, inc;
                if (volume.GetVolumeRange(out min, out max, out inc) == 0)
                {
                    d.MinDb = min;
                    d.MaxDb = max;
                }
                float db;
                bool muted;
                if (volume.GetMasterVolumeLevel(out db) == 0 && volume.GetMute(out muted) == 0)
                {
                    d.LevelKnown = true;
                    d.MasterDb = db;
                    d.Muted = muted;
                }
            }
            finally
            {
                Marshal.ReleaseComObject(volume);
            }
        }

        // Crête-mètre de chaque sortie de rendu active (§ 11.2, étape 5), relevé `releves` fois à
        // `intervalleMs` d'intervalle. CreteMax : la crête la plus haute, toutes sorties
        // confondues (la comparaison au seuil est faite par l'appelant). Un relevé NaN est noté
        // dans NaN, toute erreur d'activation ou de lecture dans Erreur : l'appelant ne redémarre
        // alors pas le son. Details : la crête maximale relevée par sortie.
        public static BilanCretes LireCretes(int releves, int intervalleMs)
        {
            BilanCretes b = new BilanCretes();
            List<IAudioMeterInformation> compteurs = new List<IAudioMeterInformation>();
            List<string> ids = new List<string>();
            try
            {
                ForEachDevice(DEVICE_STATE_ACTIVE, delegate(IMMDevice device, string id, int state)
                {
                    b.Sorties++;
                    Guid iid = typeof(IAudioMeterInformation).GUID;
                    object instance;
                    int hr = device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out instance);
                    if (hr != 0 || instance == null)
                    {
                        b.Erreur = true;
                        b.Details.Add(id + " : Activate(IAudioMeterInformation) 0x" + hr.ToString("X8"));
                        return;
                    }
                    compteurs.Add((IAudioMeterInformation)instance);
                    ids.Add(id);
                });
                float[] maxi = new float[compteurs.Count];
                bool[] enErreur = new bool[compteurs.Count];
                bool[] nan = new bool[compteurs.Count];
                for (int r = 0; r < releves; r++)
                {
                    if (r > 0) Thread.Sleep(intervalleMs);
                    for (int i = 0; i < compteurs.Count; i++)
                    {
                        if (enErreur[i]) continue;
                        float crete;
                        int hr = compteurs[i].GetPeakValue(out crete);
                        if (hr != 0)
                        {
                            b.Erreur = true;
                            enErreur[i] = true;
                            b.Details.Add(ids[i] + " : GetPeakValue 0x" + hr.ToString("X8"));
                            continue;
                        }
                        if (float.IsNaN(crete))
                        {
                            b.NaN = true;
                            nan[i] = true;
                            continue;
                        }
                        if (crete > maxi[i]) maxi[i] = crete;
                        if (crete > b.CreteMax) b.CreteMax = crete;
                    }
                }
                for (int i = 0; i < compteurs.Count; i++)
                    b.Details.Add(ids[i] + " : crête maximale " + maxi[i].ToString("0.000000", CultureInfo.InvariantCulture)
                        + (nan[i] ? " (relevé NaN)" : "") + (enErreur[i] ? " (lecture interrompue)" : ""));
            }
            catch (Exception ex)
            {
                b.Erreur = true;
                b.Details.Add("crête-mètre illisible : " + ex.Message);
            }
            finally
            {
                foreach (IAudioMeterInformation c in compteurs) Marshal.ReleaseComObject(c);
            }
            return b;
        }
    }
}
