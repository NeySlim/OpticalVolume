// Tous les libellés de l'appli (texte exact de docs/DESIGN.md, section 9.6, quand il y est donné).
namespace OpticalVolume
{
    static class Texts
    {
        // Fenêtre principale
        public const string WindowTitle = "OpticalVolume — volume Windows sur sortie optique";
        public const string SimulationTitleSuffix = " [simulation]";
        public const string Header = "Choisissez la sortie audio sur laquelle le curseur de volume de Windows doit agir. Les sorties à volume matériel sont celles que Windows ne règle pas lui-même.";

        // Colonnes
        public const string ColumnEndpoint = "Sortie";
        public const string ColumnDevice = "Périphérique";
        public const string ColumnState = "État";
        public const string ColumnHardwareVolume = "Volume matériel";
        public const string ColumnModule = "OpticalVolume";

        // État de la sortie
        public const string StateActive = "Active";
        public const string StateDisabled = "Désactivée";
        public const string StateAbsent = "Absente";
        public const string StateUnplugged = "Débranchée";

        // Volume matériel : {0} et {1} = bornes en dB
        public const string HardwareYesFormat = "Oui ({0} à {1} dB)";
        public const string HardwareNo = "Non";
        public const string HardwareUnknown = "Inconnu";

        // État du module
        public const string ModuleInstalledActive = "Installé — actif";
        public const string ModuleInstalledInactive = "Installé — inactif";
        public const string ModuleNotInstalled = "Non installé";
        public const string ModuleSlotOccupiedFormat = "Emplacement occupé : {0}";

        public const string ShowAbsent = "Afficher les sorties absentes ou désactivées";

        // Cadre Détails
        public const string DetailsTitle = "Détails";
        public const string DetailsNone = "Aucune sortie sélectionnée.";
        public const string DetailsIdFormat = "Identifiant : {0}";
        public const string DetailsEffectsFormat = "Effets Windows : flux {0}, mode {1}, sortie {2}";
        public const string EffectNone = "aucun";
        public const string DetailsEnhancementsOn = "Améliorations audio : activées";
        public const string DetailsEnhancementsOff = "Améliorations audio : désactivées";
        public const string DetailsModuleLoadedFormat = "Module : chargé depuis {0}, volume {1}";
        public const string DetailsModuleNotLoaded = "Module : pas encore chargé (redémarrez le service audio)";
        public const string DetailsModuleNotInstalled = "Module : non installé";
        public const string SourceNotification = "reçu par notification Windows";
        public const string SourceInitialRead = "lu au démarrage";
        public const string SourceCallback = "reçu par rappel de repli";
        public const string SourceFallback = "inconnu, atténuation de secours -30 dB";
        public const string SourceNone = "pas encore reçu";
        public const string DetailsVolumeFormat = "Volume : {0} dB";
        public const string DetailsVolumeMuted = "Sourdine";
        public const string DetailsVolumeUnknown = "Volume : inconnu";

        // Boutons
        public const string ButtonInstall = "Installer sur cette sortie";
        public const string ButtonRemove = "Retirer de cette sortie";
        public const string ButtonRestartAudio = "Redémarrer le service audio";
        public const string ButtonRefresh = "Actualiser";
        public const string ButtonUninstall = "Tout désinstaller…";
        public const string ButtonSaveRescue = "Enregistrer le script de secours…";
        public const string ButtonClose = "Fermer";

        // Dialogues (texte exact de 9.6)
        public const string DialogNoHardwareVolume = "Cette sortie n'a pas de volume matériel : Windows règle déjà son volume. Installer OpticalVolume dessus appliquerait le volume deux fois. Installer quand même ?";
        public const string DialogSlotOccupiedFormat = "L'emplacement « effet de sortie » est déjà utilisé par « {0} ». OpticalVolume peut le remplacer : l'effet actuel sera sauvegardé et remis en place quand vous retirerez OpticalVolume. Remplacer ?";
        public const string DialogComposite = "Cette sortie utilise une liste d'effets composée que OpticalVolume ne sait pas modifier sans risque. Installation annulée.";
        public const string DialogSameAdapterFormat = "{0} autre(s) sortie(s) du même adaptateur existent (adaptateur branché sur un autre port USB). Installer aussi OpticalVolume dessus ?";
        public const string DialogPrototype = "Equalizer APO ou le programme VolumeOptique semble actif sur cette sortie. Arrêtez VolumeOptique.exe et retirez Equalizer APO de cette sortie (Device Selector), sinon le volume sera appliqué deux fois.";
        public const string DialogEnhancementsOffFormat = "Les améliorations audio sont désactivées pour cette sortie : Windows n'exécutera pas OpticalVolume. Activez-les dans Paramètres > Système > Son > {0} > Améliorations audio.";
        public const string DialogInstalledFormat = "OpticalVolume est installé sur « {0} ». Il sera actif après le redémarrage du service audio (le son sera coupé quelques secondes). Redémarrer le service audio maintenant ?";
        public const string DialogUninstall = "OpticalVolume va être retiré de toutes les sorties, le service audio redémarré et les fichiers supprimés. Les sauvegardes restent dans C:\\ProgramData\\OpticalVolume. Continuer ?";
        public const string DialogErrorFormat = "L'opération a échoué (code {0}) : {1}. Détails dans C:\\ProgramData\\OpticalVolume\\Journal\\opticalvolume.log.";
        public const string DialogCancelled = "Action annulée.";

        // Dialogues complémentaires (absents de 9.6, même ton)
        public const string DialogRemovedFormat = "OpticalVolume est retiré de « {0} ». Le changement prendra effet après le redémarrage du service audio (le son sera coupé quelques secondes). Redémarrer le service audio maintenant ?";
        public const string DialogUninstalled = "OpticalVolume est désinstallé. Les sauvegardes et le journal restent dans C:\\ProgramData\\OpticalVolume.";
        public const string DialogAudioRestarted = "Le service audio a été redémarré.";
        public const string DialogRescueSavedFormat = "Le script de secours a été enregistré dans {0}. Lancez Retirer-OpticalVolume.cmd pour retirer OpticalVolume sans l'appli.";
        public const string DialogRescueFolder = "Choisissez le dossier où enregistrer le script de secours (clé USB, bureau…).";
        public const string DialogAlreadyRunning = "OpticalVolume est déjà ouvert.";
        public const string DialogAdminRequired = "Cette opération demande les droits d'administrateur.";

        // Messages des codes de sortie (insérés dans DialogErrorFormat)
        public const string ErrorUnexpected = "erreur inattendue";
        public const string ErrorSlotOccupied = "l'emplacement « effet de sortie » est occupé par un autre effet";
        public const string ErrorComposite = "la sortie utilise une liste d'effets composée";
        public const string ErrorEndpointNotFound = "sortie introuvable ou identifiant invalide";
        public const string ErrorAccessDenied = "accès refusé";
        public const string ErrorAudioRestart = "le service audio n'a pas pu être redémarré";
        public const string ErrorInvalidArguments = "arguments invalides";

        // Messages de l'installation (journal et ligne de commande)
        public const string EmptyDllResource = "La DLL embarquée est vide (0 octet) : cet exécutable a été compilé sans le vrai module OpticalVolumeApo.dll. Installation annulée, rien n'a été modifié.";
        public const string MissingResourceFormat = "Ressource embarquée absente : {0}. Installation annulée, rien n'a été modifié.";
        public const string Usage = "Usage : OpticalVolume.exe [/simulate <dossier>] [/install {guid}… [/replace] | /remove {guid}… | /uninstall [/quiet] | /restart-audio]";

        public static string ErrorForCode(int code)
        {
            switch (code)
            {
                case ExitCodes.SlotOccupied: return ErrorSlotOccupied;
                case ExitCodes.CompositeKey: return ErrorComposite;
                case ExitCodes.EndpointNotFound: return ErrorEndpointNotFound;
                case ExitCodes.AccessDenied: return ErrorAccessDenied;
                case ExitCodes.AudioRestartFailed: return ErrorAudioRestart;
                case ExitCodes.InvalidArguments: return ErrorInvalidArguments;
                default: return ErrorUnexpected;
            }
        }
    }
}
