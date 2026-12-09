<#
.SYNOPSIS
    Compile OpticalVolume : module APO (DLL), banc de test et appli de configuration.

.DESCRIPTION
    Commandes de compilation de la section 11 de docs/DESIGN.md. Les outils sont trouvés
    sans chemin codé en dur : vswhere pour Visual Studio, vcvars64.bat pour MSVC et le
    Windows SDK, csc.exe du .NET Framework 4.8 pour l'appli.

    Ordre : DLL, puis banc, puis appli (l'appli embarque la DLL compilée). Arrêt au
    premier échec, avec un code de sortie non nul.

.PARAMETER Configuration
    Release (défaut) ou Debug. Sorties dans build\x64\<Configuration>\.

.PARAMETER Target
    All (défaut), Apo (la DLL), Bench (OvTestBench.exe) ou Config (OpticalVolume.exe).

.PARAMETER Test
    Lance le banc OvTestBench.exe après la compilation.

.PARAMETER Clean
    Supprime d'abord les objets et sorties des cibles choisies, puis compile.

.EXAMPLE
    .\build.ps1
    .\build.ps1 -Target Bench -Test
    .\build.ps1 -Configuration Debug -Clean
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [ValidateSet('All', 'Apo', 'Bench', 'Config')]
    [string]$Target = 'All',

    [switch]$Test,

    [switch]$Clean
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$Root = $PSScriptRoot
$OutDir = "build\x64\$Configuration"
$ApoObj = 'build\obj\apo'
$BenchObj = 'build\obj\bench'

# Options communes C++ (11.2). Debug : /Od /MTd au lieu de /O2 /MT.
if ($Configuration -eq 'Release') { $OptFlags = @('/O2', '/MT') } else { $OptFlags = @('/Od', '/MTd') }
$CppDefines = @('/DUNICODE', '/D_UNICODE', '/DWIN32_LEAN_AND_MEAN', '/DNOMINMAX', '/D_WIN32_WINNT=0x0A00')
$CppLibs = @('ole32.lib', 'oleaut32.lib', 'uuid.lib', 'advapi32.lib')

function Write-Step([string]$Message) {
    Write-Host "==> $Message" -ForegroundColor Cyan
}

# Lance un outil natif ; échec si le code de sortie n'est pas nul.
function Invoke-Tool([string]$Exe, [string[]]$Arguments, [string]$What) {
    $previous = $ErrorActionPreference
    # Sous PowerShell 5.1, la sortie d'erreur d'un outil natif ne doit pas devenir une exception.
    $ErrorActionPreference = 'Continue'
    try {
        & $Exe @Arguments
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    if ($code -ne 0) { throw "$What a échoué (code $code)." }
}

# Fichiers relatifs au dépôt correspondant à un motif (ex. src\apo\*.cpp).
function Get-RelativeFiles([string]$Folder, [string]$Filter) {
    $full = Join-Path $Root $Folder
    if (-not (Test-Path $full)) { return @() }
    return @(Get-ChildItem -Path $full -Filter $Filter -File | Sort-Object Name | ForEach-Object { Join-Path $Folder $_.Name })
}

function Remove-IfExists([string[]]$Paths) {
    foreach ($p in $Paths) {
        if (Test-Path $p) { Remove-Item -Recurse -Force $p }
    }
}

# Environnement MSVC x64 : importé depuis vcvars64.bat (sauf s'il est déjà actif).
function Import-VcEnvironment {
    $already = (Get-Command cl.exe -ErrorAction SilentlyContinue) -and $env:WindowsSdkDir -and
               ($env:VSCMD_ARG_TGT_ARCH -eq 'x64')
    if (-not $already) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (-not (Test-Path $vswhere)) {
            throw "vswhere.exe introuvable ($vswhere). Installez Visual Studio Build Tools 2022 avec la charge « Développement Desktop en C++ »."
        }
        $install = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (-not $install) {
            throw "Aucune installation de Visual Studio avec les outils MSVC x64 (composant Microsoft.VisualStudio.Component.VC.Tools.x86.x64)."
        }
        $install = @($install)[0].Trim()
        $vcvars = Join-Path $install 'VC\Auxiliary\Build\vcvars64.bat'
        if (-not (Test-Path $vcvars)) { throw "vcvars64.bat introuvable : $vcvars" }

        Write-Step "Environnement MSVC : $vcvars"
        # Arguments construits à la main : les guillemets imbriqués passent mal par PowerShell 5.1.
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $env:ComSpec
        $psi.Arguments = '/s /c ""' + $vcvars + '" >nul 2>&1 && set"'
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.CreateNoWindow = $true
        $proc = [System.Diagnostics.Process]::Start($psi)
        $output = $proc.StandardOutput.ReadToEnd()
        $proc.WaitForExit()
        if ($proc.ExitCode -ne 0) { throw "vcvars64.bat a échoué (code $($proc.ExitCode))." }
        foreach ($line in ($output -split "`r?`n")) {
            if ($line -match '^([^=]+)=(.*)$') {
                Set-Item -Path ("env:" + $Matches[1]) -Value $Matches[2]
            }
        }
    }
    if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) { throw "cl.exe introuvable après import de vcvars64.bat." }
    if (-not $env:WindowsSdkDir -or -not $env:WindowsSDKVersion) { throw "Windows SDK introuvable (WindowsSdkDir non défini par vcvars64.bat)." }

    $sdkVersion = $env:WindowsSDKVersion.TrimEnd('\')
    $header = Join-Path $env:WindowsSdkDir "Include\$sdkVersion\um\audioengineextensionapo.h"
    if (-not (Test-Path $header)) {
        throw "Windows SDK $sdkVersion trop ancien : audioengineextensionapo.h absent. Le SDK 10.0.22000 ou plus récent est requis."
    }
    Write-Host "    MSVC $env:VCToolsVersion, Windows SDK $sdkVersion"
}

function Build-Apo {
    Write-Step "Module APO : $OutDir\OpticalVolumeApo.dll"
    if ($Clean) {
        Remove-IfExists @($ApoObj, "$OutDir\OpticalVolumeApo.dll", "$OutDir\OpticalVolumeApo.pdb",
                          "$OutDir\OpticalVolumeApo.lib", "$OutDir\OpticalVolumeApo.exp")
    }
    $sources = Get-RelativeFiles 'src\apo' '*.cpp'
    if ($sources.Count -eq 0) { throw "Aucune source dans src\apo." }
    New-Item -ItemType Directory -Force -Path $ApoObj, $OutDir | Out-Null
    # Objets d'une compilation précédente : retirés pour ne pas lier un fichier source supprimé.
    Get-ChildItem -Path $ApoObj -Include '*.obj', '*.res' -File -Recurse | Remove-Item -Force

    $clArgs = @('/nologo', '/c', '/std:c++17', '/permissive-', '/W4') + $OptFlags +
              @('/EHsc', '/GS', '/guard:cf', '/Zi', '/utf-8') + $CppDefines +
              @('/Isrc\shared', "/Fo$ApoObj\", "/Fd$ApoObj\") + $sources
    Invoke-Tool 'cl.exe' $clArgs 'Compilation de la DLL (cl)'

    Invoke-Tool 'rc.exe' @('/nologo', '/fo', "$ApoObj\OpticalVolumeApo.res", 'src\apo\OpticalVolumeApo.rc') 'Ressources de la DLL (rc)'

    $objs = Get-RelativeFiles $ApoObj '*.obj'
    $linkArgs = @('/nologo', '/DLL', '/MACHINE:X64', '/DEBUG', '/OPT:REF', '/OPT:ICF', '/guard:cf',
                  '/DEF:src\apo\OpticalVolumeApo.def', "/OUT:$OutDir\OpticalVolumeApo.dll") +
                $objs + @("$ApoObj\OpticalVolumeApo.res") + $CppLibs
    Invoke-Tool 'link.exe' $linkArgs 'Édition de liens de la DLL (link)'
}

function Build-Bench {
    Write-Step "Banc de test : $OutDir\OvTestBench.exe"
    if ($Clean) { Remove-IfExists @($BenchObj, "$OutDir\OvTestBench.exe") }
    $sources = Get-RelativeFiles 'tests\bench' '*.cpp'
    if ($sources.Count -eq 0) { throw "Aucune source dans tests\bench." }
    New-Item -ItemType Directory -Force -Path $BenchObj, $OutDir | Out-Null
    Get-ChildItem -Path $BenchObj -Filter '*.obj' -File | Remove-Item -Force

    $clArgs = @('/nologo', '/std:c++17', '/permissive-', '/W4') + $OptFlags + @('/EHsc', '/utf-8') +
              $CppDefines + @('/Isrc\shared', "/Fo$BenchObj\") + $sources +
              @("/Fe:$OutDir\OvTestBench.exe", '/link') + $CppLibs
    Invoke-Tool 'cl.exe' $clArgs 'Compilation du banc (cl)'
}

function Build-Config {
    Write-Step "Appli de configuration : $OutDir\OpticalVolume.exe"
    if ($Clean) { Remove-IfExists @("$OutDir\OpticalVolume.exe", "$OutDir\OpticalVolume.pdb") }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path $csc)) { throw "csc.exe introuvable ($csc) : .NET Framework 4.8 x64 requis." }

    $dll = "$OutDir\OpticalVolumeApo.dll"
    if (-not (Test-Path $dll)) { throw "$dll absent : compilez d'abord la DLL (-Target Apo ou All)." }
    if ((Get-Item $dll).Length -eq 0) {
        Write-Warning "$dll est vide : l'appli compilée ne pourra pas installer le module."
    }
    foreach ($f in @('secours\Retirer-OpticalVolume.ps1', 'secours\Retirer-OpticalVolume.cmd', 'src\config\app.manifest')) {
        if (-not (Test-Path $f)) { throw "$f absent." }
    }
    $sources = Get-RelativeFiles 'src\config' '*.cs'
    if ($sources.Count -eq 0) { throw "Aucune source dans src\config." }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

    if ($Configuration -eq 'Release') { $cscOpt = @('/optimize+') } else { $cscOpt = @('/optimize-', '/debug:full') }
    $cscArgs = @('/nologo', '/target:winexe', '/platform:x64') + $cscOpt +
               @('/codepage:65001', '/win32manifest:src\config\app.manifest', "/out:$OutDir\OpticalVolume.exe",
                 '/reference:System.dll', '/reference:System.Drawing.dll',
                 '/reference:System.Windows.Forms.dll', '/reference:System.ServiceProcess.dll',
                 "/resource:$dll,OpticalVolume.OpticalVolumeApo.dll",
                 '/resource:secours\Retirer-OpticalVolume.ps1,OpticalVolume.Retirer-OpticalVolume.ps1',
                 '/resource:secours\Retirer-OpticalVolume.cmd,OpticalVolume.Retirer-OpticalVolume.cmd') + $sources
    Invoke-Tool $csc $cscArgs "Compilation de l'appli (csc)"
}

function Invoke-Bench {
    $exe = "$OutDir\OvTestBench.exe"
    $dll = "$OutDir\OpticalVolumeApo.dll"
    if (-not (Test-Path $exe)) { throw "$exe absent : compilez le banc (-Target Bench)." }
    if (-not (Test-Path $dll)) { throw "$dll absent : compilez la DLL (-Target Apo)." }
    Write-Step "Banc de test"
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & (Join-Path $Root $exe) (Join-Path $Root $dll)
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    if ($code -ne 0) { throw "Banc de test : $code test(s) en échec." }
}

$exitCode = 0
Push-Location $Root
try {
    $doApo = $Target -in @('All', 'Apo')
    $doBench = $Target -in @('All', 'Bench')
    $doConfig = $Target -in @('All', 'Config')

    if ($doApo -or $doBench) { Import-VcEnvironment }
    if ($doApo) { Build-Apo }
    if ($doBench) { Build-Bench }
    if ($doConfig) { Build-Config }
    if ($Test) { Invoke-Bench }

    Write-Step "Terminé ($Configuration, cible $Target)"
    foreach ($name in @('OpticalVolumeApo.dll', 'OvTestBench.exe', 'OpticalVolume.exe')) {
        $p = Join-Path $OutDir $name
        if (Test-Path $p) {
            $item = Get-Item $p
            Write-Host ("    {0,-22} {1,10:N0} octets  {2:yyyy-MM-dd HH:mm:ss}" -f $name, $item.Length, $item.LastWriteTime)
        }
    }
} catch {
    Write-Host "ERREUR : $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
} finally {
    Pop-Location
}
exit $exitCode
