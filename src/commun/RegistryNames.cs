// Constantes figées partagées entre le moteur, l'appli, le module, le script de secours et
// les tests (docs/DESIGN.md, sections 4.2, 8.1 à 8.3, 9.3, 9.5 et 12 ; DESIGN-V2 § 3.3, 3.6,
// 11.1 et 11.2).
// Fichier de src/commun : C# 5, compilé par csc (moteur) et par le SDK .NET 10 (appli).
namespace OpticalVolume
{
    static class RegistryNames
    {
        // 12.1
        public const string OurClsid = "{447372CA-F60F-4FCD-B086-E9778983C8D0}";
        public const string ModeDefault = "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}";
        public const string IidAudioProcessingObject = "{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}";
        // Version de l'interface APO (GetRegistrationProperties de la DLL), pas celle du produit.
        public const int VersionMajor = 1;
        public const int VersionMinor = 0;
        public const string ApoFriendlyName = "OpticalVolume";
        public const string ComDefaultName = "OpticalVolume APO";
        public const int ApoFlags = 0xF;

        // Arborescence des sorties audio (lecture utilisateur autorisée).
        public const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
        public const string DeviceStateValue = "DeviceState";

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

        // 8.3 et DESIGN-V2 § 3.3.1
        public const string ProductKey = @"SOFTWARE\OpticalVolume";
        public const string EndpointsKey = ProductKey + @"\Endpoints";
        public const string PendingKey = ProductKey + @"\Pending";
        public const string SettingsKey = ProductKey + @"\Settings";
        public const string BackupSubKey = "Backup";
        public const string AbsentValuesName = "AbsentValues";
        public const string SlotEfx = "EFX";

        // Valeurs de la clé produit.
        public const string InstallDirValue = "InstallDir";
        public const string VersionValue = "Version";
        public const string ModulePathValue = "ModulePath";
        public const string TraceLevelValue = "TraceLevel";
        public const string LastAudioRestartValue = "LastAudioRestartUtc";
        public const string ConserveValue = "Conserve";
        public const string FollowEnabledValue = "FollowEnabled";

        // Valeurs de Endpoints\{guid} ajoutées en v2 (§ 11.2) ; DeviceName existe depuis la v1.
        public const string AdapterKeyValue = "AdapterKey";
        public const string DeviceNameValue = "DeviceName";

        // Settings\{guid} (§ 11.1) : plafond en dixièmes de dB d'atténuation, 0 à 400.
        public const string CeilingValue = "CeilingTenthsDb";
        public const int CeilingMaxTenthsDb = 400;

        // Pending\<nom> : « action;aaaa-mm-jjThh:mm:ssZ ». Noms : {guid}, Module, Trace.
        public const string PendingModule = "Module";
        public const string PendingTrace = "Trace";
        public const string PendingInstall = "install";
        public const string PendingRemove = "remove";
        public const string PendingModuleAction = "module";
        public const string PendingTraceAction = "trace";

        // Entrée « Programmes et fonctionnalités » de la v1 (supprimée par Inno à la migration).
        public const string UninstallKeyV1 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpticalVolume";
        // Entrée de l'installeur Inno (DESIGN-V2 § 4.7).
        public const string UninstallKeyInno = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{683A153D-C844-4D66-BA82-0B39E1922CEE}_is1";

        // Détection du prototype (4.4)
        public const string EqualizerApoChildKey = @"SOFTWARE\EqualizerAPO\Child APOs";
        public const string PrototypeProcessName = "VolumeOptique";

        // 9.5 : racine de l'arbre simulé (sous HKCU).
        public const string SimulationRoot = @"Software\OpticalVolumeSimulation";
        public const string SimulationHklm = SimulationRoot + @"\HKLM";

        // 8.1 et DESIGN-V2 § 3.1 : noms de fichiers et dossiers.
        public const string ProductFolder = "OpticalVolume";
        public const string AppExeName = "OpticalVolume.exe";
        public const string EngineExeName = "OpticalVolumeMoteur.exe";
        public const string DllName = "OpticalVolumeApo.dll";
        public const string ModuleFolder = "Module";
        public const string RescueFolder = "Secours";
        public const string RescuePs1 = "Retirer-OpticalVolume.ps1";
        public const string RescueCmd = "Retirer-OpticalVolume.cmd";
        public const string StatusFolder = "Etat";
        public const string BackupFolder = "Sauvegardes";
        public const string JournalFolder = "Journal";
        public const string ConserveFolder = "Conserve";
        public const string JournalFile = "opticalvolume.log";
        public const string JournalFileOld = "opticalvolume.1.log";
        public const string ResultPrefix = "resultat-";
        public const string ResultExtension = ".json";

        // 6.6 et DESIGN-V2 § 3.6 : comptes.
        public const string SidLocalService = "S-1-5-19";
        public const string SidAudiosrv = "S-1-5-80-2676549577-1911656217-2625096541-4178041876-1366760775";
        public const string SidSystem = "S-1-5-18";
        public const string SidAdministrators = "S-1-5-32-544";
        public const string SidUsers = "S-1-5-32-545";

        // 8.6
        public const string AudioServiceName = "Audiosrv";

        // DESIGN-V2 § 3.3 : mutex du moteur (en simulation, un nom local : un processus non élevé
        // ne peut pas créer d'objet dans l'espace Global).
        public const string EngineMutexName = @"Global\OpticalVolume.Moteur";
        public const string EngineMutexNameSimulation = @"Local\OpticalVolume.Moteur.Simulation";
        // Mutex de l'interface v1 (WinForms) et de l'appli v2.
        public const string MutexNameV1 = @"Local\OpticalVolume.Config";
        public const string AppMutexName = "OpticalVolume.Interface";

        // § 11.2 : tâche planifiée de remise en place automatique.
        public const string FollowTaskName = @"\OpticalVolume\Suivi";
        public const string FollowTaskSimulationFolder = "TachePlanifiee";
        public const string FollowTaskSimulationFile = "Suivi.xml";
        // § 3.6 en simulation : les ACL calculées sont écrites en SDDL dans ce sous-dossier.
        public const string AclSimulationFolder = "ACL";

        // 9.3
        public const string GuidPattern = @"^\{[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\}$";

        // Format des dates UTC du registre et du journal.
        public const string UtcFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    }

    // Codes de sortie figés (DESIGN.md 9.3, DESIGN-V2 § 3.3.2).
    static class ExitCodes
    {
        public const int Success = 0;
        public const int Unexpected = 1;
        public const int SlotOccupied = 2;
        public const int CompositeKey = 3;
        public const int EndpointNotFound = 4;
        public const int AccessDenied = 5;
        public const int ModuleNotRegistered = 6;
        // 7 : réservé, jamais utilisé.
        public const int AudioRestartFailed = 8;
        public const int InvalidArguments = 9;
        public const int PartialUninstall = 10;
        public const int Busy = 11;
    }
}
