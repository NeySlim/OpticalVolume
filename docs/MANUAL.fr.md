# OpticalVolume

*[English](MANUAL.md) · Français · [Retour au README](../README.md)*

Rend le curseur de volume de Windows efficace sur les sorties audio numériques (USB vers
optique S/PDIF, HDMI…) dont le volume matériel n'agit pas sur le son envoyé.

## Le problème

Certains adaptateurs USB (par exemple « USB AUDIO  CODEC », puce TI PCM290x) annoncent
à Windows un réglage de volume matériel. Windows s'en sert au lieu d'atténuer le son
lui-même, mais sur ces adaptateurs le réglage ne touche que la sortie analogique : la
sortie optique reste à plein niveau, quelle que soit la position du curseur.

## La solution

OpticalVolume place un petit module (un « APO », Audio Processing Object) dans le
moteur audio de Windows, sur la sortie choisie. Ce module multiplie le signal par le
gain qui correspond au curseur de volume et à la sourdine de Windows, juste avant
l'envoi à l'adaptateur. Le curseur, les touches multimédia et la sourdine retrouvent
leur effet sur la sortie optique.

Le module agit comme « effet de sortie » (EFX) : il s'applique une seule fois à tout ce
qui sort par la sortie, y compris les flux RAW. Il n'amplifie jamais : 100 % correspond
à 0 dB (ou au niveau maximal choisi), 0 % et la sourdine donnent le silence, les
changements de volume sont lissés sur 30 ms.

OpticalVolume 2 comprend :

- `OpticalVolume.exe` : l'application (WinUI 3, style Paramètres de Windows 11), qui
  tourne sans droits administrateur ;
- `OpticalVolumeMoteur.exe` : le moteur sans fenêtre qui fait les modifications ; l'appli
  le lance avec une demande d'autorisation (UAC) pour chaque action ;
- `OpticalVolumeApo.dll` : le module audio (C++, chargé par Windows dans `audiodg.exe`) ;
- `Retirer-OpticalVolume.ps1` / `.cmd` : un script de secours autonome qui remet la
  configuration audio d'origine ;
- un installeur Inno Setup, `OpticalVolume-2.0.2-setup.exe`.

La conception est décrite dans [`docs/DESIGN-V2.md`](DESIGN-V2.md) (application,
moteur, installeur, compilation) et [`docs/DESIGN.md`](DESIGN.md) (module audio).

## Prérequis

- Windows 10 2004 (build 19041) ou plus récent, 64 bits. Les notifications de volume
  utilisées par le module demandent Windows 11 ; sinon le module lit le volume par une
  méthode de repli.
- Les droits administrateur pour installer, désinstaller et pour chaque modification.
- Les « Améliorations audio » activées sur la sortie (voir les limites).

Aucun runtime à installer : l'appli embarque .NET et le Windows App SDK, le moteur
utilise le .NET Framework 4.8 intégré à Windows.

**Langue** : l'appli, l'installeur et le script de secours sont en français si Windows
est en français (toute variante : France, Canada, Belgique, Suisse…), en anglais sinon.

## Installation

1. Lancer `OpticalVolume-2.0.2-setup.exe` et accepter la demande d'autorisation.
2. Cliquer « Installer ». Il n'y a ni choix de dossier ni options : OpticalVolume
   s'installe toujours dans `C:\Program Files\OpticalVolume`.
3. Sur la page de fin, « Ouvrir OpticalVolume » lance l'appli.

L'installeur n'active OpticalVolume sur aucune sortie : c'est un choix fait dans l'appli.

**Mise à jour** : lancer le setup d'une version plus récente. Le module est posé dans un
dossier neuf (`Module\<version>-<empreinte>\`), donc rien n'est bloqué même si le son
joue. Si des sorties sont déjà activées, la page de fin propose « Redémarrer le son
maintenant pour charger la nouvelle version » (case cochée). Sans redémarrage du son,
la nouvelle version se charge au prochain démarrage de Windows ; d'ici là, l'appli
indique « ancienne version du module ».

Fichiers installés :

```
C:\Program Files\OpticalVolume\
  OpticalVolume.exe, *.dll, *.pri, Assets\      l'appli et son framework
  OpticalVolumeMoteur.exe                       le moteur
  Module\<version>-<empreinte>\OpticalVolumeApo.dll
  Secours\Retirer-OpticalVolume.ps1 et .cmd
  LICENSE.txt, THIRD-PARTY-NOTICES.txt, licenses\   licence et mentions des composants tiers
C:\ProgramData\OpticalVolume\
  Etat\              état du module par sortie, journal de diagnostic du module
  Journal\           journal du moteur (opticalvolume.log)
  Sauvegardes\       exports .reg faits avant chaque modification
  Secours\           copie durable du script de secours
```

Dans le registre, OpticalVolume écrit exactement deux valeurs dans `FxProperties` de
chaque sortie activée (l'effet de sortie et sa liste de modes). Les valeurs d'origine
sont sauvegardées sous `HKLM\SOFTWARE\OpticalVolume\Endpoints\{guid}\Backup`, en plus
d'un export `.reg` complet avant chaque modification.

## Utilisation

L'appli présente une carte par sortie audio. Les sorties d'un même appareil (par
exemple Haut-parleurs et S/PDIF d'un adaptateur USB, ou le même adaptateur branché sur
un autre port) sont regroupées dans une seule carte.

- **Activer** : basculer l'interrupteur de la carte, puis choisir « Activer et redémarrer
  le son » (le son est coupé quelques secondes dans toutes les applications) ou « Activer
  sans redémarrer » (le changement s'appliquera au prochain redémarrage du son ou de
  Windows). Si un autre effet occupe déjà l'emplacement, il est sauvegardé puis
  remplacé, et rétabli à la désactivation.
- **Désactiver** : basculer l'interrupteur. Pensez à baisser le volume de
  l'amplificateur avant de redémarrer le son.
- **Niveau maximal** : pour une sortie activée, la ligne « Niveau maximal » règle un
  décalage de 0 à 40 dB : à 100 %, la sortie reste X dB sous son niveau maximal. Le
  réglage s'applique tout de suite, sans redémarrer le son ni demander d'autorisation.
- **Remettre en place automatiquement** (section Réglages, activé par défaut) : si
  l'appareil change de prise USB ou si une mise à jour de Windows ou du pilote retire
  le réglage, une tâche planifiée (`\OpticalVolume\Suivi`) réactive OpticalVolume. Elle
  ne redémarre le son que si rien ne joue ; sinon le changement attend le prochain
  redémarrage du son.
- L'état de chaque sortie est affiché en clair (« Actif — le curseur de volume de
  Windows règle cette sortie. », « en veille », « prendra effet au redémarrage du son »…),
  avec le niveau réellement appliqué.

Les autres sorties (volume déjà réglé par Windows, désactivées ou absentes) sont dans
« Autres sorties ».

### Diagnostic

- **Journal de diagnostic du module** (désactivé par défaut) : enregistre le chargement
  du module et ses échanges avec Windows dans le journal Application et dans
  `C:\ProgramData\OpticalVolume\Etat\trace-<pid>.log`. Il prend effet au redémarrage du
  son.
- **Copier le rapport de diagnostic** : copie dans le presse-papiers les versions, les
  réglages et l'état de chaque sortie.
- **Redémarrer le son**, **Ouvrir le dossier du journal**.
- Journal du moteur : `C:\ProgramData\OpticalVolume\Journal\opticalvolume.log`.

## Désinstallation

Par Paramètres > Applications > OpticalVolume > Désinstaller, ou par le bouton
« Désinstaller… » de l'appli (même programme de désinstallation).

1. Le moteur retire OpticalVolume de toutes les sorties, remet les effets d'origine,
   redémarre le son, supprime la tâche planifiée et l'enregistrement du module.
2. Les fichiers de `C:\Program Files\OpticalVolume` sont supprimés.
3. `C:\ProgramData\OpticalVolume` est supprimé, **sauf** `Secours` et `Sauvegardes`, qui
   restent disponibles.

Si une sortie ne peut pas être rétablie, le module est conservé dans
`C:\ProgramData\OpticalVolume\Conserve` pour que le son continue de fonctionner, et un
message indique comment terminer avec le script de secours. Si le rétablissement
échoue complètement, rien n'est supprimé dans ProgramData et un message indique le
script de secours et le journal.

## En cas de problème : script de secours

Si le son ne fonctionne plus sur une sortie :

1. **Sans droits administrateur, tout de suite** : Paramètres > Système > Son > la
   sortie > Améliorations audio > « Désactivé ». Windows n'exécute plus aucun effet
   sur cette sortie, OpticalVolume compris (le volume optique redevient fixe).
2. **Remettre la configuration d'origine** : double-cliquer
   `C:\ProgramData\OpticalVolume\Secours\Retirer-OpticalVolume.cmd` (ou la copie de
   `C:\Program Files\OpticalVolume\Secours\`). Il demande l'élévation, puis :
   - supprime la tâche planifiée de remise en place automatique ;
   - remet sur chaque sortie l'effet d'origine (depuis la sauvegarde) ou retire
     simplement le module ;
   - redémarre le service audio ;
   - supprime l'enregistrement d'OpticalVolume.

   Il ne dépend ni de l'appli ni du moteur ni du module, et affiche chaque action. Il
   reste disponible après la désinstallation.
3. **Restauration manuelle** : les exports `.reg` de
   `C:\ProgramData\OpticalVolume\Sauvegardes\` contiennent l'état complet de
   `FxProperties` avant chaque modification ; un double-clic (en administrateur) les
   réimporte.

Si le module ne semble pas actif (« en veille ») : lancer un son sur la sortie. S'il
reste inactif, redémarrer le son depuis l'appli, puis débrancher et rebrancher
l'adaptateur, puis redémarrer Windows.

## Limites connues

1. **Mode exclusif** : les applications qui ouvrent la sortie en mode exclusif WASAPI
   (certains lecteurs audiophiles, certains jeux) court-circuitent le moteur audio et
   tous ses effets. Le son sort alors à plein niveau.
2. **Améliorations audio désactivées** : Windows n'exécute plus les effets de la sortie,
   le module ne fait donc plus rien. L'appli le signale et propose d'ouvrir les
   propriétés de la sortie.
3. **Sortie analogique du même adaptateur** : elle reçoit à la fois le volume matériel
   et l'atténuation du module (volume appliqué deux fois). Le module est fait pour
   l'usage optique.
4. **Résolution** : l'atténuation est numérique. En 16 bits, à −64 dB, il reste
   environ 32 dB de dynamique. Si le récepteur l'accepte, régler le format de la sortie
   sur 24 bits (Paramètres > Son > la sortie > Format).
5. **Balance gauche/droite** : ignorée.
6. **Démarrage** : jusqu'à 250 ms de silence en tout début de lecture si Windows
   n'envoie pas tout de suite le volume ; si aucune source de volume ne répond, le
   module applique −30 dB au bout de 3 s plutôt que le plein volume.
7. **Signature** : les exécutables ne sont pas signés ; l'UAC affiche « Éditeur
   inconnu ».

## Compilation

Outils :

- Visual Studio 2022 ou Build Tools 2022 avec la charge « Développement Desktop en
  C++ » (MSVC x64, requis aussi par Native AOT) ;
- Windows SDK 10.0.22000 ou plus récent (testé avec 10.0.26100.0) ;
- SDK .NET 10 (`winget install Microsoft.DotNet.SDK.10`, version fixée par
  `global.json`) ; les paquets NuGet (Microsoft.WindowsAppSDK.WinUI 2.7.2) sont
  téléchargés à la première compilation ;
- le `csc.exe` du .NET Framework 4.8 (présent dans Windows) pour le moteur ;
- Inno Setup 6.6 ou plus récent (`winget install JRSoftware.InnoSetup`) pour
  l'installeur ;
- PowerShell 5.1 (celui de Windows).

La version de tous les binaires et du setup vient de `version.txt`.

Depuis la racine du dépôt :

```powershell
.\build.ps1 -Clean                  # supprime toutes les sorties de compilation
.\build.ps1                         # tout : module, banc, moteur, appli, tests de logique, installeur
.\build.ps1 -Test                   # tout, puis tous les tests
.\build.ps1 -Target Apo -Test       # le module seul, puis le banc
.\build.ps1 -Target App -NoAot      # l'appli en autonome non rogné
.\build.ps1 -Target Capture         # captures PNG de l'interface (mode démonstration)
.\build.ps1 -Target Logo            # régénère assets\logo\genere (Edge requis)
```

Paramètres :

| Paramètre | Effet |
|---|---|
| `-Configuration Release\|Debug` | module, banc et moteur (défaut Release) ; l'appli est toujours publiée en Release |
| `-Target` | `All` (défaut : Apo, Bench, Moteur, App, Logique, Installer), `Apo`, `Bench`, `Moteur`, `App`, `Logique`, `Installer`, `Logo` (jamais dans All), `Capture` |
| `-Test` | lance les tests des cibles choisies |
| `-Capture` | produit aussi les captures PNG |
| `-NoAot` | appli autonome non rognée au lieu de Native AOT |
| `-Clean` | seul : nettoie tout ; avec `-Target` : nettoie les cibles choisies puis compile |
| `-IsccPath <chemin>` | ISCC.exe s'il n'est pas à un emplacement habituel |

Si l'exécution des scripts est bloquée, lancer
`powershell -ExecutionPolicy Bypass -File .\build.ps1 …` (ne change aucun réglage
permanent). Le script s'arrête à la première erreur avec un code de sortie non nul.

Sorties :

| Chemin | Contenu |
|---|---|
| `build\x64\Release\OpticalVolumeApo.dll` | le module audio (CRT statique) |
| `build\x64\Release\OvTestBench.exe` | le banc de test du module |
| `build\x64\Release\OpticalVolumeMoteur.exe` | le moteur |
| `build\app\` | la publication autonome de l'appli (`OpticalVolume.exe`) |
| `build\installer\OpticalVolume-<version>-setup.exe` | l'installeur |
| `build\captures\` | les captures PNG |
| `build\obj\`, `build\bin\` | fichiers intermédiaires |

Le dossier `build\` est ignoré par git ; les fichiers du logo (`assets\logo\genere\`)
sont versionnés.

## Tests

Aucun test n'installe réellement OpticalVolume ni ne demande de droits administrateur.

| Test | Commande | Contenu |
|---|---|---|
| Banc du module | `.\build\x64\Release\OvTestBench.exe [dll] [/only T08]` | charge la DLL dans son propre processus et la pilote avec de faux périphériques audio : interfaces COM, formats, volume, rampe, fichier d'état, journal, plafond (T01 à T38) |
| Logique de l'appli | `dotnet run --project tests\Logique -c Release` | calcul des états des sorties, gain, fichier d'état, regroupement par adaptateur, choix de la langue, mêmes clés et mêmes paramètres dans les deux `Resources.resw` |
| Moteur en simulation | `.\tests\Test-Simulation.ps1 [-Keep]` | le moteur avec `/simulate` : écritures sous `HKCU\Software\OpticalVolumeSimulation` et dans un dossier temporaire ; vérifie à la fin que l'état réel n'a pas changé |
| Installeur (statique) | `.\tests\Test-Installeur.ps1` | gardes du script Inno, version et éditeur du setup, contenu de la publication ; ne lance jamais le setup |
| Captures | `.\tests\Capture-Interface.ps1` | captures PNG en mode démonstration dans `build\captures\`, en français puis en anglais (`*-en.png`) |

Le banc et `Test-Simulation.ps1` utilisent tous deux `HKCU\Software\OpticalVolumeSimulation` :
ne pas les lancer en même temps (`build.ps1 -Test` les lance l'un après l'autre).

L'appli accepte aussi `--demo` (données fictives) et `--simulate <dossier>` (arbre
simulé, moteur appelé avec `/simulate`, sans élévation), ainsi que `--lang fr|en`, qui
impose la langue de l'interface. Le script de secours accepte `-Language fr|en`.

## Arborescence

```
version.txt                 version unique (2.0.2)
global.json                 SDK .NET 10
build.ps1                   compilation et tests
installer/OpticalVolume.iss installeur Inno Setup
assets/logo/                logo (SVG) et fichiers générés (ICO, PNG)
src/shared/                 en-tête partagé du module (CLSID, constantes)
src/apo/                    le module audio (C++)
src/commun/                 code C# 5 partagé par le moteur et l'appli
src/moteur/                 le moteur (C# 5, .NET Framework 4.8)
src/app/                    l'appli (WinUI 3, .NET 10, Native AOT)
secours/                    script de secours autonome
tests/bench/                banc de test du module
tests/Logique/              tests de la logique de l'appli
tests/*.ps1                 test du moteur en simulation, de l'installeur, captures
tools/Build-Logo.ps1        génération du logo
docs/                       documents de conception
```
