; OpticalVolume — installeur (docs/DESIGN-V2.md § 7 et § 12).
; Compiler uniquement par build.ps1 -Target Installer, qui passe la version (version.txt),
; le nom du dossier du module (<version>-<sha8>), la racine du dépôt et la configuration.
; Fichier en UTF-8 avec BOM.

#if Ver < EncodeVer(6,6,0)
  #error "Inno Setup 6.6.0 ou plus récent requis (WizardStyle=modern dynamic)."
#endif
#ifndef OvVersion
  #error "OvVersion manquant : compiler via build.ps1."
#endif
#ifndef OvModuleDir
  #error "OvModuleDir manquant : compiler via build.ps1."
#endif
#ifndef OvRoot
  #define OvRoot ".."
#endif
#ifndef OvConfig
  #define OvConfig "Release"
#endif
; Module, banc et moteur : build\x64\<Config> ; appli publiée : build\app (toujours en Release).
#define OvBuild   OvRoot + "\build\x64\" + OvConfig
#define OvAppDir  OvRoot + "\build\app"
#define OvLogo    OvRoot + "\assets\logo\genere"
#define OvAppId   "{683A153D-C844-4D66-BA82-0B39E1922CEE}"
#define OvMoteur  "OpticalVolumeMoteur.exe"

[Setup]
AppId={{#OvAppId}
AppName=OpticalVolume
AppVersion={#OvVersion}
AppVerName=OpticalVolume {#OvVersion}
AppPublisher=NeySlim
VersionInfoVersion={#OvVersion}.0
VersionInfoProductVersion={#OvVersion}.0
VersionInfoProductTextVersion={#OvVersion}
VersionInfoTextVersion={#OvVersion}
VersionInfoDescription=Installation d'OpticalVolume
VersionInfoProductName=OpticalVolume
VersionInfoCompany=NeySlim
DefaultDirName={autopf}\OpticalVolume
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
UsePreviousAppDir=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern dynamic
SetupIconFile={#OvLogo}\OpticalVolume.ico
WizardSmallImageFile={#OvLogo}\Inno-58.png,{#OvLogo}\Inno-72.png,{#OvLogo}\Inno-87.png,{#OvLogo}\Inno-116.png,{#OvLogo}\Inno-145.png
UninstallDisplayIcon={app}\OpticalVolume.exe
UninstallDisplayName=OpticalVolume
OutputBaseFilename=OpticalVolume-{#OvVersion}-setup
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
; Appli ouverte ou moteur en cours (y compris lancé par la tâche planifiée) : l'installation attend.
AppMutex=OpticalVolume.Interface,Global\OpticalVolume.Moteur
SetupMutex=OpticalVolume.Setup,Global\OpticalVolume.Setup
; Langue choisie d'après la langue d'affichage de Windows, sans page de choix : français pour
; toute variante du français (comparaison sur la langue principale), anglais sinon (première
; langue de [Languages]). Le désinstalleur reprend la langue de l'installation.
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.OvOuvrir=Open OpticalVolume
en.OvRedemarrerSon=Restart audio now to load the new version (sound stops for a few seconds)
en.OvEchecRegister=Registering the audio module failed (code %1).%n%nOpticalVolume is installed but can't work until the problem is fixed. Details: %2
en.OvDesinstPartielle=Some audio outputs couldn't be restored.%n%nThe audio module is kept in %1 so they keep working. To restore them later, run:%n%2
en.OvDesinstEchec=Restoring the audio outputs failed (code %1).%n%nIf audio stops working, run:%n%2%n%nDetails: %3
en.OvDesinstRedemarrer=The audio outputs have been restored, but audio couldn't be restarted.%n%nRestart Windows to finish uninstalling OpticalVolume.
en.OvCommentaire=Windows volume for optical output
fr.OvOuvrir=Ouvrir OpticalVolume
fr.OvRedemarrerSon=Redémarrer le son maintenant pour charger la nouvelle version (coupure de quelques secondes)
fr.OvEchecRegister=L'enregistrement du module audio a échoué (code %1).%n%nOpticalVolume est installé mais ne pourra pas agir tant que le problème persiste. Détails : %2
fr.OvDesinstPartielle=Certaines sorties audio n'ont pas pu être rétablies.%n%nLe module audio est conservé dans %1 pour qu'elles continuent de fonctionner. Pour les rétablir plus tard, lancez :%n%2
fr.OvDesinstEchec=Le rétablissement des sorties audio a échoué (code %1).%n%nSi le son ne fonctionne plus, lancez :%n%2%n%nDétails : %3
fr.OvDesinstRedemarrer=Les sorties audio ont été rétablies, mais le son n'a pas pu être redémarré.%n%nRedémarrez Windows pour terminer la désinstallation d'OpticalVolume.
fr.OvCommentaire=Volume Windows sur sortie optique

[Files]
; Appli publiée (autonome) : exe, framework Windows App SDK, .pri, Assets\. Les .pdb ne sont pas installés.
Source: "{#OvAppDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
; Le moteur est posé à côté de l'appli, qui le cherche là.
Source: "{#OvBuild}\{#OvMoteur}"; DestDir: "{app}"; Flags: ignoreversion
; Module : un dossier par version et empreinte (§ 3.5) ; jamais réécrit, donc jamais verrouillé.
Source: "{#OvBuild}\OpticalVolumeApo.dll"; DestDir: "{app}\Module\{#OvModuleDir}"; Flags: onlyifdoesntexist uninsrestartdelete
Source: "{#OvRoot}\secours\Retirer-OpticalVolume.ps1"; DestDir: "{app}\Secours"; Flags: ignoreversion
Source: "{#OvRoot}\secours\Retirer-OpticalVolume.cmd"; DestDir: "{app}\Secours"; Flags: ignoreversion
; Licence et mentions des composants tiers redistribués.
Source: "{#OvRoot}\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#OvRoot}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#OvRoot}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\OpticalVolume"; Filename: "{app}\OpticalVolume.exe"; Comment: "{cm:OvCommentaire}"

[Run]
; Redémarrage du son : proposé (case cochée) seulement si /register le recommande.
Filename: "{app}\{#OvMoteur}"; Parameters: "/restart-audio"; Description: "{cm:OvRedemarrerSon}"; \
  Flags: postinstall runascurrentuser runhidden waituntilterminated skipifsilent; Check: OvRedemarrageRecommande
; L'appli est lancée sans élévation (postinstall implique runasoriginaluser).
Filename: "{app}\OpticalVolume.exe"; Description: "{cm:OvOuvrir}"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: dirifempty; Name: "{app}\Module"
Type: dirifempty; Name: "{app}"

[Code]
const
  { Dossiers de ProgramData\OpticalVolume conservés à la désinstallation (§ 12, point 5). }
  DossiersGardes = ';secours;sauvegardes;';

var
  RegisterOk: Boolean;
  RedemarrageRecommande: Boolean;

function DossierDonnees(): String;
begin
  Result := ExpandConstant('{commonappdata}\OpticalVolume');
end;

function DossierJournal(): String;
begin
  Result := DossierDonnees() + '\Journal';
end;

function NouvelId(): String;
begin
  { 32 caractères hexadécimaux, ce que le moteur exige pour /result-id. }
  Result := GetMD5OfString(GetDateTimeString('yyyymmddhhnnsszzz', #0, #0) + IntToStr(Random(2147483647)));
end;

function LireResultat(const Id: String; var Json: String): Boolean;
var
  S: AnsiString;
  Chemin: String;
begin
  Chemin := DossierJournal() + '\resultat-' + Id + '.json';
  Result := LoadStringFromFile(Chemin, S);
  if Result then begin
    Json := String(S);
    DeleteFile(Chemin);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Id, Json: String;
begin
  if CurStep = ssPostInstall then begin
    { Enregistrement du module copié : COM, clé produit, ACL, tâche planifiée, purge (§ 3.3.1). }
    Id := NouvelId();
    RegisterOk := Exec(ExpandConstant('{app}\{#OvMoteur}'),
      '/result-id ' + Id + ' /register "' + ExpandConstant('{app}\Module\{#OvModuleDir}\OpticalVolumeApo.dll') + '"',
      '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
    if RegisterOk then begin
      if LireResultat(Id, Json) then
        RedemarrageRecommande := Pos('"restartAudioRecommended":true', Json) > 0;
    end else
      SuppressibleMsgBox(FmtMessage(CustomMessage('OvEchecRegister'), [IntToStr(Code), DossierJournal() + '\opticalvolume.log']), mbError, MB_OK, IDOK);
  end;
end;

function OvRedemarrageRecommande(): Boolean;
begin
  Result := RegisterOk and RedemarrageRecommande;
end;

{ Supprime ProgramData\OpticalVolume sauf les dossiers dont le nom figure dans Gardes
  (liste « ;nom;nom; » en minuscules). Les erreurs sont ignorées : fichier encore ouvert, etc. }
procedure NettoyerDonnees(const Gardes: String);
var
  Racine: String;
  Trouve: TFindRec;
begin
  Racine := DossierDonnees();
  if FindFirst(Racine + '\*', Trouve) then begin
    try
      repeat
        if (Trouve.Name <> '.') and (Trouve.Name <> '..') and
           (Pos(';' + Lowercase(Trouve.Name) + ';', Gardes) = 0) then begin
          if (Trouve.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
            DelTree(Racine + '\' + Trouve.Name, True, True, True)
          else
            DeleteFile(Racine + '\' + Trouve.Name);
        end;
      until not FindNext(Trouve);
    finally
      FindClose(Trouve);
    end;
  end;
  RemoveDir(Racine);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Secours: String;
begin
  { usUninstall : juste avant la suppression des fichiers (exemples CodeDll.iss et
    UninstallCodeExample1.iss d'Inno Setup : « pre-uninstall tasks »). }
  if CurUninstallStep = usUninstall then begin
    { Rétablir les sorties audio avant que la DLL ne disparaisse. La désinstallation n'est
      jamais interrompue : le moteur garantit que les sorties restent fonctionnelles. }
    Secours := DossierDonnees() + '\Secours\Retirer-OpticalVolume.cmd';
    if not Exec(ExpandConstant('{app}\{#OvMoteur}'), '/uninstall /quiet', '',
                SW_HIDE, ewWaitUntilTerminated, Code) then
      Code := -1;

    if Code = 0 then
      NettoyerDonnees(DossiersGardes)
    else if Code = 8 then begin
      { Sorties rétablies et clés supprimées, mais son non redémarré : la DLL reste chargée
        jusqu'au redémarrage de Windows (uninsrestartdelete la supprime alors). }
      NettoyerDonnees(DossiersGardes);
      if not UninstallSilent then
        MsgBox(CustomMessage('OvDesinstRedemarrer'), mbInformation, MB_OK);
    end else if Code = 10 then begin
      { Désinstallation partielle : le module conservé (Conserve) et la clé produit restent. }
      NettoyerDonnees(DossiersGardes + 'conserve;');
      if not UninstallSilent then
        MsgBox(FmtMessage(CustomMessage('OvDesinstPartielle'), [DossierDonnees() + '\Conserve', Secours]), mbInformation, MB_OK);
    end else begin
      { Échec : rien n'est supprimé dans ProgramData, le journal sert au diagnostic. }
      if not UninstallSilent then
        MsgBox(FmtMessage(CustomMessage('OvDesinstEchec'), [IntToStr(Code), Secours, DossierJournal() + '\opticalvolume.log']), mbError, MB_OK);
    end;
  end;
end;
