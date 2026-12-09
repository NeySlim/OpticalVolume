<#
.SYNOPSIS
    Compile OpticalVolume v2 : module audio, banc, moteur, appli WinUI 3, tests de logique et installeur.

.DESCRIPTION
    Commandes de docs/DESIGN-V2.md § 6.5 à 6.7 (et docs/DESIGN.md § 11 pour le module et le banc).
    Les outils sont trouvés sans chemin codé en dur : vswhere pour Visual Studio, vcvars64.bat pour
    MSVC et le Windows SDK, csc.exe du .NET Framework 4.8 pour le moteur, dotnet (SDK .NET 10) pour
    l'appli et les tests de logique, ISCC (Inno Setup 6) pour l'installeur.

    La version vient de version.txt, seule source (§ 6.7) : elle est passée à cl, rc, csc, dotnet
    et ISCC. Arrêt au premier échec, avec un code de sortie non nul.

    Sorties :
      build\x64\<Configuration>\  OpticalVolumeApo.dll, OvTestBench.exe, OpticalVolumeMoteur.exe
      build\app\                  publication autonome de l'appli (toujours en Release)
      build\installer\            OpticalVolume-<version>-setup.exe
      build\obj\, build\bin\      fichiers intermédiaires

.PARAMETER Configuration
    Release (défaut) ou Debug, pour le module, le banc et le moteur. L'appli est toujours publiée
    en Release.

.PARAMETER Target
    All (défaut) = Apo, Bench, Moteur, App, Logique, Installer, dans cet ordre.
    Apo (module), Bench (banc C++), Moteur, App (appli), Logique (tests\Logique), Installer,
    Logo (régénère assets\logo\genere ; jamais compris dans All), Capture (captures PNG).

.PARAMETER Test
    Lance les tests des cibles choisies : banc (Apo, Bench), tests\Logique (App, Logique),
    tests\Test-Simulation.ps1 (Moteur), tests\Test-Installeur.ps1 (Installer). Avec All : tous,
    l'un après l'autre (le banc et Test-Simulation ne doivent jamais tourner en même temps).

.PARAMETER Capture
    Produit les captures PNG de l'interface (tests\Capture-Interface.ps1) après la compilation.

.PARAMETER NoAot
    Publie l'appli en autonome non rogné au lieu de Native AOT (-p:OvAot=false).

.PARAMETER Clean
    Seul (sans -Target) : supprime toutes les sorties de compilation, sans rien compiler.
    Avec -Target : supprime d'abord les sorties des cibles choisies, puis compile.

.PARAMETER IsccPath
    Chemin de ISCC.exe, si Inno Setup n'est pas à un emplacement habituel.

.EXAMPLE
    .\build.ps1 -Clean
    .\build.ps1 -Target All -Test
    .\build.ps1 -Target Apo -Test
    .\build.ps1 -Target Installer
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [ValidateSet('All', 'Apo', 'Bench', 'Moteur', 'App', 'Logique', 'Installer', 'Logo', 'Capture')]
    [string]$Target = 'All',

    [switch]$Test,

    [switch]$Capture,

    [switch]$NoAot,

    [switch]$Clean,

    [string]$IsccPath
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$Root = $PSScriptRoot
$OutDir = "build\x64\$Configuration"
$AppOut = 'build\app'
$InstallerOut = 'build\installer'
$ApoObj = "build\obj\apo\$Configuration"
$BenchObj = "build\obj\bench\$Configuration"
$MoteurObj = "build\obj\moteur\$Configuration"
$CleanOnly = $Clean -and -not $PSBoundParameters.ContainsKey('Target') -and -not $Test -and -not $Capture

# Options communes C++ (DESIGN.md 11.2). Debug : /Od /MTd au lieu de /O2 /MT.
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

# Lance un script PowerShell du dépôt dans un processus séparé (StrictMode et exit isolés).
function Invoke-Script([string]$Script, [string[]]$Arguments, [string]$What) {
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    Invoke-Tool $ps (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $Root $Script)) + $Arguments) $What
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

function Get-FolderSize([string]$Folder) {
    $sum = (Get-ChildItem -Path $Folder -Recurse -File | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $sum) { return 0 }
    return [long]$sum
}

# Version unique (§ 6.7) : version.txt, au format x.y.z.
function Read-Version {
    $file = Join-Path $Root 'version.txt'
    if (-not (Test-Path $file)) { throw "version.txt absent." }
    $v = (Get-Content $file -Raw).Trim()
    if ($v -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "version.txt invalide : « $v » (format attendu : x.y.z)." }
    return [pscustomobject]@{
        Text  = $v
        Quad  = "$v.0"
        Major = [int]$Matches[1]
        Minor = [int]$Matches[2]
        Patch = [int]$Matches[3]
    }
}

# vswhere.exe : chemin de l'outil et de son dossier (Native AOT le cherche dans le PATH).
function Get-VsWhere {
    $dir = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    $exe = Join-Path $dir 'vswhere.exe'
    if (-not (Test-Path $exe)) {
        throw "vswhere.exe introuvable ($exe). Installez Visual Studio Build Tools 2022 avec la charge « Développement Desktop en C++ »."
    }
    return $exe
}

# Environnement MSVC x64 : importé depuis vcvars64.bat (sauf s'il est déjà actif).
function Import-VcEnvironment {
    $vswhere = Get-VsWhere
    $vswhereDir = Split-Path -Parent $vswhere
    $already = (Get-Command cl.exe -ErrorAction SilentlyContinue) -and $env:WindowsSdkDir -and
               ($env:VSCMD_ARG_TGT_ARCH -eq 'x64')
    if (-not $already) {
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
    # Native AOT appelle vswhere par le PATH, que vcvars64 ne contient pas toujours.
    if (($env:PATH -split ';') -notcontains $vswhereDir) { $env:PATH = $env:PATH + ';' + $vswhereDir }

    $sdkVersion = $env:WindowsSDKVersion.TrimEnd('\')
    $header = Join-Path $env:WindowsSdkDir "Include\$sdkVersion\um\audioengineextensionapo.h"
    if (-not (Test-Path $header)) {
        throw "Windows SDK $sdkVersion trop ancien : audioengineextensionapo.h absent. Le SDK 10.0.22000 ou plus récent est requis."
    }
    Write-Host "    MSVC $env:VCToolsVersion, Windows SDK $sdkVersion"
}

# Macro de version pour cl et rc : /DOV_VERSION_STRING=\"x.y.z\". PowerShell 5.1 transmet tel quel
# un argument sans espace ; la barre oblique inverse protège les guillemets jusqu'au préprocesseur.
function Get-VersionStringDefine([string]$Switch) {
    return ($Switch + 'OV_VERSION_STRING=\"' + $Version.Text + '\"')
}

function Build-Apo {
    Write-Step "Module audio : $OutDir\OpticalVolumeApo.dll (version $($Version.Text))"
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
              @('/EHsc', '/GS', '/guard:cf', '/Zi', '/utf-8') + $CppDefines + @((Get-VersionStringDefine '/D')) +
              @('/Isrc\shared', "/Fo$ApoObj\", "/Fd$ApoObj\") + $sources
    Invoke-Tool 'cl.exe' $clArgs 'Compilation de la DLL (cl)'

    $rcArgs = @('/nologo', '/d', "OV_VER_MAJOR=$($Version.Major)", '/d', "OV_VER_MINOR=$($Version.Minor)",
                '/d', "OV_VER_PATCH=$($Version.Patch)", '/d', (Get-VersionStringDefine ''),
                '/fo', "$ApoObj\OpticalVolumeApo.res", 'src\apo\OpticalVolumeApo.rc')
    Invoke-Tool 'rc.exe' $rcArgs 'Ressources de la DLL (rc)'

    $objs = Get-RelativeFiles $ApoObj '*.obj'
    $linkArgs = @('/nologo', '/DLL', '/MACHINE:X64', '/DEBUG', '/OPT:REF', '/OPT:ICF', '/guard:cf',
                  '/DEF:src\apo\OpticalVolumeApo.def', "/OUT:$OutDir\OpticalVolumeApo.dll") +
                $objs + @("$ApoObj\OpticalVolumeApo.res") + $CppLibs
    Invoke-Tool 'link.exe' $linkArgs 'Édition de liens de la DLL (link)'

    $fv = (Get-Item "$OutDir\OpticalVolumeApo.dll").VersionInfo
    if ($fv.FileVersion -ne $Version.Text -or $fv.FileMajorPart -ne $Version.Major -or
        $fv.FileMinorPart -ne $Version.Minor -or $fv.FileBuildPart -ne $Version.Patch) {
        throw "Ressource de version de la DLL incorrecte : « $($fv.FileVersion) » ($($fv.FileMajorPart).$($fv.FileMinorPart).$($fv.FileBuildPart)), attendu $($Version.Text)."
    }
}

function Build-Bench {
    Write-Step "Banc de test : $OutDir\OvTestBench.exe"
    if ($Clean) { Remove-IfExists @($BenchObj, "$OutDir\OvTestBench.exe", "$OutDir\OvTestBench.pdb") }
    $sources = Get-RelativeFiles 'tests\bench' '*.cpp'
    if ($sources.Count -eq 0) { throw "Aucune source dans tests\bench." }
    New-Item -ItemType Directory -Force -Path $BenchObj, $OutDir | Out-Null
    Get-ChildItem -Path $BenchObj -Filter '*.obj' -File | Remove-Item -Force

    # Même OV_VERSION_STRING que la DLL : T37 compare moduleVersion à la valeur compilée dans le banc.
    $clArgs = @('/nologo', '/std:c++17', '/permissive-', '/W4') + $OptFlags + @('/EHsc', '/utf-8') +
              $CppDefines + @((Get-VersionStringDefine '/D')) + @('/Isrc\shared', "/Fo$BenchObj\", "/Fd$BenchObj\") + $sources +
              @("/Fe:$OutDir\OvTestBench.exe", '/link') + $CppLibs
    Invoke-Tool 'cl.exe' $clArgs 'Compilation du banc (cl)'
}

function Build-Moteur {
    $exe = "$OutDir\OpticalVolumeMoteur.exe"
    Write-Step "Moteur : $exe"
    if ($Clean) { Remove-IfExists @($MoteurObj, $exe, "$OutDir\OpticalVolumeMoteur.pdb") }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path $csc)) { throw "csc.exe introuvable ($csc) : .NET Framework 4.8 x64 requis." }
    foreach ($f in @('src\moteur\app.manifest', 'assets\logo\genere\OpticalVolume.ico')) {
        if (-not (Test-Path $f)) { throw "$f absent." }
    }
    New-Item -ItemType Directory -Force -Path $MoteurObj, $OutDir | Out-Null

    # Version de l'assembly (§ 6.5) : générée depuis version.txt.
    $gen = @(
        '// Généré par build.ps1 depuis version.txt : ne pas modifier.',
        'using System.Reflection;',
        '[assembly: AssemblyTitle("OpticalVolume")]',
        '[assembly: AssemblyProduct("OpticalVolume")]',
        ('[assembly: AssemblyVersion("' + $Version.Quad + '")]'),
        ('[assembly: AssemblyFileVersion("' + $Version.Quad + '")]'),
        ('[assembly: AssemblyInformationalVersion("' + $Version.Text + '")]')
    ) -join "`r`n"
    $versionCs = Join-Path $Root "$MoteurObj\MoteurVersion.cs"
    [IO.File]::WriteAllText($versionCs, $gen + "`r`n", (New-Object Text.UTF8Encoding($true)))

    $sources = @(Get-RelativeFiles 'src\moteur' '*.cs') + @(Get-RelativeFiles 'src\commun' '*.cs') + @("$MoteurObj\MoteurVersion.cs")
    if ($sources.Count -lt 3) { throw "Sources du moteur introuvables (src\moteur, src\commun)." }
    if ($Configuration -eq 'Release') { $cscOpt = @('/optimize+') } else { $cscOpt = @('/optimize-', '/debug:full') }
    $cscArgs = @('/nologo', '/langversion:5', '/warn:4', '/warnaserror+', '/target:winexe', '/platform:x64',
                 '/codepage:65001') + $cscOpt +
               @('/win32icon:assets\logo\genere\OpticalVolume.ico', '/win32manifest:src\moteur\app.manifest',
                 "/out:$exe", '/reference:System.dll', '/reference:System.Core.dll',
                 '/reference:System.Security.dll', '/reference:System.ServiceProcess.dll') + $sources
    Invoke-Tool $csc $cscArgs 'Compilation du moteur (csc)'
}

# SDK .NET 10 : dotnet du PATH, sinon %ProgramFiles%\dotnet.
function Get-Dotnet {
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source } else { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
    if (-not (Test-Path $dotnet)) { throw "SDK .NET 10 introuvable : winget install Microsoft.DotNet.SDK.10" }
    $sdks = & $dotnet --list-sdks 2>$null
    if (-not ($sdks | Where-Object { $_ -match '^10\.' })) { throw "SDK .NET 10 introuvable : winget install Microsoft.DotNet.SDK.10" }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    return $dotnet
}

function Build-App {
    Write-Step "Appli : $AppOut\OpticalVolume.exe (version $($Version.Text), $(if ($NoAot) { 'autonome non rognée' } else { 'Native AOT' }))"
    if ($Clean) { Remove-IfExists @($AppOut, 'build\obj\app', 'build\bin\app') }
    $dotnet = Get-Dotnet
    # Une publication précédente (AOT ou non) ne doit pas laisser de fichiers en trop.
    Remove-IfExists @($AppOut)
    $pubArgs = @('publish', 'src\app\OpticalVolume.csproj', '-c', 'Release', '-r', 'win-x64', '--nologo',
                 "-p:OvVersion=$($Version.Text)", '-o', $AppOut)
    if ($NoAot) { $pubArgs += '-p:OvAot=false' }
    Invoke-Tool $dotnet $pubArgs "Publication de l'appli (dotnet publish)"
    if (-not (Test-Path "$AppOut\OpticalVolume.exe")) { throw "$AppOut\OpticalVolume.exe absent après la publication." }
    $total = Get-FolderSize $AppOut
    $pdb = (Get-ChildItem -Path $AppOut -Recurse -File -Filter '*.pdb' | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $pdb) { $pdb = 0 }
    Write-Host ("    Publication : {0:N1} Mo, dont {1:N1} Mo de .pdb (non installés)" -f ($total / 1MB), ($pdb / 1MB))
}

function Build-Logique {
    Write-Step "Tests de logique : tests\Logique"
    if ($Clean) { Remove-IfExists @('build\obj\logique', 'build\bin\logique') }
    $dotnet = Get-Dotnet
    Invoke-Tool $dotnet @('build', 'tests\Logique\Logique.csproj', '-c', 'Release', '--nologo') 'Compilation de tests\Logique (dotnet build)'
}

function Find-Iscc {
    $candidates = @()
    if ($IsccPath) { $candidates += $IsccPath }
    $candidates += @((Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
                     (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
                     (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'))
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return (Resolve-Path $c).Path } }
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "ISCC.exe introuvable : installez Inno Setup 6 (winget install JRSoftware.InnoSetup) ou passez -IsccPath."
}

# Nom du dossier du module (§ 3.5) : <version>-<8 premiers caractères du SHA-256 de la DLL>.
function Get-ModuleDirName([string]$Dll) {
    $sha8 = (Get-FileHash -Path $Dll -Algorithm SHA256).Hash.Substring(0, 8).ToLowerInvariant()
    return "$($Version.Text)-$sha8"
}

function Build-Installer {
    $setup = "$InstallerOut\OpticalVolume-$($Version.Text)-setup.exe"
    Write-Step "Installeur : $setup"
    if ($Clean) { Remove-IfExists @($InstallerOut) }
    $dll = "$OutDir\OpticalVolumeApo.dll"
    foreach ($f in @($dll, "$OutDir\OpticalVolumeMoteur.exe", "$AppOut\OpticalVolume.exe",
                     'secours\Retirer-OpticalVolume.ps1', 'secours\Retirer-OpticalVolume.cmd', 'installer\OpticalVolume.iss',
                     'LICENSE', 'THIRD-PARTY-NOTICES.txt', 'licenses')) {
        if (-not (Test-Path $f)) { throw "$f absent : compilez d'abord les cibles Apo, Moteur et App." }
    }
    $iscc = Find-Iscc
    $moduleDir = Get-ModuleDirName $dll
    Write-Host "    ISCC : $iscc"
    Write-Host "    Dossier du module : Module\$moduleDir"
    New-Item -ItemType Directory -Force -Path $InstallerOut | Out-Null
    if (Test-Path $setup) { Remove-Item -Force $setup }
    $isccArgs = @('/Q', "/DOvVersion=$($Version.Text)", "/DOvModuleDir=$moduleDir", "/DOvRoot=$Root",
                  "/DOvConfig=$Configuration", ('/O' + (Join-Path $Root $InstallerOut)), 'installer\OpticalVolume.iss')
    Invoke-Tool $iscc $isccArgs "Compilation de l'installeur (ISCC)"
    if (-not (Test-Path $setup)) { throw "$setup absent après ISCC." }
}

function Invoke-Bench {
    $exe = "$OutDir\OvTestBench.exe"
    $dll = "$OutDir\OpticalVolumeApo.dll"
    if (-not (Test-Path $exe)) { throw "$exe absent : compilez le banc (-Target Bench)." }
    if (-not (Test-Path $dll)) { throw "$dll absent : compilez la DLL (-Target Apo)." }
    Write-Step "Test : banc C++"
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

function Invoke-Logique {
    Write-Step "Test : tests\Logique"
    $dotnet = Get-Dotnet
    Invoke-Tool $dotnet @('run', '--project', 'tests\Logique\Logique.csproj', '-c', 'Release', '--no-build') 'tests\Logique'
}

function Invoke-Simulation {
    Write-Step "Test : tests\Test-Simulation.ps1"
    Invoke-Script 'tests\Test-Simulation.ps1' @('-ExePath', (Join-Path $Root "$OutDir\OpticalVolumeMoteur.exe")) 'tests\Test-Simulation.ps1'
}

function Invoke-TestInstalleur {
    Write-Step "Test : tests\Test-Installeur.ps1"
    Invoke-Script 'tests\Test-Installeur.ps1' @('-Configuration', $Configuration) 'tests\Test-Installeur.ps1'
}

function Invoke-Capture {
    Write-Step "Captures : tests\Capture-Interface.ps1"
    Invoke-Script 'tests\Capture-Interface.ps1' @('-Exe', (Join-Path $Root "$AppOut\OpticalVolume.exe")) 'tests\Capture-Interface.ps1'
}

$exitCode = 0
Push-Location $Root
try {
    $Version = Read-Version

    if ($CleanOnly) {
        Write-Step "Nettoyage des sorties de compilation"
        Remove-IfExists @('build\x64', 'build\obj', 'build\bin', $AppOut, $InstallerOut, 'build\moteur')
        Write-Step "Terminé (nettoyage)"
    } else {
        $all = $Target -eq 'All'
        $doApo = $all -or $Target -eq 'Apo'
        $doBench = $all -or $Target -eq 'Bench'
        $doMoteur = $all -or $Target -eq 'Moteur'
        $doApp = $all -or $Target -eq 'App'
        $doLogique = $all -or $Target -eq 'Logique'
        $doInstaller = $all -or $Target -eq 'Installer'
        $doCapture = $Capture -or $Target -eq 'Capture'

        if ($doApo -or $doBench -or $doApp) { Import-VcEnvironment }
        if ($Target -eq 'Logo') {
            Write-Step "Logo : tools\Build-Logo.ps1"
            Invoke-Script 'tools\Build-Logo.ps1' @() 'tools\Build-Logo.ps1'
        }
        if ($doApo) { Build-Apo }
        if ($doBench) { Build-Bench }
        if ($doMoteur) { Build-Moteur }
        if ($doApp) { Build-App }
        if ($doLogique) { Build-Logique }
        if ($doInstaller) { Build-Installer }

        if ($Test) {
            if ($doApo -or $doBench) { Invoke-Bench }
            if ($doApp -or $doLogique) {
                if (-not $doLogique) { Build-Logique }
                Invoke-Logique
            }
            if ($doMoteur) { Invoke-Simulation }
            if ($doInstaller) { Invoke-TestInstalleur }
        }
        if ($doCapture) { Invoke-Capture }

        Write-Step "Terminé ($Configuration, cible $Target, version $($Version.Text))"
        $outputs = @("$OutDir\OpticalVolumeApo.dll", "$OutDir\OvTestBench.exe", "$OutDir\OpticalVolumeMoteur.exe",
                     "$AppOut\OpticalVolume.exe", "$InstallerOut\OpticalVolume-$($Version.Text)-setup.exe")
        foreach ($p in $outputs) {
            if (Test-Path $p) {
                $item = Get-Item $p
                Write-Host ("    {0,-52} {1,12:N0} octets  {2:yyyy-MM-dd HH:mm:ss}" -f $p, $item.Length, $item.LastWriteTime)
            }
        }
    }
} catch {
    Write-Host "ERREUR : $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
} finally {
    Pop-Location
}
exit $exitCode
