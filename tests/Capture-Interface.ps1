<#
.SYNOPSIS
    Captures PNG de l'interface en mode démonstration (docs/DESIGN-V2.md § 8.2).

.DESCRIPTION
    Lance OpticalVolume.exe --demo --capture <png> avec les options de langue (--lang fr, puis
    --lang en pour les fichiers *-en.png), de thème, de taille, d'Expander déplié et de dialogue
    rendu en ligne, une fois par capture. Chaque exécution
    rend 0 si le PNG est écrit. Ne lit ni n'écrit rien sur le système hors du dossier de sortie :
    le mode démonstration n'appelle jamais le moteur.

    La capture ouvre une vraie fenêtre (hors de la zone visible) : il faut une session de
    bureau interactive.

.PARAMETER Exe
    Chemin de OpticalVolume.exe. Par défaut : build\app\OpticalVolume.exe (publication), sinon
    la dernière compilation Debug ou Release de build\bin\app.

.PARAMETER Sortie
    Dossier des PNG (défaut : build\captures).

.PARAMETER PageComplete
    Ajoute des captures hautes (--full-page : tout le contenu défilant) qui montrent toute la page, pour la revue.

.EXAMPLE
    .\tests\Capture-Interface.ps1
    .\tests\Capture-Interface.ps1 -PageComplete
#>
[CmdletBinding()]
param(
    [string]$Exe,
    [string]$Sortie,
    [switch]$PageComplete
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$Racine = Split-Path -Parent $PSScriptRoot
if (-not $Sortie) { $Sortie = Join-Path $Racine 'build\captures' }

if (-not $Exe) {
    $candidats = @(Join-Path $Racine 'build\app\OpticalVolume.exe')
    $bin = Join-Path $Racine 'build\bin\app'
    if (Test-Path $bin) {
        $candidats += @(Get-ChildItem -Path $bin -Recurse -Filter 'OpticalVolume.exe' -File |
            Sort-Object LastWriteTime -Descending | ForEach-Object { $_.FullName })
    }
    $Exe = $candidats | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Exe) { throw "OpticalVolume.exe introuvable : compilez d'abord l'appli (build.ps1 -Target App)." }
}
if (-not (Test-Path $Exe)) { throw "OpticalVolume.exe introuvable : $Exe" }
New-Item -ItemType Directory -Force -Path $Sortie | Out-Null

# Nom du fichier, puis options (en plus de --demo et --capture).
$captures = @(
    @{ Nom = 'demo-clair-880x760.png';        Options = @('--theme', 'light', '--size', '880x760') },
    @{ Nom = 'demo-sombre-880x760.png';       Options = @('--theme', 'dark', '--size', '880x760') },
    @{ Nom = 'demo-clair-520x480.png';        Options = @('--theme', 'light', '--size', '520x480') },
    @{ Nom = 'diagnostic-clair.png';          Options = @('--theme', 'light', '--size', '880x760', '--expand', 'diagnostic') },
    @{ Nom = 'autres-sorties-sombre.png';     Options = @('--theme', 'dark', '--size', '880x760', '--expand', 'autres') },
    @{ Nom = 'dialogue-activer-clair.png';    Options = @('--theme', 'light', '--size', '880x760', '--dialog', 'activer') },
    @{ Nom = 'dialogue-desactiver-sombre.png'; Options = @('--theme', 'dark', '--size', '880x760', '--dialog', 'desactiver') },
    @{ Nom = 'dialogue-desinstaller-clair.png'; Options = @('--theme', 'light', '--size', '880x760', '--dialog', 'desinstaller') }
)
if ($PageComplete) {
    $captures += @(
        @{ Nom = 'page-clair-880.png';         Options = @('--theme', 'light', '--size', '880x760', '--full-page') },
        @{ Nom = 'page-sombre-880.png';        Options = @('--theme', 'dark', '--size', '880x760', '--full-page') },
        @{ Nom = 'page-diagnostic-sombre-880.png'; Options = @('--theme', 'dark', '--size', '880x760', '--full-page', '--expand', 'diagnostic') },
        @{ Nom = 'page-autres-clair-880.png';  Options = @('--theme', 'light', '--size', '880x760', '--full-page', '--expand', 'autres') },
        @{ Nom = 'page-clair-520.png';         Options = @('--theme', 'light', '--size', '520x480', '--full-page') },
        @{ Nom = 'dialogue-redemarrer-sombre.png';  Options = @('--theme', 'dark', '--size', '880x760', '--dialog', 'redemarrer') },
        @{ Nom = 'dialogue-activer-sombre-520x480.png'; Options = @('--theme', 'dark', '--size', '520x480', '--dialog', 'activer') }
    )
}
# Les captures ci-dessus sont en français (--lang fr, quelle que soit la langue de Windows) ;
# les mêmes en anglais (--lang en) portent le suffixe -en.
foreach ($capture in $captures) { $capture.Options = @('--lang', 'fr') + $capture.Options }
$anglais = @(
    @{ Nom = 'demo-clair-880x760-en.png';         Options = @('--theme', 'light', '--size', '880x760') },
    @{ Nom = 'demo-sombre-880x760-en.png';        Options = @('--theme', 'dark', '--size', '880x760') },
    @{ Nom = 'demo-clair-520x480-en.png';         Options = @('--theme', 'light', '--size', '520x480') },
    @{ Nom = 'diagnostic-clair-en.png';           Options = @('--theme', 'light', '--size', '880x760', '--expand', 'diagnostic') },
    @{ Nom = 'autres-sorties-sombre-en.png';      Options = @('--theme', 'dark', '--size', '880x760', '--expand', 'autres') },
    @{ Nom = 'dialogue-activer-clair-en.png';     Options = @('--theme', 'light', '--size', '880x760', '--dialog', 'activer') },
    @{ Nom = 'dialogue-desactiver-sombre-en.png'; Options = @('--theme', 'dark', '--size', '880x760', '--dialog', 'desactiver') },
    @{ Nom = 'dialogue-desinstaller-clair-en.png'; Options = @('--theme', 'light', '--size', '880x760', '--dialog', 'desinstaller') }
)
if ($PageComplete) {
    $anglais += @(
        @{ Nom = 'page-clair-880-en.png';          Options = @('--theme', 'light', '--size', '880x760', '--full-page') },
        @{ Nom = 'page-diagnostic-sombre-880-en.png'; Options = @('--theme', 'dark', '--size', '880x760', '--full-page', '--expand', 'diagnostic') },
        @{ Nom = 'page-autres-clair-880-en.png';   Options = @('--theme', 'light', '--size', '880x760', '--full-page', '--expand', 'autres') },
        @{ Nom = 'page-clair-520-en.png';          Options = @('--theme', 'light', '--size', '520x480', '--full-page') },
        @{ Nom = 'dialogue-redemarrer-sombre-en.png'; Options = @('--theme', 'dark', '--size', '880x760', '--dialog', 'redemarrer') },
        @{ Nom = 'dialogue-activer-sombre-520x480-en.png'; Options = @('--theme', 'dark', '--size', '520x480', '--dialog', 'activer') }
    )
}
foreach ($capture in $anglais) { $capture.Options = @('--lang', 'en') + $capture.Options }
$captures += $anglais

Write-Host "Exe    : $Exe"
Write-Host "Sortie : $Sortie"
$echecs = 0
foreach ($capture in $captures) {
    $fichier = Join-Path $Sortie $capture.Nom
    Remove-Item -LiteralPath $fichier -ErrorAction SilentlyContinue
    $arguments = @('--demo', '--capture', "`"$fichier`"") + $capture.Options
    $processus = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru -Wait
    if ($processus.ExitCode -eq 0 -and (Test-Path -LiteralPath $fichier)) {
        Write-Host ("  OK     {0}" -f $capture.Nom)
    } else {
        Write-Host ("  ÉCHEC  {0} (code {1})" -f $capture.Nom, $processus.ExitCode) -ForegroundColor Red
        $echecs++
    }
}
if ($echecs -gt 0) {
    Write-Host "$echecs capture(s) en échec." -ForegroundColor Red
    exit 1
}
Write-Host "$($captures.Count) captures écrites."
exit 0
