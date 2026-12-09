# Code signing policy

## Current status

The releases published so far are **not code-signed**: Windows shows "Unknown publisher"
when you run the installer.

The project plans to apply to the SignPath Foundation program for open source projects.
Once the application is accepted, release binaries will be signed under these terms:

> Free code signing provided by [SignPath.io](https://signpath.io), certificate by
> [SignPath Foundation](https://signpath.org).

## What gets signed

Only binaries built from the source code in this repository:

- the installer, `OpticalVolume-<version>-setup.exe`, and its uninstaller;
- `OpticalVolume.exe` (the app), `OpticalVolumeMoteur.exe` (the engine) and
  `OpticalVolumeApo.dll` (the audio module).

Every release binary is produced by the
[build workflow](../.github/workflows/build.yml) on GitHub Actions, from a tagged commit of
this repository. The workflow runs the same command a developer runs locally
(`build.ps1 -Target All -Test`) and publishes the installer as a build artifact.

The Microsoft components included in the installer (Windows App SDK, WebView2 loader) are
shipped as published and signed by Microsoft; they are not signed by this project. See
[THIRD-PARTY-NOTICES.txt](../THIRD-PARTY-NOTICES.txt).

## Team roles

OpticalVolume has a single maintainer, who holds all three roles:

- Committers and reviewers: [NeySlim](https://github.com/NeySlim)
- Approvers: [NeySlim](https://github.com/NeySlim)

Changes proposed by anyone else come in as pull requests and are reviewed by the
maintainer before they are merged. Each signing request is approved manually by the
maintainer.

## Privacy policy

This program will not transfer any information to other networked systems unless
specifically requested by the user or the person installing or operating it.

OpticalVolume makes no network connection at all: no telemetry, no update check, no
crash reporting. Its logs stay on your computer, in `C:\ProgramData\OpticalVolume`.

## What the installer changes on your system

OpticalVolume asks for administrator rights and announces each change before making it.
It adds an audio effect to the outputs you turn it on for, registers its audio module, and
creates one scheduled task (`\OpticalVolume\Suivi`) that puts the effect back after a
driver update or a change of USB port. Uninstalling it from Windows Settings restores the
original audio configuration and removes the task. Details are in the
[manual](MANUAL.md).
