# OpticalVolume

Rend le curseur de volume de Windows efficace sur les sorties audio USB vers optique
(S/PDIF) dont le volume matériel n'agit pas sur la sortie numérique.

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

Le projet comprend :

- `OpticalVolumeApo.dll` : le module audio (C++, chargé par Windows dans `audiodg.exe`) ;
- `OpticalVolume.exe` : l'appli de configuration (un seul exécutable, le module y est
  embarqué) qui installe, retire et diagnostique ;
- `Retirer-OpticalVolume.ps1` / `.cmd` : un script de secours autonome qui remet la
  configuration audio d'origine.

Le module agit comme « effet de sortie » (EFX) : il s'applique une seule fois à tout ce
qui sort par la sortie, y compris les flux RAW. Il n'amplifie jamais : 100 % correspond
à 0 dB, 0 % et la sourdine donnent le silence, les changements de volume sont lissés
sur 30 ms.

La conception complète (choix, interfaces, registre, tests) est dans
[`docs/DESIGN.md`](docs/DESIGN.md).

## Prérequis

Pour utiliser OpticalVolume :

- Windows 10 ou 11 64 bits (les notifications de volume utilisées par le module
  demandent Windows 11 ; sinon le module lit le volume par une méthode de repli) ;
- .NET Framework 4.8 (intégré à Windows 10 1903 et suivants) ;
- les droits administrateur pour installer ou retirer (l'interface elle-même tourne
  sans droits et demande l'élévation pour chaque action) ;
- les « Améliorations audio » activées sur la sortie (voir les limites).

Pour compiler :

- Visual Studio 2022 ou Build Tools 2022 avec la charge « Développement Desktop en
  C++ » (MSVC x64) ;
- Windows SDK 10.0.22000 ou plus récent (testé avec 10.0.26100.0) ;
- le `csc.exe` du .NET Framework 4.8 (présent dans Windows) ; aucun SDK .NET n'est
  nécessaire ;
- PowerShell 5.1 (celui de Windows).

ATL et WIL ne sont pas utilisés.

## Compilation

Depuis la racine du dépôt, dans PowerShell :

```powershell
.\build.ps1                         # tout, en Release
.\build.ps1 -Test                   # tout, puis le banc de test
.\build.ps1 -Target Apo             # la DLL seule
.\build.ps1 -Target Bench -Test     # le banc seul, puis son exécution
.\build.ps1 -Configuration Debug -Clean
```

Paramètres : `-Configuration Release|Debug` (défaut Release), `-Target
All|Apo|Bench|Config` (défaut All), `-Test` (lance le banc après la compilation),
`-Clean` (supprime d'abord les sorties des cibles choisies).

Si l'exécution des scripts est bloquée sur la machine, lancer
`powershell -ExecutionPolicy Bypass -File .\build.ps1` (ne change aucun réglage
permanent).

Le script trouve Visual Studio avec `vswhere.exe`, importe l'environnement de
`vcvars64.bat`, vérifie la présence du SDK, puis compile dans l'ordre DLL, banc, appli.
Il s'arrête à la première erreur avec un code de sortie non nul.

Sorties :

| Fichier | Rôle |
|---|---|
| `build\x64\Release\OpticalVolumeApo.dll` | le module audio (CRT statique, aucune dépendance au redistribuable VC++) |
| `build\x64\Release\OpticalVolume.exe` | l'appli de configuration, DLL et scripts de secours embarqués |
| `build\x64\Release\OvTestBench.exe` | le banc de test du module |
| `build\obj\…` | fichiers intermédiaires |

Le dossier `build\` est ignoré par git.

## Tests

### Banc du module (sans installation, sans droits)

```powershell
.\build\x64\Release\OvTestBench.exe                     # DLL du même dossier
.\build\x64\Release\OvTestBench.exe chemin\OpticalVolumeApo.dll
.\build\x64\Release\OvTestBench.exe /only T08           # un seul test
```

Le banc charge la DLL dans son propre processus, crée le module par COM et le pilote
avec de faux périphériques audio. Il couvre les 26 cas de la section 13.2 de la
conception : interfaces COM, formats, verrouillage, notifications de volume, rampe,
sourdine, valeurs limites, sources de repli, fichier d'état, concurrence,
déchargement et performance. Il n'écrit rien dans le registre. Une ligne par test
(`OK   T07 …` ou `ECHEC T07 … : attendu …, obtenu …`), code de sortie = nombre
d'échecs.

### Installation en simulation (sans droits)

```powershell
.\tests\Test-Simulation.ps1
.\tests\Test-Simulation.ps1 -ExePath chemin\OpticalVolume.exe -Keep
```

Le script lance `OpticalVolume.exe /simulate <dossier temporaire>` : les écritures
registre vont sous `HKCU:\Software\OpticalVolumeSimulation\HKLM\…` et les fichiers dans
le dossier temporaire. Il déroule installation, refus si l'emplacement est occupé,
remplacement, réinstallation, retrait, GUID invalides, désinstallation complète et
script de secours, puis vérifie que la vraie configuration de la sortie n'a pas changé.
La sortie testée par défaut est `{191b9fd5-2f91-459e-876f-d086ded8fe5f}` (paramètre
`-EndpointGuid` pour une autre). `-Keep` conserve l'arbre simulé pour inspection.

## Installation

1. Lire d'abord « Migration depuis le prototype » si Equalizer APO ou
   `VolumeOptique.exe` sont en place.
2. Lancer `OpticalVolume.exe` (sans droits administrateur).
3. Choisir la sortie dans la liste. Les sorties à volume matériel sont en gras : ce
   sont celles que Windows ne règle pas lui-même.
4. Cliquer « Installer sur cette sortie » et accepter la demande d'élévation.
   - Si la sortie n'a pas de volume matériel, l'appli prévient que le volume serait
     appliqué deux fois.
   - Si l'emplacement « effet de sortie » est déjà utilisé par un autre effet, l'appli
     propose de le remplacer : l'effet actuel est sauvegardé et remis en place au
     retrait d'OpticalVolume.
   - Si le même adaptateur a d'autres sorties (branché auparavant sur un autre port
     USB), l'appli propose de les équiper aussi.
5. Accepter le redémarrage du service audio (le son est coupé quelques secondes).
6. Vérifier dans la liste : « Installé — actif », et dans le cadre « Détails » la
   source du volume (« par notification Windows » attendu).

Fichiers installés :

```
C:\Program Files\OpticalVolume\OpticalVolume.exe
C:\Program Files\OpticalVolume\OpticalVolumeApo.dll
C:\Program Files\OpticalVolume\Secours\Retirer-OpticalVolume.ps1 et .cmd
C:\ProgramData\OpticalVolume\Etat\          état du module, pour le diagnostic
C:\ProgramData\OpticalVolume\Sauvegardes\   exports .reg faits avant chaque modification
C:\ProgramData\OpticalVolume\Journal\opticalvolume.log
```

Dans le registre, l'installation écrit exactement deux valeurs dans
`FxProperties` de la sortie (l'effet de sortie et sa liste de modes). Les valeurs
d'origine sont sauvegardées une fois pour toutes sous
`HKLM\SOFTWARE\OpticalVolume\Endpoints\{guid}\Backup`, en plus d'un export `.reg`
complet avant chaque modification.

Ligne de commande (utilisée par l'interface, utilisable dans un script élevé) :

```
OpticalVolume.exe /install {guid} [{guid}…] [/replace]
OpticalVolume.exe /remove {guid} [{guid}…]
OpticalVolume.exe /uninstall [/quiet]
OpticalVolume.exe /restart-audio
Option préfixe pour toutes : /simulate <dossier>   (simulation sans droits)
```

Codes de sortie : 0 succès, 1 erreur inattendue, 2 emplacement d'effet de sortie occupé
(sans `/replace`), 3 liste d'effets composée présente, 4 sortie introuvable ou GUID
invalide, 5 accès refusé, 8 échec du redémarrage du service audio, 9 arguments
invalides. Le détail est dans le journal.

## Désinstallation

- **Retirer d'une sortie** : bouton « Retirer de cette sortie ». La configuration
  d'origine de la sortie est restaurée depuis la sauvegarde. Si un autre logiciel a
  pris la place entre-temps, OpticalVolume n'y touche pas et prévient.
- **Tout désinstaller** : bouton « Tout désinstaller… », ou « Programmes et
  fonctionnalités », ou `OpticalVolume.exe /uninstall`. Le module est retiré de toutes
  les sorties, le service audio redémarré, puis l'enregistrement et les fichiers de
  `C:\Program Files\OpticalVolume` supprimés. Les sauvegardes et le journal restent
  dans `C:\ProgramData\OpticalVolume` (petits, utiles en cas de problème) ; on peut
  supprimer ce dossier à la main ensuite.

## En cas de problème : script de secours

Si le son ne fonctionne plus sur la sortie après l'installation :

1. **Sans droits administrateur, tout de suite** : Paramètres > Système > Son > la
   sortie > Améliorations audio > « Désactivé ». Windows n'exécute plus aucun effet
   sur cette sortie, OpticalVolume compris (le volume optique redevient fixe).
2. **Remettre la configuration d'origine** : double-cliquer
   `Retirer-OpticalVolume.cmd` (dans `C:\Program Files\OpticalVolume\Secours\`, ou la
   copie enregistrée avec le bouton « Enregistrer le script de secours… »). Il demande
   l'élévation, puis :
   - remet sur chaque sortie l'effet d'origine (depuis la sauvegarde) ou retire
     simplement le module ;
   - redémarre le service audio ;
   - supprime l'enregistrement d'OpticalVolume.

   Il ne dépend ni de l'appli ni du module et affiche chaque action. Il ne supprime pas
   les fichiers (inutile pour rétablir le son). Conseil : en garder une copie sur le
   bureau ou une clé USB.
3. **Restauration manuelle** : les exports `.reg` de
   `C:\ProgramData\OpticalVolume\Sauvegardes\` contiennent l'état complet de
   `FxProperties` avant chaque modification ; un double-clic (en administrateur) les
   réimporte.

Si le module ne semble pas actif après installation (« Installé — inactif ») :
redémarrer le service audio, lancer un son, puis actualiser. Sinon, débrancher et
rebrancher l'adaptateur, puis redémarrer Windows.

## Limites connues

1. **Mode exclusif** : les applications qui ouvrent la sortie en mode exclusif WASAPI
   (certains lecteurs audiophiles, certains jeux) court-circuitent le moteur audio et
   tous ses effets. Le son sort alors à plein niveau.
2. **Flux RAW** : couverts, car le module est un effet de sortie (EFX), appliqué même
   aux flux RAW.
3. **Améliorations audio désactivées** : Windows n'exécute plus les effets de la sortie,
   le module ne fait donc plus rien. L'appli détecte ce réglage et prévient. C'est aussi
   le premier secours sans droits administrateur.
4. **Autre port USB** : brancher l'adaptateur sur un autre port crée pour Windows une
   autre sortie, sans le module. L'appli propose d'installer aussi sur les sorties du
   même adaptateur, y compris absentes.
5. **Mise à jour du pilote ou de Windows** : elle peut réécrire la configuration des
   effets de la sortie et retirer le module sans prévenir. L'appli affiche alors « Non
   installé » : il suffit de réinstaller.
6. **Sortie analogique du même adaptateur** : elle reçoit à la fois le volume matériel
   et l'atténuation du module (volume appliqué deux fois). Le module est fait pour
   l'usage optique.
7. **Résolution** : l'atténuation est numérique. En 16 bits, à -64 dB, il reste
   environ 32 dB de dynamique. Si le récepteur l'accepte, régler le format de la sortie
   sur 24 bits (Paramètres > Son > la sortie > Format).
8. **Balance gauche/droite** : ignorée dans cette version.
9. **Démarrage** : jusqu'à 250 ms de silence en tout début de lecture si Windows
   n'envoie pas tout de suite le volume ; si aucune source de volume ne répond, le
   module applique -30 dB au bout de 3 s plutôt que le plein volume.

## Migration depuis le prototype

Le prototype (`prototype/VolumeOptique.cs`) passait par Equalizer APO : le programme
`VolumeOptique.exe` tournait en arrière-plan et écrivait un préampli dans la
configuration d'Equalizer APO. Equalizer APO occupe deux emplacements d'effets de la
sortie, dont celui qu'utilise OpticalVolume. Remplacer seulement cet emplacement
laisserait l'autre instance d'Equalizer APO appliquer encore le préampli : le volume
serait appliqué deux fois.

Avant d'installer OpticalVolume :

1. Arrêter `VolumeOptique.exe` et retirer son lancement automatique.
2. Dans « Device Selector » d'Equalizer APO, décocher la sortie (Equalizer APO remet
   alors les effets Windows d'origine et libère l'emplacement), ou désinstaller
   Equalizer APO.
3. Installer OpticalVolume : l'emplacement est libre, aucun remplacement n'est
   nécessaire.

L'appli affiche un avertissement si elle détecte Equalizer APO ou `VolumeOptique.exe`
sur la sortie.

## État du projet

Version 1.0.0 en cours de réalisation, d'après le document de conception
(`docs/DESIGN.md`).

- Le module, l'appli, le script de secours, le banc de test et le test de simulation
  sont écrits ; `build.ps1` compile l'ensemble.
- Le module passe le banc de test (26 cas) hors du moteur audio.
- Reste à valider sur la machine réelle, avec les droits administrateur (section 13.4
  et 14 de la conception) : réception des notifications de volume par un module ajouté
  hors pilote, chargement effectif comme effet de sortie, suffisance du redémarrage du
  service audio, écoute du résultat sur le récepteur optique.
- Hors périmètre de la v1 : balance, chaînage avec un autre effet, capture (micros),
  signature de code, installateur MSI.

Arborescence :

```
build.ps1                compilation (section 11)
docs/DESIGN.md           document de conception, source de vérité
prototype/               première version (Equalizer APO + VolumeOptique.exe), historique
src/shared/              en-tête partagé (CLSID, constantes)
src/apo/                 le module audio (C++)
src/config/              l'appli de configuration (C# WinForms, .NET Framework 4.8)
secours/                 script de secours autonome
tests/bench/             banc de test du module (OvTestBench.exe)
tests/Test-Simulation.ps1  test de l'installation en simulation
```
