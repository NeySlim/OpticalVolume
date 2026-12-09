# OpticalVolume — document de conception

Version du document : 3 (2026-12-09). Statut : référence pour l'implémentation v1.0.0. Les sections 17 et 18 listent les changements apportés après relecture puis après le premier essai réel ; la plus récente l'emporte.

Ce document est la source de vérité. Les trois agents de code s'y conforment. Toute
modification d'une interface figée (section 12) passe par une mise à jour de ce
document, pas par un accord entre agents.

Légende utilisée partout :

- **[vérifié]** : constaté dans un en-tête du SDK 10.0.26100.0, dans la documentation
  Microsoft en ligne, ou en lecture seule sur cette machine.
- **[supposé]** : hypothèse raisonnable non prouvée ; un test ou une observation est
  prévu pour la lever (voir section 14).

---

## 1. Problème et objectif

L'adaptateur "USB AUDIO  CODEC" (TI PCM290x, USB 08BB:29C3, pilote usbaudio.sys)
annonce un volume et une sourdine matériels (`QueryHardwareSupport` = 0x3, plage
-64..0 dB, pas de 1 dB). Windows délègue donc le volume au matériel et n'atténue
plus le signal ; or ce volume matériel n'agit que sur la sortie analogique. Sur la
sortie optique, le curseur Windows ne change rien.

OpticalVolume v1 = trois livrables :

1. `OpticalVolumeApo.dll` : un APO (Audio Processing Object, DLL COM x64 en C++)
   placé sur la sortie choisie, qui multiplie le signal par le gain correspondant au
   curseur Windows (et à la sourdine).
2. `OpticalVolume.exe` : appli de configuration graphique (un seul exécutable, DLL
   embarquée) qui installe, retire, diagnostique.
3. Une installation réversible : sauvegarde avant modification, désinstallation
   propre, script de secours autonome.

Hors périmètre v1 : balance gauche/droite, chaînage avec un autre APO, capture
(micros), signature de code, installateur MSI.

---

## 2. Faits établis sur cette machine

Repris de la demande (non redécouverts) :

- Windows 11 Insider build 26300.10075. MSVC 14.44.35207 (Build Tools 2022), Windows
  SDK 10.0.26100.0, .NET Framework 4.8 / csc.exe (C# 5).
- Equalizer APO 1.4.2 fonctionne alors que sa DLL n'est pas signée et que
  `DisableProtectedAudioDG` n'est pas défini : un APO non signé se charge ici.
- Les sessions d'agent n'ont pas les droits administrateur.

Constatés pendant cette conception, en lecture seule **[vérifié]** :

| Élément | Constat |
|---|---|
| `dotnet --list-sdks` | aucun SDK : seul l'hôte dotnet est présent. Pas de compilation .NET moderne possible. |
| ATL | absent de MSVC 14.44 (`atlmfc` inexistant). WIL absent du SDK. Donc COM écrit à la main. |
| vswhere | présent : `C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe`. |
| Outils SDK | `rc.exe`, `mt.exe`, `midl.exe`, `signtool.exe`, `uuidgen.exe` dans `Windows Kits\10\bin\10.0.26100.0\x64`. |
| Bibliothèques SDK | `audiobaseprocessingobject.lib` et `audiomediatypecrt.lib` existent ; `audiomediatypecrt.lib` est statique mais porte `/DEFAULTLIB:atls.lib` (ATL absent) → **on n'utilise ni l'une ni l'autre**. |
| Sortie cible | `{191b9fd5-2f91-459e-876f-d086ded8fe5f}`, nom "Haut-parleurs", périphérique "USB AUDIO  CODEC" (deux espaces), ID matériel `{1}.USB\VID_08BB&PID_29C3&MI_00\9&9796914&0&0000`, DeviceState 1. |
| Format moteur de la sortie | `PKEY_AudioEngine_DeviceFormat` = WAVE_FORMAT_EXTENSIBLE, 2 canaux, 48 000 Hz, 16 bits. |
| `PKEY_AudioEndpoint_Disable_SysFx` | absent → améliorations audio actives. |
| Deuxième sortie du même adaptateur | `{cc86976d-59fa-494b-b7f0-ca239d48c694}` "Haut-parleurs" / "USB AUDIO  CODEC", DeviceState 4 (absente) : c'est l'adaptateur vu sur un autre port USB. |
| Clés composites | aucune valeur `{d04e05a6-…},13/14/15` sur aucune sortie de rendu de la machine. |

État actuel de `FxProperties` de la sortie cible **[vérifié]** :

| Valeur | Type | Donnée | Sens |
|---|---|---|---|
| `{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5` | REG_SZ | `{EACD2258-FCAC-4FF4-B36D-419E924A6D79}` | SFX = EqualizerAPO Pre-Mix |
| `{d04e05a6-…},6` | REG_SZ | `{13AB3EBD-137E-4903-9D89-60BE8277FD17}` | MFX = "WM GFX APO" (Microsoft, WMALFXGFXDSP.dll) |
| `{d04e05a6-…},7` | REG_SZ | `{EC1CC9CE-FAED-4822-828A-82A81A6F018F}` | EFX = EqualizerAPO Post-Mix |
| `{d04e05a6-…},3` | REG_SZ | `{5860E1C5-F95C-4a7a-8EC8-8AEF24F379A1}` | page d'interface (SysFxUI.dll) |
| `{d3993a3f-99c2-4402-b5ec-a92a0367664b},5/6/7` | REG_MULTI_SZ | `{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}` | modes SFX/MFX/EFX = DEFAULT |
| `{b725f130-47ef-101a-a5f1-02608c9eebac},10` | REG_SZ | `Microsoft Audio Home Theater Effects` | nom des effets |
| `{9c119480-ddc2-4954-a150-5bd240d454ad},7` | REG_BINARY | `0B00000001000000FFFF0000` (VT_BOOL vrai) | inconnu, ne pas toucher |
| sous-clés `{08e54ab7-…}`, `{45da5c30-…}` (Default/User/Volatile), `{b13412ee-…}` | | | magasins de propriétés FX (contextes), ne pas toucher |

État d'origine avant Equalizer APO, lu dans `HKLM\SOFTWARE\EqualizerAPO\Child APOs\{191b9fd5-…}`
**[vérifié]** : `,5` = `{C9453E73-8C5C-4463-9984-AF8BAB2F5447}` ("WM LFX APO"),
`,6` = `{13AB3EBD-…}`, `,1`, `,2`, `,7` absents (`!VALUE`). Equalizer APO chaîne donc
l'ancien SFX Microsoft à l'intérieur du sien (`PreMixChild`). Son fichier
`backup_USB AUDIO  CODEC_Haut-parleurs.reg` est mal formé (racine
`HKEY_LOCAL_MACHINE\HKEY_LOCAL_MACHINE\…`) : il ne restaurerait rien. Leçon : nos
exports .reg sont produits par `reg.exe export`, jamais à la main.

Enregistrement COM / APO d'Equalizer APO (modèle de comportement, rien n'est recopié)
**[vérifié]** :

```
HKLM\SOFTWARE\Classes\CLSID\{EC1CC9CE-…}                  (défaut) = "EqualizerAPO Post-Mix Class"
HKLM\SOFTWARE\Classes\CLSID\{EC1CC9CE-…}\InprocServer32   (défaut) = "C:\Program Files\EqualizerAPO\EqualizerAPO.dll", ThreadingModel = "Both"
HKLM\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{EC1CC9CE-…}
    FriendlyName, Copyright (REG_SZ) ; MajorVersion, MinorVersion, Flags (=0xd),
    MinInputConnections, MaxInputConnections, MinOutputConnections, MaxOutputConnections (=1),
    MaxInstances (=0xffffffff), NumAPOInterfaces (=1) (REG_DWORD) ;
    APOInterface0 (REG_SZ) = "{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}" (IAudioProcessingObject)
```

Les APO Microsoft de la machine (`WM LFX`, `WM GFX`) sont enregistrés exactement de la
même façon.

Droits sur `FxProperties` **[vérifié]** : propriétaire SYSTEM ; ACL entièrement héritée de
`HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio`. SDDL pertinente :
`(A;CIID;CCDCSWRPRC;;;BA)` → Administrateurs : lire, **écrire des valeurs**
(KEY_SET_VALUE), énumérer, notifier ; pas de création de sous-clé ni de suppression
de clé. `(A;CIID;CCDC;;;BU)` → Utilisateurs : lire et **écrire des valeurs**. Test
effectué : un processus non élevé (niveau d'intégrité moyen) ouvre `FxProperties` avec
`KEY_SET_VALUE` avec succès (handle refermé sans aucune écriture). Conséquence : **il
n'est pas nécessaire de prendre possession de la clé ni de modifier son ACL**. Que cette
ACL soit celle de Windows par défaut ou le résultat d'un logiciel tiers n'est pas
établi **[supposé : défaut Windows]** ; la conception ne repose pas dessus (voir 9.4).

---

## 3. Vérification des interfaces dans le SDK

Toutes les déclarations ci-dessous ont été lues dans
`C:\Program Files (x86)\Windows Kits\10\Include\10.0.26100.0\um\` **[vérifié]**.

### 3.1 `audioenginebaseapo.h` / `.idl`

- `IAudioProcessingObject` `{FD7F2B29-24D0-4b5c-B177-592C39F9CA10}` : `Reset`,
  `GetLatency(HNSTIME*)`, `GetRegistrationProperties(APO_REG_PROPERTIES**)` (libéré par
  l'appelant avec `CoTaskMemFree`), `Initialize(UINT32, BYTE*)`,
  `IsInputFormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested, IAudioMediaType** supported)`,
  `IsOutputFormatSupported(…)`, `GetInputChannelCount(UINT32*)`.
- `IAudioProcessingObjectRT` `{9E1D6A6D-DDBC-4E95-A4C7-AD64BA37846C}` (local) :
  `void APOProcess(UINT32, APO_CONNECTION_PROPERTY**, UINT32, APO_CONNECTION_PROPERTY**)`,
  `UINT32 CalcInputFrames(UINT32)`, `UINT32 CalcOutputFrames(UINT32)`. Commentaire du
  SDK : ne pas bloquer, ne pas toucher de mémoire paginable, n'appeler aucune routine
  système bloquante.
- `IAudioProcessingObjectConfiguration` `{0E5ED805-ABA6-49c3-8F9A-2B8C889C4FA8}` :
  `LockForProcess(UINT32, APO_CONNECTION_DESCRIPTOR**, UINT32, APO_CONNECTION_DESCRIPTOR**)`,
  `UnlockForProcess()`.
- `IAudioSystemEffects` `{5FA00F27-ADD6-499a-8A9D-6B98521FA75B}` (vide) ;
  `IAudioSystemEffects2` `{BAFE99D2-7436-44CE-9E0E-4D89AFBFFF56}` :
  `GetEffectsList(LPGUID* ppEffectsIds, UINT* pcEffects, HANDLE Event)`.
- `APO_REG_PROPERTIES` : `clsid`, `Flags`, `szFriendlyName[256]`,
  `szCopyrightInfo[256]`, versions, min/max connexions, `u32MaxInstances`,
  `u32NumAPOInterfaces`, `IID iidAPOInterfaceList[1]` (taille 1 dans le .h généré).
- `APO_FLAG` : `INPLACE=0x1`, `SAMPLESPERFRAME_MUST_MATCH=0x2`,
  `FRAMESPERSECOND_MUST_MATCH=0x4`, `BITSPERSAMPLE_MUST_MATCH=0x8`, `MIXER=0x10`,
  `APO_FLAG_DEFAULT=0xE`.
- `APOInitBaseStruct { UINT32 cbSize; CLSID clsid; }`.
- `APOInitSystemEffects { APOInit; pAPOEndpointProperties; pAPOSystemEffectsProperties; pReserved; pDeviceCollection; }`.
- `APOInitSystemEffects2` = idem + `nSoftwareIoDeviceInCollection`,
  `nSoftwareIoConnectorIndex`, `GUID AudioProcessingMode`, `BOOL InitializeForDiscoveryOnly`.
- Codes d'erreur : `APOERR_ALREADY_INITIALIZED 0x887D0001`, `APOERR_NOT_INITIALIZED
  0x887D0002`, `APOERR_FORMAT_NOT_SUPPORTED 0x887D0003`, `APOERR_INVALID_APO_CLSID
  0x887D0004`, `APOERR_ALREADY_UNLOCKED 0x887D0006`, `APOERR_NUM_CONNECTIONS_INVALID
  0x887D0007`, `APOERR_INVALID_CONNECTION_FORMAT 0x887D0009`, `APOERR_APO_LOCKED 0x887D000A`.
- Signatures : `APO_CONNECTION_DESCRIPTOR_SIGNATURE 'ACDS'`,
  `APO_CONNECTION_PROPERTY_SIGNATURE 'ACPS'`. Limites : `AUDIO_MIN_FRAMERATE 10.0`,
  `AUDIO_MAX_FRAMERATE 384000.0`, `AUDIO_MIN_CHANNELS 1`, `AUDIO_MAX_CHANNELS 4096`.
- Clés FX : `PKEY_FX_StreamEffectClsid` = `{D04E05A6-…},5`, `PKEY_FX_ModeEffectClsid`
  = `,6`, `PKEY_FX_EndpointEffectClsid` = `,7`, `PKEY_CompositeFX_StreamEffectClsid` =
  `,13`, `PKEY_CompositeFX_ModeEffectClsid` = `,14`,
  `PKEY_CompositeFX_EndpointEffectClsid` = `,15` ; `PKEY_SFX/MFX/EFX_ProcessingModes_Supported_For_Streaming`
  = `{D3993A3F-…},5/6/7` (VT_VECTOR|VT_LPWSTR).

### 3.2 `AudioAPOTypes.h`

`APO_CONNECTION_PROPERTY { UINT_PTR pBuffer; UINT32 u32ValidFrameCount; APO_BUFFER_FLAGS u32BufferFlags; UINT32 u32Signature; }`,
`APO_BUFFER_FLAGS { BUFFER_INVALID=0, BUFFER_VALID=1, BUFFER_SILENT=2 }`.

### 3.3 `audioengineextensionapo.h` / `.idl` (Windows 11)

- `IAudioSystemEffects3 : IAudioSystemEffects2` `{C58B31CD-FC6A-4255-BC1F-AD29BB0A4A17}` :
  `GetControllableSystemEffectsList(AUDIO_SYSTEMEFFECT** effects, UINT* numEffects, HANDLE event)`,
  `SetAudioSystemEffectState(GUID, AUDIO_SYSTEMEFFECT_STATE)`.
- `APOInitSystemEffects3 { APOInit; pAPOEndpointProperties; IServiceProvider* pServiceProvider; pDeviceCollection; nSoftwareIoDeviceInCollection; nSoftwareIoConnectorIndex; AudioProcessingMode; InitializeForDiscoveryOnly; }`
  (pas de `pAPOSystemEffectsProperties`, pas de `pReserved` : sa taille diffère de
  `APOInitSystemEffects2`, on distingue les deux par `cbDataSize`).
- `IAudioProcessingObjectNotifications` `{56B0C76F-02FD-4B21-A52E-9F8219FC86E4}` :
  `GetApoNotificationRegistrationInfo(APO_NOTIFICATION_DESCRIPTOR** apoNotifications, DWORD* count)`,
  `void HandleNotification(APO_NOTIFICATION*)`.
- `IAudioProcessingObjectNotifications2` `{ca2cfbde-a9d6-4eb0-bc95-c4d026b380f0}` :
  `GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE maxApoNotificationTypeSupported, APO_NOTIFICATION_DESCRIPTOR**, DWORD*)`.
- `APO_NOTIFICATION_TYPE` : `NONE=0`, `ENDPOINT_VOLUME=1`, `ENDPOINT_PROPERTY_CHANGE=2`,
  `SYSTEM_EFFECTS_PROPERTY_CHANGE=3`, `ENDPOINT_VOLUME2=4`, `DEVICE_ORIENTATION=5`,
  `MICROPHONE_BOOST=6`, `AUDIO_ENVIRONMENT_STATE_CHANGE=7`.
- `APO_NOTIFICATION_DESCRIPTOR { type; union { AUDIO_ENDPOINT_VOLUME_APO_NOTIFICATION_DESCRIPTOR audioEndpointVolume /* { IMMDevice* device } */; … } }`.
- `APO_NOTIFICATION { type; union { AUDIO_ENDPOINT_VOLUME_CHANGE_NOTIFICATION audioEndpointVolumeChange /* { IMMDevice* endpoint; PAUDIO_VOLUME_NOTIFICATION_DATA volume } */; …; AUDIO_ENDPOINT_VOLUME_CHANGE_NOTIFICATION2 audioEndpointVolumeChange2 /* { IMMDevice* endpoint; PAUDIO_VOLUME_NOTIFICATION_DATA2 volume } */; … } }`.
- `AUDIO_VOLUME_NOTIFICATION_DATA2 { PAUDIO_VOLUME_NOTIFICATION_DATA notificationData; float masterVolumeInDb; float volumeMinInDb; float volumeMaxInDb; float volumeIncrementInDb; UINT step; UINT stepCount; float channelVolumesInDb[1]; }`.
- Services : `SID_AudioProcessingObjectLoggingService`
  `{8B8008AF-09F9-456E-A173-BDB58499BCE7}`, `SID_AudioProcessingObjectRTQueue`
  `{458C1A1F-6899-4C12-99AC-E2E6AC253104}` (non utilisés en v1).

### 3.4 `endpointvolume.h`, `mmdeviceapi.h`, `audiomediatype.h`, `ksmedia.h`

- `AUDIO_VOLUME_NOTIFICATION_DATA { GUID guidEventContext; BOOL bMuted; float fMasterVolume; UINT nChannels; float afChannelVolumes[1]; }`
  (`fMasterVolume` est la valeur normalisée 0..1 du curseur).
- `IAudioEndpointVolume` (ordre de la vtable vérifié) : RegisterControlChangeNotify,
  UnregisterControlChangeNotify, GetChannelCount, SetMasterVolumeLevel,
  SetMasterVolumeLevelScalar, GetMasterVolumeLevel, GetMasterVolumeLevelScalar,
  SetChannelVolumeLevel, SetChannelVolumeLevelScalar, GetChannelVolumeLevel,
  GetChannelVolumeLevelScalar, SetMute, GetMute, GetVolumeStepInfo, VolumeStepUp,
  VolumeStepDown, QueryHardwareSupport, GetVolumeRange.
  `ENDPOINT_HARDWARE_SUPPORT_VOLUME 0x1`, `_MUTE 0x2`, `_METER 0x4`.
- `IMMDevice` (ordre) : Activate, OpenPropertyStore, GetId, GetState.
  `DEVICE_STATE_ACTIVE 1`, `DISABLED 2`, `NOTPRESENT 4`, `UNPLUGGED 8`, masque `0xF`.
- `PKEY_AudioEndpoint_Disable_SysFx` = `{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5`
  (`ENDPOINT_SYSFX_DISABLED = 1`), `PKEY_AudioEndpoint_GUID` = même fmtid, pid 4,
  `PKEY_AudioEngine_DeviceFormat` = `{f19f064d-082c-4e27-bc73-6882a1bb8e4c},0`.
- `IAudioMediaType` `{4E997F73-B71F-4798-873B-ED7DFCF15B4D}` : `IsCompressedFormat`,
  `IsEqual`, `const WAVEFORMATEX* GetAudioFormat()`,
  `GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT*)`. `UNCOMPRESSEDAUDIOFORMAT {
  GUID guidFormatType; DWORD dwSamplesPerFrame; DWORD dwBytesPerSampleContainer; DWORD
  dwValidBitsPerSample; FLOAT fFramesPerSecond; DWORD dwChannelMask; }`.
- `AUDIO_SIGNALPROCESSINGMODE_DEFAULT` = `{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}`,
  `_RAW` = `{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}` (`shared\ksmedia.h`).

### 3.5 Ce que dit la documentation Microsoft **[vérifié en ligne]**

Pages lues : "Windows 11 APIs for Audio Processing Objects", "Audio Processing Object
Architecture", `IAudioProcessingObjectNotifications::HandleNotification`,
`IAudioProcessingObjectNotifications2::GetApoNotificationRegistrationInfo2`, et
l'exemple SwapAPO (Windows-driver-samples, MIT).

- Implémenter `IAudioSystemEffects3` est le signal implicite qui fait que l'OS traite
  l'APO comme compatible avec les cadres Windows 11 (réglages, notifications) ; l'APO
  reçoit alors `APOInitSystemEffects3` au lieu de `APOInitSystemEffects2`.
- Le point de terminaison est **le dernier `IMMDevice` de `pDeviceCollection`**
  (exemples Microsoft, avec `APOInitSystemEffects3`).
- Les descripteurs renvoyés par `GetApoNotificationRegistrationInfo[2]` sont alloués
  par `CoTaskMemAlloc` ; le champ `device` reçoit une référence (AddRef).
- `HandleNotification` est appelée après `LockForProcess` et cesse avant
  `UnlockForProcess` ; des notifications en vol peuvent s'exécuter pendant ou après
  `UnlockForProcess` : l'APO doit se synchroniser. Les notifications sont sérialisées
  ; ne pas bloquer le fil de notification.
- Valeur initiale : « APOs must query each property once to get its initial value…
  The exceptions to this are the initial audio endpoint volume when the APO registers
  for APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME » (page HandleNotification). Un autre
  passage de la page Windows 11 dit l'inverse dans un commentaire de code. **On ne s'y
  fie donc pas seul** (voir 5.3).
- Avant le build 22621, seul `GetApoNotificationRegistrationInfo` est appelé ; à partir
  de 22621, `GetApoNotificationRegistrationInfo2` reçoit le plus grand type supporté.
- Placement : SFX = une instance par flux, avant le mixage, **non utilisé pour les flux
  RAW** ; MFX = après le mixage d'un mode ; EFX = « applied to all streams that use the
  same endpoint. An endpoint effect is always applied, even to raw streams ».
- Le cadre de journalisation ne doit pas être appelé depuis le fil temps réel.
- L'exemple SwapAPO, sur le chemin non-Windows 11, enregistre lui-même un rappel
  d'endpoint depuis audiodg : appeler MMDevAPI depuis un APO est une pratique de
  Microsoft.

---

## 4. Type d'APO, emplacement, valeurs FxProperties, cohabitation

### 4.1 Décision : EFX (effet de point de terminaison)

On s'enregistre comme **EFX** (`PKEY_FX_EndpointEffectClsid`, `{d04e05a6-…},7`).

Pourquoi :

- Le volume doit s'appliquer une fois, à tout ce qui sort par la sortie, après le
  mixage : c'est exactement la place du volume logiciel de Windows. L'EFX est le seul
  emplacement appliqué à tous les modes, y compris RAW **[vérifié, doc]**.
- SFX : une instance par flux, ignoré pour RAW ; une application qui ouvre un flux RAW
  passerait à plein volume.
- MFX : par mode ; les flux RAW y échappent aussi. Il est en outre occupé ici par
  "WM GFX APO".
- Sur cette sortie, l'emplacement EFX était vide à l'origine (seul Equalizer APO l'a
  rempli) : on ne remplace aucun effet Microsoft.

Plan B si l'EFX n'est pas instancié sur cette sortie (vérifiable par le fichier d'état,
section 6.6) : passer en MFX (`,6`) avec sauvegarde de "WM GFX APO". Ce n'est pas
implémenté en v1 ; le format de sauvegarde porte déjà un champ `Slot` pour le permettre.

### 4.2 Valeurs écrites (exactement deux)

Sous `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render\{endpoint}\FxProperties` :

| Nom de valeur | Type | Donnée |
|---|---|---|
| `{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7` | REG_SZ | `{447372CA-F60F-4FCD-B086-E9778983C8D0}` |
| `{d3993a3f-99c2-4402-b5ec-a92a0367664b},7` | REG_MULTI_SZ | une seule chaîne : `{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}` |

Les noms de valeurs sont écrits en minuscules comme ceux déjà présents ; le CLSID en
majuscules avec accolades. Le type REG_SZ / REG_MULTI_SZ est celui qu'utilisent déjà
Windows et Equalizer APO dans ce magasin **[vérifié]**. Rien d'autre n'est touché :
ni `,5`, ni `,6`, ni `,3`, ni les sous-clés, ni `{b725f130…},10`, ni `Properties`.

La liste de modes EFX (`{d3993a3f…},7`) reprend la configuration qui fonctionne
aujourd'hui avec Equalizer APO. Qu'elle soit nécessaire au chargement d'un EFX n'est pas
établi **[supposé]** ; elle est sans effet nuisible.

### 4.3 Clés composites (`,13`, `,14`, `,15`)

Elles listent plusieurs APO par emplacement (VT_VECTOR|VT_LPWSTR). Aucune n'existe sur
cette machine. La règle de priorité entre clé composite et clé simple n'a pas été
trouvée dans la documentation **[non vérifié]**. Décision v1 : **si `,15`
(`PKEY_CompositeFX_EndpointEffectClsid`) existe sur la sortie, l'installation est
refusée** (code de sortie 3) avec le message de la section 8.5. `,13` et `,14` sont
ignorées (elles ne concernent pas l'emplacement EFX).

### 4.4 Cohabitation avec un APO déjà présent en `,7`

| Situation | Comportement |
|---|---|
| `,7` absent ou vide | installation directe. |
| `,7` = notre CLSID | déjà installé : rien à écrire, succès. |
| `,7` = autre CLSID (ex. Equalizer APO) | **refus par défaut** (code 2). L'interface affiche le nom de l'effet (lu dans `AudioEngine\AudioProcessingObjects\{clsid}\FriendlyName`) et propose « Remplacer ». Avec `/replace`, l'ancienne valeur est sauvegardée et restaurée à la désinstallation. |

Pas de chaînage en v1 (héberger l'APO tiers dans le nôtre, comme le fait Equalizer APO
avec ses « Child APOs ») : complexe, et inutile pour l'objectif.

Cas de cette machine : Equalizer APO occupe `,5` et `,7` et le prototype écrit un
`Preamp` qu'il applique. Remplacer seulement `,7` laisserait l'instance SFX d'Equalizer
APO appliquer encore le préampli du prototype → volume appliqué deux fois. Procédure de
migration recommandée (affichée par l'appli quand elle détecte
`HKLM\SOFTWARE\EqualizerAPO\Child APOs\{endpoint}` ou un processus `VolumeOptique.exe`) :

1. Arrêter `VolumeOptique.exe` et retirer son lancement automatique.
2. Dans « Device Selector » d'Equalizer APO, décocher la sortie (Equalizer APO remet
   `,5`=WM LFX, `,6`=WM GFX, supprime `,7`), ou désinstaller Equalizer APO.
3. Installer OpticalVolume (emplacement `,7` alors libre).

---

## 5. Comment le module connaît le volume

### 5.1 Identifier la sortie dans `Initialize`

Selon `cbDataSize` :

| `cbDataSize` | Structure | Version notée `initStruct` |
|---|---|---|
| `sizeof(APOInitSystemEffects3)` | v3 | 3 |
| `sizeof(APOInitSystemEffects2)` | v2 | 2 |
| `sizeof(APOInitSystemEffects)` | v1 | 1 |
| 0 avec `pbyData == nullptr` | aucune (banc de test) | 0 |
| autre | `E_INVALIDARG` | |

Pour v1/v2/v3 : vérifier `APOInit.clsid == CLSID_OpticalVolumeApo`, sinon
`APOERR_INVALID_APO_CLSID`. Deuxième appel → `APOERR_ALREADY_INITIALIZED`.

Point de terminaison (`m_endpoint`, `IMMDevice*` avec AddRef) :

1. Parcourir `pDeviceCollection` ; retenir le premier élément dont `GetId()` commence
   par `{0.0.0.` (format des ID de sortie de rendu, ex.
   `{0.0.0.00000000}.{191b9fd5-…}`).
2. À défaut, le dernier élément (règle Microsoft pour v3).
3. À défaut (v1 sans collection, ou collection vide) : lire `PKEY_AudioEndpoint_GUID`
   dans `pAPOEndpointProperties` ; le fil de travail obtiendra l'`IMMDevice` par
   `IMMDeviceEnumerator::GetDevice` plus tard (jamais dans `Initialize`).

`InitializeForDiscoveryOnly == TRUE` (v2/v3) : l'instance ne sert qu'à la découverte
des effets. On mémorise ce drapeau ; ni fil de travail, ni notifications, ni fichier
d'état.

`endpointGuid` = la dernière accolade de l'ID (`{191b9fd5-2f91-459e-876f-d086ded8fe5f}`,
en minuscules) ; sert de nom au fichier d'état.

### 5.2 Chemin principal : notifications Windows 11

Conditions pour les recevoir (toutes requises) :

1. L'objet répond à `QueryInterface` pour `IAudioSystemEffects`, `IAudioSystemEffects2`,
   `IAudioSystemEffects3`, `IAudioProcessingObjectNotifications`,
   `IAudioProcessingObjectNotifications2` **[vérifié, doc]**.
2. Windows ≥ 22000 pour `ENDPOINT_VOLUME`, ≥ 22621 pour `ENDPOINT_VOLUME2`
   **[vérifié, doc]** ; build 26300 ici.
3. `m_endpoint` connu au moment où l'OS appelle `GetApoNotificationRegistrationInfo[2]`.
4. L'APO a été verrouillé (`LockForProcess`) **[vérifié, doc]**.
5. Que l'OS honore ces interfaces pour un APO ajouté à la main dans FxProperties (et
   non par l'INF d'un pilote) **[supposé]** : c'est le principal point à valider sur
   machine (14.1).

`GetApoNotificationRegistrationInfo2(maxType, out, count)` :

- `*out = nullptr; *count = 0;` en entrée.
- Si `m_endpoint == nullptr` ou instance de découverte : renvoyer `S_OK` avec 0
  descripteur (on n'échoue pas, pour ne pas risquer de faire échouer le graphe).
- Sinon un descripteur alloué par `CoTaskMemAlloc(sizeof(APO_NOTIFICATION_DESCRIPTOR))`,
  `type = (maxType >= APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2) ? ENDPOINT_VOLUME2 : ENDPOINT_VOLUME`,
  `audioEndpointVolume.device = m_endpoint` avec `AddRef`. `*count = 1`.

`GetApoNotificationRegistrationInfo(out, count)` = appel de la version 2 avec
`maxType = APO_NOTIFICATION_TYPE_SYSTEM_EFFECTS_PROPERTY_CHANGE` (donc `ENDPOINT_VOLUME`).

`HandleNotification(n)` (fil de notification, non temps réel, ne bloque jamais) :

- Ignorer si `n == nullptr`, si le type n'est ni `ENDPOINT_VOLUME` ni
  `ENDPOINT_VOLUME2`, si le pointeur `volume` est nul, ou si l'ID de `endpoint` (via
  `GetId`, comparaison ordinale sans casse) diffère de celui de `m_endpoint`. L'ID de
  `m_endpoint` est mis en cache en chaîne à l'`Initialize` (pas d'allocation inutile).
- `ENDPOINT_VOLUME2` : `muted = volume->notificationData->bMuted`,
  `scalar = volume->notificationData->fMasterVolume`, `masterDb = volume->masterVolumeInDb`,
  `maxDb = volume->volumeMaxInDb`. Publier (5.5) avec source `notification2`.
- `ENDPOINT_VOLUME` (pas de dB dans ce message) : si `bMuted` ou `fMasterVolume <
  0.005` publier gain 0 immédiatement ; sinon réveiller le fil de travail pour qu'il lise
  les dB via `IAudioEndpointVolume` (source `notification1`).
- Incrémenter `notificationsReceived`. Tout est fait par écritures atomiques dans
  l'état partagé ; aucune attente, aucun verrou bloquant.

### 5.3 Valeur initiale et solution de repli

Un fil de travail par instance verrouillée (`VolumeWorker`, créé au premier
`LockForProcess` d'une instance non-découverte, détruit avec l'objet). Il exécute, en
MTA (`CoInitializeEx(nullptr, COINIT_MULTITHREADED)`) :

1. Attendre jusqu'à `INITIAL_WAIT_MS` = 250 ms une première valeur (notification).
2. Si aucune : activer `IAudioEndpointVolume` sur `m_endpoint`, lire
   `GetMasterVolumeLevel`, `GetMasterVolumeLevelScalar`, `GetMute`, `GetVolumeRange`
   (max dB), publier avec la source `initialRead`.
3. Si au bout de `CALLBACK_FALLBACK_MS` = 2000 ms après le verrouillage aucune
   notification n'est arrivée : enregistrer un `IAudioEndpointVolumeCallback` (objet
   COM interne). Son `OnNotify` publie immédiatement gain 0 si sourdine ou scalaire
   < 0.005, et dans tous les cas réveille le fil, qui relit les dB et publie avec la
   source `callback`. `OnNotify` ne rappelle jamais `IAudioEndpointVolume` lui-même.
4. Si au bout de `FALLBACK_GAIN_DELAY_MS` = 3000 ms aucune valeur n'a jamais été
   obtenue : publier `FALLBACK_GAIN_DB` = -30 dB, source `fallback`. Une valeur réelle
   ultérieure le remplace.
5. Boucle : attendre (événement) un réveil, une demande d'arrêt, ou l'échéance d'écriture
   du fichier d'état ; traiter.
6. À l'arrêt : `UnregisterControlChangeNotify` si enregistré, libérer, `CoUninitialize`,
   `FreeLibraryAndExitThread` (le fil tient une référence sur le module, prise par
   `GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, …)`, pour que la DLL ne
   soit pas déchargée sous lui).

Avant toute valeur connue, le gain cible est **0 (silence)**, puis la rampe monte vers la
valeur reçue : jamais de démarrage à plein volume. Cache de processus : une table
globale (16 entrées, `SRWLOCK`, accédée hors temps réel seulement) garde le dernier gain
publié par ID de sortie ; une nouvelle instance sur la même sortie (reconstruction du
graphe, changement de format) démarre directement à ce gain au lieu du silence.

Priorité des sources : la dernière valeur publiée gagne ; elles décrivent toutes le même
état. `fallback` n'est publié que si rien n'a jamais été publié.

Le fil de travail écrit aussi le fichier d'état (6.6).

### 5.4 Ce qui est permis ou risqué dans audiodg.exe

audiodg.exe tourne en session 0, sous un compte de service (LOCAL SERVICE
**[supposé]** ; `tasklist /v` n'affiche pas l'utilisateur sans élévation).

Permis (hors fil temps réel) : créer un fil ; COM en MTA ; activer `IAudioEndpointVolume`
et enregistrer un rappel depuis un fil à nous ; lire `HKLM` ; écrire un petit fichier
dans un dossier dont l'ACL l'autorise ; `OutputDebugStringW`.

Risqué ou interdit :

- Appels synchrones vers MMDevAPI / AudioSrv depuis `Initialize`, `LockForProcess`,
  `UnlockForProcess`, `HandleNotification` ou le destructeur : AudioSrv peut attendre
  audiodg au même moment → interblocage. Tout appel de ce genre passe par le fil de
  travail.
- Bloquer le fil de notification (file sérialisée partagée).
- Toute exception C++ ou SEH qui sort d'une méthode COM : elle tue audiodg, donc **le
  son de toutes les sorties** jusqu'au redémarrage du processus. Aucune méthode ne doit
  lever ; pas de `new` qui lève (utiliser `new (std::nothrow)`).
- Interface utilisateur, réseau, chargement d'autres DLL : interdits.
- Attente sans délai dans le destructeur : l'arrêt du fil est attendu au plus
  `WORKER_STOP_TIMEOUT_MS` = 2000 ms ; au-delà on l'abandonne (il garde sa référence
  module et son état partagé référencé, donc pas de corruption).

### 5.5 Publication et état partagé

`VolumeShared` (objet compté par références, partagé entre l'APO, le fil de travail et
le rappel) contient :

- `std::atomic<float> targetGain` (linéaire, 0..1), `std::atomic<uint32_t> known` (0 =
  aucune valeur encore), et pour le diagnostic : dB, max dB, scalaire, sourdine, source,
  compteur de notifications, dernier HRESULT (atomiques individuels, cohérence non
  requise).
- `HANDLE wakeEvent`, `HANDLE stopEvent`.

`std::atomic<float>` est sans verrou sur x64 (`static_assert(std::atomic<float>::is_always_lock_free)`).
Lecture dans `APOProcess` en `memory_order_relaxed`.

---

## 6. Traitement du signal

### 6.1 Conversion volume → gain (fonction pure, figée)

```
float ComputeTargetGain(bool muted, float scalar, float masterDb, float maxDb)
{
    if (muted) return 0.0f;                                  // sourdine
    if (!(scalar >= SCALAR_ZERO)) return 0.0f;                // curseur à 0 % (et NaN)
    float db = masterDb - (std::isfinite(maxDb) ? maxDb : 0.0f); // 100 % = 0 dB
    if (!std::isfinite(db)) return 0.0f;
    if (db > 0.0f) db = 0.0f;                                // plafond 0 dB, jamais d'amplification
    if (db <= SILENCE_DB) return 0.0f;                       // -120 dB et moins = silence
    return powf(10.0f, db / 20.0f);
}
```

- On utilise le **dB maître** fourni par Windows (`masterVolumeInDb`, ou
  `GetMasterVolumeLevel`) : c'est la valeur que Windows aurait envoyée au matériel, donc
  la loi de variation du curseur est celle de Windows. Validé par le prototype qui faisait
  la même chose (`Min(db, 0)`).
- Normalisation par le maximum : sur cet adaptateur max = 0 dB, sans effet ; sur un
  périphérique dont la plage monte au-dessus de 0 dB, 100 % donne 0 dB au lieu d'écrêter.
- 0 % : Windows donne ici -64 dB, pas le silence ; l'utilisateur attend le silence, d'où
  le test sur le scalaire (`SCALAR_ZERO` = 0.005, le curseur avance par pas de 1 %).
- Volume par canal (balance) : **ignoré en v1**. On ne sait pas établir si
  `channelVolumesInDb` est absolu ou relatif au maître **[non vérifié]** ; l'appliquer à
  tort doublerait l'atténuation. Question ouverte.
- `powf` n'est jamais appelé dans `APOProcess` : la conversion est faite à la
  publication.

### 6.2 Rampe

- Linéaire sur le gain linéaire, durée `RAMP_MS` = 30 ms :
  `m_rampFrames = max(1, (UINT32)(sampleRate * RAMP_MS / 1000.0f + 0.5f))` calculé dans
  `LockForProcess`.
- À chaque appel d'`APOProcess`, lire `targetGain`. S'il diffère de `m_rampTarget` :
  `m_rampTarget = target; m_rampStep = (target - m_gain) / m_rampFrames; m_rampRemaining = m_rampFrames;`
  (une nouvelle cible en cours de rampe repart du gain courant).
- Par trame : si `m_rampRemaining > 0` : `m_gain += m_rampStep;` puis
  `if (--m_rampRemaining == 0) m_gain = m_rampTarget;` ; tous les canaux de la trame
  sont multipliés par le même `m_gain`.
- Démarrage : `m_gain = 0` (ou gain du cache, 5.3), donc la première valeur produit un
  fondu d'entrée de 30 ms.
- `Reset()` : `m_gain = m_rampTarget`, `m_rampRemaining = 0`.

### 6.3 Contraintes temps réel dans `APOProcess`

Interdit : allocation, libération, verrou (y compris `CRITICAL_SECTION`/`SRWLOCK`),
appel système, COM, journalisation, `OutputDebugString`, E/S, exceptions, fonctions CRT
susceptibles de verrouiller, `powf`/`log` (inutiles), lecture de registre. Permis :
arithmétique sur les tampons du moteur, lectures atomiques, `memcpy`/`memset`. Aucune
mémoire autre que les membres de l'objet et les tampons fournis.

Algorithme :

1. Si non verrouillé, ou `u32NumInputConnections != 1`, `u32NumOutputConnections != 1`,
   ou un pointeur nul : ne rien faire (retour).
2. `frames = min(in->u32ValidFrameCount, m_maxFrames)`.
3. Si `in->u32BufferFlags == BUFFER_SILENT` : `out->u32BufferFlags = BUFFER_SILENT`,
   `out->u32ValidFrameCount = frames`, `m_gain = m_rampTarget = targetGain`,
   `m_rampRemaining = 0`, retour.
4. Si `BUFFER_INVALID` : traiter comme valide (le moteur ne devrait pas l'envoyer).
5. Mise à jour de la cible (6.2). Chemins rapides si pas de rampe :
   gain == 1 → copie si `in != out`, sinon rien ; gain == 0 → `memset` à 0 de la sortie.
   Sinon boucle trame × canal, en place ou non.
6. `out->u32ValidFrameCount = frames ; out->u32BufferFlags = BUFFER_VALID`.

`CalcInputFrames(n)` = `CalcOutputFrames(n)` = n. `GetLatency` = 0.

### 6.4 Formats

Accepté : `KSDATAFORMAT_SUBTYPE_IEEE_FLOAT`, conteneur 4 octets, 32 bits valides,
1 à 4096 canaux, 10 à 384 000 Hz, masque de canaux quelconque, entrée identique à la
sortie. Drapeaux APO : `APO_FLAG_INPLACE | APO_FLAG_SAMPLESPERFRAME_MUST_MATCH |
APO_FLAG_FRAMESPERSECOND_MUST_MATCH | APO_FLAG_BITSPERSAMPLE_MUST_MATCH` = **0xF**.

`IsInputFormatSupported(opposite, requested, supported)` (et symétrique pour la sortie) :

- `requested == nullptr` ou `supported == nullptr` → `E_POINTER`.
- Format compressé, ou `GetUncompressedAudioFormat` en échec, ou canaux/fréquence hors
  bornes → `APOERR_FORMAT_NOT_SUPPORTED`, `*supported` intact.
- `requested` float32 conforme et (`opposite == nullptr` ou mêmes canaux et fréquence
  qu'`opposite`) → `*supported = requested` avec `AddRef`, `S_OK`.
- Sinon → créer une suggestion float32 avec les canaux et la fréquence d'`opposite` s'il
  est donné, sinon de `requested` → `S_FALSE`.

Les suggestions sont des objets `AudioMediaType` internes (classe C++ minimale
implémentant `IAudioMediaType` sur un `WAVEFORMATEXTENSIBLE`), car
`CreateAudioMediaTypeFromUncompressedAudioFormat` est dans `audiomediatypecrt.lib`,
qui dépend d'ATL absent. `IsEqual` compare type, format et données (`AUDIOMEDIATYPE_EQUAL_FORMAT_TYPES | _DATA`).

`LockForProcess` : 1 entrée et 1 sortie sinon `APOERR_NUM_CONNECTIONS_INVALID` ; déjà
verrouillé → `APOERR_APO_LOCKED` ; non initialisé → `APOERR_NOT_INITIALIZED` ; formats
non conformes ou différents entre entrée et sortie → `APOERR_INVALID_CONNECTION_FORMAT`.
Mémorise canaux, fréquence, `u32MaxFrameCount`, calcule `m_rampFrames`, démarre le fil
de travail si besoin. `UnlockForProcess` : non verrouillé → `APOERR_ALREADY_UNLOCKED`.

### 6.5 Erreurs

Principe : **en cas de doute, le son passe**, sauf avant la première valeur connue
(silence puis repli à -30 dB, 5.3), car un passage à plein volume sur un ampli est le
défaut le plus dangereux. Toute erreur hors temps réel est notée dans `lastError` (état)
et envoyée par `OutputDebugStringW(L"[OpticalVolume] …")`. `APOProcess` ne signale rien.

### 6.6 Fichier d'état (diagnostic)

Écrit par le fil de travail uniquement, au plus une fois par seconde et seulement si une
valeur a changé, dans `%ProgramData%\OpticalVolume\Etat\{endpoint-guid}.txt` (GUID en
minuscules), ou dans le dossier donné par la variable d'environnement
`OPTICALVOLUME_STATUS_DIR` si elle est définie (banc de test). Écriture dans
`{nom}.tmp` puis `MoveFileExW(…, MOVEFILE_REPLACE_EXISTING)`. ASCII pur, lignes
`clé=valeur`, fin de ligne CRLF, ordre libre. Échec d'écriture = ignoré (note
`lastError`). Clés (figées) :

```
format=1
pid=<PID d'audiodg>
loadedUtc=2026-12-09T10:35:02Z        (premier LockForProcess de l'instance)
updatedUtc=2026-12-09T10:41:17Z
initStruct=3                           (0,1,2,3, voir 5.1)
endpointId={0.0.0.00000000}.{191b9fd5-2f91-459e-876f-d086ded8fe5f}
volumeSource=notification2             (none|notification2|notification1|initialRead|callback|fallback)
notificationsReceived=12
callbackRegistered=0
masterDb=-23.0
maxDb=0.0
scalar=0.4500
muted=0
targetGainDb=-23.0                     (ou -inf)
sampleRate=48000
channels=2
locked=1
lastError=0x00000000
```

Le dossier `Etat` est créé par l'installation avec une ACL qui ajoute « Modifier » pour
`S-1-5-19` (LOCAL SERVICE) et pour `NT SERVICE\Audiosrv`
(`S-1-5-80-2676549577-1911656217-2625096541-4178041876-1366760775`, SID lu dans l'ACL
de MMDevices).

---

## 7. Limites connues (à documenter pour l'utilisateur dans le README)

1. **Mode exclusif** (WASAPI exclusif, certains lecteurs audiophiles, jeux) : le moteur
   audio et tous les APO sont court-circuités. Le son sort à plein niveau.
2. **Flux RAW** : couverts par l'EFX **[vérifié, doc]** ; ce serait faux en SFX/MFX.
3. **Améliorations audio désactivées** (Paramètres > Système > Son > sortie >
   Améliorations audio : « Désactivé », valeur `PKEY_AudioEndpoint_Disable_SysFx` = 1) :
   Windows n'exécute plus les APO de la sortie **[supposé pour l'EFX]**. L'appli détecte la
   valeur et avertit. C'est aussi le moyen de secours le plus simple, sans droits
   administrateur, si le module casse le son.
4. **Autre port USB** : Windows crée une autre sortie (autre GUID, ex.
   `{cc86976d-…}` ici) sans le module. L'appli propose d'installer aussi sur les sorties
   du même adaptateur (même `VID_xxxx&PID_xxxx` dans `{b3f8fa53-0004-438e-9003-51a46e139bfc},2`
   de `Properties`), y compris absentes.
5. **Mise à jour du pilote ou de Windows** : peut réécrire FxProperties depuis l'INF et
   retirer le module sans prévenir. L'appli affiche alors « Non installé » ; réinstaller.
6. **Sortie analogique du même adaptateur** : elle reçoit le volume matériel ET notre
   atténuation (double). Le module est fait pour l'usage optique.
7. **Résolution** : l'atténuation est numérique ; en 16 bits (format actuel de la
   sortie), à -64 dB il reste environ 32 dB de dynamique. Conseil : régler le format de la
   sortie sur 24 bits si le récepteur l'accepte.
8. **Balance** gauche/droite ignorée en v1.
9. **Démarrage** : jusqu'à 250 ms de silence en tout début de lecture si Windows
   n'envoie pas de valeur initiale ; 3 s puis -30 dB si aucune source de volume ne
   répond.

---

## 8. Enregistrement et installation

### 8.1 Fichiers installés

```
C:\Program Files\OpticalVolume\OpticalVolume.exe          copie de l'appli
C:\Program Files\OpticalVolume\OpticalVolumeApo.dll        le module
C:\Program Files\OpticalVolume\Secours\Retirer-OpticalVolume.ps1
C:\Program Files\OpticalVolume\Secours\Retirer-OpticalVolume.cmd
C:\ProgramData\OpticalVolume\Etat\                         (ACL : voir 6.6)
C:\ProgramData\OpticalVolume\Sauvegardes\                  exports .reg
C:\ProgramData\OpticalVolume\Journal\opticalvolume.log     journal de l'appli
```

`%ProgramFiles%` et `%ProgramData%` sont résolus par
`Environment.GetFolderPath` (processus x64). Remplacement d'une DLL chargée :
renommer `OpticalVolumeApo.dll` en `OpticalVolumeApo.dll.old-<yyyyMMddHHmmss>` (le
renommage d'une DLL chargée est permis sur le même volume), copier la nouvelle,
programmer la suppression de l'ancienne par `MoveFileEx(…, null,
MOVEFILE_DELAY_UNTIL_REBOOT)`.

### 8.2 Clés COM et APO (écrites par l'appli, pas par la DLL)

```
HKLM\SOFTWARE\Classes\CLSID\{447372CA-F60F-4FCD-B086-E9778983C8D0}
    (défaut)  REG_SZ  "OpticalVolume APO"
HKLM\SOFTWARE\Classes\CLSID\{447372CA-F60F-4FCD-B086-E9778983C8D0}\InprocServer32
    (défaut)        REG_SZ  "C:\Program Files\OpticalVolume\OpticalVolumeApo.dll"
    ThreadingModel  REG_SZ  "Both"
HKLM\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{447372CA-F60F-4FCD-B086-E9778983C8D0}
    FriendlyName          REG_SZ     "OpticalVolume"
    Copyright             REG_SZ     "OpticalVolume"
    MajorVersion          REG_DWORD  1
    MinorVersion          REG_DWORD  0
    Flags                 REG_DWORD  0xF
    MinInputConnections   REG_DWORD  1
    MaxInputConnections   REG_DWORD  1
    MinOutputConnections  REG_DWORD  1
    MaxOutputConnections  REG_DWORD  1
    MaxInstances          REG_DWORD  0xFFFFFFFF
    NumAPOInterfaces      REG_DWORD  1
    APOInterface0         REG_SZ     "{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}"
```

Toujours via la vue 64 bits du registre. Ces valeurs doivent correspondre à
`GetRegistrationProperties` de la DLL. Ne lister que `IAudioProcessingObject` est ce que
font Microsoft et Equalizer APO ; que l'OS découvre `IAudioSystemEffects3` par
`QueryInterface` sans qu'il figure dans cette liste est **[supposé]** (doc : « implicit
signal »). La DLL n'exporte pas `DllRegisterServer` : un seul écrivain pour ces clés.

### 8.3 Clés propres à OpticalVolume

```
HKLM\SOFTWARE\OpticalVolume
    InstallDir   REG_SZ  "C:\Program Files\OpticalVolume"
    Version      REG_SZ  "1.0.0"
HKLM\SOFTWARE\OpticalVolume\Endpoints\{endpoint-guid}          (GUID tel qu'écrit sous Render, minuscules)
    FormatVersion  REG_DWORD  1
    InstalledUtc   REG_SZ     "2026-12-09T10:35:02Z"
    DeviceName     REG_SZ     "Haut-parleurs"
    DeviceDesc     REG_SZ     "USB AUDIO  CODEC"
    Slot           REG_SZ     "EFX"
    ReplacedClsid  REG_SZ     "" ou le CLSID remplacé
    RegExportFile  REG_SZ     "C:\ProgramData\OpticalVolume\Sauvegardes\{guid}_20261209-103502.reg"
HKLM\SOFTWARE\OpticalVolume\Endpoints\{endpoint-guid}\Backup
    {d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7   type et données d'origine, si la valeur existait
    {d3993a3f-99c2-4402-b5ec-a92a0367664b},7   type et données d'origine, si la valeur existait
    AbsentValues   REG_MULTI_SZ  noms (parmi les deux ci-dessus) qui n'existaient pas
HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpticalVolume
    DisplayName "OpticalVolume", DisplayVersion "1.0.0", Publisher "OpticalVolume",
    InstallLocation, DisplayIcon (= chemin de l'exe),
    UninstallString "\"C:\Program Files\OpticalVolume\OpticalVolume.exe\" /uninstall",
    NoModify 1, NoRepair 1 (REG_DWORD)
```

**Format de la sauvegarde** : la clé `Backup` ci-dessus (exploitable par C#, PowerShell
et `reg.exe`), créée **une seule fois** à la première installation sur la sortie (une
réinstallation ne l'écrase pas). En complément, un export intégral de `FxProperties` par
`reg.exe export "<clé>" "<fichier>" /y` (UTF-16, format standard
« Windows Registry Editor Version 5.00 ») avant chaque modification, pour une
restauration manuelle.

### 8.4 Écriture dans FxProperties

Méthode retenue (la moins intrusive) : ouvrir
`HKLM\…\Render\{guid}\FxProperties` en `KEY_QUERY_VALUE | KEY_SET_VALUE` (vue 64 bits)
depuis le processus élevé et écrire/supprimer des **valeurs**. Les Administrateurs ont ce
droit par l'ACL héritée **[vérifié]** ; on ne prend pas possession, on ne modifie pas
l'ACL, on ne crée ni ne supprime de sous-clé.

Si l'ouverture échoue avec `ERROR_ACCESS_DENIED` (ACL différente sur une autre machine) :
activer `SeBackupPrivilege` et `SeRestorePrivilege` dans le jeton élevé et rouvrir par
`RegCreateKeyEx(…, REG_OPTION_BACKUP_RESTORE, KEY_QUERY_VALUE | KEY_SET_VALUE, …)` (P/Invoke),
qui contourne l'ACL sans la modifier **[supposé : non testé ici, la première méthode
suffit sur cette machine]**. Si cela échoue aussi : code de sortie 5, rien n'est modifié.

### 8.5 Séquences

**Installer** (élevé ; ordre important : la sortie n'est pointée vers le CLSID qu'une
fois tout le reste en place) :

1. Valider chaque GUID (`^\{[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\}$`) et
   l'existence de `Render\{guid}\FxProperties` ; sinon code 4.
2. Créer les dossiers, extraire la DLL (ressource embarquée), copier l'exe et les
   scripts de secours, poser l'ACL de `Etat`.
3. Écrire 8.2 puis `HKLM\SOFTWARE\OpticalVolume` et l'entrée Uninstall.
4. Pour chaque sortie : lire `,7` et `,15`. `,15` présent → code 3. `,7` = autre CLSID
   sans `/replace` → code 2. Exporter `.reg`. Créer `Endpoints\{guid}` et `Backup` si
   absents. Écrire les deux valeurs de 4.2.
5. Journaliser. L'interface propose ensuite de redémarrer le service audio.

**Retirer d'une sortie** : si `,7` = notre CLSID → pour chacune des deux valeurs gérées,
la réécrire depuis `Backup` (même type, mêmes données) ou la supprimer si elle figure dans
`AbsentValues` ; supprimer `Endpoints\{guid}`. Si `,7` ≠ notre CLSID (quelqu'un d'autre
a pris la place) : ne rien écrire dans FxProperties, supprimer notre clé, avertir. Les
clés COM et fichiers restent (d'autres sorties peuvent les utiliser).

**Tout désinstaller** (`/uninstall`) :

1. Retirer de toutes les sorties listées dans `Endpoints`, puis balayer toutes les
   sorties de `Render` : toute valeur `{d04e05a6…},1..15` contenant notre CLSID est
   supprimée (ou, pour une liste composite, notre CLSID retiré de la liste).
2. Redémarrer le service audio (la DLL est déchargée).
3. Supprimer 8.2, `HKLM\SOFTWARE\OpticalVolume`, l'entrée Uninstall.
4. Supprimer les fichiers de `C:\Program Files\OpticalVolume` (renommer + suppression
   au redémarrage si verrouillé ; l'exe en cours d'exécution se programme lui-même pour
   suppression au redémarrage). Conserver `C:\ProgramData\OpticalVolume\Sauvegardes` et
   `Journal` (petits, utiles en cas de problème) ; l'indiquer à l'utilisateur.

Ordre impératif : FxProperties d'abord, enregistrement COM ensuite. Une sortie qui pointe
vers un CLSID non enregistré risque de casser le son de la sortie **[supposé]**.

### 8.6 Redémarrage du service audio

Une modification de FxProperties n'est prise en compte qu'à la reconstruction du graphe
de la sortie. Méthode v1 : arrêter puis démarrer le service `Audiosrv`
(`ServiceController`, attente de chaque état 15 s max), ce qui relance audiodg. Coupure
de 2 à 3 s. Toujours sur confirmation de l'utilisateur. Que ce soit suffisant (sans
redémarrer `AudioEndpointBuilder`) est **[supposé]** ; si le fichier d'état n'apparaît
pas, procédure d'escalade documentée : débrancher/rebrancher l'adaptateur, puis
redémarrer Windows.

### 8.7 Script de secours

`secours\Retirer-OpticalVolume.ps1` (PowerShell 5.1, **UTF-8 avec BOM**) et
`Retirer-OpticalVolume.cmd` (lance le .ps1 avec `-ExecutionPolicy Bypass`, s'élève par
`Start-Process -Verb RunAs` si besoin). Autonome : ne dépend ni de l'exe ni de la DLL.

1. Pour chaque sortie sous `Render` : si `,7` contient notre CLSID, restaurer depuis
   `HKLM\SOFTWARE\OpticalVolume\Endpoints\{guid}\Backup` si présente, sinon supprimer
   `,7` seulement. Retirer notre CLSID de toute autre valeur `{d04e05a6…},n`.
2. Redémarrer `Audiosrv`.
3. Supprimer les clés 8.2 et `HKLM\SOFTWARE\OpticalVolume`.
4. Ne supprime pas les fichiers (inutile pour rétablir le son).
5. Affiche en français chaque action et un résumé. Paramètre `-Simulation` (voir 9.5) :
   travaille sous `HKCU:\Software\OpticalVolumeSimulation\HKLM\…`, sans élévation ni
   service.

Il est copié dans `C:\Program Files\OpticalVolume\Secours\` et l'appli peut l'enregistrer
où l'on veut (bouton dédié) — à garder sur une clé USB ou le bureau.

Premiers secours sans droits admin : Paramètres > Son > la sortie > Améliorations audio
> Désactivé (voir 7.3).

---

## 9. Appli de configuration

### 9.1 Technologie : C# WinForms sur .NET Framework 4.8, compilé par csc

| Critère | C# WinForms / .NET 4.8 / csc | C++ Win32 |
|---|---|---|
| Dépendance à l'exécution | .NET 4.8, intégré à Windows 10 1903+ et 11 | aucune (CRT statique) |
| Outil de compilation | `csc.exe` présent dans Windows, sans SDK | MSVC + SDK (déjà requis pour la DLL) |
| Coût de l'interface (liste, boutons, dialogues) | faible | élevé (ListView, messages, mise en page à la main) |
| Interop audio COM | déjà écrite et validée dans le prototype | native |
| Registre, ACL, services, privilèges | `Microsoft.Win32`, `System.Security.AccessControl`, `System.ServiceProcess` | API Win32 directes |
| Langage | C# 5 seulement (pas d'interpolation, pas de `?.`, pas de `nameof`) | C++17 |
| Un seul fichier | oui, DLL et scripts en ressources (`/resource`) | oui, ressources RCDATA |

Décision : **C# WinForms**, interface construite en code (pas de concepteur, pas de
.resx), `/platform:x64` pour garantir la vue 64 bits du registre (et `RegistryView.Registry64`
explicite malgré tout). Manifeste : `asInvoker`, `dpiAware`/`PerMonitorV2`, Windows 10/11
`supportedOS`. Fichiers sources en UTF-8, compilés avec `/codepage:65001`.

### 9.2 Embarquement de la DLL

Ressources de l'assembly (noms figés) :
`OpticalVolume.OpticalVolumeApo.dll`, `OpticalVolume.Retirer-OpticalVolume.ps1`,
`OpticalVolume.Retirer-OpticalVolume.cmd`. Extraction à l'installation uniquement (jamais
dans `%TEMP%` pour l'exécuter).

### 9.3 Élévation

L'interface tourne sans élévation (lecture du registre et de l'état : droits
utilisateur suffisent). Chaque action privilégiée relance l'exe lui-même avec
`ProcessStartInfo { Verb = "runas", UseShellExecute = true }` et un verbe de ligne de
commande ; l'interface attend la fin et lit le code de sortie. Refus UAC
(`Win32Exception.NativeErrorCode == 1223`) → message « Action annulée. ». Boutons
concernés marqués du bouclier (`BCM_SETSHIELD`, `FlatStyle.System`).

Ligne de commande (figée) :

```
OpticalVolume.exe                                   interface
OpticalVolume.exe /install {guid} [{guid}…] [/replace]
OpticalVolume.exe /remove {guid} [{guid}…]
OpticalVolume.exe /uninstall [/quiet]
OpticalVolume.exe /restart-audio
Option préfixe pour toutes : /simulate <dossier>    (9.5, pas d'élévation)
```

Codes de sortie : 0 succès ; 1 erreur inattendue ; 2 emplacement EFX occupé par un autre
effet (sans `/replace`) ; 3 clé composite EFX présente ; 4 sortie introuvable ou GUID
invalide ; 5 accès refusé ; 8 échec du redémarrage du service audio ; 9 arguments
invalides. Le détail va dans le journal (`aaaa-mm-jjThh:mm:ssZ [verbe] message`, UTF-8).
Instance unique de l'interface : mutex `Local\OpticalVolume.Config`.

### 9.4 Détection des sorties

- Énumération : `IMMDeviceEnumerator.EnumAudioEndpoints(eRender=0, DEVICE_STATEMASK_ALL=0xF)`.
  Pour chaque `IMMDevice` : `GetId`, `GetState`. Noms lus dans
  `…\Render\{guid}\Properties` (lecture utilisateur autorisée, méthode du prototype) :
  `{a45c254e-df1c-4efd-8020-67d146a850e0},2` (nom de la sortie), `{b3f8fa53-0004-438e-9003-51a46e139bfc},6`
  (périphérique), `{b3f8fa53-…},2` (ID matériel, pour regrouper les sorties d'un même
  adaptateur par `VID_xxxx&PID_xxxx`), `{1da5d803-…},5` (améliorations désactivées si = 1).
- Volume matériel (sorties actives seulement) : `Activate(IAudioEndpointVolume)` puis
  `QueryHardwareSupport` ; bit `0x1` = volume matériel ; `GetVolumeRange` pour la plage.
  Sortie non active → « Inconnu ».
- Effets présents : `,5`, `,6`, `,7` de `FxProperties`, traduits par
  `AudioEngine\AudioProcessingObjects\{clsid}\FriendlyName`.
- État du module : notre CLSID en `,7` → installé ; puis fichier d'état
  `%ProgramData%\OpticalVolume\Etat\{guid}.txt` : `updatedUtc` récent et `locked=1` →
  actif.
- On ne dépend pas de l'ACL permissive observée (2) : l'écriture passe toujours par le
  processus élevé.

### 9.5 Mode simulation (pour les tests sans droits)

`/simulate <dossier>` : toutes les écritures registre vont sous
`HKCU\Software\OpticalVolumeSimulation\HKLM\<même chemin que sous HKLM>` ; avant de
modifier une sortie, ses valeurs réelles de `FxProperties` (lecture seule) sont copiées
dans l'arbre simulé si celui-ci ne les contient pas encore. Fichiers sous
`<dossier>\ProgramFiles\OpticalVolume` et `<dossier>\ProgramData\OpticalVolume`. Pas
d'élévation, pas de service, pas d'ACL, pas d'entrée Uninstall réelle. Mêmes codes de
sortie. C'est la seule façon de tester l'installation sans administrateur.

### 9.6 Écrans et libellés

Fenêtre principale, titre : **« OpticalVolume — volume Windows sur sortie optique »**.

- Texte d'en-tête : « Choisissez la sortie audio sur laquelle le curseur de volume de
  Windows doit agir. Les sorties à volume matériel sont celles que Windows ne règle pas
  lui-même. »
- Liste (ListView détails, sélection simple), colonnes : « Sortie », « Périphérique »,
  « État » (Active / Désactivée / Absente / Débranchée), « Volume matériel » (« Oui
  (-64 à 0 dB) » / « Non » / « Inconnu »), « OpticalVolume » (« Installé — actif » /
  « Installé — inactif » / « Non installé » / « Emplacement occupé : <nom> »).
  Lignes à volume matériel en gras.
- Case : « Afficher les sorties absentes ou désactivées » (décochée par défaut).
- Cadre « Détails » de la sortie sélectionnée : « Identifiant : … », « Effets Windows :
  flux <nom|aucun>, mode <nom|aucun>, sortie <nom|aucun> », « Améliorations audio :
  activées|désactivées », « Module : chargé depuis 10:35, volume reçu par notification
  Windows » (selon `volumeSource` : notification2/notification1 → « par notification
  Windows », initialRead → « lu au démarrage », callback → « par rappel de repli »,
  fallback → « inconnu, atténuation de secours -30 dB ») ou « Module : pas encore chargé
  (redémarrez le service audio) », « Volume : -23 dB » / « Sourdine ».
- Boutons : « Installer sur cette sortie », « Retirer de cette sortie », « Redémarrer le
  service audio », « Actualiser », « Tout désinstaller… », « Enregistrer le script de
  secours… », « Fermer ».

Dialogues (texte exact) :

- Sortie sans volume matériel : « Cette sortie n'a pas de volume matériel : Windows
  règle déjà son volume. Installer OpticalVolume dessus appliquerait le volume deux fois.
  Installer quand même ? » (Oui/Non, défaut Non).
- Emplacement occupé : « L'emplacement « effet de sortie » est déjà utilisé par
  « {nom} ». OpticalVolume peut le remplacer : l'effet actuel sera sauvegardé et remis en
  place quand vous retirerez OpticalVolume. Remplacer ? »
- Clé composite : « Cette sortie utilise une liste d'effets composée que OpticalVolume ne
  sait pas modifier sans risque. Installation annulée. »
- Autres sorties du même adaptateur : « {n} autre(s) sortie(s) du même adaptateur
  existent (adaptateur branché sur un autre port USB). Installer aussi OpticalVolume
  dessus ? »
- Prototype détecté : « Equalizer APO ou le programme VolumeOptique semble actif sur
  cette sortie. Arrêtez VolumeOptique.exe et retirez Equalizer APO de cette sortie
  (Device Selector), sinon le volume sera appliqué deux fois. »
- Améliorations désactivées : « Les améliorations audio sont désactivées pour cette
  sortie : Windows n'exécutera pas OpticalVolume. Activez-les dans Paramètres > Système >
  Son > {sortie} > Améliorations audio. »
- Après installation : « OpticalVolume est installé sur « {sortie} ». Il sera actif après
  le redémarrage du service audio (le son sera coupé quelques secondes). Redémarrer le
  service audio maintenant ? »
- Tout désinstaller : « OpticalVolume va être retiré de toutes les sorties, le service
  audio redémarré et les fichiers supprimés. Les sauvegardes restent dans
  C:\ProgramData\OpticalVolume. Continuer ? »
- Erreur : « L'opération a échoué (code {n}) : {message}. Détails dans
  C:\ProgramData\OpticalVolume\Journal\opticalvolume.log. »

---

## 10. Arborescence du dépôt

```
OpticalVolume/
  README.md                         agent 3
  .gitignore                        agent 3
  build.ps1                         agent 3
  docs/DESIGN.md                    architecte (ce document)
  prototype/VolumeOptique.cs        historique, ne pas modifier
  src/shared/OpticalVolumeShared.h  agent 1
  src/apo/                          agent 1
    OpticalVolumeApo.def
    OpticalVolumeApo.rc
    Dll.cpp                         DllMain, DllGetClassObject, DllCanUnloadNow, compteur de module
    ClassFactory.h / ClassFactory.cpp
    OpticalVolumeApo.h / OpticalVolumeApo.cpp   classe APO (toutes les interfaces)
    VolumeShared.h / VolumeShared.cpp           état partagé, ComputeTargetGain, cache global
    VolumeWorker.h / VolumeWorker.cpp           fil de travail, rappel IAudioEndpointVolumeCallback, fichier d'état
    AudioMediaType.h / AudioMediaType.cpp       IAudioMediaType interne, validation des formats
    Guids.cpp                                   seule unité avec #include <initguid.h>
  src/config/                       agent 2
    Program.cs  MainForm.cs  CoreAudio.cs  Endpoints.cs  Installer.cs  Backup.cs
    RegistryNames.cs  AudioService.cs  StatusFile.cs  Elevation.cs  Journal.cs
    Texts.cs  NativeMethods.cs  app.manifest
  secours/                          agent 2
    Retirer-OpticalVolume.ps1
    Retirer-OpticalVolume.cmd
  tests/bench/                      agent 3
    Bench.cpp  Fakes.h  Fakes.cpp  Tests.cpp
  tests/Test-Simulation.ps1         agent 3
```

Sorties de compilation : `build\x64\Release\` (ou `Debug`) et objets dans
`build\obj\…` (ignorés par git).

---

## 11. Compilation

### 11.1 `build.ps1` (PowerShell 5.1, UTF-8 avec BOM)

Paramètres : `-Configuration Release|Debug` (défaut Release), `-Target All|Apo|Bench|Config`
(défaut All), `-Test` (lance le banc après compilation), `-Clean`.

Recherche des outils, sans chemin codé en dur :

1. `vswhere.exe` dans `${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\` ;
   `vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`.
2. Importer l'environnement de `<installationPath>\VC\Auxiliary\Build\vcvars64.bat` :
   `cmd /c "`"$vcvars`" >nul && set"` puis recopier chaque `NOM=valeur` dans `$env:`.
3. Vérifier `Test-Path "$env:WindowsSdkDir\Include\$env:WindowsSDKVersion\um\audioengineextensionapo.h"`
   (SDK ≥ 10.0.22000 requis) ; sinon message clair et code 1.
4. `csc.exe` = `$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe`.

Ordre : DLL → banc → appli (l'appli embarque la DLL compilée). Arrêt au premier échec,
code de sortie non nul.

### 11.2 Commandes (figées ; chaque agent peut les lancer à la main avant que build.ps1 existe)

DLL :

```
cl /nologo /c /std:c++17 /permissive- /W4 /O2 /MT /EHsc /GS /guard:cf /Zi /utf-8
   /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /DNOMINMAX /D_WIN32_WINNT=0x0A00
   /Isrc\shared /Fobuild\obj\apo\ /Fdbuild\obj\apo\ src\apo\*.cpp
rc /nologo /fo build\obj\apo\OpticalVolumeApo.res src\apo\OpticalVolumeApo.rc
link /nologo /DLL /MACHINE:X64 /DEBUG /OPT:REF /OPT:ICF /guard:cf
   /DEF:src\apo\OpticalVolumeApo.def /OUT:build\x64\Release\OpticalVolumeApo.dll
   build\obj\apo\*.obj build\obj\apo\OpticalVolumeApo.res
   ole32.lib oleaut32.lib uuid.lib advapi32.lib
```

(Debug : `/Od /MTd` au lieu de `/O2 /MT`.) CRT statique obligatoire : audiodg ne doit
pas dépendre du redistribuable VC++. `/W4` sans `/WX` (les en-têtes du SDK émettent
C4201) ; zéro avertissement dans notre code.

Banc :

```
cl /nologo /std:c++17 /permissive- /W4 /O2 /MT /EHsc /utf-8 /DUNICODE /D_UNICODE
   /DWIN32_LEAN_AND_MEAN /DNOMINMAX /D_WIN32_WINNT=0x0A00 /Isrc\shared
   /Fobuild\obj\bench\ tests\bench\*.cpp /Fe:build\x64\Release\OvTestBench.exe
   /link ole32.lib oleaut32.lib uuid.lib advapi32.lib
```

Appli :

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe
   /platform:x64 /optimize+ /codepage:65001 /win32manifest:src\config\app.manifest
   /out:build\x64\Release\OpticalVolume.exe
   /reference:System.dll /reference:System.Drawing.dll
   /reference:System.Windows.Forms.dll /reference:System.ServiceProcess.dll
   /resource:build\x64\Release\OpticalVolumeApo.dll,OpticalVolume.OpticalVolumeApo.dll
   /resource:secours\Retirer-OpticalVolume.ps1,OpticalVolume.Retirer-OpticalVolume.ps1
   /resource:secours\Retirer-OpticalVolume.cmd,OpticalVolume.Retirer-OpticalVolume.cmd
   src\config\*.cs
```

---

## 12. Interfaces partagées figées

### 12.1 Identifiants

| Nom | Valeur |
|---|---|
| `CLSID_OpticalVolumeApo` | `{447372CA-F60F-4FCD-B086-E9778983C8D0}` |
| `OPTICALVOLUME_EFFECT_ID` (réservé ; non renvoyé en v1) | `{497D17F5-94EF-4367-826F-D7E59850BDDD}` |
| GUID de la fausse sortie du banc | `{aef9835f-d797-4686-954e-a6b63a855e75}` (ID complet `{0.0.0.00000000}.{aef9835f-d797-4686-954e-a6b63a855e75}`) |
| `IID_IAudioProcessingObject` (valeur `APOInterface0`) | `{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}` |
| Mode DEFAULT | `{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}` |
| Version | 1.0.0 (MajorVersion 1, MinorVersion 0) |
| FriendlyName APO | `OpticalVolume` |

### 12.2 `src/shared/OpticalVolumeShared.h` (agent 1 ; inclus par la DLL et le banc)

Contenu obligatoire, noms exacts :

```cpp
#pragma once
#include <windows.h>
// {447372CA-F60F-4FCD-B086-E9778983C8D0}
inline constexpr GUID CLSID_OpticalVolumeApo =
    { 0x447372ca, 0xf60f, 0x4fcd, { 0xb0, 0x86, 0xe9, 0x77, 0x89, 0x83, 0xc8, 0xd0 } };
namespace ov {
inline constexpr DWORD  kApoFlags              = 0xF;
inline constexpr DWORD  kVersionMajor          = 1;
inline constexpr DWORD  kVersionMinor          = 0;
inline constexpr wchar_t kFriendlyName[]       = L"OpticalVolume";
inline constexpr float  kRampMs                = 30.0f;
inline constexpr float  kSilenceDb             = -120.0f;
inline constexpr float  kScalarZero            = 0.005f;
inline constexpr float  kFallbackGainDb        = -30.0f;
inline constexpr DWORD  kInitialWaitMs         = 250;
inline constexpr DWORD  kCallbackFallbackMs    = 2000;
inline constexpr DWORD  kFallbackGainDelayMs   = 3000;
inline constexpr DWORD  kWorkerStopTimeoutMs   = 2000;
inline constexpr DWORD  kStatusMinIntervalMs   = 1000;
inline constexpr wchar_t kStatusDirEnv[]       = L"OPTICALVOLUME_STATUS_DIR";
inline constexpr wchar_t kFastTimersEnv[]      = L"OPTICALVOLUME_FAST_TIMERS"; // "1" : délais divisés par 10
inline constexpr wchar_t kStatusSubDir[]       = L"OpticalVolume\\Etat";       // sous %ProgramData%
float ComputeTargetGain(bool muted, float scalar, float masterDb, float maxDb); // définie dans VolumeShared.cpp
}
```

`ComputeTargetGain` est déclarée ici pour la documentation mais n'est pas exportée : le
banc en réimplémente l'oracle selon 6.1 (pas de lien entre banc et DLL autre que COM).
`OPTICALVOLUME_FAST_TIMERS=1` divise par 10 `kInitialWaitMs`, `kCallbackFallbackMs`,
`kFallbackGainDelayMs` et `kStatusMinIntervalMs` (lu une fois au chargement de la DLL ;
jamais défini dans audiodg).

### 12.3 Exports de la DLL (`OpticalVolumeApo.def`)

```
LIBRARY OpticalVolumeApo
EXPORTS
    DllGetClassObject   PRIVATE
    DllCanUnloadNow     PRIVATE
```

Rien d'autre. `DllGetClassObject` ne connaît que `CLSID_OpticalVolumeApo`
(`CLASS_E_CLASSNOTAVAILABLE` sinon). `DllCanUnloadNow` = `S_OK` seulement si aucun
objet, aucun verrou de fabrique, aucun fil de travail vivant.

### 12.4 Contrat COM de l'objet APO

`QueryInterface` réussit pour : `IUnknown`, `IAudioProcessingObject`,
`IAudioProcessingObjectRT`, `IAudioProcessingObjectConfiguration`,
`IAudioSystemEffects`, `IAudioSystemEffects2`, `IAudioSystemEffects3`,
`IAudioProcessingObjectNotifications`, `IAudioProcessingObjectNotifications2`. Échoue
(`E_NOINTERFACE`) pour tout le reste, notamment `IAudioProcessingObjectVBR` et
`IAudioSystemEffectsCustomFormats`. Agrégation refusée (`CLASS_E_NOAGGREGATION`).

- `GetRegistrationProperties` : `CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES))`, valeurs de
  8.2, `szCopyrightInfo = L"OpticalVolume"`.
- `GetEffectsList(pp, pc, event)` : `*pp = nullptr`, `*pc = 0`, `S_OK` ; l'événement
  n'est pas conservé.
- `GetControllableSystemEffectsList(pp, pc, event)` : idem.
- `SetAudioSystemEffectState` : `E_INVALIDARG` (aucun effet contrôlable).
- `GetInputChannelCount` : canaux du format verrouillé, sinon `APOERR_NOT_INITIALIZED`.

Méthodes non temps réel protégées par un `SRWLOCK` de l'objet (jamais pris dans
`APOProcess`, `CalcInputFrames`, `CalcOutputFrames`).

### 12.5 Registre, fichiers, codes de sortie

Figés tels que décrits en 4.2 (valeurs FxProperties), 8.1 (chemins), 8.2 (clés COM/APO),
8.3 (clés OpticalVolume et format de sauvegarde), 6.6 (fichier d'état), 9.2 (ressources),
9.3 (ligne de commande et codes de sortie), 9.5 (arbre de simulation).
Agent 2 recopie ces constantes dans `RegistryNames.cs` et dans le script de secours ; le
banc (agent 3) reprend 12.1 et 12.2.

---

## 13. Stratégie de test sans installer le module

### 13.1 Banc `OvTestBench.exe`

Console x64, aucun droit requis, aucune écriture registre. Usage :
`OvTestBench.exe [chemin\OpticalVolumeApo.dll] [/only Txx]` (défaut : DLL dans le même
dossier). Il fixe `OPTICALVOLUME_FAST_TIMERS=1` et `OPTICALVOLUME_STATUS_DIR=<dossier
temporaire du banc>` **avant** `LoadLibrary`, appelle `CoInitializeEx(MTA)`, charge la
DLL, obtient la fabrique par `DllGetClassObject` et crée les instances.

Faux objets (`Fakes.h/.cpp`) : `FakeMMDevice` (`GetId` → ID choisi, `Activate` →
`FakeEndpointVolume` ou erreur paramétrable), `FakeMMDeviceCollection` (liste ordonnée),
`FakeEndpointVolume` (dB, scalaire, sourdine, plage réglables ; capture le rappel passé à
`RegisterControlChangeNotify` ; peut échouer), `FakeAudioMediaType` (float32/int16/
float64/compressé, canaux, fréquence), notifications `APO_NOTIFICATION` fabriquées avec
`AUDIO_VOLUME_NOTIFICATION_DATA2` alloué à la bonne taille.

Sortie : une ligne par test, `OK   T07 Notification initiale` ou
`ECHEC T07 Notification initiale : attendu 0.100000, obtenu 1.000000 (trame 1440, canal 0)`.
Code de sortie = nombre d'échecs (0 = tout bon). Tolérance flottante 1e-6 relative.

### 13.2 Cas de test

| N° | Cas | Attendu |
|---|---|---|
| T01 | Chargement, fabrique, création, `QueryInterface` | 9 interfaces OK, VBR et CustomFormats refusées, agrégation refusée |
| T02 | `GetRegistrationProperties` | CLSID, Flags 0xF, connexions 1/1/1/1, MaxInstances 0xFFFFFFFF, 1 interface = IAudioProcessingObject ; libérable par `CoTaskMemFree` |
| T03 | `Initialize` | v3 avec collection [topologie, onde, sortie] OK ; v2 OK ; (0, null) OK ; 2ᵉ appel → `APOERR_ALREADY_INITIALIZED` ; mauvais CLSID → `APOERR_INVALID_APO_CLSID` ; taille quelconque → `E_INVALIDARG` |
| T04 | Choix de la sortie dans la collection | l'élément `{0.0.0.…}` est retenu même s'il n'est pas le dernier ; sinon le dernier |
| T05 | Formats d'entrée/sortie | float32 1, 2, 6, 8 canaux ; 44 100, 48 000, 96 000, 192 000, 384 000 Hz → `S_OK` et même pointeur ; int16 et float64 → `S_FALSE` + suggestion float32 mêmes canaux/fréquence ; opposé différent → suggestion = opposé ; compressé → `APOERR_FORMAT_NOT_SUPPORTED` et sortie intacte ; pointeurs nuls → `E_POINTER` |
| T06 | `LockForProcess`/`UnlockForProcess` | entrée ≠ sortie → `APOERR_INVALID_CONNECTION_FORMAT` ; 2 entrées → `APOERR_NUM_CONNECTIONS_INVALID` ; double verrou → `APOERR_APO_LOCKED` ; déverrouillage à vide → `APOERR_ALREADY_UNLOCKED` ; avant `Initialize` → `APOERR_NOT_INITIALIZED` |
| T07 | Notification initiale VOLUME2 (-20 dB, max 0) | après la rampe, sortie = entrée × 0.1 |
| T08 | Rampe | passage de g0 à g1 : linéaire, monotone, cible atteinte exactement à la trame `round(fs×0.030)`, aucun saut > |g1−g0|/N + ε ; nouvelle cible en cours de rampe repart du gain courant |
| T09 | Silence avant toute valeur | sans notification et `Activate` en échec : sortie nulle pendant les premiers tampons |
| T10 | Sourdine | sourdine → 0 après rampe ; levée → retour au gain |
| T11 | Curseur à 0 % non muet (scalaire 0) | sortie nulle |
| T12 | Bornes dB | master +6 / max +6 → gain 1 ; master 0 / max +6 → -6 dB ; master -130 → 0 ; NaN → 0 |
| T13 | Notification d'une autre sortie | ignorée |
| T14 | Notification VOLUME (v1) | sourdine → 0 immédiat ; non muet → lecture des dB sur le faux `IAudioEndpointVolume` |
| T15 | Lecture initiale de repli | aucune notification, faux volume à -12 dB → gain -12 dB après ~25 ms (délais rapides) |
| T16 | Rappel de repli | aucune notification ; après ~200 ms le rappel est enregistré ; l'appel de `OnNotify` après changement à -6 dB → gain -6 dB |
| T17 | Gain de secours | tout échoue → -30 dB après ~300 ms |
| T18 | Tampon `BUFFER_SILENT` | sortie marquée SILENT, nombre de trames propagé, pas d'écriture |
| T19 | En place / hors place | résultats identiques à l'échantillon près |
| T20 | Robustesse `APOProcess` | 0 trame ; `u32ValidFrameCount` > max (borné) ; pointeurs nuls ; non verrouillé → aucun plantage, tampon de sortie non modifié |
| T21 | Instance de découverte (`InitializeForDiscoveryOnly`) | aucun fil créé (compte de fils du processus inchangé, Toolhelp32), `GetEffectsList` → 0 effet, `GetApoNotificationRegistrationInfo2` → 0 descripteur |
| T22 | Enregistrement des notifications | `…Info2(max=VOLUME2)` → 1 descripteur VOLUME2 dont `device` = la sortie (référence ajoutée) ; `…Info2(max=SYSTEM_EFFECTS_PROPERTY_CHANGE)` et `…Info` → VOLUME ; libération propre |
| T23 | Fichier d'état | après une notification, `{aef9835f-…}.txt` apparaît dans le dossier du banc avec toutes les clés de 6.6 et `volumeSource=notification2` |
| T24 | Notifications concurrentes | un fil envoie 10 000 notifications pendant qu'un autre appelle `APOProcess` en boucle : aucun plantage, aucune valeur hors [0,1] |
| T25 | Déchargement | tout libérer ; `DllCanUnloadNow` passe à `S_OK` en moins de 3 s ; `FreeLibrary` sans plantage |
| T26 | Performance (informatif) | 10 s de 8 canaux à 48 kHz traités en moins de 50 ms ; affiché, n'échoue pas |

### 13.3 Test de l'installation sans droits : `tests/Test-Simulation.ps1`

Utilise `/simulate <dossier temporaire>` sur la vraie sortie
`{191b9fd5-2f91-459e-876f-d086ded8fe5f}` (lecture seule des vraies valeurs) :

1. `/install` → code 2 attendu (Equalizer APO en `,7` sur cette machine).
2. `/install /replace` → code 0 ; arbre simulé : `,7` = notre CLSID, `{d3993a3f…},7` =
   DEFAULT, `Backup\{d04e05a6…},7` = `{EC1CC9CE-…}`, clés 8.2 présentes, fichiers extraits,
   export .reg présent.
3. Deuxième `/install /replace` → code 0, `Backup` inchangée.
4. `/remove` → `,7` = `{EC1CC9CE-…}` restauré, `Endpoints\{guid}` supprimée.
5. `/install` sur un GUID inexistant → 4 ; GUID mal formé → 4.
6. `/uninstall` → plus aucune trace de notre CLSID dans l'arbre simulé.
7. `secours\Retirer-OpticalVolume.ps1 -Simulation` après un `/install /replace` → même
   résultat que 4.
8. Nettoyage de `HKCU:\Software\OpticalVolumeSimulation`.

Vérifie aussi qu'aucune clé réelle n'a changé (instantané de `FxProperties` réel avant/
après, comparaison).

### 13.4 Validation sur machine (faite par l'utilisateur, élevé)

Ordre : migration 4.4 → `OpticalVolume.exe` → installer sur `{191b9fd5-…}` →
redémarrer le service audio → vérifier dans l'appli « Installé — actif » et
`volumeSource` → bouger le curseur (0 %, 2 %, 50 %, 100 %, sourdine) en écoutant le
récepteur optique → lancer une lecture en mode exclusif pour constater la limite →
retirer → vérifier que FxProperties est revenu à l'état sauvegardé.

---

## 14. Points à lever en priorité sur machine

1. Notifications reçues par un APO ajouté hors INF ? Lecture : `volumeSource` et
   `notificationsReceived` dans le fichier d'état. Si `initialRead`/`callback` : le repli
   fonctionne, rien à changer. Si `fallback` : ni notification ni `IAudioEndpointVolume`
   dans audiodg → revoir (lecture via `pAPOEndpointProperties`, ou processus compagnon).
2. EFX instancié ? Si aucun fichier d'état n'apparaît après redémarrage audio et
   lecture d'un son : vérifier ACL du dossier (DebugView pour les messages
   `[OpticalVolume]`), puis plan B MFX (4.1).
3. Le redémarrage d'`Audiosrv` suffit-il ? Sinon `AudioEndpointBuilder`, sinon
   redémarrage Windows ; mettre à jour 8.6.
4. `masterVolumeInDb` = valeur de `GetMasterVolumeLevel` ? Comparer `masterDb` du fichier
   d'état avec l'appli (qui lit `GetMasterVolumeLevel`).

---

## 15. Découpage du travail (trois agents en parallèle)

Règle : un fichier = un propriétaire. Un agent ne modifie jamais le fichier d'un autre ;
s'il a besoin d'un changement, il le signale. `docs/DESIGN.md` et `prototype/` ne sont
modifiés par aucun agent.

### Agent 1 — module APO (C++)

Possède : `src/shared/OpticalVolumeShared.h`, `src/apo/OpticalVolumeApo.def`,
`src/apo/OpticalVolumeApo.rc`, `src/apo/Dll.cpp`, `src/apo/ClassFactory.h`,
`src/apo/ClassFactory.cpp`, `src/apo/OpticalVolumeApo.h`, `src/apo/OpticalVolumeApo.cpp`,
`src/apo/VolumeShared.h`, `src/apo/VolumeShared.cpp`, `src/apo/VolumeWorker.h`,
`src/apo/VolumeWorker.cpp`, `src/apo/AudioMediaType.h`, `src/apo/AudioMediaType.cpp`,
`src/apo/Guids.cpp`.

Livre : DLL conforme aux sections 5, 6, 12.2–12.4, compilable par la commande 11.2.
Ressource de version (`VS_VERSION_INFO`, 1.0.0.0, `FileDescription` « OpticalVolume —
module audio »). Commentaires en français. Ne touche à aucun fichier hors de cette liste.

### Agent 2 — appli de configuration et installation (C#, PowerShell)

Possède : `src/config/Program.cs`, `MainForm.cs`, `CoreAudio.cs`, `Endpoints.cs`,
`Installer.cs`, `Backup.cs`, `RegistryNames.cs`, `AudioService.cs`, `StatusFile.cs`,
`Elevation.cs`, `Journal.cs`, `Texts.cs`, `NativeMethods.cs`, `app.manifest` (tous sous
`src/config/`), `secours/Retirer-OpticalVolume.ps1`, `secours/Retirer-OpticalVolume.cmd`.

Livre : sections 4.2–4.4, 7 (détections et avertissements), 8, 9, 12.5. C# 5 strict.
Tous les libellés dans `Texts.cs`. Pour compiler sans la vraie DLL : créer un fichier
vide `build\x64\Release\OpticalVolumeApo.dll` en local (ignoré par git) ; l'extraction
doit refuser une ressource de taille nulle avec un message clair.

### Agent 3 — compilation, banc de test, README

Possède : `build.ps1`, `tests/bench/Bench.cpp`, `tests/bench/Fakes.h`,
`tests/bench/Fakes.cpp`, `tests/bench/Tests.cpp`, `tests/Test-Simulation.ps1`,
`README.md`, `.gitignore`.

Livre : 11, 13.1–13.3. Le banc n'inclut de la DLL que `OpticalVolumeShared.h`.
`README.md` en français : présentation, prérequis, compilation, installation,
désinstallation, script de secours, limites de la section 7, migration depuis le
prototype (4.4), état du projet. `.gitignore` : garder les règles actuelles, ajouter
`build/` (déjà présent) et rien qui masque `secours/`.

### Points de synchronisation

- Agent 1 publie d'abord `OpticalVolumeShared.h` exactement tel que 12.2 (l'agent 3
  peut l'écrire à l'identique dans un brouillon local en attendant, sans le committer).
- Le banc découvre les écarts de l'agent 1 ; l'agent 3 les signale, ne corrige pas la DLL.
- Les constantes recopiées (CLSID, chemins, noms de valeurs) sont celles de ce document
  ; en cas de doute, c'est le document qui fait foi.

---

## 16. Questions ouvertes (à trancher par le propriétaire)

1. Emplacement EFX occupé : refuser par défaut et proposer « Remplacer » (choix actuel)
   ou remplacer d'office avec sauvegarde ?
2. Gain de secours quand aucune source de volume ne répond : -30 dB (choix actuel),
   silence permanent, ou autre valeur ?
3. Balance gauche/droite : à prendre en charge dans une v1.1 (nécessite de vérifier la
   sémantique de `channelVolumesInDb`) ?
4. Installer automatiquement sur toutes les sorties du même adaptateur, ou seulement
   proposer (choix actuel) ?
5. Equalizer APO : faut-il que l'appli propose de le retirer de la sortie elle-même, ou
   seulement l'expliquer (choix actuel) ?
6. Licence du dépôt (MIT proposée, compatible avec les exemples Microsoft), icône,
   signature de code éventuelle.
7. Entrée « Programmes et fonctionnalités » et raccourci menu Démarrer : l'entrée
   Uninstall est prévue, pas de raccourci en v1. Convient-il ?

---

## 17. Modifications après relecture (révision 2)

Deux relectures indépendantes ont signalé 14 défauts (5 importants, 9 mineurs), tous
confirmés et corrigés. Les comportements ci-dessous remplacent ceux des sections
indiquées.

### Module APO

- **5.2, notification `ENDPOINT_VOLUME`** : en sourdine ou avec un scalaire < 0.005, on
  publie le gain 0 tout de suite ET on demande quand même une relecture au fil de
  travail (comme `OnNotify`). `notificationsReceived` est incrémenté avant la publication.
- **5.3, étape 2** : une lecture du fil de travail ne publie pas si
  `notificationsReceived` a changé pendant ses appels (une notification plus récente
  l'emporte).
- **5.3, étape 3** : après un enregistrement réussi du rappel, le fil relit le volume
  (source `callback`). Sans rappel enregistré, la lecture initiale est retentée si aucune
  valeur réelle n'est connue. Nouvel essai à 3 s, avant le gain de secours.
- **5.3, étape 4** : le gain de secours est aussi publié par un temporisateur du pool de
  fils (`CreateThreadpoolTimer`) armé au premier verrouillage, pour ne pas dépendre du
  fil de travail, qui peut rester bloqué dans un appel MMDevAPI. Le destructeur le
  désarme et attend ses rappels.
- **5.3, étape 6** : à l'arrêt, le fil met `locked=0`, rafraîchit le cache et fait une
  dernière écriture du fichier d'état, sans intervalle minimal.
- **5.3, cache de processus** : chaque entrée est horodatée et ignorée au-delà de
  `kCacheMaxAgeMs` = 2000 ms (divisé par 10 avec `OPTICALVOLUME_FAST_TIMERS`). Le cache
  est rafraîchi à chaque changement, à `UnlockForProcess` (valeur réelle seulement) et à
  l'arrêt du fil. Une instance amorcée par le cache lit le volume dès le verrouillage,
  sans attendre `INITIAL_WAIT_MS`. Si aucune valeur réelle n'arrive, le gain de secours la
  ramène à min(-30 dB, gain amorcé).
- **5.3 / 6.4** : un nouveau `LockForProcess` sur la même instance demande une relecture
  du volume.
- **6.6** : `masterDb`, `maxDb` et `scalar` valent `nan` tant qu'aucune valeur n'est
  connue ; `targetGainDb` vaut `-inf` quand le gain est nul ; une amplitude >= 1e6 est
  écrite `inf` ou `-inf`. Le fichier n'est réécrit que sur changement : `updatedUtc`
  peut donc être ancien alors que le module tourne.
- **12.2** : nouvelle constante `kCacheMaxAgeMs = 2000`.
- **Chaînes** : toutes les mises en forme passent par `_snprintf_s` / `_snwprintf_s`
  avec `_TRUNCATE` (les variantes sans troncature terminent le processus si le tampon
  est trop petit).
- **13.2** : tests T27 à T32 ajoutés (âge du cache et repli, relecture après
  enregistrement du rappel, reverrouillage, valeur extrême dans le fichier d'état,
  fichier d'état à l'arrêt, gain de secours avec fil bloqué).

### Appli de configuration et installation

- **8.1, remplacement d'un fichier** : écrire la nouvelle version sous
  `<nom>.new-<yyyyMMddHHmmss>`, renommer l'ancienne en `.old-<yyyyMMddHHmmss>`, renommer
  la nouvelle vers le nom final (en remettant l'ancienne si cela échoue), puis supprimer
  l'ancienne ou programmer sa suppression.
- **8.3, sauvegarde** : la clé `Backup` n'est pas écrasée à la réinstallation, sauf si
  `Endpoints\{guid}` existe alors que `,7` ne contient plus notre CLSID (mise à jour de
  pilote ou de Windows, autre logiciel). Elle est alors périmée et refaite depuis l'état
  courant. L'export `.reg` n'est bloquant qu'à l'installation ; au retrait et au
  balayage, son échec est un avertissement et la restauration continue.
- **8.5 et 8.7, restauration** : un CLSID sauvegardé pour `,7` n'est réécrit que s'il a
  encore une clé `HKLM\SOFTWARE\Classes\CLSID\{…}\InprocServer32`. Sinon `,7` est
  supprimée et l'opération est journalisée.
- **8.5, ordre de l'installation** : les refus (clé composite, emplacement occupé, DLL
  embarquée vide) sont vérifiés en lecture seule avant toute écriture, puis de nouveau à
  l'étape 4. Un refus ne laisse ni fichier ni clé.
- **8.5, tout désinstaller** : l'exe en cours d'exécution se renomme en
  `OpticalVolume.exe.old-<yyyyMMddHHmmss>` et programme la suppression du fichier renommé
  au redémarrage. Si une sortie n'a pas pu être nettoyée, le service n'est pas redémarré
  et l'enregistrement COM est conservé (code 1).
- **8.6, service audio** : arrêt attendu jusqu'à 60 s au total ; démarrage tenté dans
  tous les cas, même après un dépassement ou une erreur à l'arrêt, en 4 tentatives au
  plus ; code 8 seulement si le service ne tourne pas à la fin.
- **9.3, élévation** : hors `/simulate`, un verbe lancé sans élévation sort avec le code
  5 sans rien modifier. Exception : `/uninstall` sans `/quiet` demande confirmation puis
  se relance élevé (cas de « Programmes et fonctionnalités »).
- **9.4, « Installé — actif »** : `locked=1` et processus du `pid` du fichier d'état
  encore vivant et nommé audiodg ; à défaut, `updatedUtc` de moins de 10 minutes.
- **7.4, sorties du même adaptateur** : même `VID_xxxx&PID_xxxx`, même nom de sortie et
  ID matériel complet différent.
- **9.5, simulation** : `/simulate <dossier>` est refusé (code 9) si le dossier est une
  racine de lecteur ou s'il mène aux vrais dossiers `ProgramData` ou `Program Files`.
  L'interface accepte aussi `/simulate`.
- **13.3** : vérifications ajoutées (effet d'origine plus enregistré, sauvegarde périmée,
  dossier de simulation refusé).

### Décisions du propriétaire

Pas de licence ni d'intégration continue pour l'instant ; dépôt privé ; compilation et
tests en local.

---

## 18. Modifications après le premier essai réel (révision 3)

Constat du premier essai (2026-12-09, Windows 26300) : `audiodg.exe` charge bien la DLL
non signée depuis l'emplacement EFX, mais le module n'entre pas en service (aucun fichier
d'état, son au niveau d'avant l'installation). Windows ne consigne rien. Cette révision
ajoute un journal de diagnostic et assouplit ce qui était plus strict que le contrat du
SDK. Elle l'emporte sur la section 17.

### Journal de diagnostic

- **Canaux** : journal d'événements « Application », source `OpticalVolume` non
  enregistrée (`RegisterEventSourceW` / `ReportEventW`, texte dans la première donnée de
  l'événement), et fichier `<dossier d'état>\trace-<pid>.log` (UTF-8 avec marque d'ordre,
  ajout ligne par ligne), avec repli dans `GetTempPathW`. Le premier événement indique le
  fichier retenu ou l'erreur d'ouverture, ainsi que la date de compilation de la DLL.
- **Contenu** : toutes les entrées non temps réel avec arguments et HRESULT (chargement,
  `DllGetClassObject`, `CreateInstance`, chaque `QueryInterface` avec les refus marqués,
  `Initialize`, requêtes de format, `LockForProcess`, `UnlockForProcess`, notifications,
  étapes du fil de travail, destructeur). Bilan du fil à 2 s et à 15 s après le
  verrouillage. Un HRESULT en échec donne un événement d'avertissement.
- **Temps réel** : `APOProcess` n'écrit rien ; il met à jour des compteurs atomiques
  (5.4 et 6.3 : les `fetch_add` relaxés sur ces compteurs sont permis).
- **Bornes** : 400 lignes par chargement puis « journal plafonné » ; une ligne identique
  au plus 3 fois, sans tenir compte du numéro d'instance. Aucune E/S dans `DllMain`, sauf
  la dernière ligne et la fermeture du fichier au déchargement.
- **Réglage** : variable `OPTICALVOLUME_TRACE` lue au chargement (`0` = désactivé,
  `2` = fichier seul, sinon événements et fichier). Le banc la fixe à `0`.
- **Constantes (12.2)** : `kTraceEnv`, `kTraceEventSource = L"OpticalVolume"`,
  `kTraceMaxLines = 400`, `kTraceMaxRepeats = 3`.
- **Lecture sans élévation** :
  `Get-WinEvent -LogName Application -FilterXPath "*[System[Provider[@Name='OpticalVolume']]]"`
  (le texte est dans `Properties[0]`, pas dans `Message`).
- **Limite** : chaque redémarrage d'`audiodg` crée un `trace-<pid>.log` (60 ko au plus)
  et ajoute au plus 400 événements au journal Application. À désactiver par défaut une
  fois le module validé.

### Tolérance

- **5.1, `Initialize`** : pointeur nul avec une taille non nulle → `E_INVALIDARG`. Taille
  inférieure à `APOInitBaseStruct` → acceptée sans structure. Sinon le CLSID est vérifié
  (`APOERR_INVALID_APO_CLSID`), puis : 88 octets = v2, 56 = v1, toute taille >= 80 (sauf
  88) = préfixe v3, autre taille = acceptée sans lire la structure (pas de sortie connue,
  donc gain de secours).
- **6.4, `LockForProcess`** : un flottant 4 octets annoncé avec
  `dwValidBitsPerSample = 0` est accepté. Un `u32MaxFrameCount` nul d'un côté est
  remplacé par celui de l'autre.
- **6.5** : `LogError` écrit aussi dans le journal de diagnostic.

### Tests

- **13.1** : le banc fixe `OPTICALVOLUME_TRACE=0` avant de charger la DLL.
- **13.2** : T03 modifié (tailles non reconnues acceptées ; mauvais CLSID et pointeur nul
  toujours refusés) ; T33 (v3 agrandie de 16 octets) ; T34 (journal : fichier,
  événements relus, 3 répétitions, plafond, mode fichier seul).
- **13.3** : le test de simulation refuse de tourner quand OpticalVolume est réellement
  installé sur la sortie.

### Agrégation COM (remplace 12.4)

Constat dans `audiodg.exe` grâce au journal : Windows crée l'APO **en agrégation**
(`CreateInstance(pUnkOuter non nul, IID_IUnknown)`). Le refus de l'agrégation prévu en
12.4 était la cause du module inactif.

- L'APO porte un `IUnknown` interne non délégant (vrai compteur, vraie table
  d'interfaces ; interrogé pour `IID_IUnknown`, il se rend lui-même).
- Toutes les interfaces de l'APO délèguent `QueryInterface` / `AddRef` / `Release` à
  `m_outer` (non AddRef'é) : l'objet externe en agrégation, sinon le non délégant.
- La fabrique ne renvoie `CLASS_E_NOAGGREGATION` que pour un externe fourni avec une
  interface autre que `IID_IUnknown`.
- Aucun composant interne ne tient de référence sur l'APO (seulement sur
  `VolumeShared`), donc pas de cycle avec l'externe.
- **13.2** : T01 adapté, T35 ajouté (faux objet externe).
