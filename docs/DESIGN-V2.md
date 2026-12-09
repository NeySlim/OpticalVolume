# OpticalVolume v2 — conception : interface WinUI 3 et installeur Inno Setup

Statut : conception, rédigée le 9/12/2026. Aucun code n'est écrit à cette étape.

Ce document complète `docs/DESIGN.md`, qui reste la référence pour le module audio (APO), les clés de registre, la sauvegarde et la restauration, les codes de sortie existants et le banc de test. En cas de contradiction sur un sujet traité ici (interface, installation, désinstallation, moteur de configuration, journal de diagnostic, compilation), **ce document l'emporte**. Les sections 17 et 18 de `DESIGN.md` gardent la priorité sur tout ce qui touche au fonctionnement interne du module.

Conventions :
- **[Sx]** renvoie à une source de la section 0, consultée les 8 et 9/12/2026 ;
- **[vérifié machine]** signale une lecture faite sur le poste du propriétaire (Windows 11 Insider 26300), en lecture seule ;
- **[supposé]** signale une hypothèse non vérifiée, qui doit être levée dans le lot indiqué ;
- « epx » désigne les pixels effectifs (indépendants de la mise à l'échelle) ;
- les textes entre « » sont les textes exacts de l'interface.

---

## 0. Sources

| Réf. | Page | Ce qui en est tiré |
|---|---|---|
| S1 | https://www.nuget.org/packages/Microsoft.WindowsAppSDK | Dernière stable **2.7.2** (8/12/2026), précédente 2.7.0 (17/11/2026). Métapaquet qui dépend de AI, Base, DWrite, Foundation, InteractiveExperiences, ML, Runtime, Search, Widgets et WinUI (≥ 2.7.2). |
| S2 | https://www.nuget.org/packages/Microsoft.WindowsAppSDK.WinUI | 2.7.2, cible net6.0-windows10.0.17763. Dépend de Microsoft.Web.WebView2 ≥ 1.0.3719.77, Base, Foundation et InteractiveExperiences ≥ 2.7.2. |
| S3 | https://www.nuget.org/packages/Microsoft.WindowsAppSDK.Base | 2.7.2. Dépend de Microsoft.Windows.SDK.BuildTools ≥ 10.0.26100.4654 et de Microsoft.Windows.SDK.BuildTools.MSIX ≥ 1.7.251221100. |
| S4 | https://www.nuget.org/packages/Microsoft.WindowsAppSDK.Runtime | 2.7.2, 164,69 Mo (paquet NuGet, pas la taille installée). |
| S5 | https://www.nuget.org/packages/Microsoft.Windows.CsWinRT | Stable 2.3.1 (22/07/2026) ; 3.0.0-preview.261104.1 en préversion. |
| S6 | https://www.nuget.org/packages/CommunityToolkit.WinUI.Controls.SettingsControls | 8.3.261208, dépend de Microsoft.WindowsAppSDK.WinUI ≥ 1.8.260204000. |
| S7 | https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-channels (tableau des versions, mis à jour le 8/12/2026) | 2.0 : sortie le 29/04/2026, dernier correctif 2.7.2 (8/12/2026), « Current », servie jusqu'au 29/04/2027. 1.8 : dernier correctif 1.8.260921001, **fin de service le 24/09/2026**. |
| S8 | https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-2-0?pivots=stable | Versionnage sémantique (numéro égal à celui de NuGet) et SystemBackdropElement. Window.Width/Height/MinWidth et Window.PlacementId ne figurent que dans les préversions expérimentales. 2.7.2 : mise à jour de Windows ML. |
| S9 | https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps (20/11/2026) | `WindowsAppSDKSelfContained=true` copie le framework dans la sortie, sans programme d'amorçage. « .NET apps need to be published as self-contained ». Pas de fichier unique sans extraction. |
| S10 | https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app (20/11/2026) | `WindowsPackageType=None`. L'autonome augmente nettement la taille. Le fichier unique exige EnableMsixTooling et IncludeAllContentForSelfExtract, puis s'extrait dans un dossier temporaire. Inno Setup est cité comme alternative. |
| S11 | https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/project-properties (20/11/2026) | WindowsAppSdkBootstrapInitialize, WindowsAppSdkDeploymentManagerInitialize (à mettre à false si Main/Singleton ne sert pas), UseWinUI, EnableMsixTooling. |
| S12 | https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-6 | Prise en charge de PublishAot. Exige CsWinRT ≥ 2.1.1 et WindowsSdkPackageVersion. Classes WinRT `partial`. `{Binding}` impose d'enraciner les types. Blocs unsafe autorisés. WebView2 non compatible AOT. |
| S13 | https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-single-instance (10/09/2026) | DISABLE_XAML_GENERATED_MAIN, Program.Main, InitializeComWrappers, AppInstance.FindOrRegisterForKey, RedirectActivationToAsync. Problèmes connus si l'application est rognée. |
| S14 | https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/ (3/12/2026) | Prérequis : charge de travail « Desktop development with C++ ». `dotnet publish -r win-x64 -c Release`. « Windows: No built-in COM ». |
| S15 | https://learn.microsoft.com/en-us/dotnet/standard/native-interop/comwrappers-source-generation | [GeneratedComInterface], [GeneratedComClass], StrategyBasedComWrappers, [PreserveSig]. |
| S16 | https://dotnet.microsoft.com/en-us/download/dotnet/10.0 | SDK **10.0.405** (8/12/2026, runtime 10.0.16). Bande 1xx : 10.0.116. |
| S17 | https://learn.microsoft.com/en-us/windows/apps/develop/title-bar (14/10/2026) | ExtendsContentIntoTitleBar. AppWindow.SetIcon n'accepte que du .ico. AppWindow compte en pixels physiques (RasterizationScale). AppInfo.Current.DisplayInfo exige une identité de package. |
| S18 | https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/title-bar | Contrôle TitleBar (depuis 1.7) : Title, Subtitle, IconSource, SetTitleBar. Exemple avec `<MicaBackdrop Kind="Base"/>`. Zone de glisser automatique depuis 2.1.3. |
| S19 | https://learn.microsoft.com/en-us/windows/apps/design/style/mica | Repli en couleur pleine (sous la build 22000, transparence désactivée, économiseur de batterie, fenêtre inactive). LayerFillColorDefaultBrush et disposition en cartes. |
| S20 | https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.media.imaging.rendertargetbitmap | RenderAsync et GetPixelsAsync en BGRA8. Les Popup (donc ContentDialog) et les éléments Collapsed ne sont pas capturés ; un élément de l'arbre hors écran l'est. |
| S21 | https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/mrtcore/localize-strings | Strings/<langue>/Resources.resw, x:Uid, syntaxe `Nom.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name`, ResourceLoader. Sans package : PRI à côté de l'exe, langue d'affichage du système. |
| S22 | https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings-app | ms-settings:sound, ms-settings:sound-devices, `ms-settings:sound-properties?endpointId={0.0.0.00000000}.{…}`, ms-settings:appsfeatures. |
| S23 | https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.overlappedpresenter (28/07/2026, valable pour 2.0) | PreferredMinimumWidth/Height, IsResizable, IsMaximizable… (l'unité n'est pas précisée). |
| S24 | https://jrsoftware.org/files/is6-whatsnew.htm | Inno **6.7.4** (28/10/2026, corrige une double libération d'objets COM) ; 6.7.3 (26/05/2026). 6.6.0 : `WizardStyle=modern dynamic`. x64compatible depuis 6.3.0. |
| S25 | https://jrsoftware.org/ishelp/topic_scriptevents.htm | PrepareToInstall, CurStepChanged (ssInstall, ssPostInstall, ssDone), InitializeUninstall (peut renvoyer False), CurUninstallStepChanged (usAppMutexCheck, usUninstall, usPostUninstall, usDone). |
| S26 | https://jrsoftware.org/ishelp/topic_runsection.htm | [UninstallRun] s'exécute « as the first step of uninstallation ». Drapeaux postinstall, runascurrentuser, runasoriginaluser (implicite avec postinstall), runhidden, waituntilterminated, skipifsilent, unchecked, nowait. RunOnceId. Aucun moyen documenté de lire le code de sortie. |
| S27 | https://jrsoftware.org/ishelp/topic_filessection.htm | ignoreversion, onlyifdoesntexist, restartreplace, uninsrestartdelete, uninsneveruninstall. |
| S28 | https://jrsoftware.org/ishelp/topic_compilercmdline.htm et https://jrsoftware.org/ishelp/topic_isppcc.htm | ISCC : codes 0, 1, 2 ; `/O`, `/F`, `/Q` ; ISPP : `/D<nom>=<valeur>`. |
| S29 | https://jrsoftware.org/ishelp/topic_setup_wizardsmallimagefile.htm | .bmp et .png avec transparence. Plusieurs fichiers séparés par des virgules (choix selon le DPI). Au-delà de 58×58 recommandé. Tailles revues en 6.6.0. |

Faits relevés sur la machine (lecture seule, 8–9/12/2026) [vérifié machine] :
- `dotnet --list-sdks` ne renvoie rien. Runtimes présents : Microsoft.NETCore.App 6.0.36, 8.0.34 et 9.0.23 ; WindowsDesktop.App 6.0.36 et 9.0.23. **.NET 10 est absent.**
- ISCC est introuvable : Inno Setup n'est pas installé.
- Runtimes Windows App SDK installés : 1.8 et 2.x jusqu'à **2.7.0.0**. Le déploiement autonome retenu (§ 6.3) rend ce point sans objet.
- Edge est présent (158.0.4370.61) : `C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe`.
- La v1 est installée : `HKLM\SOFTWARE\OpticalVolume` (Version 1.0.0), deux sorties sous `Endpoints` ({191b9fd5-…}, {cc86976d-…}) et l'entrée `Uninstall\OpticalVolume`. Fichiers : `OpticalVolume.exe` (326 656 octets), `OpticalVolumeApo.dll` (235 520 octets), `Secours\*`.
- ACL : `HKLM\SOFTWARE\OpticalVolume` hérite de « Utilisateurs : ReadKey ». En revanche, `C:\ProgramData\OpticalVolume\Journal` hérite de « Utilisateurs : **Write** » (ACL par défaut de ProgramData). Voir § 3.6.
- En-têtes du SDK Windows 10.0.26100.0 : IMMDeviceEnumerator `A95664D2-9614-4F35-A746-DE8DB63617E6`, IMMNotificationClient `7991EEC9-7E89-4D85-8390-6C703CEC60C0`, IAudioEndpointVolume `5CDF2C82-841E-4546-9722-0CF74078229A`, IAudioEndpointVolumeCallback `657804FA-D6AD-4496-8A60-352752AF4F89`.

---

## 1. Objectifs et périmètre

La v2 remplace l'interface WinForms et l'auto-installation de la v1 par :
1. **une application WinUI 3** non empaquetée, au style de Paramètres de Windows 11 (« OpticalVolume.exe ») ;
2. **un moteur** sans interface, élevé à la demande (« OpticalVolumeMoteur.exe »), qui reprend la logique éprouvée de `src/config` ;
3. **un vrai installeur Inno Setup** (« OpticalVolume-2.0.0-setup.exe ») qui gère la première installation, la mise à jour (y compris quand la DLL est verrouillée par audiodg), la désinstallation (y compris depuis Paramètres > Applications) et la migration depuis la v1 ;
4. un logo ;
5. une version unique pour tous les binaires ;
6. des réglages : journal de diagnostic, suivi de l'adaptateur.

Le module audio (`OpticalVolumeApo.dll`) ne change que sur trois points : la source du réglage de journal (§ 5.1), deux nouvelles clés dans le fichier d'état (§ 5.2) et un VERSIONINFO alimenté par la version unique (§ 7.6). Le traitement audio, les CLSID, FxProperties, la sauvegarde et la restauration sont inchangés.

Hors périmètre : signature, CI, licence, MSIX, Microsoft Store, mise à jour automatique, traduction effective (seule la structure de ressources est prête), plafond, courbe, balance, lancement au démarrage (§ 5.4).

---

## 2. Versions des outils

| Outil / paquet | Version retenue | Source | Remarque |
|---|---|---|---|
| SDK .NET | **10.0.405** (winget `Microsoft.DotNet.SDK.10`) | S16 | Absent de la machine : le propriétaire l'installe (lot 0). `global.json` fixe `10.0.405` avec `rollForward: latestFeature`. |
| Microsoft.WindowsAppSDK | **2.7.2** | S1, S7 | **Écart avec l'hypothèse de départ** (« runtime 1.8 présent ») : la 1.8 n'est plus servie depuis le 24/09/2026 (S7). Sans conséquence ici : le déploiement est autonome, les runtimes installés sur la machine ne servent pas. |
| Microsoft.Windows.CsWinRT | celle qu'apporte le SDK .NET 10 et Windows App SDK (pas de référence explicite) | S5, S12 | La version 2.3.1 répond à l'exigence « ≥ 2.1.1 » de l'AOT. On n'ajoute une référence explicite à 2.3.1 que si la compilation AOT l'exige. |
| Microsoft.Windows.SDK.BuildTools | transitive (≥ 10.0.26100.4654) | S3 | — |
| Inno Setup | **6.7.4** (6.7.3 acceptée) | S24 | 6.7.4 corrige une double libération d'objets COM. Le script exige ≥ 6.6.0 (`modern dynamic`). Le propriétaire vérifie ce que propose winget (`winget show JRSoftware.InnoSetup`). |
| Visual Studio Build Tools (cl, link, rc) | inchangé (celui de la v1, trouvé par vswhere) | DESIGN.md § 11.2, S14 | Également requis par Native AOT (« Desktop development with C++ »). |
| csc (.NET Framework 4.8) | inchangé | build.ps1 | Pour le moteur, en C# 5. |
| Edge (headless) | celui du système | [vérifié machine] | Sert seulement à régénérer le logo (§ 6.4). Les sorties sont versionnées. |
| CommunityToolkit SettingsControls | **non utilisé** | S6 | Écarté : une dépendance de plus et un risque AOT, pour une carte qui tient en 15 lignes de XAML (§ 4.4). |

---

## 3. Architecture

### 3.1 Composants installés

```
C:\Program Files\OpticalVolume\            ({autopf}\OpticalVolume, fixe, identique à la v1)
  OpticalVolume.exe                         appli WinUI 3, autonome, AOT, asInvoker
  OpticalVolumeMoteur.exe                   moteur csc / .NET Framework 4.8, sans interface
  *.dll, *.pri, Microsoft.UI.Xaml\…          framework Windows App SDK autonome (publication)
  Assets\OpticalVolume.ico, Assets\Logo-*.png
  Module\2.0.0-1a2b3c4d\OpticalVolumeApo.dll  module audio, dossier nommé « version-empreinte »
  Secours\Retirer-OpticalVolume.ps1, .cmd
  unins000.exe, unins000.dat                 désinstalleur Inno

C:\ProgramData\OpticalVolume\
  Etat\{guid}.txt, Etat\trace-<pid>.log     écrits par le module (ACL v1 inchangée)
  Journal\opticalvolume.log                  journal du moteur
  Journal\resultat-<id>.json                 résultats du moteur pour l'appli (§ 3.4)
  Sauvegardes\…                              exports .reg (v1, inchangé)
  Secours\Retirer-OpticalVolume.ps1, .cmd    copie durable du script de secours (§ 3.5)
  Conserve\OpticalVolumeApo.dll              seulement après une désinstallation partielle (§ 3.5)
```

Le dossier d'installation est **fixe** (`DisableDirPage=yes`). Il doit rester protégé en écriture, puisque audiodg charge une DLL qui s'y trouve. C'est aussi le dossier de la v1, ce qui simplifie la migration.

### 3.2 Partage des rôles

| Action | Qui la fait | Élévation |
|---|---|---|
| Lire l'état (sorties, FxProperties, clé produit, fichiers d'état, volume) | Appli | **aucune** : HKLM\SOFTWARE est lisible par Utilisateurs [vérifié machine] ; la v1 lisait déjà FxProperties sans élévation |
| Activer ou désactiver une sortie, redémarrer le son, régler le journal | Appli → moteur | un UAC par action (le moteur est lancé avec `runas`) |
| Copier les fichiers, raccourcis, entrée Désinstaller | Inno | installeur élevé (`PrivilegesRequired=admin`) |
| Enregistrer le module (COM, clé produit, ACL, purge des anciens modules) | Inno → moteur `/register` | hérite de l'élévation d'Inno |
| Retirer le module de toutes les sorties avant la suppression des fichiers | Inno (désinstalleur) → moteur `/uninstall` | hérite de l'élévation du désinstalleur |
| Supprimer les fichiers, l'entrée Désinstaller, les raccourcis | Inno | — |

Règles :
- **L'appli n'écrit jamais dans HKLM ni dans Program Files.**
- **Le moteur ne copie ni ne supprime jamais rien dans Program Files**, à une exception près : la purge des anciens `Module\*` et de l'ancienne DLL v1 (§ 3.5).
- **Inno ne touche jamais au registre audio ni au COM.** Il passe toujours par le moteur.

### 3.3 Le moteur (`OpticalVolumeMoteur.exe`)

Il provient de `src/config` sans `MainForm.cs`, sans la partie interface de `Texts.cs`, sans `Elevation.cs` côté interface, et sans les ressources embarquées (DLL et scripts), puisqu'Inno pose les fichiers. Il reste en C# 5 compilé par csc pour .NET Framework 4.8, inclus dans Windows : aucun runtime à installer, petit exe, et le code testé de la v1 est conservé.

- **Cible** : `/target:winexe`, donc aucune console ne s'ouvre.
- **Manifeste** : `asInvoker`. Le moteur refuse lui-même avec le code 5 hors simulation s'il n'est pas élevé, comme en v1. La simulation tourne sans élévation.
- **Ressource de version** : FileDescription = « OpticalVolume », texte affiché par l'UAC ; ProductName = « OpticalVolume » ; icône du logo.
- **Mutex** : `Global\OpticalVolume.Moteur` (en v1 : `Local\OpticalVolume.Config`, détenu par l'interface WinForms). Si le mutex est pris, le moteur attend jusqu'à 30 s, puis rend le code 11.

#### 3.3.1 Ligne de commande

```
OpticalVolumeMoteur.exe [/simulate <dossier>] [/result-id <32 hex>] <verbe> [arguments]

  /register "<chemin complet de OpticalVolumeApo.dll>"
  /install {guid} [{guid}…] [/replace] [/restart-audio]
  /remove  {guid} [{guid}…] [/restart-audio]
  /restart-audio
  /set-trace 0|1|2 [/restart-audio]
  /uninstall [/quiet]
```

| Verbe | Effet | Inchangé / nouveau |
|---|---|---|
| `/register <dll>` | Le chemin est vérifié : absolu, sous `<InstallDir>\Module\`, nom `OpticalVolumeApo.dll`, fichier présent (sinon 9). Ensuite : 1) dossiers ProgramData et ACL (§ 3.6) ; 2) clés COM et AudioProcessingObjects (DESIGN.md § 8.2) avec `InprocServer32` = ce chemin ; 3) clé produit : `InstallDir` (dossier parent du moteur), `Version` (version du moteur), `ModulePath` ; 4) copie de `<InstallDir>\Secours\*` vers `%ProgramData%\OpticalVolume\Secours\` ; 5) si des sorties sont installées et que `ModulePath` a changé, `Pending\Module` et `restartAudioRecommended=true` ; 6) purge des anciens modules (§ 3.5). | nouveau (remplace l'auto-copie de `Install`) |
| `/install` | Comme en v1 (`InstallEndpoint`), précédé d'un contrôle : module enregistré et fichier `ModulePath` présent, sinon **6**. Écrit `Pending\{guid}` = « install ». Avec `/restart-audio` : redémarre le son ensuite. | modifié |
| `/remove` | Comme en v1 (`RemoveEndpoint` et Backup.Restore). Écrit `Pending\{guid}` = « remove ». | modifié |
| `/restart-audio` | AudioService.Restart (v1). En cas de succès : vide `Pending`, écrit `LastAudioRestartUtc` et relance la purge des anciens modules. Code 8 en cas d'échec. | modifié |
| `/set-trace n` | Écrit `TraceLevel` (DWORD) dans la clé produit, ou le supprime pour 0. Écrit `Pending\Trace`. | nouveau |
| `/uninstall` | Comme en v1 : retrait des sorties connues, balayage des autres, redémarrage du son, suppression des clés COM et produit. **Sans** suppression de fichiers ni d'entrée Désinstaller. Si une sortie ne peut pas être nettoyée : repli vers Conserve et code **10** (§ 3.5). `/quiet` est accepté et ignoré (le moteur n'a pas d'interface). | modifié |

Les sous-clés de `HKLM\SOFTWARE\OpticalVolume` ajoutées en v2 :

| Nom | Type | Écrit par | Sens |
|---|---|---|---|
| `ModulePath` | REG_SZ | `/register` | Chemin de la DLL enregistrée (identique à `InprocServer32`). |
| `TraceLevel` | REG_DWORD | `/set-trace` | 0 ou absent : désactivé ; 1 : complet (événements et fichier) ; 2 : fichier seul (§ 5.1). |
| `LastAudioRestartUtc` | REG_SZ (`aaaa-mm-jjThh:mm:ssZ`) | `/restart-audio`, `/install /restart-audio`… | Dernier redémarrage du son fait par le moteur. |
| `Pending\<nom>` | REG_SZ (`install`/`remove`/`module`/`trace` + `;` + date UTC) | moteur | Changement qui attend un redémarrage du son. Vidé par `/restart-audio`. **Ignoré par l'appli si la date précède le démarrage de Windows** (`Environment.TickCount64`), puisqu'un redémarrage de Windows applique tout. |
| `Conserve` | REG_DWORD 1 | `/uninstall` partiel | Le module a été déplacé dans `%ProgramData%\OpticalVolume\Conserve`. |

#### 3.3.2 Codes de sortie

Les codes de la v1 sont inchangés (DESIGN.md § 9.3). Ajouts :

| Code | Nom (`ExitCodes`) | Sens |
|---|---|---|
| 0 | Success | — |
| 1 | Unexpected | exception ; détail dans le journal |
| 2 | SlotOccupied | emplacement occupé, `/replace` nécessaire |
| 3 | CompositeKey | clé composite non prise en charge |
| 4 | EndpointNotFound | sortie introuvable |
| 5 | AccessDenied | non élevé, ou accès refusé |
| **6** | ModuleNotRegistered | `/install` sans module enregistré, ou `ModulePath` absent du disque |
| 7 | (réservé, jamais utilisé) | — |
| 8 | AudioRestartFailed | réglage écrit, mais le redémarrage du son a échoué |
| 9 | InvalidArguments | arguments refusés |
| **10** | PartialUninstall | désinstallation partielle : sorties non nettoyées, module conservé dans ProgramData |
| **11** | Busy | une autre opération du moteur est en cours depuis plus de 30 s |

#### 3.3.3 Résultat lisible par machine

Un processus lancé avec `runas` ne peut pas renvoyer sa sortie standard à son parent. Le moteur écrit donc son résultat dans un fichier. Si `/result-id <id>` est fourni (32 caractères hexadécimaux, sinon code 9), il écrit `%ProgramData%\OpticalVolume\Journal\resultat-<id>.json` : d'abord en `.tmp`, puis par renommage. Le chemin est fixé par le moteur, jamais fourni par l'appelant. Le dossier est protégé (§ 3.6) et lisible par Utilisateurs. JSON compact, UTF-8 sans BOM, clés anglaises comme dans le fichier d'état :

```json
{"format":1,"verb":"install","exitCode":0,"message":"","engineVersion":"2.0.0",
 "endpoints":[{"id":"{191b9fd5-2f91-459e-876f-d086ded8fe5f}","outcome":"installed","exitCode":0,"message":""}],
 "audioRestarted":true,"restartAudioRecommended":false,"warnings":[]}
```

- `outcome` prend l'une des valeurs `installed`, `alreadyInstalled`, `replaced`, `removed`, `notInstalled`, `failed` ou `kept`.
- `message` est le texte français du journal du moteur ; l'appli ne l'affiche que dans « Détails ».
- Le JSON est écrit sans espaces, ce qui permet à Inno de le lire par `Pos('"restartAudioRecommended":true', …)`.
- Il est produit par une petite classe d'écriture JSON en C# 5 (échappement de `"`, `\` et des caractères de contrôle).
- Le moteur supprime les `resultat-*.json` de plus de 24 h à chaque exécution.

Côté appli :
- elle génère l'id (`Guid.NewGuid().ToString("N")`) ;
- elle lance le moteur (`UseShellExecute=true`, `Verb="runas"`), puis attend la fin du processus de façon asynchrone ;
- elle lit le fichier, le désérialise avec un `JsonSerializerContext` généré par les sources (compatible AOT), puis le supprime ;
- si le fichier manque, elle se contente du code de sortie ;
- une `Win32Exception` de NativeErrorCode 1223 (ERROR_CANCELLED) signifie que l'UAC a été refusé : InfoBar « Action annulée » (§ 4.6).

#### 3.3.4 Journal du moteur

Format v1 inchangé : `aaaa-mm-jjThh:mm:ssZ [verbe] message`, dans `Journal\opticalvolume.log`. Quand le fichier dépasse 1 Mo, il est renommé en `opticalvolume.1.log` (une seule génération conservée).

### 3.4 Lecture de l'état par l'appli

L'appli calcule l'état sans élévation, à partir des sources suivantes :
1. **Core Audio** (COM généré par les sources, § 6.2) : liste des sorties Render (tous les états), DeviceState, volume matériel (`QueryHardwareSupport`, `GetVolumeRange`), volume courant et sourdine. Rappels `IAudioEndpointVolumeCallback` et `IMMNotificationClient`.
2. **Registre MMDevices** : noms (`Render\{guid}\Properties`), FxProperties (emplacement, occupant, clé composite, améliorations désactivées, prototype) — même logique que `Endpoints.cs`.
3. **Clé produit** : `Endpoints\{guid}`, `ModulePath`, `TraceLevel`, `Pending`, `LastAudioRestartUtc`, `Conserve`.
4. **Fichiers d'état** `Etat\{guid}.txt` (`StatusFile.cs`), avec les nouvelles clés `modulePath` et `moduleVersion` (§ 5.2).

La logique pure (entrées ci-dessus → état d'affichage, § 4.5) tient dans une classe `CalculEtat` sans dépendance WinUI, testée par `tests/Logique` (§ 8.1).

Rafraîchissement :
- `IMMNotificationClient` (ajout ou retrait, état, sortie par défaut) ;
- `FileSystemWatcher` sur `Etat` et sur `Journal` (résultats), filtré et regroupé sur 300 ms ;
- rappel de volume pour les sorties actives ;
- relecture complète au retour au premier plan (`Activated`) et sur F5 ;
- pas de minuterie permanente.

Les rappels COM arrivent sur des fils MTA ; ils sont renvoyés vers le fil de l'interface par `DispatcherQueue.TryEnqueue`.

### 3.5 Le module sur disque : nom par empreinte, mise à jour sans verrou

Problème : audiodg tient `OpticalVolumeApo.dll` ouverte. En v1, `ReplaceFile` renommait le fichier puis programmait sa suppression.

**Décision** : chaque version du module est posée dans un dossier qui lui est propre, `{app}\Module\<version>-<sha8>\OpticalVolumeApo.dll`, où `<sha8>` correspond aux 8 premiers caractères hexadécimaux (minuscules) du SHA-256 de la DLL. Ce nom est calculé par build.ps1 et passé à ISCC (`/DOvModuleDir=…`).
- Inno pose ce fichier avec `onlyifdoesntexist uninsrestartdelete` (S27). Un dossier neuf n'est jamais verrouillé, donc la copie ne peut pas échouer. Réinstaller la même version ne réécrit rien.
- Puis Inno appelle le moteur avec `/register "<ce chemin>"`. `InprocServer32` change de chemin. Les FxProperties ne contiennent que le CLSID et ne bougent pas.
- La nouvelle version est chargée au prochain démarrage d'audiodg : redémarrage du son proposé par Inno (case cochée, § 7.4) ou par l'appli, sinon au prochain démarrage de Windows.

**Purge des anciens modules** (moteur, à chaque `/register` et `/restart-audio` réussi). Pour chaque fichier candidat :
- les candidats sont : chaque dossier `<InstallDir>\Module\*` autre que celui de `ModulePath`, l'ancienne `<InstallDir>\OpticalVolumeApo.dll` (v1), les restes `*.old-*` et `*.new-*` de la v1, et `%ProgramData%\OpticalVolume\Conserve\` si `ModulePath` n'y pointe pas ;
- le moteur tente `File.Delete` ;
- si le fichier est verrouillé, il appelle `MoveFileEx(…, MOVEFILE_DELAY_UNTIL_REBOOT)` (code v1 de `DeleteOrSchedule`) ;
- les dossiers vides sont ensuite supprimés ;
- la purge ne rend jamais d'erreur : un échec est journalisé et ajouté à `warnings`.

[supposé] Entre `/register` et le redémarrage du son, une instance déjà chargée garde l'ancienne DLL, tandis qu'un nouveau graphe audio ouvert dans le même audiodg pourrait charger la nouvelle. Deux versions coexisteraient alors dans le même processus, chacune avec ses propres variables globales, et écriraient le même `Etat\{guid}.txt`. Il est aussi possible que COM garde en cache l'ancien chemin jusqu'au redémarrage d'audiodg. Les deux cas restent sans danger pour le son (chaque instance applique la même formule), mais ils justifient de proposer le redémarrage du son par défaut. À observer au lot 8.

**Désinstallation partielle.** Si `/uninstall` ne parvient pas à rétablir une sortie (FxProperties inaccessibles, restauration refusée…), il doit garantir qu'aucune sortie ne pointera vers une DLL supprimée par Inno. Il :
1. crée `%ProgramData%\OpticalVolume\Conserve\` avec une ACL protégée (§ 3.6) ;
2. y copie la DLL de `ModulePath` ;
3. repointe `InprocServer32` vers cette copie ;
4. écrit `ModulePath` et `Conserve=1` ;
5. conserve la clé produit, les `Endpoints\{guid}` restants et les clés COM ;
6. rend 10 avec `outcome:"kept"` pour les sorties concernées.

Une réinstallation ultérieure repointe vers `{app}\Module\…` et purge `Conserve`. Le script de secours, copié dans `%ProgramData%\OpticalVolume\Secours\` par `/register`, reste disponible après la désinstallation.

### 3.6 ACL des dossiers ProgramData

Le moteur tourne en administrateur et écrit dans ProgramData ; audiodg pourrait charger une DLL depuis `Conserve`. Or ProgramData donne par défaut « Utilisateurs : Write » aux sous-dossiers [vérifié machine sur `Journal`]. Dans chaque dossier, un utilisateur pourrait donc déposer un fichier ou un lien avant le moteur.

| Dossier | ACL posée par `/register` (et `/uninstall` pour Conserve) |
|---|---|
| `OpticalVolume\Etat` | inchangée (v1) : héritage, avec en plus Modifier pour S-1-5-19 et pour le SID d'Audiosrv |
| `OpticalVolume\Journal` | **protégée** : SYSTEM et Administrateurs Contrôle total ; Utilisateurs Lecture et exécution |
| `OpticalVolume\Secours` | protégée, comme Journal |
| `OpticalVolume\Conserve` | protégée : SYSTEM et Administrateurs Contrôle total ; Utilisateurs et S-1-5-19 (LOCAL SERVICE) Lecture et exécution. Si le dossier existe déjà, son propriétaire doit être Administrateurs ou SYSTEM ; sinon le moteur le supprime puis le recrée. |
| `OpticalVolume\Sauvegardes` | protégée, comme Journal (les exports .reg peuvent contenir des CLSID tiers) |

Le résultat JSON est créé avec `FileMode.CreateNew` après suppression d'un éventuel fichier homonyme. Comme le dossier est protégé, un lien préparé par un utilisateur est impossible.

---

## 4. Interface (application WinUI 3)

### 4.1 Principes

- **Une seule page**, sans NavigationView : l'appli a une seule fonction. Le style suit Paramètres : titre, puis sections faites de cartes.
- `TitleBar` (S18) avec icône et titre ; `MicaBackdrop Kind="Base"` (S18, S19) ; contenu dans un `ScrollViewer` avec `MaxWidth=1000` epx, centré.
- **Thème** : celui du système, sans réglage dans l'appli. Le changement de thème s'applique en direct (ressources `ThemeResource` uniquement). `--theme` ne sert qu'aux captures (§ 8.2).
- **Taille** : la fenêtre s'ouvre à 880 × 760 epx, centrée sur la zone de travail de l'écran qui contient le curseur. Comme AppWindow compte en pixels physiques (S17), on multiplie par `XamlRoot.RasterizationScale`, ou par le DPI de l'écran (`GetDpiForWindow`) avant le premier rendu. Minimum : 520 × 480 epx, via `OverlappedPresenter.PreferredMinimumWidth/Height` (S23). L'unité n'est pas documentée : on suppose des pixels physiques, à vérifier au lot 4. La taille n'est pas mémorisée.
- **Instance unique** (S13) : `Program.Main` avec `DISABLE_XAML_GENERATED_MAIN`. `AppInstance.FindOrRegisterForKey("OpticalVolume.Interface")` : si l'instance n'est pas la première, `RedirectActivationToAsync`, puis la première instance remet sa fenêtre au premier plan (`SetForegroundWindow` sur le HWND et restauration si elle est réduite). La première instance crée aussi le mutex nommé `OpticalVolume.Interface`, que l'installeur surveille (`AppMutex`, § 7.4). En mode `--capture`, l'appli ne s'inscrit pas et ne prend pas le mutex.
- **Icône de fenêtre** : `AppWindow.SetIcon("<dossier de l'exe>\Assets\OpticalVolume.ico")` (.ico seulement, S17) ; `ApplicationIcon` dans le csproj pour l'exe.
- **Langue** : tous les textes viennent de `Strings/fr-FR/Resources.resw` (x:Uid dans le XAML, `ResourceLoader` dans le code, S21). La langue par défaut du projet est `fr-FR`. En mode non empaqueté, la langue d'affichage du système sélectionne la ressource ; sans `en-US`, le français s'affiche partout.
- **Compatibilité AOT** : `x:Bind` uniquement (aucun `{Binding}`), classes WinRT `partial` (S12), JSON généré par les sources, COM généré par les sources (§ 6.2).

### 4.2 Structure de la page

```
[TitleBar : icône · « OpticalVolume » · sous-titre (« Démonstration » / « Simulation »)]
 Volume Windows sur sortie optique                                   (TitleTextBlockStyle)
 Sur une sortie numérique (optique, HDMI, USB), Windows laisse…     (BodyTextBlockStyle, secondaire)

 [InfoBar(s) globales : en attente de redémarrage, module absent, prototype, sortie effacée, erreur]

 Sorties                                                             (BodyStrongTextBlockStyle, titre de section)
 ┌──────────────────────────────────────────────────────────────────────┐
 │ (icône)  Haut-parleurs                                  Activé  [●━] │  carte de sortie
 │          Realtek USB Audio · Optique                                  │
 │          ● Actif — le curseur de volume de Windows règle cette sortie.│
 │          Niveau appliqué : −23,5 dB                                    │
 └──────────────────────────────────────────────────────────────────────┘
 ┌ Autres sorties ─────────────────────────────────────────────── (v) ┐  Expander, replié
 │ cartes des sorties non éligibles ou absentes, interrupteur désactivé │
 └──────────────────────────────────────────────────────────────────────┘

 Diagnostic                                                          (Expander, replié)
   Journal de diagnostic du module                                [━○]
   [Ouvrir le dossier du journal] [Copier le rapport de diagnostic] [Redémarrer le son]

 À propos
   OpticalVolume 2.0.0 · module audio 2.0.0
   Script de secours : C:\ProgramData\OpticalVolume\Secours\Retirer-OpticalVolume.cmd
   [Ouvrir le dossier des données]  [Désinstaller…]
```

Sous 640 epx de largeur, l'interrupteur passe sous le texte de la carte (`VisualStateManager`, `AdaptiveTrigger MinWindowWidth=640`).

### 4.3 Squelette XAML (indicatif)

```xml
<Window x:Class="OpticalVolume.FenetrePrincipale"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:local="using:OpticalVolume">
  <Window.SystemBackdrop>
    <MicaBackdrop Kind="Base"/>
  </Window.SystemBackdrop>

  <Grid x:Name="Racine">
    <Grid.RowDefinitions>
      <RowDefinition Height="Auto"/>
      <RowDefinition Height="*"/>
    </Grid.RowDefinitions>

    <TitleBar x:Name="BarreTitre" x:Uid="BarreTitre"
              IsBackButtonVisible="False" IsPaneToggleButtonVisible="False">
      <TitleBar.IconSource>
        <ImageIconSource ImageSource="ms-appx:///Assets/Logo-32.png"/>
      </TitleBar.IconSource>
    </TitleBar>

    <ScrollViewer Grid.Row="1" HorizontalScrollMode="Disabled">
      <StackPanel MaxWidth="1000" Padding="36,8,36,36" Spacing="4">
        <TextBlock x:Uid="EnTete" Style="{StaticResource TitleTextBlockStyle}"
                   AutomationProperties.HeadingLevel="Level1"/>
        <TextBlock x:Uid="Introduction" Style="{StaticResource BodyTextBlockStyle}"
                   Foreground="{ThemeResource TextFillColorSecondaryBrush}"
                   TextWrapping="WrapWholeWords" Margin="0,4,0,12"/>

        <StackPanel x:Name="InfoBars" Spacing="8"/>

        <TextBlock x:Uid="SectionSorties" Style="{StaticResource BodyStrongTextBlockStyle}"
                   AutomationProperties.HeadingLevel="Level2" Margin="1,24,0,8"/>
        <ItemsRepeater ItemsSource="{x:Bind Vue.Sorties}"
                       ItemTemplate="{StaticResource ModeleCarteSortie}">
          <ItemsRepeater.Layout><StackLayout Spacing="4"/></ItemsRepeater.Layout>
        </ItemsRepeater>

        <Expander x:Uid="AutresSorties" HorizontalAlignment="Stretch"
                  HorizontalContentAlignment="Stretch" Margin="0,4,0,0"> … </Expander>

        <TextBlock x:Uid="SectionDiagnostic" … />
        <Expander x:Name="Diagnostic" x:Uid="Diagnostic" … > … </Expander>

        <TextBlock x:Uid="SectionAPropos" … />
        <Grid Style="{StaticResource StyleCarte}"> … </Grid>
      </StackPanel>
    </ScrollViewer>
  </Grid>
</Window>
```

Dans le constructeur de la fenêtre : `ExtendsContentIntoTitleBar = true; SetTitleBar(BarreTitre);` (S17, S18). Le titre de la fenêtre pour la barre des tâches et Alt+Tab est « OpticalVolume » (`AppWindow.Title`).

### 4.4 Carte de sortie

```xml
<Style x:Key="StyleCarte" TargetType="Grid">
  <Setter Property="Background" Value="{ThemeResource CardBackgroundFillColorDefaultBrush}"/>
  <Setter Property="BorderBrush" Value="{ThemeResource CardStrokeColorDefaultBrush}"/>
  <Setter Property="BorderThickness" Value="1"/>
  <Setter Property="CornerRadius" Value="{StaticResource ControlCornerRadius}"/>
  <Setter Property="Padding" Value="16,12,16,12"/>
  <Setter Property="MinHeight" Value="68"/>
</Style>

<DataTemplate x:Key="ModeleCarteSortie" x:DataType="local:CarteSortie">
  <Grid Style="{StaticResource StyleCarte}" ColumnSpacing="16">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/>
    </Grid.ColumnDefinitions>
    <FontIcon Glyph="{x:Bind Glyphe}" FontSize="20" VerticalAlignment="Center"/>
    <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="2">
      <TextBlock Text="{x:Bind Nom, Mode=OneWay}" Style="{StaticResource BodyTextBlockStyle}" TextWrapping="Wrap"/>
      <TextBlock Text="{x:Bind Appareil, Mode=OneWay}" Style="{StaticResource CaptionTextBlockStyle}"
                 Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
      <StackPanel Orientation="Horizontal" Spacing="6">
        <FontIcon Glyph="{x:Bind GlypheEtat, Mode=OneWay}" FontSize="12"
                  Foreground="{x:Bind PinceauEtat, Mode=OneWay}"/>
        <TextBlock Text="{x:Bind TexteEtat, Mode=OneWay}" Style="{StaticResource CaptionTextBlockStyle}"
                   TextWrapping="Wrap" AutomationProperties.LiveSetting="Polite"/>
      </StackPanel>
      <TextBlock Text="{x:Bind TexteNiveau, Mode=OneWay}" Visibility="{x:Bind NiveauVisible, Mode=OneWay}"
                 Style="{StaticResource CaptionTextBlockStyle}"/>
      <HyperlinkButton Content="{x:Bind TexteLien, Mode=OneWay}" Visibility="{x:Bind LienVisible, Mode=OneWay}"
                       Click="{x:Bind OuvrirLien}" Padding="0"/>
      <!-- Sorties sœurs (même adaptateur) : liste en lecture seule, visible si NombreMembres > 1 -->
    </StackPanel>
    <Grid Grid.Column="2" VerticalAlignment="Center">
      <ToggleSwitch IsOn="{x:Bind EstActivee, Mode=OneWay}" IsEnabled="{x:Bind PeutBasculer, Mode=OneWay}"
                    Toggled="{x:Bind Basculer}" OnContent="" OffContent=""
                    AutomationProperties.Name="{x:Bind NomAccessible, Mode=OneWay}"
                    Visibility="{x:Bind PasOccupee, Mode=OneWay}"/>
      <ProgressRing IsActive="{x:Bind Occupee, Mode=OneWay}" Width="20" Height="20"/>
    </Grid>
  </Grid>
</DataTemplate>
```

Le libellé « Activé » ou « Désactivé » est affiché à gauche de l'interrupteur par un TextBlock, comme dans Paramètres. Les `OnContent` et `OffContent` vides évitent que le ToggleSwitch change de largeur.

Comportement de l'interrupteur :
- `IsOn` est lié en sens unique au modèle.
- `Toggled` compare `IsOn` à `EstActivee` : s'ils sont égaux, le changement vient du programme et est ignoré. Sinon, le dialogue de confirmation s'ouvre (§ 4.7).
- Si l'utilisateur annule, ou si le moteur échoue, le modèle republie l'état réel et l'interrupteur revient à sa position.
- Pendant une action, la carte affiche un `ProgressRing` à la place de l'interrupteur, et les autres interrupteurs sont désactivés (une seule action à la fois).

**Suivi de l'adaptateur.** Les sorties qui partagent la même clé d'adaptateur (`Endpoints.AdapterKeyOf`, VID/PID) sont regroupées en **une seule carte**, absentes comprises :
- le titre est le nom de la sortie par défaut du groupe, ou à défaut de la première sortie active ;
- sous l'état, une ligne « Comprend aussi : S/PDIF, Casque (débranché) » ;
- l'interrupteur agit sur toutes les sorties éligibles du groupe, en un seul appel `/install {g1} {g2}…` ;
- en cas de couverture partielle, l'interrupteur est sur Désactivé et l'état indique « Activé sur 1 des 2 sorties de cet appareil. » ; basculer complète l'installation.

Cela couvre le cas où Windows bascule entre deux sorties du même appareil.

### 4.5 États d'une sortie (textes exacts)

Les états sont listés par priorité décroissante : on affiche le premier qui s'applique. Glyphes : Segoe Fluent Icons. Couleurs : pinceaux `SystemFillColor*Brush`. Le texte porte toujours le sens, la couleur ne fait que le doubler.

| # | État | Condition (CalculEtat) | Interrupteur | Texte d'état (clé resw) | Action |
|---|---|---|---|---|---|
| 1 | Effacée par Windows | `Endpoints\{guid}` présent mais CLSID absent de FxProperties | Désactivé, actif | « Windows a retiré OpticalVolume de cette sortie, probablement lors d'une mise à jour du pilote. » (`EtatEfface`) | InfoBar globale avec « Réactiver » → `/install` |
| 2 | Clé composite | `HasCompositeEndpoint` | grisé | « Le pilote de cette sortie utilise une configuration d'effets qu'OpticalVolume ne sait pas modifier. » (`EtatComposite`) | — |
| 3 | Améliorations désactivées | `EnhancementsDisabled` | actif | « Les améliorations audio sont désactivées pour cette sortie : OpticalVolume ne peut pas agir. » (`EtatAmeliorationsDesactivees`) | lien « Ouvrir les propriétés de la sortie » → `ms-settings:sound-properties?endpointId=<id complet>` (S22) |
| 4 | Emplacement occupé | `Occupied` et non installée | actif | « Un autre effet audio occupe l'emplacement : {0}. Il sera sauvegardé et remplacé. » (`EtatOccupeFormat`) | dialogue d'activation avec mention du remplacement |
| 5 | En attente du redémarrage du son | `Pending\{guid}` (ou `Pending\Module`) plus récent que le démarrage de Windows | position demandée | activation : « Activé — prendra effet au redémarrage du son. » (`EtatAttenteActivation`) ; retrait : « Désactivé — prendra effet au redémarrage du son. » (`EtatAttenteRetrait`) | InfoBar globale « Redémarrer le son » |
| 6 | Gain de secours | installée, fichier d'état frais (`StatusFile.IsActive`), `volumeSource=fallback` | Activé | « Actif, mais le volume de Windows n'a pas pu être lu : atténuation de secours de 30 dB. » (`EtatSecours`) | — |
| 7 | Active | installée, fichier d'état actif, `modulePath` = `ModulePath` | Activé | « Actif — le curseur de volume de Windows règle cette sortie. » (`EtatActif`) | ligne de niveau (ci-dessous) |
| 8 | Ancienne version chargée | installée, fichier d'état actif, `modulePath` ≠ `ModulePath` | Activé | « Actif (ancienne version du module) — la nouvelle version sera chargée au redémarrage du son. » (`EtatAncienneVersion`) | InfoBar « Redémarrer le son » |
| 9 | En veille | installée, active, pas de fichier d'état frais | Activé | « Activé — en veille jusqu'à la prochaine lecture sur cette sortie. » (`EtatVeille`) | — |
| 10 | Débranchée | installée, DeviceState ≠ ACTIVE | Activé | « Débranchée — OpticalVolume s'appliquera dès son retour. » (`EtatDebrancheeActivee`) | — |
| 11 | Non installée, éligible | volume matériel ou inconnu, active | Désactivé | « Désactivé — le volume de cette sortie dépend de l'appareil branché. » (`EtatNonInstalle`) | — |
| 12 | Non éligible | volume logiciel (pas de volume matériel) | grisé, dans « Autres sorties » | « Windows règle déjà le volume de cette sortie. » (`EtatVolumeLogiciel`) | — |
| 13 | Absente ou désactivée, non installée | DeviceState NOTPRESENT, DISABLED ou UNPLUGGED | grisé, dans « Autres sorties » (sauf si elle fait partie d'un groupe d'adaptateur) | « Débranchée » / « Désactivée » / « Absente » (`EtatDebranchee`, `EtatDesactivee`, `EtatAbsente`) | — |

**Ligne de niveau** (états 6 à 8) :
- « Niveau appliqué : {0} dB » (`NiveauFormat`, nombre formaté avec `N1` en culture fr-FR, par exemple « −23,5 ») ;
- « Niveau appliqué : silence (sourdine) » (`NiveauSourdine`) ;
- « Niveau appliqué : 0 dB (maximum) » (`NiveauMaximum`).

Le niveau est recalculé en direct à chaque rappel `IAudioEndpointVolumeCallback`, avec un portage exact de `ComputeTargetGain` (`src/apo/VolumeShared.cpp`) : kScalarZero = 0,005, kSilenceDb = −120 et plafond à 0 dB (`OpticalVolumeShared.h`). Le gain linéaire est converti en dB pour l'affichage. Le rappel ne sert qu'à déclencher une relecture : sur le fil de l'interface, on relit `GetMasterVolumeLevel`, `GetVolumeRange` et `GetMute`, sans décoder `AUDIO_VOLUME_NOTIFICATION_DATA`.

Les règles d'éligibilité (volume matériel, sorties absentes) sont celles de `MainForm.cs` et `Endpoints.cs`, reprises telles quelles dans `CalculEtat`.

### 4.6 InfoBars globales (textes exacts)

| Clé | Gravité | Titre | Message | Bouton |
|---|---|---|---|---|
| `IbAttente` | Informational | « Redémarrage du son nécessaire » | « Des changements attendent le redémarrage du son. Le son sera coupé quelques secondes dans toutes les applications. » | « Redémarrer le son » |
| `IbModuleAbsent` | Error | « Module audio absent » | « Le module audio d'OpticalVolume est introuvable. Réinstallez OpticalVolume. » | — |
| `IbPrototype` | Warning | « Ancien prototype détecté » | « Equalizer APO avec VolumeOptique.exe agit encore sur {0}. Retirez-le pour éviter que le volume soit appliqué deux fois. » | — |
| `IbEfface` | Warning | « OpticalVolume a été retiré par Windows » | « Windows a retiré OpticalVolume de {0}, probablement lors d'une mise à jour du pilote. » | « Réactiver » |
| `IbAnnule` | Informational, refermable | « Action annulée » | « L'autorisation d'administrateur n'a pas été accordée. » | — |
| `IbErreur` | Error, refermable | « Opération impossible » | texte selon le code (ci-dessous), suivi de « Détails : {chemin du journal} » | « Copier les détails » |
| `IbConserve` | Warning | « Module conservé » | « Une désinstallation précédente n'a pas pu rétablir toutes les sorties. Le module est conservé dans {0}. » | — |
| `IbSucces` | Success, fermée automatiquement après 5 s | « C'est fait » | « Le réglage a été appliqué. » | — |

Messages selon le code de sortie :

| Code | Message (`ErreurCodeN`) |
|---|---|
| 1 | « Une erreur inattendue s'est produite. » |
| 2 | (n'arrive pas : le dialogue propose le remplacement) |
| 3 | « Cette sortie utilise une configuration d'effets non prise en charge. » |
| 4 | « Cette sortie n'existe plus. » |
| 5 | « Accès refusé. L'opération demande les droits d'administrateur. » |
| 6 | « Le module audio n'est pas enregistré. Réinstallez OpticalVolume. » |
| 8 | « Le réglage est enregistré, mais le son n'a pas pu être redémarré. Redémarrez Windows pour l'appliquer. » |
| 9 | « Erreur interne : arguments refusés par le moteur. » |
| 11 | « Une autre opération d'OpticalVolume est en cours. Réessayez dans un instant. » |
| autre | « Le moteur a renvoyé le code {0}. » |

### 4.7 Dialogues (ContentDialog, textes exacts)

**Activer** (`DlgActiver`)
- Titre : « Activer OpticalVolume sur « {0} » ? »
- Corps : « Le curseur de volume de Windows réglera cette sortie. Le changement s'applique au redémarrage du son, qui coupe le son quelques secondes dans toutes les applications. »
- Paragraphe ajouté si l'emplacement est occupé : « L'effet « {1} » occupe déjà l'emplacement. Il sera sauvegardé puis remplacé, et rétabli si vous désactivez OpticalVolume. »
- Paragraphe ajouté pour un groupe : « Les autres sorties de cet appareil seront aussi activées : {2}. »
- Bouton principal (par défaut) : « Activer et redémarrer le son ». Le moteur reçoit `/install … [/replace] /restart-audio`.
- Bouton secondaire : « Activer sans redémarrer ». Le moteur reçoit `/install … [/replace]` ; l'état passe à 5.
- Fermer : « Annuler ».

**Désactiver** (`DlgDesactiver`)
- Titre : « Désactiver OpticalVolume sur « {0} » ? »
- Corps : « Le volume de cette sortie dépendra de nouveau de l'appareil branché. Pensez à baisser le volume de l'amplificateur avant de redémarrer le son. »
- Boutons : « Désactiver et redémarrer le son », « Désactiver sans redémarrer », « Annuler ».

**Redémarrer le son** (`DlgRedemarrer`, depuis une InfoBar ou Diagnostic)
- Titre : « Redémarrer le son ? »
- Corps : « Le son sera coupé quelques secondes dans toutes les applications. »
- Boutons : « Redémarrer le son », « Annuler ».

**Désinstaller** (`DlgDesinstaller`)
- Titre : « Désinstaller OpticalVolume ? »
- Corps : « Le programme de désinstallation va s'ouvrir. Il rétablit les réglages d'origine de toutes les sorties, puis supprime OpticalVolume. »
- Boutons : « Désinstaller », « Annuler ».
- « Désinstaller » lance la valeur `UninstallString` de `HKLM\…\Uninstall\{683A153D-C844-4D66-BA82-0B39E1922CEE}_is1` (ShellExecute ; le désinstalleur demande lui-même l'élévation), puis ferme l'appli pour libérer le mutex.

Pendant un dialogue, les boutons portent `AutomationProperties.Name` par x:Uid, et Échap correspond à « Annuler ».

### 4.8 Diagnostic et À propos

Expander « Diagnostic » (`Diagnostic.Header`), description : « Pour analyser un problème avec le module audio. »
- ToggleSwitch « Journal de diagnostic du module » ; description : « Enregistre le chargement du module et ses échanges avec Windows dans le journal Application et dans {0}. Désactivé en temps normal. Prend effet au redémarrage du son. »
- Il appelle le moteur avec `/set-trace 1` ou `/set-trace 0`, après le même choix « … et redémarrer le son » ou « … sans redémarrer » que l'activation, avec les textes « Activer et redémarrer le son » et « Activer sans redémarrer ».
- Boutons :
  - « Ouvrir le dossier du journal » : `%ProgramData%\OpticalVolume\Etat` dans l'Explorateur ;
  - « Copier le rapport de diagnostic » : texte brut copié dans le presse-papiers (version de l'appli et du module, `ModulePath`, `TraceLevel`, `Pending`, puis pour chaque sortie : GUID, nom, DeviceState, valeurs des emplacements FxProperties, contenu brut du fichier d'état) ; InfoBar Success « Rapport copié dans le presse-papiers. » ;
  - « Redémarrer le son ».

Carte « À propos » :
- « OpticalVolume {0} » (version de l'exe) ;
- « Module audio : {0} » (`Version` de la clé produit), ou « Module audio : non enregistré » ;
- « Script de secours : {0} » (`%ProgramData%\OpticalVolume\Secours\Retirer-OpticalVolume.cmd`), avec la phrase « À utiliser si le son ne fonctionne plus après une modification. » ;
- boutons « Ouvrir le dossier des données » et « Désinstaller… ».

Compatibilité : l'appli lancée avec `/uninstall` (ancien raccourci v1) ouvre directement le dialogue Désinstaller.

### 4.9 Accessibilité

- Chaque ToggleSwitch : `AutomationProperties.Name` = « Volume Windows pour {0} » (`NomAccessibleFormat`) et `HelpText` = le texte d'état.
- Titres de section : `AutomationProperties.HeadingLevel` (Level1 pour l'en-tête, Level2 pour les sections).
- Texte d'état en `LiveSetting="Polite"`. Après une action, `AutomationPeer.RaiseNotificationEvent` annonce le résultat (« Activé sur {0}. », « Désactivé sur {0}. »).
- Clavier :
  - ordre de tabulation naturel (haut → bas, gauche → droite) ;
  - F5 actualise (`KeyboardAccelerator`) ;
  - Échap ferme un dialogue ;
  - les boutons des InfoBars sont accessibles au clavier.
- Contraste élevé : seulement des ressources de thème (`ThemeResource`), aucune couleur codée en dur sauf dans le logo.
- Taille du texte (Paramètres > Accessibilité > Taille du texte jusqu'à 225 %) : aucune hauteur fixe, `TextWrapping` partout, cartes en `MinHeight`. Capture de contrôle prévue (§ 8.2).
- Narrateur : passage prévu au lot 7, avec Accessibility Insights en option (non installé ; à la discrétion du propriétaire).

### 4.10 Ressources de chaînes

Fichier `src/app/Strings/fr-FR/Resources.resw`. Clés XAML de la forme `<x:Uid>.<Propriété>`, clés de code sans point. Extrait normatif (les textes des tableaux 4.5 à 4.8 complètent la liste) :

| Clé | Valeur |
|---|---|
| `BarreTitre.Title` | OpticalVolume |
| `EnTete.Text` | Volume Windows sur sortie optique |
| `Introduction.Text` | Sur une sortie numérique (optique, HDMI, USB), Windows laisse souvent le réglage du volume à l'appareil branché. OpticalVolume fait agir le curseur de volume de Windows directement sur le son envoyé. |
| `SectionSorties.Text` | Sorties |
| `AucuneSortie.Text` | Aucune sortie audio à volume matériel n'a été trouvée. |
| `AutresSorties.Header` | Autres sorties |
| `AutresSortiesDescription.Text` | Sorties dont Windows règle déjà le volume, désactivées ou absentes. |
| `SectionDiagnostic.Text` | Diagnostic |
| `SectionAPropos.Text` | À propos |
| `LibelleActive` | Activé |
| `LibelleDesactive` | Désactivé |
| `ComprendAussiFormat` | Comprend aussi : {0} |
| `CouverturePartielleFormat` | Activé sur {0} des {1} sorties de cet appareil. |
| `NomAccessibleFormat` | Volume Windows pour {0} |
| `SousTitreDemo` | Démonstration |
| `SousTitreSimulation` | Simulation |
| `LienProprietes` | Ouvrir les propriétés de la sortie |

---

## 5. Réglages et options

### 5.1 Journal de diagnostic du module

**Où le réglage est stocké** : `HKLM\SOFTWARE\OpticalVolume`, valeur `TraceLevel` (REG_DWORD : 0 ou absente = désactivé, 1 = complet, 2 = fichier seul). Le module tourne dans audiodg sous LOCAL SERVICE. La clé hérite de « Utilisateurs : ReadKey » [vérifié machine], et LOCAL SERVICE porte les SID Utilisateurs et Utilisateurs authentifiés. [supposé] audiodg peut donc la lire, comme Equalizer APO lit sa configuration dans HKLM depuis audiodg. Test T36 et vérification sur machine au lot 2.

**Quand le module le lit** :
- jamais dans DllMain, à cause du verrou du chargeur (règle de `Trace.h`) ;
- `InitFromEnvironment` ne fait plus que noter le module, l'heure de chargement et la valeur brute de `OPTICALVOLUME_TRACE` (`GetEnvironmentVariableW`, déjà utilisé là) ;
- le niveau est résolu une seule fois par `InitOnceExecuteOnce` au premier appel de `trace::Enabled()`, `Line()` ou `LineHr()`. `DllGetClassObject` est le premier point d'entrée qui trace ; on n'est alors plus sous le verrou du chargeur.

Règle de résolution :
1. si `OPTICALVOLUME_TRACE` est définie, elle l'emporte, avec la sémantique actuelle (« 0 », « 2 », autre = complet). Elle sert au banc et au diagnostic avancé ;
2. sinon, `RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\OpticalVolume", 0, KEY_QUERY_VALUE | KEY_WOW64_64KEY)` puis `RegGetValueW(…, L"TraceLevel", RRF_RT_REG_DWORD…)` : 1 → complet, 2 → fichier seul, toute autre valeur ou une erreur → désactivé ;
3. **changement de comportement par défaut** : sans variable ni valeur, le journal est **désactivé**, alors que la v1 l'activait par défaut. Le fichier d'état `Etat\{guid}.txt` reste toujours écrit, quel que soit le réglage.

Nouvelle variable de test `OPTICALVOLUME_TRACE_REGKEY` (constante `kTraceRegKeyEnv` dans `OpticalVolumeShared.h`). Si elle est définie, le module lit `TraceLevel` sous `HKEY_CURRENT_USER\<valeur>` au lieu de HKLM. Le banc et la simulation la pointent vers `Software\OpticalVolumeSimulation\HKLM\SOFTWARE\OpticalVolume`. Elle n'a aucun effet en production (audiodg n'a pas cette variable).

**Prise d'effet** : au prochain chargement de la DLL, c'est-à-dire au prochain démarrage d'audiodg (redémarrage du son ou de Windows). L'appli l'indique (§ 4.8) et propose le redémarrage.

**Sort de `OPTICALVOLUME_TRACE`** : elle est conservée comme réglage prioritaire du banc et documentée comme « non prise en charge pour l'utilisateur ». Une variable système n'atteint audiodg qu'après un redémarrage de Windows. L'appli ne la lit ni ne l'écrit. Le rapport de diagnostic signale seulement sa présence dans l'environnement système (`HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment`, lecture seule).

### 5.2 Fichier d'état : deux clés ajoutées

`format=1` est conservé : les lecteurs ignorent les clés inconnues (`StatusFile.cs`). Ajouts :
- `modulePath=<chemin complet de la DLL chargée>` (GetModuleFileNameW sur le HMODULE noté au chargement, hors DllMain) ;
- `moduleVersion=2.0.0` (macro `OV_VERSION_STRING`, § 7.6).

L'appli s'en sert pour détecter l'état 8 « ancienne version chargée ».

### 5.3 Options retenues

| Option | Décision | Raison |
|---|---|---|
| Journal de diagnostic | **Oui**, dans Diagnostic, désactivé par défaut | § 5.1 |
| Suivi de l'adaptateur | **Oui, sans réglage** : regroupement par appareil (§ 4.4) et détection de l'effacement par Windows (état 1, InfoBar « Réactiver ») | répond au cas réel de Windows qui bascule de sortie ou d'un pilote qui réécrit FxProperties ; aucun processus résident |
| Redémarrage automatique du son | **Non comme réglage** : choix explicite dans chaque dialogue (« … et redémarrer le son » ou « … sans redémarrer ») | couper le son de toutes les applications ne doit jamais être implicite |

### 5.4 Options écartées

| Option | Décision | Raison |
|---|---|---|
| Plafond de volume | Jamais dans le module ; peut-être plus tard | l'amplificateur fait déjà ce travail ; un plafond ajoute un état caché qui peut faire croire à une panne |
| Courbe de volume | Jamais | le curseur de Windows est déjà en dB (100 % = 0 dB) ; une courbe changerait le contrat de `ComputeTargetGain` |
| Lancement au démarrage | Jamais | l'appli ne fait rien en arrière-plan ; le module travaille seul |
| Réparation automatique (tâche planifiée qui réactive après effacement) | Plus tard | il faudrait une tâche élevée permanente ; l'InfoBar suffit pour la v2 |
| Balance gauche/droite | Plus tard | hors du besoin exprimé |
| Choix du dossier d'installation | Non | le dossier doit rester protégé ; le chemin fixe simplifie la migration |

---

## 6. Compilation

### 6.1 Arborescence cible

```
OpticalVolume/
  version.txt                    « 2.0.0 » : seule source de la version
  global.json                    SDK .NET 10.0.405, rollForward latestFeature
  build.ps1
  assets/logo/
    OpticalVolume.svg            logo principal (§ 6.4)
    OpticalVolume-petit.svg      variante 16–32 px
    genere/                      sorties de tools/Build-Logo.ps1, versionnées
      OpticalVolume.ico          16,20,24,32,40,48,64,96,128,256
      Logo-16.png … Logo-256.png
      Inno-58.png, Inno-72.png, Inno-87.png, Inno-116.png, Inno-145.png
  installer/
    OpticalVolume.iss
  src/
    apo/                         module (inchangé, sauf Trace.cpp/.h, VolumeWorker.cpp, OpticalVolumeApo.rc)
    shared/                      en-tête C++ (ajout de kTraceRegKeyEnv, kTraceLevelValue)
    commun/                      C# 5 partagé entre moteur et appli
      RegistryNames.cs           (déplacé, ExitCodes complété)
      StatusFile.cs              (déplacé, clés modulePath/moduleVersion)
      OvChemins.cs               (partie « chemins réels / simulés » extraite de OvContext)
      FxEmplacements.cs          (analyse de FxProperties extraite de Endpoints.cs, sans COM)
    moteur/                      ex-src/config sans interface
      Program.cs Installer.cs Backup.cs AudioService.cs Endpoints.cs CoreAudio.cs
      Journal.cs NativeMethods.cs Resultat.cs Acl.cs Messages.cs app.manifest
    app/
      OpticalVolume.csproj  app.manifest  Program.cs  App.xaml(.cs)
      FenetrePrincipale.xaml(.cs)
      Modele/   CarteSortie.cs  VuePrincipale.cs  CalculEtat.cs  LecteurEtat.cs  SourceDemo.cs  ResultatMoteur.cs
      Services/ Moteur.cs  CoreAudioCom.cs  Surveillance.cs  Capture.cs  Fenetre.cs
      Strings/fr-FR/Resources.resw
      Assets/   (copiés depuis assets/logo/genere par le csproj)
  tests/
    bench/                       banc C++ (T36 ajouté)
    Test-Simulation.ps1          étendu au moteur v2
    Logique/                     console net10.0, sans paquet : tests de CalculEtat et StatusFile
    Capture-Interface.ps1        captures PNG (§ 8.2)
  tools/
    Build-Logo.ps1
  secours/                       inchangé
  docs/DESIGN.md, docs/DESIGN-V2.md
```

`src/config` est supprimé au lot 3 (déplacé, pas réécrit : `git mv` pour garder l'historique).

Les fichiers de `src/commun` sont compilés deux fois : par csc dans le moteur, et par le SDK .NET 10 dans l'appli (`<Compile Include="..\commun\*.cs" />`). Ils doivent donc rester en **C# 5** (pas d'interpolation, pas de `?.`, pas de membres à corps d'expression) et n'utiliser que des API présentes dans les deux mondes (`Microsoft.Win32.Registry`, `System.IO`). Ils ne contiennent ni WinForms ni `[ComImport]`.

### 6.2 COM côté appli (Native AOT)

`[ComImport]` n'est pas disponible avec Native AOT (« No built-in COM », S14). `CoreAudioCom.cs` déclare donc, avec `[GeneratedComInterface]` et `[Guid]` sur des interfaces `partial`, et `[PreserveSig]` partout (S15), les interfaces IMMDeviceEnumerator, IMMDeviceCollection, IMMDevice, IAudioEndpointVolume, IAudioEndpointVolumeCallback et IMMNotificationClient. Les GUID et l'ordre des méthodes sont repris de `src/config/CoreAudio.cs` et des en-têtes du SDK ([vérifié machine], § 0). Mise en œuvre :
- création de l'énumérateur par `CoCreateInstance` (`[LibraryImport("ole32")]`, CLSID `BCDE0395-E52F-467C-8E3D-C4579291692E`), puis `StrategyBasedComWrappers.GetOrCreateObjectForComInstance` ;
- les deux rappels sont des classes `[GeneratedComClass]`, transmises par `GetOrCreateComInterfaceForObject` ;
- les noms des sorties sont lus dans le registre (comme en v1) pour ne pas avoir à décoder de PROPVARIANT ;
- `IMMDevice.Activate` utilise `CLSCTX_ALL` et renvoie un `nint`, enveloppé ensuite.

### 6.3 Projet de l'appli (`src/app/OpticalVolume.csproj`)

Décision : **déploiement entièrement autonome** (.NET et Windows App SDK copiés dans `{app}`), **avec Native AOT**.

Pourquoi l'autonome :
- la machine n'a ni .NET 10 ni Windows App SDK 2.7.2 [vérifié machine] ;
- un déploiement dépendant obligerait Inno à installer deux runtimes (dont le programme d'installation Windows App SDK) et à suivre leur cycle de service, alors que la 1.8 est déjà hors service (S7) ;
- l'autonome n'a pas besoin du programme d'amorçage (S9) et .NET doit alors être autonome lui aussi (S9) ;
- l'AOT réduit la taille et accélère le démarrage (S12, S14).

Repli : `build.ps1 -NoAot` publie en autonome non rogné, si l'AOT bloque.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <!-- Version unique : passée par build.ps1 (-p:OvVersion=…), lue dans version.txt sinon. -->
  <PropertyGroup>
    <OvVersion Condition="'$(OvVersion)' == ''">$([System.IO.File]::ReadAllText('$(MSBuildThisFileDirectory)..\..\version.txt').Trim())</OvVersion>
  </PropertyGroup>

  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>
    <TargetPlatformMinVersion>10.0.19041.0</TargetPlatformMinVersion>
    <SupportedOSPlatformVersion>10.0.19041.0</SupportedOSPlatformVersion>
    <Platforms>x64</Platforms>
    <PlatformTarget>x64</PlatformTarget>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <RootNamespace>OpticalVolume</RootNamespace>
    <AssemblyName>OpticalVolume</AssemblyName>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>

    <!-- WinUI 3 non empaqueté, autonome (S9, S10, S11) -->
    <UseWinUI>true</UseWinUI>
    <WindowsPackageType>None</WindowsPackageType>
    <EnableMsixTooling>true</EnableMsixTooling>              <!-- génération du PRI hors package [supposé, lot 4] -->
    <WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>
    <SelfContained>true</SelfContained>
    <WindowsAppSdkDeploymentManagerInitialize>false</WindowsAppSdkDeploymentManagerInitialize>
    <DefineConstants>$(DefineConstants);DISABLE_XAML_GENERATED_MAIN</DefineConstants>
    <DefaultLanguage>fr-FR</DefaultLanguage>
    <SatelliteResourceLanguages>fr</SatelliteResourceLanguages>

    <!-- Native AOT (S12, S14) ; build.ps1 -NoAot passe -p:OvAot=false -->
    <OvAot Condition="'$(OvAot)' == ''">true</OvAot>
    <PublishAot Condition="'$(OvAot)' == 'true'">true</PublishAot>
    <PublishTrimmed Condition="'$(OvAot)' != 'true'">false</PublishTrimmed>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>      <!-- inclut IL2xxx / IL3xxx -->

    <ApplicationManifest>app.manifest</ApplicationManifest>
    <ApplicationIcon>..\..\assets\logo\genere\OpticalVolume.ico</ApplicationIcon>

    <Version>$(OvVersion)</Version>
    <FileVersion>$(OvVersion).0</FileVersion>
    <InformationalVersion>$(OvVersion)</InformationalVersion>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
    <Product>OpticalVolume</Product>
    <AssemblyTitle>OpticalVolume</AssemblyTitle>
    <Company>OpticalVolume</Company>
    <Copyright></Copyright>
    <NeutralLanguage>fr-FR</NeutralLanguage>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.WindowsAppSDK" Version="2.7.2" />
  </ItemGroup>

  <ItemGroup>
    <Compile Include="..\commun\*.cs" Link="Commun\%(Filename)%(Extension)" />
    <Content Include="..\..\assets\logo\genere\OpticalVolume.ico" Link="Assets\OpticalVolume.ico" CopyToOutputDirectory="PreserveNewest" />
    <Content Include="..\..\assets\logo\genere\Logo-*.png" Link="Assets\%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

Points à trancher au lot 4, avec mesure :
- **Métapaquet ou composants.** Le métapaquet `Microsoft.WindowsAppSDK` tire AI, ML, Widgets et Search (S1), qui sont inutiles ici. Essai de remplacement par `Microsoft.WindowsAppSDK.WinUI` 2.7.2 plus le minimum nécessaire à l'autonome (`Microsoft.WindowsAppSDK.Runtime` 2.7.2 ?). On garde la plus petite publication qui démarre. [supposé] Le paquet WinUI seul ne suffit pas pour une publication autonome.
- **WebView2**, tiré par WinUI (S2), n'est pas compatible AOT (S12). Il n'est pas utilisé ; à vérifier qu'il ne déclenche pas d'avertissement bloquant.
- `WindowsSdkPackageVersion` (S12) : on ne le fixe que si la compilation AOT le réclame.
- `TreatWarningsAsErrors` : on ajoute à `NoWarn` uniquement les avertissements générés par le SDK, identifiés et justifiés.

Taille estimée, à mesurer au lot 4 : publication autonome AOT d'environ 45 à 80 Mo sur disque, installeur compressé (lzma2) d'environ 20 à 35 Mo. Sans AOT : environ 30 à 50 Mo de plus. Ces chiffres ne sont pas vérifiés. Pour comparaison, un déploiement dépendant pèserait moins de 5 Mo pour l'appli, mais exigerait .NET 10 et Windows App SDK 2.7 installés à part.

`app.manifest` de l'appli : `asInvoker`, `dpiAwareness` PerMonitorV2, `supportedOS` Windows 10/11 et `longPathAware`. C'est le modèle WinUI, sans changement de comportement.

`global.json` :

```json
{ "sdk": { "version": "10.0.405", "rollForward": "latestFeature" } }
```

### 6.4 Logo

Concept : une tuile arrondie bleue façon Windows 11, un haut-parleur blanc, une onde blanche, puis une onde « lumière » orange-rouge (la lumière rouge du câble Toslink) terminée par un point lumineux.

Couleurs :
- fond : dégradé de `#3A96DD` à `#0F4C9E` ;
- lumière : dégradé de `#FFB347` à `#F0442C` ;
- glyphe : `#FFFFFF` ;
- liseré : blanc à 18 %.

La tuile se lit sur fond clair comme sur fond sombre, donc une seule variante de couleur suffit.

`assets/logo/OpticalVolume.svg` (sans `width`/`height`, ce qui permet de le rendre à toute taille) :

```svg
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256">
  <title>OpticalVolume</title>
  <defs>
    <linearGradient id="ov-fond" x1="32" y1="16" x2="224" y2="240" gradientUnits="userSpaceOnUse">
      <stop offset="0" stop-color="#3A96DD"/>
      <stop offset="1" stop-color="#0F4C9E"/>
    </linearGradient>
    <linearGradient id="ov-lumiere" x1="160" y1="72" x2="224" y2="184" gradientUnits="userSpaceOnUse">
      <stop offset="0" stop-color="#FFB347"/>
      <stop offset="1" stop-color="#F0442C"/>
    </linearGradient>
    <radialGradient id="ov-halo" cx="212" cy="128" r="22" gradientUnits="userSpaceOnUse">
      <stop offset="0" stop-color="#FFE2B0" stop-opacity="1"/>
      <stop offset="0.45" stop-color="#FFB347" stop-opacity="0.9"/>
      <stop offset="1" stop-color="#F0442C" stop-opacity="0"/>
    </radialGradient>
  </defs>
  <!-- Tuile -->
  <rect x="16" y="16" width="224" height="224" rx="52" fill="url(#ov-fond)"/>
  <rect x="16.5" y="16.5" width="223" height="223" rx="51.5" fill="none" stroke="#FFFFFF" stroke-opacity="0.18"/>
  <!-- Haut-parleur : corps 58..88 x 96..160, pavillon jusqu'à x=136, y 66..190 -->
  <path d="M58 106 a10 10 0 0 1 10 -10 h20 l38 -30 a6 6 0 0 1 10 4.7 v114.6 a6 6 0 0 1 -10 4.7 l-38 -30 h-20 a10 10 0 0 1 -10 -10 z"
        fill="#FFFFFF"/>
  <!-- Onde sonore (rayon 30, ±50°, centre 136,128) -->
  <path d="M155.3 105 A30 30 0 0 1 155.3 151" fill="none" stroke="#FFFFFF" stroke-width="14" stroke-linecap="round"/>
  <!-- Onde lumineuse (rayon 62, ±50°) -->
  <path d="M175.9 80.5 A62 62 0 0 1 175.9 175.5" fill="none" stroke="url(#ov-lumiere)" stroke-width="14" stroke-linecap="round"/>
  <!-- Point lumineux (sortie optique) -->
  <circle cx="212" cy="128" r="22" fill="url(#ov-halo)"/>
  <circle cx="212" cy="128" r="7" fill="#FFF4E0"/>
</svg>
```

`assets/logo/OpticalVolume-petit.svg` (16 à 32 px : traits épais, une seule onde, sans halo ni liseré) :

```svg
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256">
  <title>OpticalVolume</title>
  <defs>
    <linearGradient id="ov-fond" x1="32" y1="16" x2="224" y2="240" gradientUnits="userSpaceOnUse">
      <stop offset="0" stop-color="#3A96DD"/>
      <stop offset="1" stop-color="#0F4C9E"/>
    </linearGradient>
    <linearGradient id="ov-lumiere" x1="150" y1="84" x2="200" y2="172" gradientUnits="userSpaceOnUse">
      <stop offset="0" stop-color="#FFB347"/>
      <stop offset="1" stop-color="#F0442C"/>
    </linearGradient>
  </defs>
  <rect x="8" y="8" width="240" height="240" rx="48" fill="url(#ov-fond)"/>
  <path d="M48 104 a12 12 0 0 1 12 -12 h24 l44 -34 a7 7 0 0 1 11 5.5 v129 a7 7 0 0 1 -11 5.5 l-44 -34 h-24 a12 12 0 0 1 -12 -12 z"
        fill="#FFFFFF"/>
  <!-- Une onde lumineuse, rayon 50, ±50°, centre 139,128 -->
  <path d="M171.1 89.7 A50 50 0 0 1 171.1 166.3" fill="none" stroke="url(#ov-lumiere)" stroke-width="26" stroke-linecap="round"/>
</svg>
```

Emplacements des fichiers produits :
- `OpticalVolume.ico` : icône de l'exe de l'appli (`ApplicationIcon`), du moteur (`csc /win32icon:`), `AppWindow.SetIcon`, `SetupIconFile` et l'icône de désinstallation ;
- `Logo-32.png` : `TitleBar.IconSource` ;
- `Logo-64.png` : carte À propos ;
- `Inno-*.png` : `WizardSmallImageFile`, liste choisie selon le DPI (S29).

**Méthode reproductible, sans Python** (`tools/Build-Logo.ps1`, Windows PowerShell 5.1 ou PowerShell 7) :
1. **Rendu vectoriel** par Edge sans fenêtre, à 1024 × 1024 et sur fond transparent, pour chacun des deux SVG :
   `msedge.exe --headless=new --disable-gpu --hide-scrollbars --default-background-color=00000000 --window-size=1024,1024 --screenshot="<sortie>.png" "file:///<chemin>.svg"`
   Un SVG sans `width`/`height` occupe toute la fenêtre. [supposé, à valider au lot 1] Ces options Chromium sont documentées par Chromium et non par Microsoft Learn.
2. **Réduction** avec System.Drawing (`Add-Type -AssemblyName System.Drawing`, inclus dans .NET Framework 4.8) : `InterpolationMode=HighQualityBicubic`, `PixelOffsetMode=HighQuality`, `CompositingMode=SourceCopy`. Tailles 16, 20, 24 et 32 depuis la variante petite ; 40, 48, 64, 96, 128 et 256 depuis le logo principal ; 58, 72, 87, 116 et 145 pour Inno.
3. **Assemblage de l'ICO** en PowerShell (`BinaryWriter`) :
   - en-tête de 6 octets (0, 1, n) ;
   - n entrées de 16 octets (largeur et hauteur, 0 valant 256 ; 0 couleurs ; 1 plan ; 32 bits ; taille ; décalage) ;
   - les PNG à la suite.
   Le format ICO accepte des entrées PNG depuis Windows Vista. [supposé] Si csc `/win32icon` ou rc refusaient les petites entrées en PNG, le script les écrirait en DIB 32 bits (BITMAPINFOHEADER avec hauteur doublée et masque AND vide) à partir des mêmes pixels.
4. Le script affiche le SHA-256 de chaque fichier. Les fichiers de `assets/logo/genere/` sont **versionnés** : la compilation ne dépend ni d'Edge ni du script, qui ne sert que si le logo change. `.gitignore` n'exclut ni `.png` ni `.ico`.

Repli si Edge pose problème : l'appli sait rendre un SVG (`SvgImageSource`) et capturer une image (§ 8.2). Une option cachée `--render-logo <svg> <png> <taille>` peut servir, puisque l'appli de la version précédente compile avec les fichiers versionnés.

### 6.5 Moteur (csc)

`build.ps1` reprend `Build-Config`, renommé `Build-Moteur`, avec ces changements :
- sources `src/moteur/*.cs` et `src/commun/*.cs`, ainsi qu'un `MoteurVersion.cs` généré dans `build\x64\<Config>\obj\` :

  ```
  [assembly: AssemblyTitle("OpticalVolume")]
  [assembly: AssemblyProduct("OpticalVolume")]
  [assembly: AssemblyVersion("2.0.0.0")]
  [assembly: AssemblyFileVersion("2.0.0.0")]
  [assembly: AssemblyInformationalVersion("2.0.0")]
  ```

- `/target:winexe /platform:x64 /win32manifest:src\moteur\app.manifest /win32icon:assets\logo\genere\OpticalVolume.ico /out:OpticalVolumeMoteur.exe` ;
- **plus aucune option `/resource`** : ni DLL ni scripts embarqués ;
- références : System.dll, System.Core.dll et System.Security (pour les ACL, comme en v1).

### 6.6 build.ps1

Paramètres :

```
build.ps1 [-Configuration Release|Debug] [-Target All|Apo|Bench|Moteur|App|Installer|Logo]
          [-Test] [-Capture] [-NoAot] [-Clean] [-IsccPath <chemin>]
```

- **Version** : `$version = (Get-Content version.txt -Raw).Trim()`, validée par `^\d+\.\d+\.\d+$`. On en tire `$versionQuad = "$version.0"` et les quatre nombres pour rc.
- **Apo** : comme en v1, avec en plus `rc /d OV_VER_MAJOR=2 /d OV_VER_MINOR=0 /d OV_VER_PATCH=0 /d OV_VERSION_STRING="\"2.0.0\""`. Le compilateur C++ reçoit les mêmes `/D` (pour `moduleVersion`).
- **Bench** : comme en v1, ajout de T36.
- **Moteur** : § 6.5.
- **App** :
  - contrôle préalable : `dotnet --list-sdks` doit contenir `10.0.` ; sinon arrêt avec « SDK .NET 10 introuvable : winget install Microsoft.DotNet.SDK.10 » ;
  - `dotnet publish src\app\OpticalVolume.csproj -c Release -r win-x64 -p:OvVersion=$version [-p:OvAot=false] -o build\x64\Release\app` ;
  - `vcvars64` est déjà chargé par `Import-VcEnvironment`, ce que demande l'AOT ;
  - la taille totale de `build\x64\Release\app` est affichée.
- **Logo** : lance `tools\Build-Logo.ps1` (jamais dans `All`).
- **Installer** :
  - `$sha8 = (Get-FileHash build\x64\Release\OpticalVolumeApo.dll -Algorithm SHA256).Hash.Substring(0,8).ToLower()` ;
  - ISCC est cherché ainsi : `-IsccPath`, puis `${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe`, puis `$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe`, puis `Get-Command ISCC` ;
  - appel : `& $iscc /Q "/DOvVersion=$version" "/DOvModuleDir=$version-$sha8" "/DOvRoot=$PWD" "/DOvConfig=$Configuration" "/O$PWD\build\installer" installer\OpticalVolume.iss` ;
  - code ≠ 0 → échec (S28).
- **All** = Apo, Bench, Moteur, App, Installer, dans cet ordre.
- **-Test** : banc, `tests\Test-Simulation.ps1` et `dotnet run --project tests\Logique`.
- **-Capture** : `tests\Capture-Interface.ps1` (§ 8.2).

Sorties : `build\x64\<Config>\` (DLL, banc, moteur), `build\x64\<Config>\app\`, `build\installer\OpticalVolume-<version>-setup.exe`.

### 6.7 Version unique

`version.txt` est la seule source.

| Cible | Comment |
|---|---|
| DLL (VERSIONINFO, `moduleVersion`) | `rc /d` et `cl /D` (`OpticalVolumeApo.rc` lit `OV_VER_*` au lieu de 1,0,0,0) |
| Moteur | `MoteurVersion.cs` généré ; `/register` écrit `Version` dans la clé produit |
| Appli | `-p:OvVersion` (ou lecture de `version.txt` par le csproj) |
| Installeur | `/DOvVersion` → `AppVersion`, `VersionInfoVersion`, nom du fichier |
| Dossier du module | `<version>-<sha8>` |

La v2 commence à **2.0.0**.

---

## 7. Installeur Inno Setup

### 7.1 Première installation

1. Assistant : page « Prêt à installer », puis installation, puis page de fin. Il n'y a ni choix de dossier ni page de groupe.
2. Copie des fichiers (appli, moteur, `Module\<v>-<sha8>\`, `Secours\`).
3. `CurStepChanged(ssPostInstall)` : `Exec` du moteur avec `/result-id <id> /register "<…>\OpticalVolumeApo.dll"`. Si le code est différent de 0 : message d'erreur (« L'enregistrement du module audio a échoué (code {n}). Détails : C:\ProgramData\OpticalVolume\Journal\opticalvolume.log »). L'installation reste en place ; l'appli affichera « Module audio absent » ou réessaiera.
4. Page de fin : case « Ouvrir OpticalVolume », cochée, qui lance l'appli **sans élévation** (`postinstall`, donc `runasoriginaluser`, S26).

Aucune sortie n'est activée par l'installeur : c'est un choix explicite fait dans l'appli.

### 7.2 Mise à jour (v2 → v2.x)

Même `AppId`, donc Inno met à jour l'installation en place.
- `AppMutex` bloque l'installation tant que l'appli est ouverte, et `CloseApplications=yes` propose de la fermer.
- Le module va dans un nouveau dossier `Module\…`, donc **aucun fichier verrouillé** (§ 3.5).
- L'exe de l'appli n'est jamais tenu par audiodg.
- `/register` repointe le COM et répond `restartAudioRecommended` si des sorties sont installées.
- La page de fin affiche en plus la case « Redémarrer le son maintenant pour charger la nouvelle version (coupure de quelques secondes) », **cochée**. Elle lance `/restart-audio` élevé (`runascurrentuser`). Décochée, la nouvelle version se charge au prochain démarrage de Windows, et l'appli affiche l'état 8 en attendant.

### 7.3 Migration depuis la v1

Situation de départ [vérifié machine] : `C:\Program Files\OpticalVolume\{OpticalVolume.exe, OpticalVolumeApo.dll, Secours\}`, la clé produit avec `Endpoints` et `Backup`, et l'entrée `Uninstall\OpticalVolume`.

1. `InitializeSetup` détecte la v1 (`Uninstall\OpticalVolume` existe et `{AppId}_is1` n'existe pas) et note `MigrationV1`.
2. `AppMutex` inclut `OpticalVolume.Config` (mutex `Local\` de l'interface WinForms v1), ce qui empêche de remplacer `OpticalVolume.exe` pendant que la v1 est ouverte.
3. Inno écrase `OpticalVolume.exe` (`ignoreversion`) et `Secours\*`. L'ancienne `{app}\OpticalVolumeApo.dll`, chargée par audiodg, **n'est pas touchée par Inno**.
4. `/register` repointe `InprocServer32` de `{app}\OpticalVolumeApo.dll` vers `{app}\Module\2.0.0-…\OpticalVolumeApo.dll`. `Endpoints` et `Backup` restent tels quels : le format v1 est conservé. Il programme ensuite la suppression de l'ancienne DLL (immédiate si elle n'est pas chargée, sinon au redémarrage de Windows, ou à la purge qui suit `/restart-audio`).
5. Si `/register` a réussi, `[Code]` supprime `HKLM\…\Uninstall\OpticalVolume` (`RegDeleteKeyIncludingSubkeys(HKLM64, …)`). Il ne reste alors qu'une seule entrée « OpticalVolume » dans Paramètres. Si `/register` a échoué, l'entrée v1 est conservée, ce qui laisse un chemin de retrait (l'appli v2 lancée avec `/uninstall` ouvre le désinstalleur v2, § 4.8).
6. Case de fin « Redémarrer le son… » cochée : sorties v1 existantes (`restartAudioRecommended`).

La v1 ne contient aucun fichier à rapatrier : `Sauvegardes`, `Etat` et `Journal` sont déjà dans ProgramData.

### 7.4 Script `installer/OpticalVolume.iss`

```pascal
; OpticalVolume — installeur. Compiler uniquement via build.ps1 -Target Installer.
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
#define OvBuild   OvRoot + "\build\x64\" + OvConfig
#define OvAppId   "{683A153D-C844-4D66-BA82-0B39E1922CEE}"
#define OvMoteur  "OpticalVolumeMoteur.exe"

[Setup]
AppId={{#OvAppId}
AppName=OpticalVolume
AppVersion={#OvVersion}
AppVerName=OpticalVolume {#OvVersion}
AppPublisher=OpticalVolume
VersionInfoVersion={#OvVersion}.0
VersionInfoDescription=Installation d'OpticalVolume
VersionInfoProductName=OpticalVolume
DefaultDirName={autopf}\OpticalVolume
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern dynamic
SetupIconFile={#OvRoot}\assets\logo\genere\OpticalVolume.ico
WizardSmallImageFile={#OvRoot}\assets\logo\genere\Inno-58.png,{#OvRoot}\assets\logo\genere\Inno-72.png,{#OvRoot}\assets\logo\genere\Inno-87.png,{#OvRoot}\assets\logo\genere\Inno-116.png,{#OvRoot}\assets\logo\genere\Inno-145.png
UninstallDisplayIcon={app}\OpticalVolume.exe
UninstallDisplayName=OpticalVolume
OutputBaseFilename=OpticalVolume-{#OvVersion}-setup
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
AppMutex=OpticalVolume.Interface,OpticalVolume.Config,Global\OpticalVolume.Moteur
SetupMutex=OpticalVolume.Setup,Global\OpticalVolume.Setup
ShowLanguageDialog=no
LanguageDetectionMethod=none

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
fr.OvOuvrir=Ouvrir OpticalVolume
fr.OvRedemarrerSon=Redémarrer le son maintenant pour charger la nouvelle version (coupure de quelques secondes)
fr.OvEchecRegister=L'enregistrement du module audio a échoué (code %1).%n%nOpticalVolume est installé mais ne pourra pas agir tant que le problème persiste. Détails : %2
fr.OvDesinstPartielle=Certaines sorties audio n'ont pas pu être rétablies.%n%nLe module audio est conservé dans %1 pour qu'elles continuent de fonctionner. Pour les rétablir plus tard, lancez :%n%2
fr.OvDesinstEchec=Le rétablissement des sorties audio a échoué (code %1).%n%nSi le son ne fonctionne plus, lancez :%n%2%n%nDétails : %3

[Files]
Source: "{#OvBuild}\app\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#OvBuild}\{#OvMoteur}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#OvBuild}\OpticalVolumeApo.dll"; DestDir: "{app}\Module\{#OvModuleDir}"; Flags: onlyifdoesntexist uninsrestartdelete
Source: "{#OvRoot}\secours\Retirer-OpticalVolume.ps1"; DestDir: "{app}\Secours"; Flags: ignoreversion
Source: "{#OvRoot}\secours\Retirer-OpticalVolume.cmd"; DestDir: "{app}\Secours"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\OpticalVolume"; Filename: "{app}\OpticalVolume.exe"; Comment: "Volume Windows sur sortie optique"

[Run]
Filename: "{app}\{#OvMoteur}"; Parameters: "/restart-audio"; Description: "{cm:OvRedemarrerSon}"; \
  Flags: postinstall runascurrentuser runhidden waituntilterminated skipifsilent; Check: OvRedemarrageRecommande
Filename: "{app}\OpticalVolume.exe"; Description: "{cm:OvOuvrir}"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: dirifempty; Name: "{app}\Module"
Type: dirifempty; Name: "{app}"

[Code]
const
  UninstallV1 = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpticalVolume';

var
  MigrationV1: Boolean;
  RegisterOk: Boolean;
  RedemarrageRecommande: Boolean;

function DossierJournal(): String;
begin
  Result := ExpandConstant('{commonappdata}\OpticalVolume\Journal');
end;

function NouvelId(): String;
begin
  { 32 caractères hexadécimaux : GUID sans tirets ni accolades }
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

function InitializeSetup(): Boolean;
begin
  MigrationV1 := RegKeyExists(HKLM64, UninstallV1) and
    not RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{#OvAppId}_is1');
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Id, Json: String;
begin
  if CurStep = ssPostInstall then begin
    Id := NouvelId();
    RegisterOk := Exec(ExpandConstant('{app}\{#OvMoteur}'),
      '/result-id ' + Id + ' /register "' + ExpandConstant('{app}\Module\{#OvModuleDir}\OpticalVolumeApo.dll') + '"',
      '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
    if RegisterOk then begin
      if LireResultat(Id, Json) then
        RedemarrageRecommande := Pos('"restartAudioRecommended":true', Json) > 0;
      if MigrationV1 then
        RegDeleteKeyIncludingSubkeys(HKLM64, UninstallV1);
    end else
      SuppressibleMsgBox(FmtMessage(CustomMessage('OvEchecRegister'),
        [IntToStr(Code), DossierJournal() + '\opticalvolume.log']), mbError, MB_OK, IDOK);
  end;
end;

function OvRedemarrageRecommande(): Boolean;
begin
  Result := RegisterOk and RedemarrageRecommande;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Secours: String;
begin
  if CurUninstallStep = usUninstall then begin
    { Avant toute suppression de fichier : rétablir les sorties audio. }
    Secours := ExpandConstant('{commonappdata}\OpticalVolume\Secours\Retirer-OpticalVolume.cmd');
    if not Exec(ExpandConstant('{app}\{#OvMoteur}'), '/uninstall /quiet', '',
                SW_HIDE, ewWaitUntilTerminated, Code) then
      Code := -1;
    if (Code = 10) and not UninstallSilent then
      MsgBox(FmtMessage(CustomMessage('OvDesinstPartielle'),
        [ExpandConstant('{commonappdata}\OpticalVolume\Conserve'), Secours]), mbInformation, MB_OK)
    else if (Code <> 0) and (Code <> 10) and not UninstallSilent then
      MsgBox(FmtMessage(CustomMessage('OvDesinstEchec'),
        [IntToStr(Code), Secours, DossierJournal() + '\opticalvolume.log']), mbError, MB_OK);
  end;
end;
```

Notes :
- `NouvelId` produit 32 caractères hexadécimaux (MD5), ce qui suffit comme identifiant opaque. L'unicité est assurée par la date à la milliseconde et un aléa. Le moteur n'exige que le format.
- La désinstallation passe par `CurUninstallStepChanged(usUninstall)` plutôt que par `[UninstallRun]`, pour **lire le code de sortie** : `[UninstallRun]` n'en donne aucun (S26). [supposé] `usUninstall` est appelé avant la suppression des fichiers ; c'est le sens documenté de l'étape (S25), à confirmer au lot 6 avec le journal `/LOG` du désinstalleur.
- La désinstallation n'est **jamais interrompue**. S'arrêter laisserait l'utilisateur avec un produit à moitié retiré, et rien ne garantit qu'on puisse l'arrêter depuis `usUninstall`. Le moteur garantit à la place que les sorties restent fonctionnelles (code 10, Conserve).
- Désinstallation depuis Paramètres > Applications : Windows lance `UninstallString` (`unins000.exe`), qui s'élève lui-même (`PrivilegesRequired=admin`). Le chemin est **identique** à celui du bouton de l'appli. `usAppMutexCheck` demande de fermer l'appli si elle est ouverte.
- Données conservées après la désinstallation : `%ProgramData%\OpticalVolume` (journal, sauvegardes, état, secours). Leur suppression est une question ouverte (§ 10).
- `AppPublisher` est requis pour un affichage propre dans Paramètres ; « OpticalVolume » est provisoire (§ 10).

### 7.5 Ce que l'installeur ne fait pas

- Il n'active aucune sortie.
- Il ne redémarre pas le son sans la case cochée par l'utilisateur ; en mode silencieux, jamais (`skipifsilent`).
- Il n'installe aucun runtime (tout est autonome) et n'écrit pas dans le registre audio.
- Il ne demande jamais de redémarrer Windows : la DLL est dans un dossier neuf, et les suppressions programmées sont du ménage.

### 7.6 Module : `OpticalVolumeApo.rc`

Le bloc VERSIONINFO lit `OV_VER_MAJOR`, `OV_VER_MINOR` et `OV_VER_PATCH`, avec 0 par défaut s'ils sont absents (compilation à la main) ; `FileVersion` et `ProductVersion` valent `OV_VERSION_STRING`. La langue 040C est inchangée.

---

## 8. Tests et revue visuelle

### 8.1 Tests automatiques

| Suite | Contenu ajouté en v2 |
|---|---|
| Banc C++ (`tests/bench`) | **T36** : `TraceLevel` lu depuis `HKCU\…\OpticalVolumeSimulation\HKLM\SOFTWARE\OpticalVolume` via `OPTICALVOLUME_TRACE_REGKEY` : 0, 1, 2, absent, type incorrect. Vérifie aussi que `OPTICALVOLUME_TRACE` l'emporte. **T37** : `modulePath` et `moduleVersion` présents dans le fichier d'état. |
| `Test-Simulation.ps1` | Chemin du moteur ; `/register` (clés COM, `ModulePath`, ACL simulées, copie de Secours, purge d'un faux `Module\1.9.9-deadbeef`) ; `/install` sans module enregistré (code 6) ; `Pending` puis `/restart-audio` en simulation (vidage) ; `/set-trace` ; `/result-id` (JSON valide, `outcome`, suppression après 24 h simulée) ; `/uninstall` avec une sortie rendue inaccessible (code 10, Conserve, `InprocServer32` repointé) ; migration (arbre v1 simulé avec `InprocServer32` = `{app}\OpticalVolumeApo.dll` et `/register` qui le repointe). Les 73 vérifications de la v1 sont conservées. |
| `tests/Logique` (console net10.0) | `CalculEtat` : une entrée par ligne du tableau 4.5 ; `ComputeTargetGain` porté en C# comparé aux valeurs du banc C++ ; `StatusFile` avec les clés nouvelles et inconnues ; `Pending` antérieur au démarrage de Windows ignoré ; regroupement par adaptateur. |
| Installeur (`tests/Test-Installeur.ps1`, statique) | ISCC rend 0 ; le setup existe et sa ressource de version porte `version.txt`. Contrôle sur la publication : `OpticalVolume.exe`, `OpticalVolumeMoteur.exe` et un `*.pri` présents. |

Aucun test automatique n'installe réellement : l'installation et la désinstallation réelles relèvent du propriétaire (§ 9.2).

### 8.2 Mode démonstration et capture PNG

Options de ligne de commande de l'appli (traitées dans `Program.Main` avant l'inscription d'instance unique) :

| Option | Effet |
|---|---|
| `--demo` | Remplace `LecteurEtat` par `SourceDemo`, qui produit une sortie fictive par état du tableau 4.5, les InfoBars `IbAttente` et `IbPrototype`, et un groupe d'adaptateur. Les actions simulent 1,5 s d'attente puis réussissent, sans moteur ni UAC. Sous-titre « Démonstration ». |
| `--simulate <dossier>` | Lecture dans l'arbre simulé `HKCU\Software\OpticalVolumeSimulation\HKLM` et le dossier donné ; le moteur est appelé avec `/simulate`, sans élévation. Sous-titre « Simulation ». |
| `--capture <fichier.png>` | Après le premier rendu stable, capture puis fermeture. Code 0 si le PNG est écrit, 1 sinon. |
| `--theme light\|dark` | Force `RequestedTheme` de la racine (captures). |
| `--size <L>x<H>` | Taille de la fenêtre en epx (captures). |
| `--expand <diagnostic\|autres>` | Déplie un Expander avant la capture. |
| `--dialog <activer\|desactiver\|redemarrer\|desinstaller>` | Rend le contenu du dialogue **en ligne**, dans une carte au centre de la fenêtre et non dans un ContentDialog : les Popup ne sont pas capturés (S20). |
| `--text-scale <1.0–2.25>` | Ne change rien par lui-même : la capture suit le réglage système. Sert seulement à nommer le fichier. |

Déroulé de `--capture` (`Services/Capture.cs`) :
1. La fenêtre est créée normalement et activée. Le fond `Racine.Background` est forcé à `{ThemeResource SolidBackgroundFillColorBaseBrush}`, puisque Mica n'apparaît pas dans RenderTargetBitmap.
2. On attend `Loaded`, puis deux événements `CompositionTarget.Rendering` (mise en page et premier rendu des ItemsRepeater). Délai maximal de 10 s, sinon code 1.
3. `new RenderTargetBitmap().RenderAsync(Racine)` (taille naturelle), puis `GetPixelsAsync()` en BGRA8 (S20).
4. Encodage PNG avec `Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, …)`, `SetPixelData(Bgra8, Premultiplied, …)` et un DPI de 96 × `RasterizationScale`.
5. Écriture du fichier, puis `Application.Current.Exit()`.

`tests/Capture-Interface.ps1` produit dans `build\captures\` :
- `demo-clair-880x760.png` et `demo-sombre-880x760.png` ;
- `demo-clair-520x480.png` (taille minimale, carte en disposition étroite) ;
- `diagnostic-clair.png` et `autres-sorties-sombre.png` ;
- `dialogue-activer-clair.png`, `dialogue-desactiver-sombre.png` et `dialogue-desinstaller-clair.png`.

La revue visuelle par un agent se fait en ouvrant ces PNG (outil Read). [supposé] La capture demande une session de bureau interactive : un agent lancé depuis l'application de bureau de Claude tourne dans la session du propriétaire et devrait pouvoir l'utiliser. Sinon, le propriétaire lance `build.ps1 -Capture` lui-même.

---

## 9. Lots et vérifications

### 9.1 Lots ordonnés

| Lot | Contenu | Fini quand |
|---|---|---|
| **0 — Outils** (propriétaire) | `winget install Microsoft.DotNet.SDK.10` (10.0.405) et `winget install JRSoftware.InnoSetup` (6.7.4 si proposée) ; vérifier `dotnet --list-sdks` et `ISCC.exe /?` | les deux commandes répondent |
| **1 — Version et logo** | `version.txt`, `global.json`, SVG, `tools/Build-Logo.ps1`, fichiers générés versionnés ; macros de version dans `OpticalVolumeApo.rc` et build.ps1 | ICO et PNG relus visuellement ; la DLL compilée porte 2.0.0.0 |
| **2 — Module** | `TraceLevel` (InitOnce, registre, `OPTICALVOLUME_TRACE_REGKEY`), désactivé par défaut ; `modulePath` et `moduleVersion` ; T36 et T37 | banc entièrement vert |
| **3 — Moteur** | `git mv src/config → src/moteur` et `src/commun` ; retrait de l'interface, des ressources, de l'auto-copie, de l'entrée Uninstall et de la suppression des fichiers ; verbes `/register`, `/set-trace`, `/result-id` ; Pending, ACL, Conserve, purge, codes 6, 10 et 11 ; `Test-Simulation.ps1` étendu | simulation entièrement verte ; état réel inchangé (contrôle du script) |
| **4 — Squelette de l'appli** | csproj, Program.Main avec instance unique, fenêtre, TitleBar, Mica, resw, `--demo`, `--capture` ; publication AOT ; **mesure de la taille** ; métapaquet ou composants | `build.ps1 -Target App` produit un exe qui démarre ; première capture PNG lisible |
| **5 — Appli fonctionnelle** | LecteurEtat, CalculEtat, COM généré, rappels, surveillance, cartes, groupes, InfoBars, dialogues, appel au moteur, diagnostic, À propos ; `tests/Logique` | `--simulate` permet d'activer et de désactiver une sortie simulée de bout en bout |
| **6 — Installeur** | `OpticalVolume.iss`, cible Installer, `Test-Installeur.ps1` ; vérification du moment de `usUninstall` (journal `/LOG` du désinstalleur, en simulation impossible, donc par le propriétaire au lot 8) | ISCC rend 0 ; le setup est produit |
| **7 — Revue visuelle et accessibilité** | captures (§ 8.2), corrections, passage au Narrateur, contraste élevé, texte à 225 % | captures validées par le propriétaire |
| **8 — Validation sur machine** (propriétaire) | § 9.2 | toutes les cases cochées |
| **9 — Documentation** | README v2 (installation, désinstallation, secours, journal) ; renvois dans DESIGN.md (§ 8, 9 → DESIGN-V2) ; suppression des mentions de l'interface WinForms | relu |

### 9.2 Ce que seul le propriétaire peut vérifier

Ces vérifications demandent une élévation, une écriture dans HKLM, un redémarrage du son ou une écoute ; elles sont interdites à l'agent.
1. **Migration v1 → v2** sur cette machine (deux sorties v1 installées) :
   - une seule entrée « OpticalVolume » dans Paramètres > Applications ;
   - `InprocServer32` pointe vers `Module\2.0.0-…` ;
   - le son suit le curseur après la case « Redémarrer le son » ;
   - l'ancienne `OpticalVolumeApo.dll` a disparu (tout de suite ou après le redémarrage de Windows).
2. **Mise à jour 2.0.0 → 2.0.1** (version incrémentée pour l'essai) avec le son en cours de lecture :
   - aucune erreur de fichier verrouillé ;
   - état 8 si la case est décochée, puis retour à l'état 7 après redémarrage du son.
3. **Désinstallation depuis Paramètres > Applications**, puis depuis le bouton de l'appli :
   - les sorties sont rétablies (FxProperties identiques à l'export de `Sauvegardes`) ;
   - le son fonctionne ;
   - `{app}` est supprimé ;
   - `%ProgramData%\OpticalVolume\Secours` est présent.
   - Journal `/LOG` du désinstalleur : le moteur s'exécute bien avant la suppression des fichiers.
4. **Réinstallation** après désinstallation : les sorties sont à réactiver à la main ; aucun reste dans le registre COM.
5. **Journal de diagnostic** : activer, redémarrer le son, puis contrôler que `trace-<pid>.log` et les événements Application apparaissent ; désactiver, redémarrer, puis contrôler qu'il n'y a plus de nouvelle trace. Cela confirme la lecture de HKLM depuis audiodg.
6. **Deux versions du module dans audiodg** (§ 3.5) : après `/register` sans redémarrage, ouvrir un nouveau flux et lire `modulePath` dans le fichier d'état.
7. **UAC** : le nom affiché est « OpticalVolume » (éditeur inconnu, attendu sans signature) ; refuser l'UAC donne l'InfoBar « Action annulée ».
8. **Écoute** : niveau, sourdine, absence de clics au basculement. Seul le propriétaire peut juger avec l'amplificateur.
9. **Captures réelles** avec Mica (ce que RenderTargetBitmap ne rend pas) en thème clair et sombre, et à 125 % / 150 % d'échelle.
10. **Désinstallation partielle** (code 10) : à provoquer seulement si le propriétaire le souhaite, en retirant temporairement les droits d'écriture sur une clé FxProperties.

---

## 10. Questions ouvertes

1. **Windows App SDK 2.7.2 au lieu de 1.8** : la 1.8 est hors service depuis le 24/09/2026 (S7). Le propriétaire valide-t-il 2.7.2 ? Les runtimes 1.8 et 2.7.0 déjà installés ne servent pas, puisque le déploiement est autonome.
2. **Inno 6.7.4 ou 6.7.3** : 6.7.4 corrige une double libération COM (S24). Quelle version winget propose-t-il réellement ?
3. **Native AOT avec WinUI 2.x** : la prise en charge est documentée depuis 1.6 (S12), pas spécifiquement pour 2.x. Si l'AOT bloque (avertissements IL incontournables, plantage XAML), accepte-t-on le repli autonome non rogné (+30 à 50 Mo, estimation) ?
4. **Métapaquet ou composants** : quelle est la plus petite combinaison de paquets qui démarre en autonome ? Taille réelle de la publication et de l'installeur ? (Mesure au lot 4.)
5. **Données dans ProgramData à la désinstallation** : on les conserve (journal, sauvegardes, secours). Faut-il une case « Supprimer aussi les journaux et sauvegardes » dans le désinstalleur ?
6. **Journal désactivé par défaut** : la v1 l'activait. Le propriétaire veut-il l'activer par défaut pendant les premières semaines de la v2 ?
7. **Nom de l'éditeur** (`AppPublisher`, affiché dans Paramètres et par l'UAC du setup) : « OpticalVolume » ou le nom du propriétaire ?
8. **Groupement par adaptateur** : faut-il pouvoir activer une seule sortie d'un appareil qui en a plusieurs (par exemple Haut-parleurs sans S/PDIF) ? La conception actuelle agit sur tout le groupe.
9. **Sorties sans volume matériel** : l'interrupteur y est grisé (risque de double atténuation). Faut-il une dérogation (« Activer quand même ») ?
10. **Ordre de `usUninstall` par rapport à la suppression des fichiers**, et possibilité d'interrompre la désinstallation : non vérifié (S25 et S26 incomplets sur ce point ; page `topic_uninstallrunsection.htm` en 404).
11. **Lecture de `HKLM\SOFTWARE\OpticalVolume` depuis audiodg** : supposée par analogie avec Equalizer APO, à confirmer (§ 9.2, point 5).
12. **Coexistence de deux versions du module** dans un même audiodg, et cache COM du chemin : supposées sans danger, à observer (§ 9.2, point 6).
13. **PRI et ressources en mode non empaqueté** : nom exact du fichier `.pri` produit par la publication autonome, et besoin réel d'`EnableMsixTooling`. À vérifier au lot 4.
14. **Unité de `PreferredMinimumWidth/Height`** (S23 ne la précise pas) et gestion du thème des boutons de légende par le contrôle TitleBar (faut-il `AppWindow.TitleBar.PreferredTheme` ?).
15. **Capture PNG depuis une session d'agent** : à confirmer au lot 4 ; sinon les captures restent à la main du propriétaire.
16. **Options Edge sans fenêtre** pour le rendu du logo (`--headless=new`, `--default-background-color`, `--screenshot`) : documentées par Chromium et non par Microsoft Learn, à valider au lot 1.

---

## 11. Ajouts décidés par le propriétaire (l'emportent sur 5.3 et 5.4)

Le propriétaire a demandé que deux options classées « plus tard » entrent dans la v2 :
le plafond de volume et la remise en place automatique.

### 11.1 Plafond de volume (par sortie)

**Sens.** Un décalage fixe appliqué à toute la course du curseur : à 100 %, la sortie est
à −X dB au lieu de 0 dB. Ce n'est pas un écrêtage (pas de zone morte en haut du curseur).
Gain final = `ComputeTargetGain(...)` × 10^(−X/20). Le plafond s'applique aussi au gain de
secours. X va de 0 (aucune limite, valeur par défaut) à 40 dB, par pas de 0,5 dB.

**Stockage.** `HKLM\SOFTWARE\OpticalVolume\Settings\{guid}`, valeur `CeilingTenthsDb`
(REG_DWORD, dixièmes de dB d'atténuation, 0 à 400 ; absente = 0).
- La clé `Settings\{guid}` est créée par le moteur à `/install` (et supprimée à `/remove`
  et `/uninstall`), avec une ACL explicite : SYSTEM et Administrateurs contrôle total ;
  Utilisateurs **lecture + écriture de valeurs seulement** (`ReadKey | SetValue`, 2.0.1),
  sans création de sous-clé ni de lien. La clé parente `Settings` reçoit sa propre ACL
  (mêmes entrées, Utilisateurs `ReadKey`). L'appli lit avec `KEY_QUERY_VALUE` seul et
  écrit avec `KEY_SET_VALUE` seul : elle règle donc le plafond **sans élévation**, et un
  utilisateur ne peut rien y créer d'autre. `/register` remet ces ACL sur les clés
  `Settings` existantes (réparation de la 2.0.0, voir la fin du document).
- Le module ne fait confiance à rien : type REG_DWORD exigé, valeur bornée à 0–400,
  toute erreur = 0.
- Pour les tests, la base `HKLM\SOFTWARE\OpticalVolume` est redirigée par la même
  variable que `TraceLevel` (§ 5.1, `OPTICALVOLUME_TRACE_REGKEY`, à renommer
  `OPTICALVOLUME_REGKEY` puisqu'elle sert aux deux).

**Lecture par le module, sans redémarrer le son.**
- Le premier `LockForProcess` lit la valeur (hors temps réel) avant de démarrer le fil de
  travail : aucune notification de volume ne peut publier une cible sans plafond (2.0.1).
- Le fil de travail ouvre `Settings\{guid}` au démarrage, lit la valeur, puis arme
  `RegNotifyChangeKeyValue(REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
  asynchrone, événement)`. L'événement rejoint l'attente existante du fil ; à chaque
  signal : relecture, réarmement, republication du gain cible.
- Si la clé n'existe pas (sortie installée par la v1) : plafond 0, et nouvel essai
  d'ouverture à chaque bilan du fil ; le moteur crée la clé à `/register` pour toutes
  les sorties déjà installées.
- Le plafond est un `std::atomic<float>` (gain linéaire) multiplié au moment de publier
  le gain cible, hors temps réel. `APOProcess` ne change pas : il suit `targetGain` avec
  la rampe existante, donc un changement de plafond est sans clic.
- Fichier d'état : nouvelle clé `ceilingDb=-X.X` ; `targetGainDb` inclut le plafond.
- Banc : tests du calcul, du changement en direct (clé de test sous HKCU), des valeurs
  invalides (type, hors bornes), de la clé absente, et du plafond appliqué au gain de
  secours.

**Interface.** Dans la carte d'une sortie activée, une ligne dépliable « Niveau maximal » :
- `Slider` de 0 à −40 dB, pas de 0,5 dB, valeur affichée à droite (« Aucune limite » à 0,
  sinon « −6,0 dB ») ; description : « À 100 %, cette sortie reste {0} dB sous son niveau
  maximal. Utile pour protéger des enceintes puissantes. »
- La valeur est écrite au relâchement du curseur (et au clavier, après 400 ms sans
  changement), directement par l'appli. Pas de dialogue, pas de redémarrage du son.
- La ligne de niveau devient « Niveau appliqué : −23,5 dB (niveau maximal −6,0 dB) » quand
  un plafond est réglé : l'état n'est jamais caché.
- Sortie non activée ou débranchée : ligne masquée. Écriture refusée (clé absente ou ACL) :
  InfoBar d'erreur avec le détail, curseur remis à la valeur lue.

### 11.2 Remise en place automatique

**Sens.** Quand l'appareil change de prise USB (Windows crée une nouvelle sortie) ou
qu'une mise à jour de Windows ou du pilote retire le réglage, OpticalVolume se remet en
place sans intervention. Rien ne tourne en permanence : une tâche planifiée lance le
moteur, qui fait le travail et s'arrête.

**Tâche planifiée** `\OpticalVolume\Suivi`, compte SYSTEM, niveau le plus élevé,
`MultipleInstancesPolicy=IgnoreNew`, limite d'exécution 5 minutes (2.0.1 : au-delà du
pire cas du moteur, attente du mutex, arrêt du service jusqu'à 60 s, essais de
démarrage ; `/register` recrée la tâche avec `/F`), action
`"<InstallDir>\OpticalVolumeMoteur.exe" /follow`. Déclencheurs :
1. au démarrage de Windows (délai 30 s) ;
2. à l'ouverture de session de tout utilisateur ;
3. sur événement du journal `Microsoft-Windows-Audio/Operational`, ID 65 (« état du
   périphérique audio modifié », constaté sur cette machine à l'arrivée d'une sortie).
   Le lot vérifie sur machine que le canal est activé et relève le XML exact d'un
   événement 65 ; si un déclencheur plus précis existe (arrivée d'une sortie Render),
   il le prend.
Créée et supprimée par le moteur avec `schtasks.exe /Create /XML` et `/Delete` (XML
généré par le moteur, UTF-16). Neutralisée en simulation (le XML est écrit dans le
dossier simulé et vérifié par le test).

**Verbe `/follow`** (élevé ; refuse avec 5 sinon) :
1. attend 3 s (les propriétés d'une sortie neuve se stabilisent), prend le mutex du moteur ;
2. dresse la liste des **appareils suivis** : pour chaque `Endpoints\{guid}` connu, sa clé
   d'adaptateur (`Endpoints.AdapterKeyOf`, VID/PID) et son nom de sortie (règle « même
   adaptateur » de DESIGN.md § 7.4 révisée en § 17). Ces deux valeurs sont enregistrées
   dans `Endpoints\{guid}` à l'installation (`AdapterKey`, `DeviceName`) pour rester
   connues quand la sortie d'origine a disparu ;
3. pour chaque sortie Render **active** d'un appareil suivi, sans notre CLSID dans `,7` :
   - emplacement libre, pas de clé composite → `InstallEndpoint` (cas « nouvelle prise »
     et cas « réglage effacé ») ; le plafond de la sortie d'origine est recopié dans le
     `Settings\{guid}` de la nouvelle ;
   - emplacement occupé par un autre effet, ou clé composite → rien, journalisé (l'appli
     montre l'état 4 ou 2 ; le remplacement reste une décision de l'utilisateur) ;
4. s'il n'a rien modifié : fin, code 0, sans rien toucher (idempotent : le redémarrage du
   son qu'il provoque redéclenche la tâche, qui ne doit alors rien faire) ;
5. s'il a modifié quelque chose : **règle du redémarrage du son** — il ne redémarre le
   son que si aucune sortie Render active ne joue de son (2.0.1 : crête-mètre de chaque
   sortie, `IAudioMeterInformation::GetPeakValue` sur l'`IMMDevice`, relevé 10 fois en
   900 ms ; un seul relevé au-dessus du seuil de 0,0001 (−80 dB) sur une seule sortie =
   son en cours ; le seuil écarte les signaux de maintien inaudibles de type Sound Keeper,
   qui empêchent la sortie de s'endormir (relevés à 0,000006, environ −104 dB) ; mesure
   indépendante de la session Windows, contrairement à l'énumération des sessions de la
   2.0.0 faite depuis la session 0) ; un relevé NaN ou toute erreur d'activation ou de
   lecture : pas de redémarrage. La crête maximale de chaque sortie, le seuil et la décision
   sont journalisés. Sans
   redémarrage, il écrit `Pending\{guid}` : l'appli affiche « en attente du redémarrage
   du son » et le réglage prend effet au prochain redémarrage du son ou de Windows ;
6. journal `[follow]` : chaque sortie examinée, la décision et sa raison.

**Réglage.** `HKLM\SOFTWARE\OpticalVolume\FollowEnabled` (REG_DWORD, absent = 1). Verbe
`/set-follow 0|1` : écrit la valeur, crée ou supprime la tâche. `/register` crée la tâche
si le réglage vaut 1 ; `/uninstall` la supprime toujours. Dans l'appli, section
« Réglages » placée avant Diagnostic, un interrupteur « Remettre en place
automatiquement » ; description : « Si l'appareil change de prise USB ou si une mise à
jour de Windows retire le réglage, OpticalVolume se réactive tout seul. » Activé par
défaut. Le changer demande une élévation (UAC).

L'InfoBar `IbEfface` et son bouton « Réactiver » restent : ils servent quand le suivi est
désactivé ou n'a pas encore tourné.

**Tests (simulation).** `/follow` : sortie sœur neuve dans l'arbre simulé → installée,
plafond recopié ; réglage effacé → remis ; emplacement occupé → rien ; deuxième passage →
aucune modification ; `/set-follow` → XML de tâche présent ou absent, bien formé.

### 11.3 Le test de simulation doit tourner sur une machine où OpticalVolume est installé

La v1 est réellement installée et en service sur la machine de développement, et le
restera pendant le développement. `Test-Simulation.ps1` refusait de tourner dans ce cas.
La copie de l'état réel vers l'arbre simulé doit donc être **assainie** : notre CLSID est
retiré du `,7` simulé (remplacé par l'état de la sauvegarde), et la clé produit ainsi que
les clés COM simulées partent vides. Le contrôle final « état réel inchangé » reste.

---

## 12. Décisions sur les questions ouvertes (§ 10)

1. Windows App SDK **2.7.2** : validé.
2. Inno Setup : la version installée par winget sur la machine (ISCC dans
   `%LOCALAPPDATA%\Programs\Inno Setup 6\`) ; build.ps1 cherche là, puis dans
   `Program Files (x86)` et `Program Files`.
3. Native AOT : à tenter, **sans y passer plus d'une heure**. Si l'AOT pose problème, on
   livre en autonome non rogné ; le poids n'est pas un critère. Le code reste écrit de
   façon compatible AOT (§ 4.1, § 6.2).
5. Désinstallation : `%ProgramData%\OpticalVolume` est supprimé, sauf `Secours` et
   `Sauvegardes`. Pas de case à cocher.
6. Journal de diagnostic : désactivé par défaut, sans période transitoire.
7. `AppPublisher` : « NeySlim ».
8. Groupement par adaptateur : on agit sur tout le groupe, pas de réglage par sortie.
9. Sorties sans volume matériel : pas de dérogation.
Les points 4 et 10 à 16 se tranchent par mesure pendant les lots ; ce qui ne peut pas
être vérifié sans élévation est consigné pour le propriétaire.

### Logo retenu (remplace le concept et les SVG du § 6.4)

Le propriétaire a écarté le haut-parleur, trop générique, et choisi **une molette de
volume** sur une tuile arrondie bleue façon Windows 11. Un arc de jauge ouvert en bas
figure la course du volume : la partie pleine est le niveau réglé, la partie atténuée le
reste de la course. L'arc se termine par un bouton blanc dont le centre rouge rappelle la
lumière d'une fibre optique (Toslink).

- Couleurs : fond en dégradé de `#3A96DD` à `#0F4C9E` ; glyphe `#FFFFFF` ; reste de la
  course en blanc à 40 % (50 % dans la variante petite) ; lumière en dégradé radial de
  `#FF7A5C` à `#E8352B` (aplat `#E8352B` dans la variante petite) ; ombre du bouton
  `#0B3A7A` à 28 % ; liseré blanc à 18 %.
- Variante petite (16 à 32 px), dessinée sur une grille de 16 unités : arc de 2 px,
  bouton de 6 px centré sur un coin de pixel, lumière de 2 × 2 px, sans liseré, sans
  ombre ni dégradé rouge.
- Les fichiers `assets/logo/OpticalVolume.svg` et `OpticalVolume-petit.svg` font foi ;
  les blocs SVG recopiés au § 6.4 sont périmés. La méthode de génération
  (`tools/Build-Logo.ps1`) et les noms des fichiers produits ne changent pas.

### Simplifications décidées par le propriétaire (l'emportent sur tout le reste)

OpticalVolume a un seul utilisateur et une seule machine. Les versions précédentes n'ont
servi que quelques minutes. On ne code donc **aucune reprise d'un état antérieur** et
aucune protection contre des situations qui n'existent pas.

- **Pas de migration depuis la v1.** Le § 7.3 est supprimé, ainsi que tout ce qui en
  dépend : purge de l'ancienne `OpticalVolumeApo.dll` et des restes `*.old-*` / `*.new-*`
  (§ 3.5), suppression de l'entrée `Uninstall\OpticalVolume` de la v1, mutex
  `OpticalVolume.Config` dans `AppMutex`, compatibilité de l'appli avec l'ancien argument
  `/uninstall` (§ 4.8), vérification « migration » du test de simulation (§ 8.1) et
  point 1 du § 9.2. Le propriétaire désinstalle la v1 lui-même avant d'installer la v2.
- **Pas de détection de l'ancien prototype** (Equalizer APO + VolumeOptique.exe) : plus
  d'InfoBar `IbPrototype`, plus de détection dans la lecture des sorties, plus de texte
  associé. Le dossier `prototype/` du dépôt est supprimé (il reste dans l'historique git).
- Règle pour la suite : ne pas ajouter de fonction « au cas où » sans besoin exprimé.

### Corrections de la 2.0.1 (l'emportent sur tout ce qui précède)

1. **Plafond illisible par l'appli.** L'ACL de la 2.0.0 sur `Settings\{guid}` ne donnait pas
   `KEY_ENUMERATE_SUB_KEYS` aux Utilisateurs, alors que l'appli ouvrait la clé avec `KEY_READ` :
   accès refusé avalé, « Aucune limite » toujours affiché, plafond impossible à retirer. L'appli
   lit désormais avec `KEY_QUERY_VALUE` seul ; le moteur donne `ReadKey | SetValue` sur
   `Settings\{guid}` et `ReadKey` sur `Settings` ; `/register` remet ces ACL sur les clés
   existantes. `tests\Logique` pose réellement ces ACL sur une clé de l'arbre simulé et y fait
   lire et écrire l'appli.
2. **Règle du redémarrage du son** : crête-mètre des sorties au lieu des sessions (§ 11.2).
   Seuil du son en cours : 0,0001 (−80 dB). Variable de simulation : `OPTICALVOLUME_SIM_SON`
   (crête maximale simulée, comparée au seuil ; absente ou illisible = doute, pas de
   redémarrage).
3. **Désinstallation, code 8** (sorties rétablies, son non redémarré) : nettoyage normal de
   ProgramData et message « redémarrez Windows » (anglais et français).
4. **Tâche de suivi** : limite d'exécution 5 minutes (§ 11.2).
5. **Plafond au démarrage d'une instance** : lu par `LockForProcess` avant le fil (§ 11.1) ;
   banc T39.
