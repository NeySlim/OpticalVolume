// Analyse de FxProperties et des propriétés d'une sortie, sans COM (DESIGN.md 4.2 à 4.4, 9.4 et
// 17 ; DESIGN-V2 § 6.1). Extrait de l'ancien Endpoints.cs.
// Fichier de src/commun : C# 5, compilé par csc (moteur) et par le SDK .NET 10 (appli).
using System;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpticalVolume
{
    // Contenu utile de FxProperties pour une sortie.
    sealed class FxEtat
    {
        public bool HasFxKey;
        public string FxStream, FxMode, FxEndpoint;
        public bool HasCompositeEndpoint;

        public bool Installed { get { return FxEmplacements.IsOurClsid(FxEndpoint); } }
        public bool Occupied { get { return !string.IsNullOrEmpty(FxEndpoint) && !Installed; } }
    }

    // Noms et identifiants d'une sortie (Render\{guid}\Properties).
    sealed class SortieNoms
    {
        public string Name;               // « Haut-parleurs »
        public string DeviceDesc;         // « USB AUDIO  CODEC »
        public string HardwareId;
        public string AdapterKey;         // VID_xxxx&PID_xxxx, ou null
        public bool EnhancementsDisabled; // PKEY_AudioEndpoint_Disable_SysFx = 1
    }

    static class FxEmplacements
    {
        public static bool IsValidGuid(string s)
        {
            return s != null && Regex.IsMatch(s, RegistryNames.GuidPattern);
        }

        public static bool IsOurClsid(string s)
        {
            return s != null && string.Equals(s.Trim(), RegistryNames.OurClsid, StringComparison.OrdinalIgnoreCase);
        }

        // Valeur d'emplacement lue en chaîne (REG_SZ attendu ; première chaîne d'un REG_MULTI_SZ toléré).
        public static string ReadClsid(RegistryKey fx, string name)
        {
            object v = fx.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string s = v as string;
            if (s != null) return s.Trim();
            string[] m = v as string[];
            if (m != null && m.Length > 0) return m[0].Trim();
            return null;
        }

        // Vrai si une valeur d'effet {d04e05a6…},n contient notre CLSID.
        public static bool ContainsOurClsid(RegistryKey fx)
        {
            foreach (string name in fx.GetValueNames())
            {
                if (!name.StartsWith(RegistryNames.FxPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                object v = fx.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                string s = v as string;
                if (s != null && s.IndexOf(RegistryNames.OurClsid, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                string[] m = v as string[];
                if (m != null)
                    foreach (string e in m)
                        if (IsOurClsid(e)) return true;
            }
            return false;
        }

        // Lit les emplacements de FxProperties ; fx peut être null (clé absente).
        public static FxEtat Lire(RegistryKey fx)
        {
            FxEtat e = new FxEtat();
            e.HasFxKey = fx != null;
            if (fx != null)
            {
                e.FxStream = ReadClsid(fx, RegistryNames.FxStream);
                e.FxMode = ReadClsid(fx, RegistryNames.FxMode);
                e.FxEndpoint = ReadClsid(fx, RegistryNames.FxEndpoint);
                e.HasCompositeEndpoint = fx.GetValue(RegistryNames.FxCompositeEndpoint) != null;
            }
            return e;
        }

        public static FxEtat Lire(OvChemins chemins, string guid)
        {
            using (RegistryKey fx = chemins.OpenFxRead(guid)) return Lire(fx);
        }

        // Nom d'un APO d'après AudioEngine\AudioProcessingObjects\{clsid}\FriendlyName ; le CLSID à défaut.
        public static string ApoName(OvChemins chemins, string clsid)
        {
            if (string.IsNullOrEmpty(clsid)) return null;
            string path = RegistryNames.ApoRegistryRoot + "\\" + clsid.Trim();
            try
            {
                if (chemins != null && chemins.Simulated)
                {
                    using (RegistryKey k = chemins.OpenRead(path))
                    {
                        string n = k == null ? null : k.GetValue("FriendlyName") as string;
                        if (!string.IsNullOrEmpty(n)) return n;
                    }
                }
                using (RegistryKey k = OvChemins.OpenRealRead(path))
                {
                    string n = k == null ? null : k.GetValue("FriendlyName") as string;
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch (Exception)
            {
            }
            if (IsOurClsid(clsid)) return RegistryNames.ApoFriendlyName;
            return clsid.Trim();
        }

        // Noms, ID matériel, clé d'adaptateur et améliorations désactivées d'une sortie.
        public static SortieNoms LireNoms(OvChemins chemins, string guid)
        {
            SortieNoms n = new SortieNoms();
            using (RegistryKey k = chemins.OpenPropertiesRead(guid))
            {
                if (k == null) return n;
                n.Name = k.GetValue(RegistryNames.PropEndpointName) as string;
                n.DeviceDesc = k.GetValue(RegistryNames.PropDeviceDesc) as string;
                n.HardwareId = k.GetValue(RegistryNames.PropHardwareId) as string;
                n.AdapterKey = AdapterKeyOf(n.HardwareId);
                n.EnhancementsDisabled = IsSysFxDisabled(k.GetValue(RegistryNames.PropDisableSysFx));
            }
            return n;
        }

        // PKEY_AudioEndpoint_Disable_SysFx : DWORD, ou PROPVARIANT sérialisé (VT sur 2 octets,
        // 6 octets de remplissage, puis la donnée).
        public static bool IsSysFxDisabled(object v)
        {
            if (v is int) return (int)v == 1;
            byte[] b = v as byte[];
            if (b != null && b.Length >= 12) return BitConverter.ToUInt32(b, 8) == 1;
            if (b != null && b.Length >= 4) return BitConverter.ToUInt32(b, 0) == 1;
            return false;
        }

        // Clé d'adaptateur : VID_xxxx&PID_xxxx de l'ID matériel, en majuscules ; null sinon.
        public static string AdapterKeyOf(string hardwareId)
        {
            if (hardwareId == null) return null;
            Match m = Regex.Match(hardwareId, @"VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}");
            return m.Success ? m.Value.ToUpperInvariant() : null;
        }

        // GUID (dernière accolade, en minuscules) d'un ID MMDevice complet {0.0.0.00000000}.{guid}.
        public static string GuidOfId(string id)
        {
            if (id == null) return null;
            int brace = id.LastIndexOf('{');
            return brace < 0 ? null : id.Substring(brace).ToLowerInvariant();
        }

        // Règle « même adaptateur » (DESIGN.md 7.4 révisée en 17, et § 11.2) : même clé
        // d'adaptateur (non nulle) et même nom de sortie.
        public static bool SameAdapter(string adapterA, string nameA, string adapterB, string nameB)
        {
            if (string.IsNullOrEmpty(adapterA) || string.IsNullOrEmpty(adapterB)) return false;
            if (!string.Equals(adapterA, adapterB, StringComparison.OrdinalIgnoreCase)) return false;
            return string.Equals(nameA ?? "", nameB ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }
}
