// Interop COM minimal avec MMDevAPI (énumération des sorties, volume du point de terminaison).
// Ordre des méthodes = ordre des vtables de mmdeviceapi.h et endpointvolume.h (section 3.4).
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

        // Énumère toutes les sorties de rendu (tous états). Le volume n'est lu que pour les actives.
        public static List<CoreAudioDevice> EnumerateRender()
        {
            List<CoreAudioDevice> list = new List<CoreAudioDevice>();
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            try
            {
                IMMDeviceCollection devices;
                int hr = enumerator.EnumAudioEndpoints(eRender, DEVICE_STATEMASK_ALL, out devices);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                int count;
                hr = devices.GetCount(out count);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                for (int i = 0; i < count; i++)
                {
                    IMMDevice device;
                    if (devices.Item(i, out device) != 0 || device == null) continue;
                    try
                    {
                        CoreAudioDevice d = new CoreAudioDevice();
                        string id;
                        if (device.GetId(out id) != 0 || id == null) continue;
                        d.Id = id;
                        int state;
                        d.State = device.GetState(out state) == 0 ? state : 0;
                        if (d.State == DEVICE_STATE_ACTIVE) ReadVolume(device, d);
                        list.Add(d);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }
                Marshal.ReleaseComObject(devices);
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
            return list;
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
    }
}
