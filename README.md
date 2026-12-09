<img src="assets/logo/genere/Logo-96.png" width="72" alt="" align="left">

# OpticalVolume

Make the Windows volume slider work on optical (S/PDIF) outputs.

<br clear="left">

Some USB-to-optical adapters ignore the Windows volume: the slider moves, but the sound
stays at full level and you have to reach for the speaker remote. OpticalVolume fixes
that. Turn it on for your output, and the Windows slider, the volume keys and mute work
like on any other sound card.

![The OpticalVolume app: one switch per audio output](docs/images/screenshot.png)

## How to use it

1. Download the setup from the
   [latest release](https://github.com/NeySlim/OpticalVolume/releases/latest) and run it.
2. Open OpticalVolume and flip the switch next to your output.
3. That's it. Use the Windows volume as usual.

It keeps working after a restart, and follows the adapter if you plug it into another
USB port. If your speakers are too loud even at low volume, **Maximum level** lowers the
whole range. To remove everything, uninstall OpticalVolume from Windows Settings: your
audio configuration is put back as it was.

## Good to know

- **Windows 10 (version 2004 or later) or Windows 11, 64-bit.** So far it has been tested
  on Windows 11 with a PCM2902-based USB-to-optical adapter ("USB AUDIO CODEC").
- **The installer isn't code-signed**, so Windows shows "Unknown publisher" and may show a
  SmartScreen warning.
- **Turn your amplifier down before turning OpticalVolume off**: the output goes back to
  full level.
- Apps that use WASAPI exclusive mode bypass every Windows audio effect, OpticalVolume
  included, and play at full level.
- The app is in English or French, depending on your Windows language.

Details, troubleshooting, the recovery script and build instructions are in the
[manual](docs/MANUAL.md) ([français](docs/MANUAL.fr.md)).

## Code signing policy

Releases are not code-signed yet. See the [code signing policy](docs/CODE_SIGNING_POLICY.md)
for what will be signed, by whom, and the privacy policy (OpticalVolume makes no network
connection).

## License

[MIT](LICENSE)

The installer also includes third-party components under their own licenses: see
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
