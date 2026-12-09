// Constantes figées partagées avec la DLL, le script de secours et les tests
// (docs/DESIGN.md, sections 4.2, 8.1 à 8.3, 9.2, 9.3, 9.5 et 12).
using System;

namespace OpticalVolume
{
    static class RegistryNames
    {
        // 12.1
        public const string OurClsid = "{447372CA-F60F-4FCD-B086-E9778983C8D0}";
        public const string ModeDefault = "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}";
        public const string IidAudioProcessingObject = "{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}";
        public const string Version = "1.0.0";
        public const int VersionMajor = 1;
        public const int VersionMinor = 0;
        public const string ApoFriendlyName = "OpticalVolume";
        public const string ComDefaultName = "OpticalVolume APO";
        public const int ApoFlags = 0xF;

        // Arborescence des sorties audio (lecture utilisateur autorisée).
        public const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";

        // Valeurs FxProperties (noms en minuscules, comme ceux écrits par Windows).
        public const string FxPrefix = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},";
        public const string FxStream = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5";
        public const string FxMode = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6";
        public const string FxEndpoint = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7";
        public const string FxCompositeEndpoint = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},15";
        public const string FxEndpointModes = "{d3993a3f-99c2-4402-b5ec-a92a0367664b},7";

        // Les deux seules valeurs que l'installation écrit (4.2).
        public static readonly string[] ManagedValues = { FxEndpoint, FxEndpointModes };

        // Valeurs de Properties lues pour l'affichage (9.4).
        public const string PropEndpointName = "{a45c254e-df1c-4efd-8020-67d146a850e0},2";
        public const string PropDeviceDesc = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";
        public const string PropHardwareId = "{b3f8fa53-0004-438e-9003-51a46e139bfc},2";
        public const string PropDisableSysFx = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";

        // 8.2
        public const string ClsidKey = @"SOFTWARE\Classes\CLSID\" + OurClsid;
        public const string InprocKey = ClsidKey + @"\InprocServer32";
        public const string ApoRegistryRoot = @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects";
        public const string ApoKey = ApoRegistryRoot + @"\" + OurClsid;

        // 8.3
        public const string ProductKey = @"SOFTWARE\OpticalVolume";
        public const string EndpointsKey = ProductKey + @"\Endpoints";
        public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpticalVolume";
        public const string BackupSubKey = "Backup";
        public const string AbsentValuesName = "AbsentValues";
        public const string SlotEfx = "EFX";

        // Détection du prototype (4.4)
        public const string EqualizerApoChildKey = @"SOFTWARE\EqualizerAPO\Child APOs";
        public const string PrototypeProcessName = "VolumeOptique";

        // 9.5 : racine de l'arbre simulé (sous HKCU).
        public const string SimulationRoot = @"Software\OpticalVolumeSimulation";
        public const string SimulationHklm = SimulationRoot + @"\HKLM";

        // 9.2 : noms des ressources embarquées.
        public const string ResourceDll = "OpticalVolume.OpticalVolumeApo.dll";
        public const string ResourcePs1 = "OpticalVolume.Retirer-OpticalVolume.ps1";
        public const string ResourceCmd = "OpticalVolume.Retirer-OpticalVolume.cmd";

        // 8.1 : noms de fichiers et dossiers.
        public const string ProductFolder = "OpticalVolume";
        public const string ExeName = "OpticalVolume.exe";
        public const string DllName = "OpticalVolumeApo.dll";
        public const string RescueFolder = "Secours";
        public const string RescuePs1 = "Retirer-OpticalVolume.ps1";
        public const string RescueCmd = "Retirer-OpticalVolume.cmd";
        public const string StatusFolder = "Etat";
        public const string BackupFolder = "Sauvegardes";
        public const string JournalFolder = "Journal";
        public const string JournalFile = "opticalvolume.log";

        // 6.6 : comptes autorisés à écrire le fichier d'état (LOCAL SERVICE, NT SERVICE\Audiosrv).
        public const string SidLocalService = "S-1-5-19";
        public const string SidAudiosrv = "S-1-5-80-2676549577-1911656217-2625096541-4178041876-1366760775";

        // 8.6
        public const string AudioServiceName = "Audiosrv";

        // 9.3
        public const string MutexName = @"Local\OpticalVolume.Config";
        public const string GuidPattern = @"^\{[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\}$";
    }

    // Codes de sortie figés (9.3).
    static class ExitCodes
    {
        public const int Success = 0;
        public const int Unexpected = 1;
        public const int SlotOccupied = 2;
        public const int CompositeKey = 3;
        public const int EndpointNotFound = 4;
        public const int AccessDenied = 5;
        public const int AudioRestartFailed = 8;
        public const int InvalidArguments = 9;
    }
}
