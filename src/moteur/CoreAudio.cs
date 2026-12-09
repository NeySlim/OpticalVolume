// Interop COM minimal avec MMDevAPI : énumération des sorties, volume du point de terminaison et
// sessions audio (règle du redémarrage du son de /follow, DESIGN-V2 § 11.2).
// Ordre des méthodes = ordre des vtables de mmdeviceapi.h, endpointvolume.h et audiopolicy.h
// (SDK 10.0.26100.0). En interop COM, une interface dérivée redéclare les méthodes de sa base.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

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

    // IAudioSessionManager2 (méthodes de IAudioSessionManager redéclarées en tête).
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int streamFlags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int streamFlags, out IntPtr audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr duckNotification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
    }

    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    // IAudioSessionControl2 (méthodes de IAudioSessionControl redéclarées en tête).
    [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eventContext);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid groupingParam, IntPtr eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out int pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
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

    // Bilan des sessions audio des sorties de rendu actives.
    sealed class BilanSessions
    {
        public int Sorties;               // sorties actives examinées
        public int Sessions;              // sessions vues (sons système compris)
        public int Actives;               // sessions actives hors sons système
        public bool Erreur;               // au moins une lecture a échoué : situation douteuse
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
        const int AudioSessionStateActive = 1;
        const int S_OK = 0;

        static readonly Guid IidAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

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

        // Sessions audio de toutes les sorties de rendu actives (§ 11.2, étape 5). Une session
        // compte si son état est AudioSessionStateActive et si ce n'est pas la session des sons
        // système. Toute erreur est notée dans Erreur : l'appelant ne redémarre alors pas le son.
        public static BilanSessions LireSessions()
        {
            BilanSessions b = new BilanSessions();
            try
            {
                ForEachDevice(DEVICE_STATE_ACTIVE, delegate(IMMDevice device, string id, int state)
                {
                    b.Sorties++;
                    Guid iid = IidAudioSessionManager2;
                    object instance;
                    int hr = device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out instance);
                    if (hr != 0 || instance == null)
                    {
                        b.Erreur = true;
                        b.Details.Add(id + " : Activate(IAudioSessionManager2) 0x" + hr.ToString("X8"));
                        return;
                    }
                    IAudioSessionManager2 manager = (IAudioSessionManager2)instance;
                    try
                    {
                        IAudioSessionEnumerator sessions;
                        hr = manager.GetSessionEnumerator(out sessions);
                        if (hr != 0 || sessions == null)
                        {
                            b.Erreur = true;
                            b.Details.Add(id + " : GetSessionEnumerator 0x" + hr.ToString("X8"));
                            return;
                        }
                        try
                        {
                            int count;
                            hr = sessions.GetCount(out count);
                            if (hr != 0)
                            {
                                b.Erreur = true;
                                b.Details.Add(id + " : GetCount 0x" + hr.ToString("X8"));
                                return;
                            }
                            for (int i = 0; i < count; i++)
                            {
                                IAudioSessionControl2 session;
                                hr = sessions.GetSession(i, out session);
                                if (hr != 0 || session == null)
                                {
                                    b.Erreur = true;
                                    b.Details.Add(id + " : GetSession(" + i + ") 0x" + hr.ToString("X8"));
                                    continue;
                                }
                                try
                                {
                                    b.Sessions++;
                                    int st;
                                    hr = session.GetState(out st);
                                    if (hr != 0)
                                    {
                                        b.Erreur = true;
                                        b.Details.Add(id + " : GetState 0x" + hr.ToString("X8"));
                                        continue;
                                    }
                                    bool system = session.IsSystemSoundsSession() == S_OK;
                                    int pid;
                                    if (session.GetProcessId(out pid) != 0) pid = -1;
                                    if (st == AudioSessionStateActive && !system) b.Actives++;
                                    if (st == AudioSessionStateActive)
                                        b.Details.Add(id + " : session active, pid " + pid + (system ? " (sons système, ignorée)" : ""));
                                }
                                finally
                                {
                                    Marshal.ReleaseComObject(session);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(sessions);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(manager);
                    }
                });
            }
            catch (Exception ex)
            {
                b.Erreur = true;
                b.Details.Add("énumération impossible : " + ex.Message);
            }
            return b;
        }
    }
}
