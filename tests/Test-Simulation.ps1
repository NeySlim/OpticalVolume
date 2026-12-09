<#
.SYNOPSIS
    Teste l'installation d'OpticalVolume sans droits administrateur (mode simulation).

.DESCRIPTION
    Scénario de la section 13.3 de docs/DESIGN.md. OpticalVolume.exe est lancé avec
    « /simulate <dossier> » : toutes ses écritures registre vont sous
    HKCU:\Software\OpticalVolumeSimulation\HKLM\..., ses fichiers sous <dossier>.
    Les vraies valeurs de FxProperties ne sont que lues.

    Le script vérifie aussi qu'aucune clé réelle n'a changé (instantané de FxProperties
    et présence des clés OpticalVolume sous HKLM, avant et après).

    Code de sortie : nombre de vérifications en échec (0 = tout bon).

.PARAMETER ExePath
    Chemin de OpticalVolume.exe (défaut : build\x64\Release\OpticalVolume.exe).

.PARAMETER RescueScript
    Chemin du script de secours (défaut : secours\Retirer-OpticalVolume.ps1).

.PARAMETER EndpointGuid
    Sortie réelle utilisée (lecture seule). Défaut : {191b9fd5-2f91-459e-876f-d086ded8fe5f}.

.PARAMETER WorkDir
    Dossier de simulation (défaut : dossier temporaire neuf).

.PARAMETER Keep
    Conserve l'arbre simulé et le dossier de simulation pour inspection.

.EXAMPLE
    .\tests\Test-Simulation.ps1
    .\tests\Test-Simulation.ps1 -ExePath build\agent2\OpticalVolume.exe
#>
[CmdletBinding()]
param(
    [string]$ExePath,
    [string]$RescueScript,
    [string]$EndpointGuid = '{191b9fd5-2f91-459e-876f-d086ded8fe5f}',
    [string]$WorkDir,
    [int]$TimeoutSeconds = 120,
    [switch]$Keep
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ExePath) { $ExePath = Join-Path $RepoRoot 'build\x64\Release\OpticalVolume.exe' }
if (-not $RescueScript) { $RescueScript = Join-Path $RepoRoot 'secours\Retirer-OpticalVolume.ps1' }
$ExePath = [IO.Path]::GetFullPath($ExePath)
$RescueScript = [IO.Path]::GetFullPath($RescueScript)
$EndpointGuid = $EndpointGuid.ToLowerInvariant()
if (-not $WorkDir) {
    $WorkDir = Join-Path ([IO.Path]::GetTempPath()) ('OpticalVolume-Simulation-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$WorkDir = [IO.Path]::GetFullPath($WorkDir).TrimEnd('\')

# --- Constantes figées (sections 4.2, 8.2, 8.3, 9.5, 12.1) ---------------------------
$OurClsid = '{447372CA-F60F-4FCD-B086-E9778983C8D0}'
$EfxName = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7'
$CompositeEfxName = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},15'
$EfxModesName = '{d3993a3f-99c2-4402-b5ec-a92a0367664b},7'
$ModeDefault = '{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}'
$IidApo = '{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}'
$RenderPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render'
$FxPath = "$RenderPath\$EndpointGuid\FxProperties"
$ClsidPath = "SOFTWARE\Classes\CLSID\$OurClsid"
$ApoRegPath = "SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\$OurClsid"
$OvPath = 'SOFTWARE\OpticalVolume'
$EndpointKeyPath = "$OvPath\Endpoints\$EndpointGuid"
$BackupPath = "$EndpointKeyPath\Backup"
$UninstallPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpticalVolume'
$SimRoot = 'Software\OpticalVolumeSimulation'

$script:Failures = 0
$script:Checks = 0

# --- Affichage -----------------------------------------------------------------------
function Write-Section([string]$Text) { Write-Host ''; Write-Host "== $Text" -ForegroundColor Cyan }

function Assert-True([bool]$Condition, [string]$Label, [string]$Detail = '') {
    $script:Checks++
    if ($Condition) {
        Write-Host "OK    $Label"
    } else {
        $script:Failures++
        if ($Detail) { Write-Host "ECHEC $Label : $Detail" -ForegroundColor Red }
        else { Write-Host "ECHEC $Label" -ForegroundColor Red }
    }
}

function Write-Warn([string]$Text) { Write-Host "AVERT $Text" -ForegroundColor Yellow }

# --- Registre (lecture) --------------------------------------------------------------
function Open-RealKey([string]$Path) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    return $base.OpenSubKey($Path)
}

# Clé de l'arbre simulé correspondant à HKLM\<Path>.
function Open-SimKey([string]$Path) {
    return [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$SimRoot\HKLM\$Path")
}

function Format-Value($Key, [string]$Name) {
    $kind = $Key.GetValueKind($Name)
    $v = $Key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    if ($kind -eq [Microsoft.Win32.RegistryValueKind]::MultiString) { $data = ($v -join '|') }
    elseif ($kind -eq [Microsoft.Win32.RegistryValueKind]::Binary) { $data = [BitConverter]::ToString($v) }
    else { $data = [string]$v }
    return "$kind=$data"
}

# Toutes les valeurs d'une clé : nom -> "Type=données" (hashtable insensible à la casse).
function Get-ValueMap($Key) {
    $map = @{}
    if ($null -ne $Key) {
        foreach ($n in $Key.GetValueNames()) { $map[$n] = Format-Value $Key $n }
    }
    return $map
}

function Compare-ValueMaps($A, $B) {
    $diff = @()
    foreach ($k in $A.Keys) {
        if (-not $B.ContainsKey($k)) { $diff += "$k absente" }
        elseif ($A[$k] -ne $B[$k]) { $diff += "$k : « $($A[$k]) » devenu « $($B[$k]) »" }
    }
    foreach ($k in $B.Keys) { if (-not $A.ContainsKey($k)) { $diff += "$k ajoutée" } }
    return , $diff
}

function Get-SimValue([string]$Path, [string]$Name) {
    $k = Open-SimKey $Path
    if ($null -eq $k) { return $null }
    try { return $k.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $k.Close() }
}

function Get-SimValueKind([string]$Path, [string]$Name) {
    $k = Open-SimKey $Path
    if ($null -eq $k) { return $null }
    try {
        if ($k.GetValueNames() -notcontains $Name) { return $null }
        return $k.GetValueKind($Name)
    } finally { $k.Close() }
}

function Test-SimKey([string]$Path) {
    $k = Open-SimKey $Path
    if ($null -eq $k) { return $false }
    $k.Close()
    return $true
}

function Get-SimFxMap {
    $k = Open-SimKey $FxPath
    try { return Get-ValueMap $k } finally { if ($null -ne $k) { $k.Close() } }
}

function ConvertTo-UInt32($v) {
    if ($null -eq $v) { return $null }
    return [BitConverter]::ToUInt32([BitConverter]::GetBytes([int32]$v), 0)
}

# Cherche notre CLSID dans les noms de clés et les données de l'arbre simulé.
function Find-OurClsid($Key, [string]$Path) {
    $found = @()
    if ($null -eq $Key) { return , $found }
    foreach ($n in $Key.GetValueNames()) {
        $text = Format-Value $Key $n
        if ($text.IndexOf($OurClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $n.IndexOf($OurClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            $found += "$Path\$n"
        }
    }
    foreach ($s in $Key.GetSubKeyNames()) {
        if ($s.IndexOf($OurClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found += "$Path\$s" }
        $sub = $Key.OpenSubKey($s)
        if ($null -ne $sub) {
            $found += Find-OurClsid $sub "$Path\$s"
            $sub.Close()
        }
    }
    return , $found
}

# État réel à surveiller : valeurs de FxProperties et présence de nos clés sous HKLM.
function Get-RealState {
    $fx = Open-RealKey $FxPath
    # Pas d'entrée nommée « Keys » : sur une hashtable, .Keys désigne la propriété intégrée.
    $state = @{ Fx = (Get-ValueMap $fx); Present = @{} }
    if ($null -ne $fx) { $fx.Close() }
    foreach ($p in @($OvPath, $UninstallPath, $ClsidPath, $ApoRegPath)) {
        $k = Open-RealKey $p
        $state.Present[$p] = ($null -ne $k)
        if ($null -ne $k) { $k.Close() }
    }
    return $state
}

# --- Lancement des programmes --------------------------------------------------------
function Join-Arguments([string[]]$Arguments) {
    $parts = foreach ($a in $Arguments) {
        if ($a -match '[\s"]') { '"' + $a.Replace('"', '\"') + '"' } else { $a }
    }
    return ($parts -join ' ')
}

# Lance un exécutable, attend sa fin et renvoie son code de sortie (-1 si délai dépassé).
function Invoke-Program([string]$File, [string[]]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    $psi.Arguments = Join-Arguments $Arguments
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $proc = [System.Diagnostics.Process]::Start($psi)
    if (-not $proc.WaitForExit($TimeoutSeconds * 1000)) {
        # Le processus n'est pas arrêté par ce script ; il faut le fermer à la main.
        Write-Warn "$File ne s'est pas terminé en $TimeoutSeconds s (PID $($proc.Id)) ; fermez-le à la main."
        return -1
    }
    return $proc.ExitCode
}

function Invoke-Ov([string[]]$Arguments) {
    $all = @('/simulate', $WorkDir) + $Arguments
    Write-Host ("  > OpticalVolume.exe " + (Join-Arguments $all)) -ForegroundColor DarkGray
    return Invoke-Program $ExePath $all
}

function Test-ClsidEqual($Value, [string]$Clsid) {
    return ($null -ne $Value) -and ([string]$Value).Trim().Equals($Clsid, [StringComparison]::OrdinalIgnoreCase)
}

# =====================================================================================
Write-Host "Test de l'installation en simulation (DESIGN 13.3)"
Write-Host "  Exe            : $ExePath"
Write-Host "  Secours        : $RescueScript"
Write-Host "  Sortie         : $EndpointGuid"
Write-Host "  Dossier simulé : $WorkDir"
Write-Host "  Arbre simulé   : HKCU:\$SimRoot"

if (-not (Test-Path $ExePath)) { Write-Host "OpticalVolume.exe introuvable : $ExePath" -ForegroundColor Red; exit 1 }
$realFx = Open-RealKey $FxPath
if ($null -eq $realFx) { Write-Host "Sortie introuvable : HKLM\$FxPath" -ForegroundColor Red; exit 1 }
$realEfx = $realFx.GetValue($EfxName)
$realEfxKind = $null
if ($null -ne $realEfx) { $realEfxKind = $realFx.GetValueKind($EfxName) }
$realModes = $realFx.GetValue($EfxModesName)
$realHasComposite = $realFx.GetValueNames() -contains $CompositeEfxName
$realFx.Close()

if ($realHasComposite) {
    Write-Host "La sortie porte une clé composite EFX (,15) : l'installation serait refusée (code 3). Scénario non applicable." -ForegroundColor Red
    exit 1
}
if (Test-ClsidEqual $realEfx $OurClsid) {
    Write-Host "OpticalVolume est réellement installé sur cette sortie : le scénario suppose le contraire." -ForegroundColor Red
    exit 1
}
$foreign = $null
if ($null -ne $realEfx -and ([string]$realEfx).Trim() -ne '') { $foreign = ([string]$realEfx).Trim() }
if ($foreign) { Write-Host "  Effet EFX réel : $foreign (emplacement occupé)" }
else { Write-Warn "emplacement EFX réel libre : le code 2 de l'étape 1 n'est pas attendu, scénario adapté." }

$realBefore = Get-RealState

# Départ propre : arbre simulé et dossier neufs.
if ([Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) {
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($SimRoot)
}
if (Test-Path $WorkDir) { Remove-Item -Recurse -Force $WorkDir }
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
$ProgramFilesDir = Join-Path $WorkDir 'ProgramFiles\OpticalVolume'
$ProgramDataDir = Join-Path $WorkDir 'ProgramData\OpticalVolume'

try {
    # ---------------------------------------------------------------------------------
    Write-Section '1. /install sans /replace'
    $code = Invoke-Ov @('/install', $EndpointGuid)
    if ($foreign) {
        Assert-True ($code -eq 2) 'code de sortie 2 (emplacement EFX occupé)' "obtenu $code"
        Assert-True (-not (Test-ClsidEqual (Get-SimValue $FxPath $EfxName) $OurClsid)) ',7 non modifié dans l''arbre simulé'
    } else {
        Assert-True ($code -eq 0) 'code de sortie 0 (emplacement libre)' "obtenu $code"
    }

    # ---------------------------------------------------------------------------------
    Write-Section '2. /install /replace'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'code de sortie 0' "obtenu $code"

    $v = Get-SimValue $FxPath $EfxName
    Assert-True (Test-ClsidEqual $v $OurClsid) ',7 = CLSID OpticalVolume' "obtenu « $v »"
    Assert-True ((Get-SimValueKind $FxPath $EfxName) -eq [Microsoft.Win32.RegistryValueKind]::String) ',7 de type REG_SZ'
    $modes = Get-SimValue $FxPath $EfxModesName
    $modesOk = ($null -ne $modes) -and ((Get-SimValueKind $FxPath $EfxModesName) -eq [Microsoft.Win32.RegistryValueKind]::MultiString) -and
               (@($modes).Count -eq 1) -and (Test-ClsidEqual @($modes)[0] $ModeDefault)
    Assert-True $modesOk '{d3993a3f…},7 = REG_MULTI_SZ [DEFAULT]' "obtenu « $(@($modes) -join '|') »"

    # Sauvegarde (8.3)
    Assert-True (Test-SimKey $BackupPath) "clé Endpoints\$EndpointGuid\Backup présente"
    $absent = @(Get-SimValue $BackupPath 'AbsentValues')
    if ($foreign) {
        $b = Get-SimValue $BackupPath $EfxName
        Assert-True (Test-ClsidEqual $b $foreign) "Backup\$EfxName = $foreign" "obtenu « $b »"
        Assert-True ((Get-SimValueKind $BackupPath $EfxName) -eq $realEfxKind) 'Backup : type d''origine conservé'
    } else {
        Assert-True ($absent -contains $EfxName) "AbsentValues contient $EfxName" "obtenu « $($absent -join '|') »"
    }
    if ($null -ne $realModes) {
        $bm = Get-SimValue $BackupPath $EfxModesName
        Assert-True ((@($bm) -join '|') -eq (@($realModes) -join '|')) "Backup\$EfxModesName = valeur d'origine" "obtenu « $(@($bm) -join '|') »"
    } else {
        Assert-True ($absent -contains $EfxModesName) "AbsentValues contient $EfxModesName"
    }

    # Clé Endpoints\{guid} (8.3)
    Assert-True ((Get-SimValue $EndpointKeyPath 'FormatVersion') -eq 1) 'Endpoints : FormatVersion = 1'
    Assert-True ((Get-SimValue $EndpointKeyPath 'Slot') -eq 'EFX') 'Endpoints : Slot = EFX'
    $replaced = Get-SimValue $EndpointKeyPath 'ReplacedClsid'
    if ($foreign) { Assert-True (Test-ClsidEqual $replaced $foreign) "Endpoints : ReplacedClsid = $foreign" "obtenu « $replaced »" }
    else { Assert-True ($replaced -eq '') 'Endpoints : ReplacedClsid vide' "obtenu « $replaced »" }
    $stamp = Get-SimValue $EndpointKeyPath 'InstalledUtc'
    Assert-True ([string]$stamp -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$') 'Endpoints : InstalledUtc au format aaaa-mm-jjThh:mm:ssZ' "obtenu « $stamp »"
    $regFile = Get-SimValue $EndpointKeyPath 'RegExportFile'
    Assert-True (($null -ne $regFile) -and (Test-Path -LiteralPath $regFile)) 'Endpoints : RegExportFile désigne un fichier existant' "obtenu « $regFile »"

    # Export .reg (8.3) : produit par reg.exe export, UTF-16
    $regs = @(Get-ChildItem -Path (Join-Path $ProgramDataDir 'Sauvegardes') -Filter '*.reg' -File -ErrorAction SilentlyContinue)
    Assert-True ($regs.Count -ge 1) "export .reg présent dans ProgramData\OpticalVolume\Sauvegardes"
    if ($regs.Count -ge 1) {
        $head = [IO.File]::ReadAllText($regs[0].FullName)
        Assert-True ($head.StartsWith('Windows Registry Editor Version 5.00')) 'export .reg au format « Windows Registry Editor Version 5.00 »'
    }

    # Clés COM et APO (8.2)
    Assert-True ((Get-SimValue $ClsidPath '') -eq 'OpticalVolume APO') 'CLSID : (défaut) = « OpticalVolume APO »'
    $inproc = [string](Get-SimValue "$ClsidPath\InprocServer32" '')
    Assert-True ($inproc -match '\\OpticalVolumeApo\.dll$') 'InprocServer32 : (défaut) = chemin de OpticalVolumeApo.dll' "obtenu « $inproc »"
    Assert-True ((Get-SimValue "$ClsidPath\InprocServer32" 'ThreadingModel') -eq 'Both') 'InprocServer32 : ThreadingModel = Both'
    $expectedApo = [ordered]@{
        FriendlyName = 'OpticalVolume'; Copyright = 'OpticalVolume'; MajorVersion = 1; MinorVersion = 0; Flags = 0xF
        MinInputConnections = 1; MaxInputConnections = 1; MinOutputConnections = 1; MaxOutputConnections = 1
        MaxInstances = [uint32]4294967295; NumAPOInterfaces = 1; APOInterface0 = $IidApo
    }
    foreach ($name in $expectedApo.Keys) {
        $got = Get-SimValue $ApoRegPath $name
        $want = $expectedApo[$name]
        if ($want -is [string]) { $ok = ($null -ne $got) -and ([string]$got).Equals($want, [StringComparison]::OrdinalIgnoreCase) }
        else {
            $ok = ((Get-SimValueKind $ApoRegPath $name) -eq [Microsoft.Win32.RegistryValueKind]::DWord) -and
                  ((ConvertTo-UInt32 $got) -eq [uint32]$want)
        }
        Assert-True $ok "AudioProcessingObjects : $name = $want" "obtenu « $got »"
    }

    # Clé OpticalVolume (8.3)
    Assert-True ((Get-SimValue $OvPath 'Version') -eq '1.0.0') 'SOFTWARE\OpticalVolume : Version = 1.0.0'
    Assert-True ($null -ne (Get-SimValue $OvPath 'InstallDir')) 'SOFTWARE\OpticalVolume : InstallDir présent'

    # Fichiers extraits (8.1, 9.5)
    $dllFile = Join-Path $ProgramFilesDir 'OpticalVolumeApo.dll'
    Assert-True ((Test-Path $dllFile) -and ((Get-Item $dllFile).Length -gt 0)) 'fichier ProgramFiles\OpticalVolume\OpticalVolumeApo.dll (non vide)'
    Assert-True (Test-Path (Join-Path $ProgramFilesDir 'OpticalVolume.exe')) 'fichier ProgramFiles\OpticalVolume\OpticalVolume.exe'
    Assert-True (Test-Path (Join-Path $ProgramFilesDir 'Secours\Retirer-OpticalVolume.ps1')) 'fichier Secours\Retirer-OpticalVolume.ps1'
    Assert-True (Test-Path (Join-Path $ProgramFilesDir 'Secours\Retirer-OpticalVolume.cmd')) 'fichier Secours\Retirer-OpticalVolume.cmd'

    $backupBefore = $null
    $bk = Open-SimKey $BackupPath
    if ($null -ne $bk) { $backupBefore = Get-ValueMap $bk; $bk.Close() }

    # ---------------------------------------------------------------------------------
    Write-Section '3. Deuxième /install /replace'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'code de sortie 0' "obtenu $code"
    Assert-True (Test-ClsidEqual (Get-SimValue $FxPath $EfxName) $OurClsid) ',7 = CLSID OpticalVolume'
    $bk = Open-SimKey $BackupPath
    $backupAfter = Get-ValueMap $bk
    if ($null -ne $bk) { $bk.Close() }
    if ($null -ne $backupBefore) {
        $diff = Compare-ValueMaps $backupBefore $backupAfter
        Assert-True ($diff.Count -eq 0) 'Backup inchangée' ($diff -join ' ; ')
    }

    # ---------------------------------------------------------------------------------
    Write-Section '4. /remove'
    $code = Invoke-Ov @('/remove', $EndpointGuid)
    Assert-True ($code -eq 0) 'code de sortie 0' "obtenu $code"
    $v = Get-SimValue $FxPath $EfxName
    if ($foreign) { Assert-True (Test-ClsidEqual $v $foreign) ",7 = $foreign restauré" "obtenu « $v »" }
    else { Assert-True ($null -eq $v) ',7 supprimé (absent à l''origine)' "obtenu « $v »" }
    Assert-True (-not (Test-SimKey $EndpointKeyPath)) "clé Endpoints\$EndpointGuid supprimée"
    $diff = Compare-ValueMaps $realBefore.Fx (Get-SimFxMap)
    Assert-True ($diff.Count -eq 0) 'FxProperties simulé identique aux valeurs réelles d''origine' ($diff -join ' ; ')

    # ---------------------------------------------------------------------------------
    # Ces cas ne modifient que l'arbre simulé sous HKCU.
    Write-Section '4b. Effet d''origine plus enregistré, sauvegarde périmée'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'réinstallation : code de sortie 0' "obtenu $code"
    $ghost = '{' + [guid]::NewGuid().ToString().ToUpperInvariant() + '}'
    $bk = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$SimRoot\HKLM\$BackupPath", $true)
    if ($null -ne $bk) {
        $bk.SetValue($EfxName, $ghost, [Microsoft.Win32.RegistryValueKind]::String)
        $bk.SetValue('AbsentValues', [string[]]@(), [Microsoft.Win32.RegistryValueKind]::MultiString)
        $bk.Close()
    }
    $code = Invoke-Ov @('/remove', $EndpointGuid)
    Assert-True ($code -eq 0) '/remove avec CLSID d''origine non enregistré : code 0' "obtenu $code"
    $v = Get-SimValue $FxPath $EfxName
    Assert-True ($null -eq $v) ',7 supprimé au lieu de pointer vers un CLSID non enregistré' "obtenu « $v »"

    # Sauvegarde périmée : notre clé Endpoints existe mais ,7 n'est plus à nous (mise à jour de pilote).
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'réinstallation : code de sortie 0' "obtenu $code"
    $fxw = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$SimRoot\HKLM\$FxPath", $true)
    if ($null -ne $fxw) { $fxw.DeleteValue($EfxName, $false); $fxw.Close() }
    $code = Invoke-Ov @('/install', $EndpointGuid)
    Assert-True ($code -eq 0) 'installation sur ,7 libre avec ancienne clé Endpoints : code 0' "obtenu $code"
    $absent = @(Get-SimValue $BackupPath 'AbsentValues')
    Assert-True ($absent -contains $EfxName) 'Backup refaite depuis l''état actuel (,7 absente)' "obtenu « $($absent -join '|') »"
    Assert-True ((Get-SimValue $EndpointKeyPath 'ReplacedClsid') -eq '') 'Endpoints : ReplacedClsid vide après réfection'
    $code = Invoke-Ov @('/remove', $EndpointGuid)
    Assert-True ($code -eq 0) '/remove : code 0' "obtenu $code"
    Assert-True ($null -eq (Get-SimValue $FxPath $EfxName)) ',7 supprimé (absent avant la réinstallation)'
    # Retour aux vraies valeurs pour la suite : la clé simulée sera recopiée depuis la vraie.
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree("$SimRoot\HKLM\$RenderPath\$EndpointGuid", $false)

    # ---------------------------------------------------------------------------------
    Write-Section '4c. Dossier de simulation refusé'
    $driveRoot = [IO.Path]::GetPathRoot($WorkDir)
    Write-Host ("  > OpticalVolume.exe /simulate $driveRoot /restart-audio") -ForegroundColor DarkGray
    $code = Invoke-Program $ExePath @('/simulate', $driveRoot, '/restart-audio')
    Assert-True ($code -eq 9) "racine de lecteur $driveRoot : code 9" "obtenu $code"

    # ---------------------------------------------------------------------------------
    Write-Section '5. GUID inexistant ou mal formé'
    $unknown = '{' + [guid]::NewGuid().ToString() + '}'
    $code = Invoke-Ov @('/install', $unknown)
    Assert-True ($code -eq 4) "GUID inexistant $unknown : code 4" "obtenu $code"
    $code = Invoke-Ov @('/install', '{1234}')
    Assert-True ($code -eq 4) 'GUID mal formé {1234} : code 4' "obtenu $code"
    $code = Invoke-Ov @('/install', $EndpointGuid.Trim('{', '}'))
    Assert-True ($code -eq 4) 'GUID sans accolades : code 4' "obtenu $code"

    # ---------------------------------------------------------------------------------
    Write-Section '6. /uninstall'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'réinstallation : code de sortie 0' "obtenu $code"
    $code = Invoke-Ov @('/uninstall', '/quiet')
    Assert-True ($code -eq 0) '/uninstall /quiet : code de sortie 0' "obtenu $code"
    $simKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)
    $traces = Find-OurClsid $simKey "HKCU:\$SimRoot"
    if ($null -ne $simKey) { $simKey.Close() }
    Assert-True ($traces.Count -eq 0) 'plus aucune trace du CLSID dans l''arbre simulé' ($traces -join ' ; ')
    $v = Get-SimValue $FxPath $EfxName
    if ($foreign) { Assert-True (Test-ClsidEqual $v $foreign) ",7 = $foreign restauré" "obtenu « $v »" }
    Assert-True (-not (Test-SimKey $OvPath)) 'clé SOFTWARE\OpticalVolume supprimée'
    if (Test-Path $dllFile) { Write-Warn "OpticalVolumeApo.dll encore présent dans $ProgramFilesDir après /uninstall (8.5, étape 4)" }

    # ---------------------------------------------------------------------------------
    Write-Section '7. Script de secours -Simulation'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'réinstallation : code de sortie 0' "obtenu $code"
    if (-not (Test-Path $RescueScript)) {
        Assert-True $false 'script de secours présent' $RescueScript
    } else {
        $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        Write-Host "  > Retirer-OpticalVolume.ps1 -Simulation" -ForegroundColor DarkGray
        $code = Invoke-Program $ps @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $RescueScript, '-Simulation')
        if ($code -ne 0) { Write-Warn "le script de secours a rendu le code $code" }
        Assert-True ($code -ne -1) 'script de secours terminé'
        $v = Get-SimValue $FxPath $EfxName
        if ($foreign) { Assert-True (Test-ClsidEqual $v $foreign) ",7 = $foreign restauré" "obtenu « $v »" }
        else { Assert-True ($null -eq $v) ',7 supprimé' "obtenu « $v »" }
        Assert-True (-not (Test-SimKey $EndpointKeyPath)) "clé Endpoints\$EndpointGuid supprimée"
        Assert-True (-not (Test-SimKey $ClsidPath)) 'clé CLSID supprimée (8.7, étape 3)'
        Assert-True (-not (Test-SimKey $ApoRegPath)) 'clé AudioProcessingObjects supprimée (8.7, étape 3)'
        Assert-True (-not (Test-SimKey $OvPath)) 'clé SOFTWARE\OpticalVolume supprimée (8.7, étape 3)'
    }
} finally {
    # ---------------------------------------------------------------------------------
    Write-Section '8. Nettoyage et état réel'
    if ($Keep) {
        Write-Host "  Arbre simulé et dossier conservés (-Keep)."
    } else {
        if ([Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) {
            [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($SimRoot)
        }
        if (Test-Path $WorkDir) { Remove-Item -Recurse -Force $WorkDir -ErrorAction SilentlyContinue }
        Assert-True (-not [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) "HKCU:\$SimRoot supprimée"
    }
    $realAfter = Get-RealState
    $diff = Compare-ValueMaps $realBefore.Fx $realAfter.Fx
    Assert-True ($diff.Count -eq 0) 'FxProperties réel inchangé' ($diff -join ' ; ')
    foreach ($p in @($realBefore.Present.Keys)) {
        Assert-True ($realBefore.Present[$p] -eq $realAfter.Present[$p]) "HKLM\$p : présence inchangée ($($realBefore.Present[$p]))"
    }
}

Write-Host ''
$color = 'Green'
if ($script:Failures -gt 0) { $color = 'Red' }
Write-Host ("Résultat : {0} vérification(s), {1} échec(s)" -f $script:Checks, $script:Failures) -ForegroundColor $color
exit $script:Failures
