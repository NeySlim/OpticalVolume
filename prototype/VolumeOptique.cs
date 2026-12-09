// VolumeOptique : recopie le volume Windows d'une sortie audio dans Equalizer APO.
//
// Certains adaptateurs USB vers optique annoncent un volume matériel qui n'agit
// pas sur leur sortie optique. Ce programme lit le curseur de volume Windows de
// la sortie choisie et écrit l'atténuation correspondante dans un fichier
// qu'Equalizer APO recharge tout seul.
//
// Usage : VolumeOptique.exe ["nom du périphérique"]
//   Sans argument, il cherche une sortie dont le nom contient "USB AUDIO CODEC".
//
// Compilation :
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /optimize VolumeOptique.cs

using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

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
}

static class Program
{
    const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
    const string DeviceDescValue = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";
    const string OutputFileName = "volume_windows.txt";
    const float MutedDb = -150f;      // atténuation utilisée pour la sourdine et le volume 0
    const int PollMs = 40;            // période de lecture du volume
    const int RescanMs = 3000;        // période de recherche du périphérique

    static string Normalize(string s)
    {
        return Regex.Replace(s ?? "", @"\s+", " ").Trim().ToUpperInvariant();
    }

    // Cherche la sortie active dont le nom de périphérique contient "wanted".
    static bool FindEndpoint(string wanted, out string id, out IAudioEndpointVolume volume)
    {
        id = null;
        volume = null;
        IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
        IMMDeviceCollection devices;
        if (enumerator.EnumAudioEndpoints(0 /* sorties */, 1 /* actives */, out devices) != 0) return false;
        int count;
        devices.GetCount(out count);
        for (int i = 0; i < count; i++)
        {
            IMMDevice device;
            if (devices.Item(i, out device) != 0) continue;
            string deviceId;
            if (device.GetId(out deviceId) != 0 || deviceId == null) continue;
            int brace = deviceId.LastIndexOf('{');
            if (brace < 0) continue;
            string guid = deviceId.Substring(brace);
            string desc = null;
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(RenderKey + "\\" + guid + "\\Properties"))
            {
                if (key != null) desc = key.GetValue(DeviceDescValue) as string;
            }
            if (!Normalize(desc).Contains(wanted)) continue;
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            object instance;
            if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out instance) != 0) continue;
            id = deviceId;
            volume = (IAudioEndpointVolume)instance;
            return true;
        }
        return false;
    }

    static string ConfigDir()
    {
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\EqualizerAPO"))
        {
            string path = key == null ? null : key.GetValue("ConfigPath") as string;
            return string.IsNullOrEmpty(path) ? @"C:\Program Files\EqualizerAPO\config" : path;
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        bool isNew;
        using (Mutex mutex = new Mutex(true, "VolumeOptique_instance_unique", out isNew))
        {
            if (!isNew) return; // déjà lancé

            string wanted = Normalize(args.Length > 0 ? args[0] : "USB AUDIO CODEC");
            string outputPath = Path.Combine(ConfigDir(), OutputFileName);

            string currentId = null;
            IAudioEndpointVolume volume = null;
            float lastWritten = float.NaN;
            int sinceRescan = RescanMs;

            while (true)
            {
                try
                {
                    // Le périphérique peut être débranché puis rebranché : on le recherche régulièrement.
                    if (sinceRescan >= RescanMs)
                    {
                        sinceRescan = 0;
                        string id;
                        IAudioEndpointVolume found;
                        if (FindEndpoint(wanted, out id, out found))
                        {
                            if (id != currentId) { currentId = id; volume = found; }
                        }
                        else
                        {
                            currentId = null;
                            volume = null;
                        }
                    }

                    if (volume != null)
                    {
                        float db, scalar;
                        bool mute;
                        if (volume.GetMasterVolumeLevel(out db) == 0 &&
                            volume.GetMasterVolumeLevelScalar(out scalar) == 0 &&
                            volume.GetMute(out mute) == 0)
                        {
                            float target = (mute || scalar <= 0.001f) ? MutedDb : Math.Min(db, 0f);
                            if (float.IsNaN(lastWritten) || Math.Abs(target - lastWritten) > 0.05f)
                            {
                                string text = "# Fichier genere par VolumeOptique : ne pas modifier a la main.\r\n" +
                                              "Preamp: " + target.ToString("0.0", CultureInfo.InvariantCulture) + " dB\r\n";
                                File.WriteAllText(outputPath, text);
                                lastWritten = target;
                            }
                        }
                        else
                        {
                            sinceRescan = RescanMs; // lecture en échec : on recherche le périphérique
                        }
                    }
                }
                catch (Exception)
                {
                    // Fichier verrouillé, périphérique retiré, etc. : on réessaie au tour suivant.
                    currentId = null;
                    volume = null;
                    sinceRescan = RescanMs;
                    Thread.Sleep(500);
                }

                Thread.Sleep(PollMs);
                sinceRescan += PollMs;
            }
        }
    }
}
