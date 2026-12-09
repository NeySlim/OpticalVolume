// Détection des sorties et de leur état (9.4) : noms, volume matériel, effets, module, avertissements (7).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpticalVolume
{
    sealed class EndpointInfo
    {
        public string Id;                 // ID MMDevice complet, ex. {0.0.0.00000000}.{guid}
        public string Guid;               // dernière accolade, en minuscules
        public int State;
        public string Name;               // « Haut-parleurs »
        public string DeviceDesc;         // « USB AUDIO  CODEC »
        public string HardwareId;
        public string AdapterKey;         // VID_xxxx&PID_xxxx, ou null
        public bool EnhancementsDisabled; // PKEY_AudioEndpoint_Disable_SysFx = 1
        public CoreAudioDevice Audio;

        public bool HasFxKey;
        public string FxStream, FxMode, FxEndpoint;
        public bool HasCompositeEndpoint;
        public StatusFile Status;
        public bool PrototypeDetected;    // Equalizer APO (Child APOs) ou VolumeOptique.exe

        public bool Installed { get { return Installer.IsOurClsid(FxEndpoint); } }
        public bool Occupied { get { return !string.IsNullOrEmpty(FxEndpoint) && !Installed; } }
        public bool Active { get { return Installed && Status != null && Status.IsActive; } }
        public bool HardwareVolumeKnown { get { return State == CoreAudio.DEVICE_STATE_ACTIVE && Audio != null && Audio.VolumeKnown; } }
        public bool HardwareVolume { get { return HardwareVolumeKnown && Audio.HardwareVolume; } }
    }

    static class Endpoints
    {
        // Nom d'un APO d'après AudioEngine\AudioProcessingObjects\{clsid}\FriendlyName ; le CLSID à défaut.
        public static string ApoName(OvContext ctx, string clsid)
        {
            if (string.IsNullOrEmpty(clsid)) return null;
            string path = RegistryNames.ApoRegistryRoot + "\\" + clsid.Trim();
            try
            {
                if (ctx != null && ctx.Simulated)
                {
                    using (RegistryKey k = ctx.OpenRead(path))
                    {
                        string n = k == null ? null : k.GetValue("FriendlyName") as string;
                        if (!string.IsNullOrEmpty(n)) return n;
                    }
                }
                using (RegistryKey k = OvContext.OpenRealRead(path))
                {
                    string n = k == null ? null : k.GetValue("FriendlyName") as string;
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch (Exception)
            {
            }
            if (Installer.IsOurClsid(clsid)) return RegistryNames.ApoFriendlyName;
            return clsid.Trim();
        }

        public static void ReadNames(string guid, out string name, out string desc, out string hardwareId)
        {
            name = desc = hardwareId = null;
            using (RegistryKey k = OvContext.OpenRealRead(RegistryNames.RenderKey + "\\" + guid + "\\Properties"))
            {
                if (k == null) return;
                name = k.GetValue(RegistryNames.PropEndpointName) as string;
                desc = k.GetValue(RegistryNames.PropDeviceDesc) as string;
                hardwareId = k.GetValue(RegistryNames.PropHardwareId) as string;
            }
        }

        static bool ReadSysFxDisabled(string guid)
        {
            using (RegistryKey k = OvContext.OpenRealRead(RegistryNames.RenderKey + "\\" + guid + "\\Properties"))
            {
                if (k == null) return false;
                object v = k.GetValue(RegistryNames.PropDisableSysFx);
                if (v is int) return (int)v == 1;
                byte[] b = v as byte[];
                // PROPVARIANT sérialisé : VT sur 2 octets, 6 octets de remplissage, puis la donnée.
                if (b != null && b.Length >= 12) return BitConverter.ToUInt32(b, 8) == 1;
                if (b != null && b.Length >= 4) return BitConverter.ToUInt32(b, 0) == 1;
                return false;
            }
        }

        public static string AdapterKeyOf(string hardwareId)
        {
            if (hardwareId == null) return null;
            Match m = Regex.Match(hardwareId, @"VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}");
            return m.Success ? m.Value.ToUpperInvariant() : null;
        }

        public static string GuidOfId(string id)
        {
            int brace = id.LastIndexOf('{');
            return brace < 0 ? null : id.Substring(brace).ToLowerInvariant();
        }

        public static bool VolumeOptiqueRunning()
        {
            Process[] ps = Process.GetProcessesByName(RegistryNames.PrototypeProcessName);
            foreach (Process p in ps) p.Dispose();
            return ps.Length > 0;
        }

        public static List<EndpointInfo> Load(OvContext ctx)
        {
            List<EndpointInfo> list = new List<EndpointInfo>();
            bool prototypeRunning = VolumeOptiqueRunning();
            foreach (CoreAudioDevice d in CoreAudio.EnumerateRender())
            {
                string guid = GuidOfId(d.Id);
                if (guid == null || !Installer.IsValidGuid(guid)) continue;
                EndpointInfo e = new EndpointInfo();
                e.Id = d.Id;
                e.Guid = guid;
                e.State = d.State;
                e.Audio = d;
                ReadNames(guid, out e.Name, out e.DeviceDesc, out e.HardwareId);
                e.AdapterKey = AdapterKeyOf(e.HardwareId);
                e.EnhancementsDisabled = ReadSysFxDisabled(guid);
                using (RegistryKey fx = ctx.OpenFxRead(guid))
                {
                    e.HasFxKey = fx != null;
                    if (fx != null)
                    {
                        e.FxStream = Installer.ReadClsid(fx, RegistryNames.FxStream);
                        e.FxMode = Installer.ReadClsid(fx, RegistryNames.FxMode);
                        e.FxEndpoint = Installer.ReadClsid(fx, RegistryNames.FxEndpoint);
                        e.HasCompositeEndpoint = fx.GetValue(RegistryNames.FxCompositeEndpoint) != null;
                    }
                }
                if (e.Installed) e.Status = StatusFile.Read(ctx, guid);
                using (RegistryKey k = OvContext.OpenRealRead(RegistryNames.EqualizerApoChildKey + "\\" + guid))
                    e.PrototypeDetected = k != null || prototypeRunning;
                list.Add(e);
            }
            return list;
        }

        // 7.4 : autres sorties du même adaptateur vu sur un autre port USB : même VID/PID, même nom
        // de sortie, mais instance matérielle différente (les sorties multiples d'un même
        // périphérique, ex. « Haut-parleurs » et « SPDIF », ne sont pas proposées).
        public static List<EndpointInfo> SameAdapterOthers(List<EndpointInfo> all, EndpointInfo e)
        {
            List<EndpointInfo> result = new List<EndpointInfo>();
            if (e.AdapterKey == null) return result;
            foreach (EndpointInfo o in all)
            {
                if (o == e || o.Guid == e.Guid) continue;
                if (o.AdapterKey != e.AdapterKey) continue;
                if (!string.Equals(o.Name, e.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(o.HardwareId, e.HardwareId, StringComparison.OrdinalIgnoreCase)) continue;
                if (o.Installed || !o.HasFxKey) continue;
                result.Add(o);
            }
            return result;
        }
    }
}
