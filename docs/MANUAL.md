# OpticalVolume

*English · [Français](MANUAL.fr.md) · [Back to the README](../README.md)*

Makes the Windows volume slider work on digital audio outputs (USB to S/PDIF optical,
HDMI…) whose hardware volume doesn't affect the audio that's sent.

## The problem

Some USB adapters (for example "USB AUDIO  CODEC", TI PCM290x chip) tell Windows they
have a hardware volume control. Windows uses it instead of attenuating the audio itself,
but on these adapters it only affects the analog output: the optical output stays at
full level, wherever the slider is.

## The solution

OpticalVolume adds a small module (an APO, Audio Processing Object) to the Windows
audio engine on the output you choose. The module multiplies the signal by the gain that
matches the Windows volume slider and mute, just before it's sent to the adapter. The
slider, the media keys and mute work again on the optical output.

The module runs as an endpoint effect (EFX): it applies once to everything that goes out
of the output, RAW streams included. It never amplifies: 100% is 0 dB (or the maximum
level you set), 0% and mute are silence, and volume changes are smoothed over 30 ms.

OpticalVolume 2 includes:

- `OpticalVolume.exe`: the app (WinUI 3, in the style of Windows 11 Settings), which
  runs without administrator rights;
- `OpticalVolumeMoteur.exe`: the windowless engine that makes the changes; the app
  starts it with a permission prompt (UAC) for each action;
- `OpticalVolumeApo.dll`: the audio module (C++, loaded by Windows into `audiodg.exe`);
- `Retirer-OpticalVolume.ps1` / `.cmd`: a standalone recovery script that puts back the
  original audio configuration;
- an Inno Setup installer, `OpticalVolume-2.0.2-setup.exe`.

The design is described (in French) in [`docs/DESIGN-V2.md`](DESIGN-V2.md) (app,
engine, installer, build) and [`docs/DESIGN.md`](DESIGN.md) (audio module).

## Requirements

- Windows 10 version 2004 (build 19041) or later, 64-bit. The volume notifications the
  module uses need Windows 11; otherwise the module reads the volume another way.
- Administrator rights to install, uninstall and for each change.
- Audio enhancements turned on for the output (see the limitations).

Nothing else to install: the app includes .NET and the Windows App SDK, and the engine
uses the .NET Framework 4.8 built into Windows.

**Language**: the app, the installer and the recovery script are in French when Windows
is in French (any variant: France, Canada, Belgium, Switzerland…), and in English
otherwise.

## Installation

1. Run `OpticalVolume-2.0.2-setup.exe` and accept the permission prompt.
2. Select **Install**. There's no folder choice and no options: OpticalVolume always
   installs to `C:\Program Files\OpticalVolume`.
3. On the last page, **Open OpticalVolume** starts the app.

The installer doesn't turn on OpticalVolume for any output: you do that in the app.

**Update**: run the setup of a newer version. The module goes into a new folder
(`Module\<version>-<hash>\`), so nothing is locked, even while audio is playing. If
outputs are already turned on, the last page offers **Restart audio now to load the new
version** (selected). Without an audio restart, the new version loads the next time
Windows starts; until then, the app shows "older module version".

Installed files:

```
C:\Program Files\OpticalVolume\
  OpticalVolume.exe, *.dll, *.pri, Assets\      the app and its framework
  OpticalVolumeMoteur.exe                       the engine
  Module\<version>-<hash>\OpticalVolumeApo.dll
  Secours\Retirer-OpticalVolume.ps1 and .cmd    recovery script
  LICENSE.txt, THIRD-PARTY-NOTICES.txt, licenses\   license and third-party notices
C:\ProgramData\OpticalVolume\
  Etat\              module status per output, module diagnostic log
  Journal\           engine log (opticalvolume.log)
  Sauvegardes\       .reg exports made before each change
  Secours\           durable copy of the recovery script
```

In the registry, OpticalVolume writes exactly two values in the `FxProperties` key of
each output it's turned on for (the endpoint effect and its mode list). The original
values are backed up under `HKLM\SOFTWARE\OpticalVolume\Endpoints\{guid}\Backup`, in
addition to a full `.reg` export before each change.

## Usage

The app shows one card per audio output. Outputs of the same device (for example the
Speakers and S/PDIF of a USB adapter, or the same adapter plugged into another port) are
grouped in a single card.

- **Turn on**: switch the card's toggle, then choose **Turn on and restart audio** (sound
  stops for a few seconds in all apps) or **Turn on without restarting** (the change
  applies the next time audio or Windows restarts). If another effect is already using
  the slot, it's backed up and replaced, and restored when you turn OpticalVolume off.
- **Turn off**: switch the toggle. Turn down your amplifier before restarting audio.
- **Maximum level**: for an output that's turned on, the **Maximum level** row sets an
  offset from 0 to 40 dB: at 100%, the output stays X dB below its maximum level. It
  applies right away, without restarting audio or asking for permission.
- **Reapply automatically** (Settings section, on by default): if the device moves to
  another USB port or a Windows or driver update removes the setting, a scheduled task
  (`\OpticalVolume\Suivi`) turns OpticalVolume back on. It only restarts audio when
  nothing is playing; otherwise the change waits for the next audio restart.
- Each output shows its status in plain words ("Active — the Windows volume slider
  controls this output.", "idle", "takes effect when audio restarts"…), with the level
  actually applied.

Other outputs (volume already controlled by Windows, disabled or not present) are under
**Other outputs**.

### Diagnostics

- **Audio module diagnostic log** (off by default): records module loading and its
  exchanges with Windows in the Application log and in
  `C:\ProgramData\OpticalVolume\Etat\trace-<pid>.log`. It takes effect when audio
  restarts.
- **Copy diagnostic report**: copies the versions, settings and status of each output to
  the clipboard.
- **Restart audio**, **Open log folder**.
- Engine log: `C:\ProgramData\OpticalVolume\Journal\opticalvolume.log`.

## Uninstalling

From Settings > Apps > OpticalVolume > Uninstall, or with the app's **Uninstall…**
button (same uninstaller).

1. The engine removes OpticalVolume from all outputs, puts back the original effects,
   restarts audio, and deletes the scheduled task and the module registration.
2. The files in `C:\Program Files\OpticalVolume` are deleted.
3. `C:\ProgramData\OpticalVolume` is deleted, **except** `Secours` and `Sauvegardes`,
   which stay available.

If an output can't be restored, the module is kept in
`C:\ProgramData\OpticalVolume\Conserve` so audio keeps working, and a message explains
how to finish with the recovery script. If restoring fails completely, nothing is
deleted in ProgramData and a message points to the recovery script and the log.

## If something goes wrong: recovery script

If audio stops working on an output:

1. **Right away, without administrator rights**: Settings > System > Sound > the output
   > Audio enhancements > Off. Windows then runs no effect on this output, OpticalVolume
   included (the optical volume is fixed again).
2. **Put back the original configuration**: double-click
   `C:\ProgramData\OpticalVolume\Secours\Retirer-OpticalVolume.cmd` (or the copy in
   `C:\Program Files\OpticalVolume\Secours\`). It asks for elevation, then:
   - deletes the scheduled task that reapplies OpticalVolume automatically;
   - puts back the original effect on each output (from the backup) or just removes the
     module;
   - restarts the audio service;
   - deletes the OpticalVolume registration.

   It doesn't depend on the app, the engine or the module, and shows each action. It
   stays available after uninstalling.
3. **Manual restore**: the `.reg` exports in `C:\ProgramData\OpticalVolume\Sauvegardes\`
   contain the full `FxProperties` state before each change; double-clicking one (as an
   administrator) imports it again.

If the module doesn't seem to be active ("idle"): play something on the output. If it
stays inactive, restart audio from the app, then unplug and plug the adapter back in,
then restart Windows.

## Known limitations

1. **Exclusive mode**: apps that open the output in WASAPI exclusive mode (some
   audiophile players, some games) bypass the audio engine and all its effects. Audio
   then plays at full level.
2. **Audio enhancements off**: Windows no longer runs the output's effects, so the module
   does nothing. The app shows this and offers to open the output properties.
3. **Analog output of the same adapter**: it gets both the hardware volume and the
   module's attenuation (volume applied twice). The module is meant for optical use.
4. **Resolution**: the attenuation is digital. At 16 bits and −64 dB, about 32 dB of
   dynamic range is left. If the receiver supports it, set the output format to 24 bits
   (Settings > Sound > the output > Format).
5. **Left/right balance**: ignored.
6. **Startup**: up to 250 ms of silence at the very start of playback if Windows doesn't
   send the volume right away; if no volume source answers, the module applies −30 dB
   after 3 s rather than full volume.
7. **Signing**: the executables aren't signed; UAC shows "Unknown publisher".

## Building

Tools:

- Visual Studio 2022 or Build Tools 2022 with the "Desktop development with C++"
  workload (MSVC x64, also needed by Native AOT);
- Windows SDK 10.0.22000 or later (tested with 10.0.26100.0);
- .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`, version pinned by
  `global.json`); the NuGet packages (Microsoft.WindowsAppSDK.WinUI 2.7.2) are downloaded
  on the first build;
- the .NET Framework 4.8 `csc.exe` (included in Windows) for the engine;
- Inno Setup 6.6 or later (`winget install JRSoftware.InnoSetup`) for the installer;
- PowerShell 5.1 (the one in Windows).

The version of all binaries and of the setup comes from `version.txt`.

From the repository root:

```powershell
.\build.ps1 -Clean                  # deletes all build outputs
.\build.ps1                         # everything: module, bench, engine, app, logic tests, installer
.\build.ps1 -Test                   # everything, then all tests
.\build.ps1 -Target Apo -Test       # the module only, then the bench
.\build.ps1 -Target App -NoAot      # the app as self-contained, not trimmed
.\build.ps1 -Target Capture         # PNG screenshots of the UI (demo mode)
.\build.ps1 -Target Logo            # regenerates assets\logo\genere (needs Edge)
```

Parameters:

| Parameter | Effect |
|---|---|
| `-Configuration Release\|Debug` | module, bench and engine (default Release); the app is always published in Release |
| `-Target` | `All` (default: Apo, Bench, Moteur, App, Logique, Installer), `Apo`, `Bench`, `Moteur`, `App`, `Logique`, `Installer`, `Logo` (never in All), `Capture` |
| `-Test` | runs the tests of the chosen targets |
| `-Capture` | also produces the PNG screenshots |
| `-NoAot` | self-contained, untrimmed app instead of Native AOT |
| `-Clean` | alone: cleans everything; with `-Target`: cleans the chosen targets, then builds |
| `-IsccPath <path>` | ISCC.exe, if it isn't in a usual location |

If running scripts is blocked, run
`powershell -ExecutionPolicy Bypass -File .\build.ps1 …` (no permanent setting is
changed). The script stops at the first error with a nonzero exit code.

Outputs:

| Path | Contents |
|---|---|
| `build\x64\Release\OpticalVolumeApo.dll` | the audio module (static CRT) |
| `build\x64\Release\OvTestBench.exe` | the module test bench |
| `build\x64\Release\OpticalVolumeMoteur.exe` | the engine |
| `build\app\` | the self-contained app (`OpticalVolume.exe`) |
| `build\installer\OpticalVolume-<version>-setup.exe` | the installer |
| `build\captures\` | the PNG screenshots |
| `build\obj\`, `build\bin\` | intermediate files |

The `build\` folder is ignored by git; the logo files (`assets\logo\genere\`) are
versioned.

## Tests

No test actually installs OpticalVolume or asks for administrator rights.

| Test | Command | Contents |
|---|---|---|
| Module bench | `.\build\x64\Release\OvTestBench.exe [dll] [/only T08]` | loads the DLL in its own process and drives it with fake audio devices: COM interfaces, formats, volume, ramp, status file, log, ceiling (T01 to T38) |
| App logic | `dotnet run --project tests\Logique -c Release` | output status, gain, status file, grouping by adapter, language choice, same keys and parameters in both `Resources.resw` files |
| Engine in simulation | `.\tests\Test-Simulation.ps1 [-Keep]` | the engine with `/simulate`: writes under `HKCU\Software\OpticalVolumeSimulation` and in a temporary folder; checks at the end that the real state didn't change |
| Installer (static) | `.\tests\Test-Installeur.ps1` | Inno script guards and languages, setup version and publisher, published app contents; never runs the setup |
| Screenshots | `.\tests\Capture-Interface.ps1` | PNG screenshots in demo mode in `build\captures\`, in French then in English (`*-en.png`) |

The bench and `Test-Simulation.ps1` both use `HKCU\Software\OpticalVolumeSimulation`:
don't run them at the same time (`build.ps1 -Test` runs them one after the other).

The app also accepts `--demo` (sample data), `--simulate <folder>` (simulated tree,
engine called with `/simulate`, no elevation) and `--lang fr|en`, which forces the UI
language. The recovery script accepts `-Language fr|en`.

## Repository layout

```
version.txt                 single version number (2.0.2)
global.json                 .NET 10 SDK
build.ps1                   build and tests
installer/OpticalVolume.iss Inno Setup installer
assets/logo/                logo (SVG) and generated files (ICO, PNG)
src/shared/                 module shared header (CLSID, constants)
src/apo/                    the audio module (C++)
src/commun/                 C# 5 code shared by the engine and the app
src/moteur/                 the engine (C# 5, .NET Framework 4.8)
src/app/                    the app (WinUI 3, .NET 10, Native AOT)
secours/                    standalone recovery script
tests/bench/                module test bench
tests/Logique/              app logic tests
tests/*.ps1                 engine simulation test, installer test, screenshots
tools/Build-Logo.ps1        logo generation
docs/                       design documents (in French)
```
