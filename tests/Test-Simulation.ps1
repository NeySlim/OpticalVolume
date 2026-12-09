<#
.SYNOPSIS
    Teste le moteur d'installation d'OpticalVolume sans droits administrateur (mode simulation).

.DESCRIPTION
    Scénarios de docs/DESIGN.md § 13.3 (v1, conservés) et de docs/DESIGN-V2.md § 8.1, 11.1,
    11.2 et 11.3. OpticalVolumeMoteur.exe est lancé avec « /simulate <dossier> » : toutes ses
    écritures registre vont sous HKCU:\Software\OpticalVolumeSimulation\HKLM\..., ses fichiers
    sous <dossier>, la tâche planifiée est un fichier XML de ce dossier, les ACL des fichiers
    SDDL de <dossier>\ACL. Les vraies valeurs ne sont que lues.

    § 11.3 : le test tourne même quand OpticalVolume est réellement installé. Le moteur copie
    l'état réel dans l'arbre simulé en l'assainissant (notre CLSID retiré de ,7 et remplacé par
    l'état de la vraie sauvegarde) ; clé produit et clés COM simulées partent vides.

    Contrôle final : l'état réel est inchangé (FxProperties de toutes les sorties, clés
    OpticalVolume et COM sous HKLM, entrées Désinstaller, tâche planifiée, fichiers de
    Program Files\OpticalVolume et de ProgramData\OpticalVolume hors Etat).

    Code de sortie : nombre de vérifications en échec (0 = tout bon).

.PARAMETER ExePath
    Chemin de OpticalVolumeMoteur.exe (défaut : le plus récent de build\x64\Release\ et build\moteur\).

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
    .\tests\Test-Simulation.ps1 -ExePath build\moteur\OpticalVolumeMoteur.exe -Keep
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
if (-not $ExePath) {
    $candidates = @(@('build\x64\Release\OpticalVolumeMoteur.exe', 'build\moteur\OpticalVolumeMoteur.exe') |
        ForEach-Object { Join-Path $RepoRoot $_ } | Where-Object { Test-Path $_ } |
        Sort-Object { (Get-Item $_).LastWriteTimeUtc } -Descending)
    if ($candidates.Count -gt 0) { $ExePath = $candidates[0] } else { $ExePath = Join-Path $RepoRoot 'build\moteur\OpticalVolumeMoteur.exe' }
}
if (-not $RescueScript) { $RescueScript = Join-Path $RepoRoot 'secours\Retirer-OpticalVolume.ps1' }
$ExePath = [IO.Path]::GetFullPath($ExePath)
$RescueScript = [IO.Path]::GetFullPath($RescueScript)
$EndpointGuid = $EndpointGuid.ToLowerInvariant()
if (-not $WorkDir) {
    $WorkDir = Join-Path ([IO.Path]::GetTempPath()) ('OpticalVolume-Simulation-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$WorkDir = [IO.Path]::GetFullPath($WorkDir).TrimEnd('\')
$ExpectedVersion = '2.0.0'
$versionFile = Join-Path $RepoRoot 'version.txt'
if (Test-Path $versionFile) { $ExpectedVersion = (Get-Content $versionFile -Raw).Trim() }

# --- Constantes figées (DESIGN.md 4.2, 8.2, 8.3, 9.5, 12.1 ; DESIGN-V2 § 3.3, 11) ------------
$OurClsid = '{447372CA-F60F-4FCD-B086-E9778983C8D0}'
$FxPrefix = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},'
$EfxName = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7'
$CompositeEfxName = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},15'
$EfxModesName = '{d3993a3f-99c2-4402-b5ec-a92a0367664b},7'
$ManagedValues = @($EfxName, $EfxModesName)
$ModeDefault = '{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}'
$IidApo = '{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}'
$PropName = '{a45c254e-df1c-4efd-8020-67d146a850e0},2'
$PropDesc = '{b3f8fa53-0004-438e-9003-51a46e139bfc},6'
$PropHwid = '{b3f8fa53-0004-438e-9003-51a46e139bfc},2'
$RenderPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render'
$FxPath = "$RenderPath\$EndpointGuid\FxProperties"
$ClsidPath = "SOFTWARE\Classes\CLSID\$OurClsid"
$ApoRegPath = "SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\$OurClsid"
$OvPath = 'SOFTWARE\OpticalVolume'
$PendingPath = "$OvPath\Pending"
$EndpointKeyPath = "$OvPath\Endpoints\$EndpointGuid"
$BackupPath = "$EndpointKeyPath\Backup"
$UninstallPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpticalVolume'
$InnoUninstallPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{683A153D-C844-4D66-BA82-0B39E1922CEE}_is1'
$SimRoot = 'Software\OpticalVolumeSimulation'
$SimMutexName = 'Local\OpticalVolume.Moteur.Simulation'
$SessionsEnv = 'OPTICALVOLUME_SIM_SESSIONS'
$SidUsers = 'S-1-5-32-545'

$script:Failures = 0
$script:Checks = 0

# --- Affichage -----------------------------------------------------------------------------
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

# --- Registre (lecture) --------------------------------------------------------------------
function Open-RealKey([string]$Path) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    return $base.OpenSubKey($Path)
}

# Clé de l'arbre simulé correspondant à HKLM\<Path>.
function Open-SimKey([string]$Path, [bool]$Writable = $false) {
    return [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$SimRoot\HKLM\$Path", $Writable)
}

function New-SimKey([string]$Path) {
    return [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("$SimRoot\HKLM\$Path")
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

# Arborescence complète : "sous-clé|valeur" -> "Type=données", plus "sous-clé|" pour chaque clé.
function Get-TreeMap($Key, [string]$Prefix = '') {
    $map = @{}
    if ($null -eq $Key) { return $map }
    $map["$Prefix|"] = 'clé'
    foreach ($n in $Key.GetValueNames()) { $map["$Prefix|$n"] = Format-Value $Key $n }
    foreach ($s in $Key.GetSubKeyNames()) {
        $sub = $Key.OpenSubKey($s)
        if ($null -ne $sub) {
            $child = Get-TreeMap $sub "$Prefix\$s"
            foreach ($k in $child.Keys) { $map[$k] = $child[$k] }
            $sub.Close()
        }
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

function Get-SimValueNames([string]$Path) {
    $k = Open-SimKey $Path
    if ($null -eq $k) { return @() }
    try { return @($k.GetValueNames()) } finally { $k.Close() }
}

function Get-SimFxMap([string]$Guid = $EndpointGuid) {
    $k = Open-SimKey "$RenderPath\$Guid\FxProperties"
    try { return Get-ValueMap $k } finally { if ($null -ne $k) { $k.Close() } }
}

function Set-SimValue([string]$Path, [string]$Name, $Value, $Kind) {
    $k = New-SimKey $Path
    try { $k.SetValue($Name, $Value, $Kind) } finally { $k.Close() }
}

function Remove-SimValue([string]$Path, [string]$Name) {
    $k = Open-SimKey $Path $true
    if ($null -ne $k) { try { $k.DeleteValue($Name, $false) } finally { $k.Close() } }
}

function Remove-SimTree {
    if ([Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) {
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($SimRoot)
    }
}

function ConvertTo-UInt32($v) {
    if ($null -eq $v) { return $null }
    return [BitConverter]::ToUInt32([BitConverter]::GetBytes([int32]$v), 0)
}

function Test-ContainsOurs($Data) {
    if ($Data -is [string]) { return $Data.IndexOf($OurClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0 }
    if ($Data -is [string[]]) { foreach ($e in $Data) { if ($e.Trim() -ieq $OurClsid) { return $true } } }
    return $false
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

# § 11.3, calcul indépendant de celui du moteur : FxProperties réel « assaini » (valeurs gérées
# reprises de la vraie sauvegarde si ,7 contient notre CLSID ; CLSID retiré des autres valeurs).
function Get-SanitizedRealFx([string]$Guid) {
    $fx = Open-RealKey "$RenderPath\$Guid\FxProperties"
    if ($null -eq $fx) { return @{} }
    $map = Get-ValueMap $fx
    $efx = $fx.GetValue($EfxName, $null, 'DoNotExpandEnvironmentNames')
    $oursInEfx = $false
    if ($efx -is [string]) { $oursInEfx = $efx.Trim() -ieq $OurClsid }
    elseif ($efx -is [string[]] -and $efx.Count -gt 0) { $oursInEfx = $efx[0].Trim() -ieq $OurClsid }
    if ($oursInEfx) {
        $backup = Open-RealKey "$OvPath\Endpoints\$Guid\Backup"
        if ($null -eq $backup) { $map.Remove($EfxName) }
        else {
            $absent = @($backup.GetValue('AbsentValues'))
            foreach ($v in $ManagedValues) {
                if ($absent -contains $v) { $map.Remove($v) }
                elseif ($backup.GetValueNames() -contains $v) { $map[$v] = Format-Value $backup $v }
                elseif ($v -eq $EfxName) { $map.Remove($v) }
            }
            $backup.Close()
        }
    }
    foreach ($n in @($fx.GetValueNames())) {
        if (-not $n.StartsWith($FxPrefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        if ($n -ieq $EfxName -and $oursInEfx) { continue }
        $data = $fx.GetValue($n, $null, 'DoNotExpandEnvironmentNames')
        if (-not (Test-ContainsOurs $data)) { continue }
        if ($data -is [string[]]) {
            $kept = @($data | Where-Object { $_.Trim() -ine $OurClsid })
            if ($kept.Count -eq 0) { $map.Remove($n) } else { $map[$n] = 'MultiString=' + ($kept -join '|') }
        } else { $map.Remove($n) }
    }
    $fx.Close()
    return $map
}

# --- État réel surveillé -------------------------------------------------------------------
function Get-FileMap([string]$Folder, [string[]]$ExcludeTop) {
    $map = @{}
    if (-not (Test-Path -LiteralPath $Folder)) { return $map }
    foreach ($f in @(Get-ChildItem -LiteralPath $Folder -Recurse -Force -ErrorAction SilentlyContinue)) {
        $rel = $f.FullName.Substring($Folder.Length).TrimStart('\')
        $top = $rel.Split('\')[0]
        if ($ExcludeTop -contains $top) { continue }
        if ($f.PSIsContainer) { $map[$rel] = 'dossier' }
        else { $map[$rel] = '{0} {1:o}' -f $f.Length, $f.LastWriteTimeUtc }
    }
    return $map
}

function Get-RealState {
    $state = @{ Fx = @{}; Tree = @{}; Present = @{}; Task = ''; Files = @{} }
    $render = Open-RealKey $RenderPath
    foreach ($g in @($render.GetSubKeyNames())) {
        $fx = $render.OpenSubKey("$g\FxProperties")
        if ($null -ne $fx) {
            $m = Get-ValueMap $fx
            foreach ($k in $m.Keys) { $state.Fx["$g|$k"] = $m[$k] }
            $fx.Close()
        }
    }
    $render.Close()
    foreach ($p in @($OvPath, $ClsidPath, $ApoRegPath)) {
        $k = Open-RealKey $p
        $m = Get-TreeMap $k $p
        foreach ($x in $m.Keys) { $state.Tree[$x] = $m[$x] }
        if ($null -ne $k) { $k.Close() }
    }
    foreach ($p in @($UninstallPath, $InnoUninstallPath)) {
        $k = Open-RealKey $p
        $state.Present[$p] = ($null -ne $k)
        if ($null -ne $k) { $k.Close() }
    }
    $tasks = @(Get-ScheduledTask -TaskPath '\OpticalVolume\' -ErrorAction SilentlyContinue)
    $state.Task = (@($tasks | ForEach-Object { $_.TaskName }) -join ',')
    $pf = Join-Path $env:ProgramFiles 'OpticalVolume'
    $pd = Join-Path $env:ProgramData 'OpticalVolume'
    foreach ($e in (Get-FileMap $pf @()).GetEnumerator()) { $state.Files["PF\$($e.Key)"] = $e.Value }
    foreach ($e in (Get-FileMap $pd @('Etat')).GetEnumerator()) { $state.Files["PD\$($e.Key)"] = $e.Value }
    return $state
}

# --- Lancement des programmes --------------------------------------------------------------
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
    Write-Host ("  > OpticalVolumeMoteur.exe " + (Join-Arguments $all)) -ForegroundColor DarkGray
    return Invoke-Program $ExePath $all
}

# Lance le moteur avec /result-id et renvoie le code, le texte brut et l'objet JSON.
function Invoke-OvR([string[]]$Arguments) {
    $id = [guid]::NewGuid().ToString('N')
    $code = Invoke-Ov (@('/result-id', $id) + $Arguments)
    $file = Join-Path $ProgramDataDir "Journal\resultat-$id.json"
    $res = @{ Code = $code; Raw = $null; Json = $null; Bytes = $null; File = $file }
    if (Test-Path -LiteralPath $file) {
        $res.Bytes = [IO.File]::ReadAllBytes($file)
        $res.Raw = (New-Object Text.UTF8Encoding($false)).GetString($res.Bytes)
        try { $res.Json = $res.Raw | ConvertFrom-Json } catch { $res.Json = $null }
        Remove-Item -LiteralPath $file -Force
    }
    return $res
}

function Get-Outcome($Res, [string]$Guid) {
    if ($null -eq $Res.Json) { return $null }
    foreach ($e in @($Res.Json.endpoints)) { if ($e.id -eq $Guid.ToLowerInvariant()) { return $e.outcome } }
    return $null
}

function Test-ClsidEqual($Value, [string]$Clsid) {
    return ($null -ne $Value) -and ([string]$Value).Trim().Equals($Clsid, [StringComparison]::OrdinalIgnoreCase)
}

function Test-PendingValue($Value, [string]$Action) {
    return ([string]$Value) -match ('^' + $Action + ';\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$')
}

function Get-JournalText {
    $f = Join-Path $ProgramDataDir 'Journal\opticalvolume.log'
    if (-not (Test-Path $f)) { return '' }
    return [IO.File]::ReadAllText($f, [Text.Encoding]::UTF8)
}

function Get-Sddl([string]$Name) {
    $f = Join-Path $WorkDir "ACL\$Name.sddl"
    if (-not (Test-Path -LiteralPath $f)) { return $null }
    return ([IO.File]::ReadAllText($f)).Trim()
}

# Valide le XML de tâche par l'API du planificateur (ITaskDefinition.XmlText), sans rien
# enregistrer. Renvoie la définition, ou le message d'erreur.
function Test-TaskXml([string]$File) {
    $xml = [IO.File]::ReadAllText($File)
    $svc = New-Object -ComObject Schedule.Service
    $svc.Connect()
    $def = $svc.NewTask(0)
    try { $def.XmlText = $xml; return $def } catch { return $_.Exception.Message }
}

# Prépare un dossier de simulation neuf : arbre simulé vide, dossier d'installation simulé avec
# un module Module\<version>-<sha8>\OpticalVolumeApo.dll et le dossier Secours.
function Initialize-Simulation {
    Remove-SimTree
    if (Test-Path $WorkDir) { Remove-Item -Recurse -Force $WorkDir }
    New-Item -ItemType Directory -Force -Path $InstallDir, (Join-Path $InstallDir 'Secours') | Out-Null
    $bytes = New-Object byte[] 4096
    (New-Object Random 42).NextBytes($bytes)
    $sha = [Security.Cryptography.SHA256]::Create()
    $sha8 = ([BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').Substring(0, 8).ToLowerInvariant()
    $dir = Join-Path $InstallDir "Module\$ExpectedVersion-$sha8"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $script:ModuleDll = Join-Path $dir 'OpticalVolumeApo.dll'
    [IO.File]::WriteAllBytes($script:ModuleDll, $bytes)
    Copy-Item -LiteralPath $RescueScript -Destination (Join-Path $InstallDir 'Secours\Retirer-OpticalVolume.ps1')
    $cmd = Join-Path (Split-Path $RescueScript) 'Retirer-OpticalVolume.cmd'
    if (Test-Path $cmd) { Copy-Item -LiteralPath $cmd -Destination (Join-Path $InstallDir 'Secours\Retirer-OpticalVolume.cmd') }
}

# Sortie fictive de l'arbre simulé (n'existe pas dans le vrai registre).
function New-FakeEndpoint([string]$Guid, [string]$Name, [string]$HardwareId, [int]$State, [hashtable]$Fx) {
    Set-SimValue "$RenderPath\$Guid" 'DeviceState' $State ([Microsoft.Win32.RegistryValueKind]::DWord)
    Set-SimValue "$RenderPath\$Guid\Properties" $PropName $Name ([Microsoft.Win32.RegistryValueKind]::String)
    Set-SimValue "$RenderPath\$Guid\Properties" $PropDesc 'USB AUDIO TEST' ([Microsoft.Win32.RegistryValueKind]::String)
    Set-SimValue "$RenderPath\$Guid\Properties" $PropHwid $HardwareId ([Microsoft.Win32.RegistryValueKind]::String)
    $k = New-SimKey "$RenderPath\$Guid\FxProperties"
    try {
        $k.SetValue('{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5', '{C9453E73-8C5C-4463-9984-AF8BAB2F5447}', [Microsoft.Win32.RegistryValueKind]::String)
        foreach ($n in $Fx.Keys) { $k.SetValue($n, $Fx[$n], [Microsoft.Win32.RegistryValueKind]::String) }
    } finally { $k.Close() }
}

# =====================================================================================
Write-Host "Test du moteur en simulation (DESIGN 13.3, DESIGN-V2 § 8.1, 11.2, 11.3)"
Write-Host "  Moteur         : $ExePath"
Write-Host "  Secours        : $RescueScript"
Write-Host "  Sortie         : $EndpointGuid"
Write-Host "  Dossier simulé : $WorkDir"
Write-Host "  Arbre simulé   : HKCU:\$SimRoot"
Write-Host "  Version        : $ExpectedVersion"

if (-not (Test-Path $ExePath)) { Write-Host "OpticalVolumeMoteur.exe introuvable : $ExePath" -ForegroundColor Red; exit 1 }
$realFx = Open-RealKey $FxPath
if ($null -eq $realFx) { Write-Host "Sortie introuvable : HKLM\$FxPath" -ForegroundColor Red; exit 1 }
$realHasComposite = $realFx.GetValueNames() -contains $CompositeEfxName
$realInstalled = Test-ClsidEqual $realFx.GetValue($EfxName) $OurClsid
$realFx.Close()
if ($realHasComposite) {
    Write-Host "La sortie porte une clé composite EFX (,15) : l'installation serait refusée (code 3). Scénario non applicable." -ForegroundColor Red
    exit 1
}
if ($realInstalled) { Write-Host "  OpticalVolume est réellement installé sur cette sortie : copie simulée assainie (§ 11.3)." }

# État « d'origine » attendu dans l'arbre simulé (assaini), et effet tiers éventuel en ,7.
$SanitizedFx = Get-SanitizedRealFx $EndpointGuid
$foreign = $null
if ($SanitizedFx.ContainsKey($EfxName)) {
    $foreign = ($SanitizedFx[$EfxName] -replace '^[A-Za-z]+=', '').Split('|')[0].Trim()
    if ($foreign -eq '') { $foreign = $null }
}
$realEfxKind = $null
if ($foreign) { $realEfxKind = [Microsoft.Win32.RegistryValueKind]($SanitizedFx[$EfxName].Split('=')[0]) }
$realModes = $null
if ($SanitizedFx.ContainsKey($EfxModesName)) { $realModes = ($SanitizedFx[$EfxModesName] -replace '^[A-Za-z]+=', '') }
if ($foreign) { Write-Host "  Effet EFX d'origine : $foreign (emplacement occupé)" }
else { Write-Warn "emplacement EFX d'origine libre : le code 2 de l'étape 2 n'est pas attendu, scénario adapté." }

$realBefore = Get-RealState
if ($null -ne (Get-Item "Env:$SessionsEnv" -ErrorAction SilentlyContinue)) { Remove-Item "Env:$SessionsEnv" }

$InstallDir = Join-Path $WorkDir 'ProgramFiles\OpticalVolume'
$ProgramDataDir = Join-Path $WorkDir 'ProgramData\OpticalVolume'
$TaskFile = Join-Path $WorkDir 'TachePlanifiee\Suivi.xml'
$script:ModuleDll = $null
$heldMutex = $null
$deniedKey = $null

try {
    Initialize-Simulation

    # ---------------------------------------------------------------------------------
    Write-Section '1. /install sans module enregistré'
    $code = Invoke-Ov @('/install', $EndpointGuid)
    Assert-True ($code -eq 6) 'code de sortie 6 (module non enregistré)' "obtenu $code"
    Assert-True (-not (Test-SimKey $OvPath)) 'aucune clé produit créée'
    $traces = Find-OurClsid ([Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) "HKCU:\$SimRoot"
    Assert-True ($traces.Count -eq 0) 'arbre simulé sans notre CLSID (copie assainie, § 11.3)' ($traces -join ' ; ')

    # ---------------------------------------------------------------------------------
    Write-Section '2. /register'
    $oldModuleDir = Join-Path $InstallDir 'Module\1.9.9-deadbeef'
    New-Item -ItemType Directory -Force -Path $oldModuleDir | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $oldModuleDir 'OpticalVolumeApo.dll'), [byte[]](1, 2, 3))

    $code = Invoke-Ov @('/register', 'Module\x\OpticalVolumeApo.dll')
    Assert-True ($code -eq 9) '/register avec un chemin relatif : code 9' "obtenu $code"
    $code = Invoke-Ov @('/register', (Join-Path $WorkDir 'OpticalVolumeApo.dll'))
    Assert-True ($code -eq 9) '/register hors de <InstallDir>\Module : code 9' "obtenu $code"
    $code = Invoke-Ov @('/register', (Join-Path $InstallDir 'Module\2.0.0-absent\OpticalVolumeApo.dll'))
    Assert-True ($code -eq 9) '/register sur un fichier absent : code 9' "obtenu $code"
    $code = Invoke-Ov @('/register', (Join-Path (Split-Path $script:ModuleDll) 'Autre.dll'))
    Assert-True ($code -eq 9) '/register avec un autre nom de fichier : code 9' "obtenu $code"
    Assert-True (-not (Test-SimKey $ClsidPath)) 'refus : aucune clé COM écrite'

    $res = Invoke-OvR @('/register', $script:ModuleDll)
    Assert-True ($res.Code -eq 0) 'code de sortie 0' "obtenu $($res.Code)"
    Assert-True ($null -ne $res.Json) 'résultat JSON présent et valide'
    if ($null -ne $res.Json) {
        Assert-True ($res.Json.verb -eq 'register' -and $res.Json.exitCode -eq 0 -and $res.Json.format -eq 1) 'JSON : format 1, verb register, exitCode 0'
        Assert-True ($res.Json.engineVersion -eq $ExpectedVersion) "JSON : engineVersion = $ExpectedVersion" "obtenu « $($res.Json.engineVersion) »"
        Assert-True ($res.Json.restartAudioRecommended -eq $false) 'JSON : restartAudioRecommended = false (aucune sortie installée)'
    }

    # Clés COM et APO (DESIGN.md 8.2)
    Assert-True ((Get-SimValue $ClsidPath '') -eq 'OpticalVolume APO') 'CLSID : (défaut) = « OpticalVolume APO »'
    $inproc = [string](Get-SimValue "$ClsidPath\InprocServer32" '')
    Assert-True ($inproc -ieq $script:ModuleDll) 'InprocServer32 : (défaut) = chemin donné à /register' "obtenu « $inproc »"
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

    # Clé produit (DESIGN-V2 § 3.3.1)
    Assert-True ((Get-SimValue $OvPath 'Version') -eq $ExpectedVersion) "SOFTWARE\OpticalVolume : Version = $ExpectedVersion" "obtenu « $(Get-SimValue $OvPath 'Version') »"
    Assert-True ((Get-SimValue $OvPath 'InstallDir') -ieq $InstallDir) 'SOFTWARE\OpticalVolume : InstallDir = dossier d''installation'
    Assert-True ((Get-SimValue $OvPath 'ModulePath') -ieq $script:ModuleDll) 'SOFTWARE\OpticalVolume : ModulePath = InprocServer32'
    Assert-True (-not (Test-SimKey $UninstallPath)) 'aucune entrée Désinstaller écrite par le moteur'

    # ACL simulées (§ 3.6)
    foreach ($d in @('Journal', 'Secours', 'Sauvegardes')) {
        $s = Get-Sddl $d
        $ok = ($null -ne $s) -and $s.StartsWith('O:BAD:P') -and $s.Contains('(A;OICI;FA;;;SY)') -and $s.Contains('(A;OICI;FA;;;BA)') -and
              $s.Contains('(A;OICI;0x1200a9;;;BU)') -and -not $s.Contains(';;;LS)')
        Assert-True $ok "ACL $d : protégée, SYSTEM et Administrateurs Contrôle total, Utilisateurs Lecture et exécution" "obtenu « $s »"
    }
    $s = Get-Sddl 'Etat'
    $ok = ($null -ne $s) -and $s.Contains('(A;OICI;0x1301bf;;;LS)') -and $s.Contains('(A;OICI;0x1301bf;;;S-1-5-80-2676549577-1911656217-2625096541-4178041876-1366760775)') -and -not $s.Contains('D:P')
    Assert-True $ok 'ACL Etat : héritage conservé, Modifier pour LOCAL SERVICE et Audiosrv' "obtenu « $s »"

    # Secours, purge, tâche planifiée
    Assert-True (Test-Path (Join-Path $ProgramDataDir 'Secours\Retirer-OpticalVolume.ps1')) 'ProgramData\OpticalVolume\Secours\Retirer-OpticalVolume.ps1 copié'
    Assert-True (Test-Path (Join-Path $ProgramDataDir 'Secours\Retirer-OpticalVolume.cmd')) 'ProgramData\OpticalVolume\Secours\Retirer-OpticalVolume.cmd copié'
    Assert-True (-not (Test-Path $oldModuleDir)) 'purge : ancien Module\1.9.9-deadbeef supprimé'
    Assert-True (Test-Path $script:ModuleDll) 'purge : module enregistré conservé'
    Assert-True (Test-Path $TaskFile) 'tâche planifiée simulée écrite (FollowEnabled absent = 1)'
    if (Test-Path $TaskFile) {
        $head = [IO.File]::ReadAllBytes($TaskFile)
        Assert-True ($head[0] -eq 0xFF -and $head[1] -eq 0xFE) 'XML de tâche en UTF-16 avec BOM'
        $def = Test-TaskXml $TaskFile
        Assert-True ($def -isnot [string]) 'XML de tâche accepté par le planificateur (ITaskDefinition.XmlText)' "$def"
        if ($def -isnot [string]) {
            $types = @(); foreach ($t in $def.Triggers) { $types += $t.Type }
            Assert-True ((($types | Sort-Object) -join ',') -eq '0,8,9') 'déclencheurs : événement, démarrage, ouverture de session' "obtenu $($types -join ',')"
            $boot = $null; $evt = $null; $logon = $null
            foreach ($t in $def.Triggers) { if ($t.Type -eq 8) { $boot = $t }; if ($t.Type -eq 0) { $evt = $t }; if ($t.Type -eq 9) { $logon = $t } }
            Assert-True ($null -ne $boot -and $boot.Delay -eq 'PT30S') 'démarrage : délai 30 s'
            Assert-True ($null -ne $logon -and [string]::IsNullOrEmpty($logon.UserId)) 'ouverture de session de tout utilisateur'
            Assert-True ($null -ne $evt -and $evt.Subscription -match 'Microsoft-Windows-Audio/Operational' -and $evt.Subscription -match 'EventID=65' -and
                         $evt.Subscription -match "Data\[@Name='flow'\]='0'" -and $evt.Subscription -match "Data\[@Name='NewState'\]='1'") 'événement 65 du canal Audio/Operational, sortie de rendu devenue active'
            Assert-True ($def.Principal.UserId -match 'S-1-5-18|SYSTEM|Syst' -and $def.Principal.RunLevel -eq 1) 'compte SYSTEM, niveau le plus élevé' "obtenu $($def.Principal.UserId) / $($def.Principal.RunLevel)"
            Assert-True ($def.Settings.MultipleInstances -eq 2 -and $def.Settings.ExecutionTimeLimit -eq 'PT2M') 'IgnoreNew, limite 2 minutes'
            $act = $def.Actions.Item(1)
            Assert-True ($act.Path -ieq (Join-Path $InstallDir 'OpticalVolumeMoteur.exe') -and $act.Arguments -eq '/follow') 'action : <InstallDir>\OpticalVolumeMoteur.exe /follow' "obtenu $($act.Path) $($act.Arguments)"
        }
    }

    # ---------------------------------------------------------------------------------
    Write-Section '3. /install sans /replace'
    $res = Invoke-OvR @('/install', $EndpointGuid)
    if ($foreign) {
        Assert-True ($res.Code -eq 2) 'code de sortie 2 (emplacement EFX occupé)' "obtenu $($res.Code)"
        Assert-True (-not (Test-ClsidEqual (Get-SimValue $FxPath $EfxName) $OurClsid)) ',7 non modifié dans l''arbre simulé'
        Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'failed') 'JSON : outcome failed'
    } else {
        Assert-True ($res.Code -eq 0) 'code de sortie 0 (emplacement libre)' "obtenu $($res.Code)"
        Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'installed') 'JSON : outcome installed' "obtenu $(Get-Outcome $res $EndpointGuid)"
    }

    # ---------------------------------------------------------------------------------
    Write-Section '4. /install /replace'
    $res = Invoke-OvR @('/install', $EndpointGuid, '/replace')
    Assert-True ($res.Code -eq 0) 'code de sortie 0' "obtenu $($res.Code)"
    if ($foreign) { Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'replaced') 'JSON : outcome replaced' "obtenu $(Get-Outcome $res $EndpointGuid)" }
    else { Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'alreadyInstalled') 'JSON : outcome alreadyInstalled' "obtenu $(Get-Outcome $res $EndpointGuid)" }

    $v = Get-SimValue $FxPath $EfxName
    Assert-True (Test-ClsidEqual $v $OurClsid) ',7 = CLSID OpticalVolume' "obtenu « $v »"
    Assert-True ((Get-SimValueKind $FxPath $EfxName) -eq [Microsoft.Win32.RegistryValueKind]::String) ',7 de type REG_SZ'
    $modes = Get-SimValue $FxPath $EfxModesName
    $modesOk = ($null -ne $modes) -and ((Get-SimValueKind $FxPath $EfxModesName) -eq [Microsoft.Win32.RegistryValueKind]::MultiString) -and
               (@($modes).Count -eq 1) -and (Test-ClsidEqual @($modes)[0] $ModeDefault)
    Assert-True $modesOk '{d3993a3f…},7 = REG_MULTI_SZ [DEFAULT]' "obtenu « $(@($modes) -join '|') »"

    # Sauvegarde (DESIGN.md 8.3)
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
        Assert-True ((@($bm) -join '|') -eq $realModes) "Backup\$EfxModesName = valeur d'origine" "obtenu « $(@($bm) -join '|') »"
    } else {
        Assert-True ($absent -contains $EfxModesName) "AbsentValues contient $EfxModesName"
    }

    # Clé Endpoints\{guid} (DESIGN.md 8.3, DESIGN-V2 § 11.2)
    Assert-True ((Get-SimValue $EndpointKeyPath 'FormatVersion') -eq 1) 'Endpoints : FormatVersion = 1'
    Assert-True ((Get-SimValue $EndpointKeyPath 'Slot') -eq 'EFX') 'Endpoints : Slot = EFX'
    $replaced = Get-SimValue $EndpointKeyPath 'ReplacedClsid'
    if ($foreign) { Assert-True (Test-ClsidEqual $replaced $foreign) "Endpoints : ReplacedClsid = $foreign" "obtenu « $replaced »" }
    else { Assert-True ($replaced -eq '') 'Endpoints : ReplacedClsid vide' "obtenu « $replaced »" }
    $stamp = Get-SimValue $EndpointKeyPath 'InstalledUtc'
    Assert-True ([string]$stamp -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$') 'Endpoints : InstalledUtc au format aaaa-mm-jjThh:mm:ssZ' "obtenu « $stamp »"
    $regFile = Get-SimValue $EndpointKeyPath 'RegExportFile'
    Assert-True (($null -ne $regFile) -and (Test-Path -LiteralPath $regFile)) 'Endpoints : RegExportFile désigne un fichier existant' "obtenu « $regFile »"
    $realProps = Open-RealKey "$RenderPath\$EndpointGuid\Properties"
    $realName = $realProps.GetValue($PropName)
    $realAdapter = $null
    if ([string]$realProps.GetValue($PropHwid) -match 'VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}') { $realAdapter = $Matches[0].ToUpperInvariant() }
    $realProps.Close()
    Assert-True ((Get-SimValue $EndpointKeyPath 'DeviceName') -eq $realName) "Endpoints : DeviceName = $realName"
    Assert-True ((Get-SimValue $EndpointKeyPath 'AdapterKey') -eq $realAdapter) "Endpoints : AdapterKey = $realAdapter" "obtenu « $(Get-SimValue $EndpointKeyPath 'AdapterKey') »"

    # Export .reg (DESIGN.md 8.3) : produit par reg.exe export, UTF-16
    $regs = @(Get-ChildItem -Path (Join-Path $ProgramDataDir 'Sauvegardes') -Filter '*.reg' -File -ErrorAction SilentlyContinue)
    Assert-True ($regs.Count -ge 1) "export .reg présent dans ProgramData\OpticalVolume\Sauvegardes"
    if ($regs.Count -ge 1) {
        $head = [IO.File]::ReadAllText($regs[0].FullName)
        Assert-True ($head.StartsWith('Windows Registry Editor Version 5.00')) 'export .reg au format « Windows Registry Editor Version 5.00 »'
    }

    # Pending, Settings (§ 3.3.1, § 11.1)
    Assert-True (Test-PendingValue (Get-SimValue $PendingPath $EndpointGuid) 'install') "Pending\$EndpointGuid = install;<date UTC>" "obtenu « $(Get-SimValue $PendingPath $EndpointGuid) »"
    Assert-True (Test-SimKey "$OvPath\Settings\$EndpointGuid") "clé Settings\$EndpointGuid créée"
    $s = Get-Sddl "Settings-$EndpointGuid"
    $ok = ($null -ne $s) -and $s.StartsWith('O:BAD:P') -and $s.Contains('KA;;;SY)') -and $s.Contains('KA;;;BA)') -and $s.Contains('(A;;CCDCRPRC;;;BU)')
    Assert-True $ok 'ACL Settings : protégée, Utilisateurs QueryValues|SetValue|Notify|ReadPermissions seulement' "obtenu « $s »"
    if ($null -ne $s) {
        $sd = New-Object System.Security.AccessControl.RegistrySecurity
        $sd.SetSecurityDescriptorSddlForm($s)
        $users = @($sd.GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq $SidUsers })
        $rights = [System.Security.AccessControl.RegistryRights]0
        foreach ($u in $users) { $rights = $rights -bor $u.RegistryRights }
        $forbidden = [System.Security.AccessControl.RegistryRights]::CreateSubKey -bor [System.Security.AccessControl.RegistryRights]::CreateLink -bor
                     [System.Security.AccessControl.RegistryRights]::Delete -bor [System.Security.AccessControl.RegistryRights]::ChangePermissions
        Assert-True ((($rights -band $forbidden) -eq 0) -and (($rights -band [System.Security.AccessControl.RegistryRights]::SetValue) -ne 0)) 'Utilisateurs : écriture de valeurs, ni sous-clé, ni lien, ni suppression'
    }

    $backupBefore = $null
    $bk = Open-SimKey $BackupPath
    if ($null -ne $bk) { $backupBefore = Get-ValueMap $bk; $bk.Close() }

    # ---------------------------------------------------------------------------------
    Write-Section '5. Deuxième /install /replace'
    Remove-SimValue $PendingPath $EndpointGuid
    $res = Invoke-OvR @('/install', $EndpointGuid, '/replace')
    Assert-True ($res.Code -eq 0) 'code de sortie 0' "obtenu $($res.Code)"
    Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'alreadyInstalled') 'JSON : outcome alreadyInstalled'
    Assert-True ($null -ne $res.Json -and $res.Json.restartAudioRecommended -eq $false) 'JSON : restartAudioRecommended = false (rien de changé)'
    Assert-True ($null -eq (Get-SimValue $PendingPath $EndpointGuid)) 'pas de Pending sans changement'
    Assert-True (Test-ClsidEqual (Get-SimValue $FxPath $EfxName) $OurClsid) ',7 = CLSID OpticalVolume'
    $bk = Open-SimKey $BackupPath
    $backupAfter = Get-ValueMap $bk
    if ($null -ne $bk) { $bk.Close() }
    if ($null -ne $backupBefore) {
        $diff = Compare-ValueMaps $backupBefore $backupAfter
        Assert-True ($diff.Count -eq 0) 'Backup inchangée' ($diff -join ' ; ')
    }

    # ---------------------------------------------------------------------------------
    Write-Section '6. /restart-audio (simulé) et Pending'
    $res = Invoke-OvR @('/install', $EndpointGuid, '/replace')
    Set-SimValue $PendingPath 'Module' ('module;' + (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')) ([Microsoft.Win32.RegistryValueKind]::String)
    $res = Invoke-OvR @('/restart-audio')
    Assert-True ($res.Code -eq 0) 'code de sortie 0' "obtenu $($res.Code)"
    Assert-True (-not (Test-SimKey $PendingPath)) 'Pending vidé'
    Assert-True ([string](Get-SimValue $OvPath 'LastAudioRestartUtc') -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$') 'LastAudioRestartUtc écrit' "obtenu « $(Get-SimValue $OvPath 'LastAudioRestartUtc') »"
    Assert-True ($null -ne $res.Json -and $res.Json.audioRestarted -eq $true -and $res.Json.restartAudioRecommended -eq $false) 'JSON : audioRestarted = true'

    # ---------------------------------------------------------------------------------
    Write-Section '7. /set-trace'
    $res = Invoke-OvR @('/set-trace', '1')
    Assert-True ($res.Code -eq 0) '/set-trace 1 : code 0' "obtenu $($res.Code)"
    Assert-True ((Get-SimValueKind $OvPath 'TraceLevel') -eq [Microsoft.Win32.RegistryValueKind]::DWord -and (Get-SimValue $OvPath 'TraceLevel') -eq 1) 'TraceLevel = 1 (REG_DWORD)'
    Assert-True (Test-PendingValue (Get-SimValue $PendingPath 'Trace') 'trace') 'Pending\Trace = trace;<date UTC>'
    Assert-True ($null -ne $res.Json -and $res.Json.restartAudioRecommended -eq $true) 'JSON : restartAudioRecommended = true'
    $code = Invoke-Ov @('/set-trace', '2')
    Assert-True ($code -eq 0 -and (Get-SimValue $OvPath 'TraceLevel') -eq 2) '/set-trace 2 : TraceLevel = 2'
    $code = Invoke-Ov @('/set-trace', '0')
    Assert-True ($code -eq 0 -and (Get-SimValueNames $OvPath) -notcontains 'TraceLevel') '/set-trace 0 : TraceLevel supprimé'
    $code = Invoke-Ov @('/set-trace', '3')
    Assert-True ($code -eq 9) '/set-trace 3 : code 9' "obtenu $code"
    $res = Invoke-OvR @('/set-trace', '1', '/restart-audio')
    Assert-True ($res.Code -eq 0 -and -not (Test-SimKey $PendingPath) -and $res.Json.audioRestarted -eq $true) '/set-trace 1 /restart-audio : Pending vidé, son redémarré'
    $code = Invoke-Ov @('/set-trace', '0')

    # ---------------------------------------------------------------------------------
    Write-Section '8. /result-id'
    $res = Invoke-OvR @('/restart-audio')
    Assert-True ($null -ne $res.Bytes -and -not ($res.Bytes[0] -eq 0xEF -and $res.Bytes[1] -eq 0xBB)) 'UTF-8 sans BOM'
    Assert-True ($null -ne $res.Raw -and $res.Raw -notmatch '[\r\n]' -and $res.Raw -notmatch '":\s' -and $res.Raw -notmatch ',\s"') 'JSON compact (sans espaces ni retours)'
    $keys = @('format', 'verb', 'exitCode', 'message', 'engineVersion', 'endpoints', 'audioRestarted', 'restartAudioRecommended', 'warnings')
    $names = @(); if ($null -ne $res.Json) { $names = @($res.Json.PSObject.Properties | ForEach-Object { $_.Name }) }
    Assert-True ((($names) -join ',') -eq ($keys -join ',')) 'JSON : toutes les clés du § 3.3.3, dans l''ordre' "obtenu $($names -join ',')"
    Assert-True (-not (Test-Path -LiteralPath ($res.File + '.tmp'))) 'pas de .tmp résiduel'
    $code = Invoke-Ov @('/result-id', '0123', '/restart-audio')
    Assert-True ($code -eq 9) '/result-id de 4 caractères : code 9' "obtenu $code"
    $code = Invoke-Ov @('/result-id', ('z' * 32), '/restart-audio')
    Assert-True ($code -eq 9) '/result-id non hexadécimal : code 9' "obtenu $code"
    $old = Join-Path $ProgramDataDir ('Journal\resultat-' + ('a' * 32) + '.json')
    $recent = Join-Path $ProgramDataDir ('Journal\resultat-' + ('b' * 32) + '.json')
    Set-Content -LiteralPath $old -Value '{}' ; (Get-Item -LiteralPath $old).LastWriteTimeUtc = (Get-Date).ToUniversalTime().AddHours(-25)
    Set-Content -LiteralPath $recent -Value '{}' ; (Get-Item -LiteralPath $recent).LastWriteTimeUtc = (Get-Date).ToUniversalTime().AddHours(-23)
    $code = Invoke-Ov @('/restart-audio')
    Assert-True (-not (Test-Path -LiteralPath $old)) 'résultat de plus de 24 h supprimé'
    Assert-True (Test-Path -LiteralPath $recent) 'résultat de moins de 24 h conservé'
    Remove-Item -LiteralPath $recent -Force
    $res = Invoke-OvR @('/install', '{1234}')
    Assert-True ($res.Code -eq 4 -and $null -ne $res.Json -and $res.Json.exitCode -eq 4 -and $res.Json.message -ne '') 'résultat écrit aussi en cas d''échec (code 4, message)'
    $res = Invoke-OvR @('/verbe-inconnu')
    Assert-True ($res.Code -eq 9 -and $null -ne $res.Json -and $res.Json.exitCode -eq 9) 'verbe inconnu : code 9 et résultat écrit'

    # ---------------------------------------------------------------------------------
    Write-Section '9. /remove'
    $res = Invoke-OvR @('/remove', $EndpointGuid)
    Assert-True ($res.Code -eq 0) 'code de sortie 0' "obtenu $($res.Code)"
    Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'removed') 'JSON : outcome removed'
    $v = Get-SimValue $FxPath $EfxName
    if ($foreign) { Assert-True (Test-ClsidEqual $v $foreign) ",7 = $foreign restauré" "obtenu « $v »" }
    else { Assert-True ($null -eq $v) ',7 supprimé (absent à l''origine)' "obtenu « $v »" }
    Assert-True (-not (Test-SimKey $EndpointKeyPath)) "clé Endpoints\$EndpointGuid supprimée"
    Assert-True (-not (Test-SimKey "$OvPath\Settings\$EndpointGuid")) "clé Settings\$EndpointGuid supprimée"
    Assert-True (Test-PendingValue (Get-SimValue $PendingPath $EndpointGuid) 'remove') "Pending\$EndpointGuid = remove;<date UTC>"
    $diff = Compare-ValueMaps $SanitizedFx (Get-SimFxMap)
    Assert-True ($diff.Count -eq 0) 'FxProperties simulé identique à l''état d''origine (assaini)' ($diff -join ' ; ')
    $res = Invoke-OvR @('/remove', $EndpointGuid)
    Assert-True ($res.Code -eq 0 -and (Get-Outcome $res $EndpointGuid) -eq 'notInstalled') 'deuxième /remove : code 0, outcome notInstalled'

    # ---------------------------------------------------------------------------------
    # Ces cas ne modifient que l'arbre simulé sous HKCU.
    Write-Section '9b. Effet d''origine plus enregistré, sauvegarde périmée'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'réinstallation : code de sortie 0' "obtenu $code"
    $ghost = '{' + [guid]::NewGuid().ToString().ToUpperInvariant() + '}'
    $bk = Open-SimKey $BackupPath $true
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
    Remove-SimValue $FxPath $EfxName
    $code = Invoke-Ov @('/install', $EndpointGuid)
    Assert-True ($code -eq 0) 'installation sur ,7 libre avec ancienne clé Endpoints : code 0' "obtenu $code"
    $absent = @(Get-SimValue $BackupPath 'AbsentValues')
    Assert-True ($absent -contains $EfxName) 'Backup refaite depuis l''état actuel (,7 absente)' "obtenu « $($absent -join '|') »"
    Assert-True ((Get-SimValue $EndpointKeyPath 'ReplacedClsid') -eq '') 'Endpoints : ReplacedClsid vide après réfection'
    $code = Invoke-Ov @('/remove', $EndpointGuid)
    Assert-True ($code -eq 0) '/remove : code 0' "obtenu $code"
    Assert-True ($null -eq (Get-SimValue $FxPath $EfxName)) ',7 supprimé (absent avant la réinstallation)'
    # Retour aux vraies valeurs pour la suite : la clé simulée sera recopiée (assainie) depuis la vraie.
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree("$SimRoot\HKLM\$RenderPath\$EndpointGuid", $false)

    # ---------------------------------------------------------------------------------
    Write-Section '9c. Dossier de simulation refusé, arguments'
    $driveRoot = [IO.Path]::GetPathRoot($WorkDir)
    Write-Host ("  > OpticalVolumeMoteur.exe /simulate $driveRoot /restart-audio") -ForegroundColor DarkGray
    $code = Invoke-Program $ExePath @('/simulate', $driveRoot, '/restart-audio')
    Assert-True ($code -eq 9) "racine de lecteur $driveRoot : code 9" "obtenu $code"
    $code = Invoke-Ov @()
    Assert-True ($code -eq 9) 'sans verbe : code 9' "obtenu $code"
    $code = Invoke-Ov @('/install', $EndpointGuid, '/inconnue')
    Assert-True ($code -eq 9) 'option inconnue : code 9' "obtenu $code"
    $code = Invoke-Ov @('/uninstall', '/x')
    Assert-True ($code -eq 9) '/uninstall avec argument inattendu : code 9' "obtenu $code"

    # ---------------------------------------------------------------------------------
    Write-Section '10. GUID inexistant ou mal formé'
    $unknown = '{' + [guid]::NewGuid().ToString() + '}'
    $code = Invoke-Ov @('/install', $unknown)
    Assert-True ($code -eq 4) "GUID inexistant $unknown : code 4" "obtenu $code"
    $code = Invoke-Ov @('/install', '{1234}')
    Assert-True ($code -eq 4) 'GUID mal formé {1234} : code 4' "obtenu $code"
    $code = Invoke-Ov @('/install', $EndpointGuid.Trim('{', '}'))
    Assert-True ($code -eq 4) 'GUID sans accolades : code 4' "obtenu $code"
    $code = Invoke-Ov @('/remove', $unknown)
    Assert-True ($code -eq 4) "/remove sur GUID inexistant : code 4" "obtenu $code"

    # ---------------------------------------------------------------------------------
    Write-Section '11. Mutex du moteur occupé (code 11, attente de 30 s)'
    $heldMutex = New-Object System.Threading.Mutex($true, $SimMutexName)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $code = Invoke-Ov @('/restart-audio')
    $watch.Stop()
    $heldMutex.ReleaseMutex(); $heldMutex.Dispose(); $heldMutex = $null
    Assert-True ($code -eq 11) 'code de sortie 11' "obtenu $code"
    Assert-True ($watch.Elapsed.TotalSeconds -ge 29) 'attente d''environ 30 s avant d''abandonner' ("{0:N1} s" -f $watch.Elapsed.TotalSeconds)

    # ---------------------------------------------------------------------------------
    Write-Section '12. /uninstall'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'réinstallation : code de sortie 0' "obtenu $code"
    $res = Invoke-OvR @('/uninstall', '/quiet')
    Assert-True ($res.Code -eq 0) '/uninstall /quiet : code de sortie 0' "obtenu $($res.Code)"
    Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'removed') 'JSON : outcome removed'
    $simKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)
    $traces = Find-OurClsid $simKey "HKCU:\$SimRoot"
    if ($null -ne $simKey) { $simKey.Close() }
    Assert-True ($traces.Count -eq 0) 'plus aucune trace du CLSID dans l''arbre simulé' ($traces -join ' ; ')
    $v = Get-SimValue $FxPath $EfxName
    if ($foreign) { Assert-True (Test-ClsidEqual $v $foreign) ",7 = $foreign restauré" "obtenu « $v »" }
    Assert-True (-not (Test-SimKey $OvPath)) 'clé SOFTWARE\OpticalVolume supprimée'
    Assert-True (-not (Test-Path $TaskFile)) 'tâche planifiée simulée supprimée'
    Assert-True (Test-Path $script:ModuleDll) 'aucun fichier supprimé par le moteur (le module reste, Inno le retire)'
    Assert-True (Test-Path (Join-Path $ProgramDataDir 'Secours\Retirer-OpticalVolume.cmd')) 'Secours de ProgramData conservé'

    # ---------------------------------------------------------------------------------
    Write-Section '13. Script de secours -Simulation'
    $code = Invoke-Ov @('/register', $script:ModuleDll)
    Assert-True ($code -eq 0) 'réenregistrement : code de sortie 0' "obtenu $code"
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) 'réinstallation : code de sortie 0' "obtenu $code"
    Set-SimValue "$OvPath\Settings\$EndpointGuid" 'CeilingTenthsDb' 60 ([Microsoft.Win32.RegistryValueKind]::DWord)
    if (-not (Test-Path $RescueScript)) {
        Assert-True $false 'script de secours présent' $RescueScript
    } else {
        $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        Write-Host "  > Retirer-OpticalVolume.ps1 -Simulation -SimulationFolder $WorkDir" -ForegroundColor DarkGray
        $code = Invoke-Program $ps @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $RescueScript, '-Simulation', '-SimulationFolder', $WorkDir)
        Assert-True ($code -eq 0) 'script de secours : code 0' "obtenu $code"
        $v = Get-SimValue $FxPath $EfxName
        if ($foreign) { Assert-True (Test-ClsidEqual $v $foreign) ",7 = $foreign restauré" "obtenu « $v »" }
        else { Assert-True ($null -eq $v) ',7 supprimé' "obtenu « $v »" }
        Assert-True (-not (Test-SimKey $EndpointKeyPath)) "clé Endpoints\$EndpointGuid supprimée"
        Assert-True (-not (Test-SimKey $ClsidPath)) 'clé CLSID supprimée (8.7, étape 3)'
        Assert-True (-not (Test-SimKey $ApoRegPath)) 'clé AudioProcessingObjects supprimée (8.7, étape 3)'
        Assert-True (-not (Test-SimKey $OvPath)) 'clé SOFTWARE\OpticalVolume supprimée, Settings compris (8.7, étape 3)'
        Assert-True (-not (Test-Path $TaskFile)) 'tâche planifiée simulée supprimée (étape 0)'
    }

    # ---------------------------------------------------------------------------------
    Write-Section '14. Remise en place automatique : /follow (§ 11.2)'
    Initialize-Simulation
    $code = Invoke-Ov @('/register', $script:ModuleDll)
    Assert-True ($code -eq 0) '/register : code 0' "obtenu $code"
    $adapterHw = '{1}.USB\VID_FFFF&PID_0001&MI_00\9&0000AAAA&0&0000'
    $origin = '{' + [guid]::NewGuid().ToString() + '}'
    $sister = '{' + [guid]::NewGuid().ToString() + '}'
    $occupied = '{' + [guid]::NewGuid().ToString() + '}'
    $composite = '{' + [guid]::NewGuid().ToString() + '}'
    $unplugged = '{' + [guid]::NewGuid().ToString() + '}'
    $otherName = '{' + [guid]::NewGuid().ToString() + '}'
    $foreignClsid = '{C9453E73-8C5C-4463-9984-AF8BAB2F5447}'
    New-FakeEndpoint $origin 'Haut-parleurs test' $adapterHw 4 @{}
    $code = Invoke-Ov @('/install', $origin)
    Assert-True ($code -eq 0) 'sortie d''origine fictive installée' "obtenu $code"
    Assert-True ((Get-SimValue "$OvPath\Endpoints\$origin" 'AdapterKey') -eq 'VID_FFFF&PID_0001') 'Endpoints\{origine} : AdapterKey = VID_FFFF&PID_0001'
    Set-SimValue "$OvPath\Settings\$origin" 'CeilingTenthsDb' 60 ([Microsoft.Win32.RegistryValueKind]::DWord)
    Remove-SimValue $PendingPath $origin

    New-FakeEndpoint $sister 'Haut-parleurs test' '{1}.USB\VID_FFFF&PID_0001&MI_00\9&0000BBBB&0&0000' 1 @{}
    New-FakeEndpoint $occupied 'Haut-parleurs test' '{1}.USB\VID_FFFF&PID_0001&MI_00\9&0000CCCC&0&0000' 1 @{ $EfxName = $foreignClsid }
    New-FakeEndpoint $composite 'Haut-parleurs test' '{1}.USB\VID_FFFF&PID_0001&MI_00\9&0000DDDD&0&0000' 1 @{ $CompositeEfxName = $foreignClsid }
    New-FakeEndpoint $unplugged 'Haut-parleurs test' '{1}.USB\VID_FFFF&PID_0001&MI_00\9&0000EEEE&0&0000' 8 @{}
    New-FakeEndpoint $otherName 'SPDIF test' '{1}.USB\VID_FFFF&PID_0001&MI_00\9&0000FFFF&0&0000' 1 @{}
    $occBefore = Get-SimFxMap $occupied
    $compBefore = Get-SimFxMap $composite
    $unplBefore = Get-SimFxMap $unplugged
    $otherBefore = Get-SimFxMap $otherName

    $res = Invoke-OvR @('/follow')
    Assert-True ($res.Code -eq 0) '/follow : code 0' "obtenu $($res.Code)"
    Assert-True (Test-ClsidEqual (Get-SimValue "$RenderPath\$sister\FxProperties" $EfxName) $OurClsid) 'sortie sœur neuve (même VID/PID, même nom) : installée'
    Assert-True ((Get-Outcome $res $sister) -eq 'installed') 'JSON : outcome installed pour la sœur'
    Assert-True ((Get-SimValue "$OvPath\Settings\$sister" 'CeilingTenthsDb') -eq 60) 'plafond recopié de la sortie d''origine (60 dixièmes de dB)'
    Assert-True ((Get-SimValue "$OvPath\Endpoints\$sister" 'AdapterKey') -eq 'VID_FFFF&PID_0001' -and
                 (Get-SimValue "$OvPath\Endpoints\$sister" 'DeviceName') -eq 'Haut-parleurs test') 'Endpoints\{sœur} : AdapterKey et DeviceName enregistrés'
    Assert-True (Test-PendingValue (Get-SimValue $PendingPath $sister) 'install') 'sessions supposées actives : son non redémarré, Pending\{sœur} = install'
    Assert-True ($res.Json.audioRestarted -eq $false -and $res.Json.restartAudioRecommended -eq $true) 'JSON : audioRestarted false, restartAudioRecommended true'
    $d = Compare-ValueMaps $occBefore (Get-SimFxMap $occupied)
    Assert-True ($d.Count -eq 0 -and -not (Test-SimKey "$OvPath\Endpoints\$occupied")) 'emplacement occupé par un autre effet : rien' ($d -join ' ; ')
    $d = Compare-ValueMaps $compBefore (Get-SimFxMap $composite)
    Assert-True ($d.Count -eq 0 -and -not (Test-SimKey "$OvPath\Endpoints\$composite")) 'clé composite : rien' ($d -join ' ; ')
    $d = Compare-ValueMaps $unplBefore (Get-SimFxMap $unplugged)
    Assert-True ($d.Count -eq 0) 'sortie du même appareil débranchée : rien' ($d -join ' ; ')
    $d = Compare-ValueMaps $otherBefore (Get-SimFxMap $otherName)
    Assert-True ($d.Count -eq 0) 'autre sortie du même adaptateur (autre nom) : rien' ($d -join ' ; ')
    $j = Get-JournalText
    Assert-True ($j -match '\[follow\].*emplacement occupé' -and $j -match '\[follow\].*clé composite' -and $j -match '\[follow\].*remis en place') 'journal [follow] : décision et raison pour chaque sortie examinée'

    Write-Host '  Deuxième passage'
    $snap = Get-TreeMap ([Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) 'sim'
    $res = Invoke-OvR @('/follow')
    $snap2 = Get-TreeMap ([Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) 'sim'
    $d = Compare-ValueMaps $snap $snap2
    Assert-True ($res.Code -eq 0 -and $d.Count -eq 0) 'deuxième passage : code 0, aucune modification' ($d -join ' ; ')
    Assert-True (@($res.Json.endpoints).Count -eq 0) 'JSON : aucune sortie traitée'

    Write-Host '  Réglage effacé (mise à jour du pilote), aucune session active'
    Remove-SimValue "$RenderPath\$sister\FxProperties" $EfxName
    Remove-SimValue "$RenderPath\$sister\FxProperties" $EfxModesName
    $env:OPTICALVOLUME_SIM_SESSIONS = '0'
    try { $res = Invoke-OvR @('/follow') } finally { Remove-Item "Env:$SessionsEnv" }
    Assert-True ($res.Code -eq 0) '/follow : code 0' "obtenu $($res.Code)"
    Assert-True (Test-ClsidEqual (Get-SimValue "$RenderPath\$sister\FxProperties" $EfxName) $OurClsid) 'réglage effacé : remis'
    Assert-True ($res.Json.audioRestarted -eq $true -and -not (Test-SimKey $PendingPath)) 'aucune session active : son redémarré, Pending vidé'
    Assert-True ((Get-SimValue "$OvPath\Settings\$sister" 'CeilingTenthsDb') -eq 60) 'plafond de la sortie conservé'

    Write-Host '  /set-follow'
    $code = Invoke-Ov @('/set-follow', '0')
    Assert-True ($code -eq 0 -and (Get-SimValue $OvPath 'FollowEnabled') -eq 0) '/set-follow 0 : FollowEnabled = 0'
    Assert-True (-not (Test-Path $TaskFile)) '/set-follow 0 : tâche absente'
    Remove-SimValue "$RenderPath\$sister\FxProperties" $EfxName
    $code = Invoke-Ov @('/follow')
    Assert-True ($code -eq 0 -and $null -eq (Get-SimValue "$RenderPath\$sister\FxProperties" $EfxName)) 'suivi désactivé : /follow ne fait rien'
    $code = Invoke-Ov @('/set-follow', '1')
    Assert-True ($code -eq 0 -and (Get-SimValue $OvPath 'FollowEnabled') -eq 1) '/set-follow 1 : FollowEnabled = 1'
    Assert-True ((Test-Path $TaskFile) -and ((Test-TaskXml $TaskFile) -isnot [string])) '/set-follow 1 : tâche présente, XML bien formé'
    $code = Invoke-Ov @('/set-follow', '2')
    Assert-True ($code -eq 9) '/set-follow 2 : code 9' "obtenu $code"
    $code = Invoke-Ov @('/follow')
    Assert-True ($code -eq 0 -and (Test-ClsidEqual (Get-SimValue "$RenderPath\$sister\FxProperties" $EfxName) $OurClsid)) 'suivi réactivé : réglage remis'

    # ---------------------------------------------------------------------------------
    Write-Section '15. /uninstall avec une sortie inaccessible (code 10, Conserve)'
    $code = Invoke-Ov @('/install', $EndpointGuid, '/replace')
    Assert-True ($code -eq 0) "installation sur $EndpointGuid : code 0" "obtenu $code"
    $me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
    $deniedKey = "$SimRoot\HKLM\$RenderPath\$sister\FxProperties"
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($deniedKey, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree,
        [System.Security.AccessControl.RegistryRights]::ReadPermissions -bor [System.Security.AccessControl.RegistryRights]::ChangePermissions -bor [System.Security.AccessControl.RegistryRights]::ReadKey)
    $acl = $k.GetAccessControl()
    $deny = New-Object System.Security.AccessControl.RegistryAccessRule($me, [System.Security.AccessControl.RegistryRights]::SetValue, [System.Security.AccessControl.AccessControlType]::Deny)
    $acl.AddAccessRule($deny)
    $k.SetAccessControl($acl)
    $k.Close()
    $res = Invoke-OvR @('/uninstall', '/quiet')
    Assert-True ($res.Code -eq 10) '/uninstall : code 10 (désinstallation partielle)' "obtenu $($res.Code)"
    Assert-True ((Get-Outcome $res $sister) -eq 'kept') 'JSON : outcome kept pour la sortie inaccessible' "obtenu $(Get-Outcome $res $sister)"
    $keptEntry = $null; if ($null -ne $res.Json) { $keptEntry = @($res.Json.endpoints | Where-Object { $_.id -eq $sister }) | Select-Object -First 1 }
    Assert-True ($null -ne $keptEntry -and $keptEntry.exitCode -eq 10) 'JSON : exitCode 10 pour la sortie conservée'
    Assert-True ((Get-Outcome $res $EndpointGuid) -eq 'removed' -and (Get-Outcome $res $origin) -eq 'removed') 'JSON : autres sorties removed'
    $conserveDll = Join-Path $ProgramDataDir 'Conserve\OpticalVolumeApo.dll'
    Assert-True (Test-Path $conserveDll) 'module copié dans ProgramData\OpticalVolume\Conserve'
    if (Test-Path $conserveDll) {
        Assert-True ((Get-FileHash $conserveDll).Hash -eq (Get-FileHash $script:ModuleDll).Hash) 'copie identique au module enregistré'
    }
    Assert-True ((Get-SimValue "$ClsidPath\InprocServer32" '') -ieq $conserveDll) 'InprocServer32 repointé vers Conserve'
    Assert-True ((Get-SimValue $OvPath 'ModulePath') -ieq $conserveDll -and (Get-SimValue $OvPath 'Conserve') -eq 1) 'ModulePath = Conserve, Conserve = 1'
    Assert-True ((Test-SimKey "$OvPath\Endpoints\$sister") -and -not (Test-SimKey $EndpointKeyPath) -and -not (Test-SimKey "$OvPath\Endpoints\$origin")) 'Endpoints : seule la sortie non rétablie reste'
    Assert-True ((Test-SimKey $ApoRegPath) -and (Test-SimKey $ClsidPath)) 'clés COM conservées'
    $s = Get-Sddl 'Conserve'
    Assert-True ($null -ne $s -and $s.StartsWith('O:BAD:P') -and $s.Contains('(A;OICI;0x1200a9;;;LS)') -and $s.Contains('(A;OICI;0x1200a9;;;BU)')) 'ACL Conserve : protégée, Utilisateurs et LOCAL SERVICE Lecture et exécution' "obtenu « $s »"
    Assert-True (-not (Test-Path $TaskFile)) 'tâche planifiée supprimée'
    Assert-True ((Test-ClsidEqual (Get-SimValue $FxPath $EfxName) $OurClsid) -eq $false) "$EndpointGuid rétablie"

    # Retour de l'accès, réinstallation : repointe vers Module\ et purge Conserve.
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($deniedKey, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree,
        [System.Security.AccessControl.RegistryRights]::ReadPermissions -bor [System.Security.AccessControl.RegistryRights]::ChangePermissions -bor [System.Security.AccessControl.RegistryRights]::ReadKey)
    $acl = $k.GetAccessControl(); [void]$acl.RemoveAccessRule($deny); $k.SetAccessControl($acl); $k.Close()
    $deniedKey = $null
    $res = Invoke-OvR @('/register', $script:ModuleDll)
    Assert-True ($res.Code -eq 0) 'réinstallation : /register code 0' "obtenu $($res.Code)"
    Assert-True ((Get-SimValue "$ClsidPath\InprocServer32" '') -ieq $script:ModuleDll -and (Get-SimValueNames $OvPath) -notcontains 'Conserve') 'InprocServer32 repointé vers Module\, Conserve effacé'
    Assert-True (-not (Test-Path (Join-Path $ProgramDataDir 'Conserve'))) 'dossier Conserve purgé'
    Assert-True ($res.Json.restartAudioRecommended -eq $true -and (Test-PendingValue (Get-SimValue $PendingPath 'Module') 'module')) 'sortie encore installée et module changé : Pending\Module, restartAudioRecommended'
    $code = Invoke-Ov @('/uninstall')
    Assert-True ($code -eq 0 -and -not (Test-SimKey $OvPath)) '/uninstall complet : code 0'

    # ---------------------------------------------------------------------------------
    Write-Section '16. Migration depuis la v1 (§ 7.3)'
    Initialize-Simulation
    $v1Dll = Join-Path $InstallDir 'OpticalVolumeApo.dll'
    [IO.File]::WriteAllBytes($v1Dll, [byte[]](9, 9, 9))
    [IO.File]::WriteAllBytes("$v1Dll.old-20261209101010", [byte[]](8, 8))
    [IO.File]::WriteAllBytes((Join-Path $InstallDir 'OpticalVolume.exe'), [byte[]](7))
    # Arbre v1 : clé produit, Endpoints + Backup (format v1), COM vers {app}\OpticalVolumeApo.dll,
    # sortie fictive installée par la v1.
    $v1Ep = '{' + [guid]::NewGuid().ToString() + '}'
    New-FakeEndpoint $v1Ep 'Haut-parleurs' '{1}.USB\VID_FFFF&PID_0002&MI_00\9&00001111&0&0000' 1 @{ $EfxName = $OurClsid }
    Set-SimValue "$RenderPath\$v1Ep\FxProperties" $EfxModesName ([string[]]@($ModeDefault)) ([Microsoft.Win32.RegistryValueKind]::MultiString)
    Set-SimValue $OvPath 'InstallDir' $InstallDir ([Microsoft.Win32.RegistryValueKind]::String)
    Set-SimValue $OvPath 'Version' '1.0.0' ([Microsoft.Win32.RegistryValueKind]::String)
    $v1EpPath = "$OvPath\Endpoints\$v1Ep"
    foreach ($pair in @(@('FormatVersion', 1, 'DWord'), @('InstalledUtc', '2026-12-09T10:51:49Z', 'String'), @('DeviceName', 'Haut-parleurs', 'String'),
                        @('DeviceDesc', 'USB AUDIO TEST', 'String'), @('Slot', 'EFX', 'String'), @('ReplacedClsid', '', 'String'), @('RegExportFile', 'x.reg', 'String'))) {
        Set-SimValue $v1EpPath $pair[0] $pair[1] ([Microsoft.Win32.RegistryValueKind]$pair[2])
    }
    Set-SimValue "$v1EpPath\Backup" 'AbsentValues' ([string[]]@($EfxName, $EfxModesName)) ([Microsoft.Win32.RegistryValueKind]::MultiString)
    Set-SimValue $ClsidPath '' 'OpticalVolume APO' ([Microsoft.Win32.RegistryValueKind]::String)
    Set-SimValue "$ClsidPath\InprocServer32" '' $v1Dll ([Microsoft.Win32.RegistryValueKind]::String)
    Set-SimValue "$ClsidPath\InprocServer32" 'ThreadingModel' 'Both' ([Microsoft.Win32.RegistryValueKind]::String)
    Set-SimValue $ApoRegPath 'FriendlyName' 'OpticalVolume' ([Microsoft.Win32.RegistryValueKind]::String)
    $epBefore = Get-TreeMap (Open-SimKey $v1EpPath) 'ep'

    $res = Invoke-OvR @('/register', $script:ModuleDll)
    Assert-True ($res.Code -eq 0) '/register sur l''arbre v1 : code 0' "obtenu $($res.Code)"
    Assert-True ((Get-SimValue "$ClsidPath\InprocServer32" '') -ieq $script:ModuleDll) 'InprocServer32 repointé de {app}\OpticalVolumeApo.dll vers Module\…'
    Assert-True ((Get-SimValue $OvPath 'ModulePath') -ieq $script:ModuleDll -and (Get-SimValue $OvPath 'Version') -eq $ExpectedVersion) 'ModulePath et Version écrits'
    Assert-True ($res.Json.restartAudioRecommended -eq $true -and (Test-PendingValue (Get-SimValue $PendingPath 'Module') 'module')) 'sorties v1 : restartAudioRecommended et Pending\Module'
    Assert-True ($res.Raw.Contains('"restartAudioRecommended":true')) 'texte lisible par Inno : Pos(''"restartAudioRecommended":true'')'
    Assert-True (-not (Test-Path $v1Dll)) 'ancienne {app}\OpticalVolumeApo.dll supprimée (non chargée)'
    Assert-True (-not (Test-Path "$v1Dll.old-20261209101010")) 'reste *.old-* de la v1 supprimé'
    Assert-True (Test-Path (Join-Path $InstallDir 'OpticalVolume.exe')) 'OpticalVolume.exe non touché par le moteur'
    $epAfter = Get-TreeMap (Open-SimKey $v1EpPath) 'ep'
    $epAfter.Remove('ep|AdapterKey')
    $d = Compare-ValueMaps $epBefore $epAfter
    Assert-True ($d.Count -eq 0) 'Endpoints et Backup v1 conservés tels quels' ($d -join ' ; ')
    Assert-True ((Get-SimValue $v1EpPath 'AdapterKey') -eq 'VID_FFFF&PID_0002') 'AdapterKey ajouté à la sortie v1'
    Assert-True (Test-SimKey "$OvPath\Settings\$v1Ep") 'Settings\{guid} créé pour la sortie v1'
    Assert-True ($null -ne (Get-Sddl "Settings-$($v1Ep.ToLowerInvariant())")) 'ACL de Settings\{guid} posée pour la sortie v1'
    Assert-True (-not (Test-SimKey $UninstallPath)) 'aucune entrée Désinstaller créée (Inno supprime celle de la v1)'
    $code = Invoke-Ov @('/restart-audio')
    Assert-True ($code -eq 0 -and -not (Test-SimKey $PendingPath)) '/restart-audio : Pending vidé'
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $code = Invoke-Program $ps @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $RescueScript, '-Simulation', '-SimulationFolder', $WorkDir)
    Assert-True ($code -eq 0 -and -not (Test-SimKey $OvPath) -and $null -eq (Get-SimValue "$RenderPath\$v1Ep\FxProperties" $EfxName)) 'script de secours sur l''installation migrée : tout retiré'
} finally {
    # ---------------------------------------------------------------------------------
    Write-Section '17. Nettoyage et état réel'
    if ($null -ne $heldMutex) { try { $heldMutex.Dispose() } catch { } }
    if ($null -ne (Get-Item "Env:$SessionsEnv" -ErrorAction SilentlyContinue)) { Remove-Item "Env:$SessionsEnv" }
    if ($null -ne $deniedKey) {
        # Accès rendu pour pouvoir supprimer l'arbre simulé.
        try {
            $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($deniedKey, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree,
                [System.Security.AccessControl.RegistryRights]::ReadPermissions -bor [System.Security.AccessControl.RegistryRights]::ChangePermissions)
            $acl = $k.GetAccessControl()
            foreach ($r in @($acl.GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier]))) {
                if ($r.AccessControlType -eq 'Deny') { [void]$acl.RemoveAccessRule($r) }
            }
            $k.SetAccessControl($acl); $k.Close()
        } catch { Write-Warn "accès à $deniedKey non rétabli : $($_.Exception.Message)" }
    }
    if ($Keep) {
        Write-Host "  Arbre simulé et dossier conservés (-Keep)."
    } else {
        Remove-SimTree
        if (Test-Path $WorkDir) { Remove-Item -Recurse -Force $WorkDir -ErrorAction SilentlyContinue }
        Assert-True (-not [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SimRoot)) "HKCU:\$SimRoot supprimée"
    }
    $realAfter = Get-RealState
    $diff = Compare-ValueMaps $realBefore.Fx $realAfter.Fx
    Assert-True ($diff.Count -eq 0) 'FxProperties réel de toutes les sorties inchangé' ($diff -join ' ; ')
    $diff = Compare-ValueMaps $realBefore.Tree $realAfter.Tree
    Assert-True ($diff.Count -eq 0) 'HKLM\SOFTWARE\OpticalVolume et clés COM réelles inchangés' ($diff -join ' ; ')
    foreach ($p in @($realBefore.Present.Keys)) {
        Assert-True ($realBefore.Present[$p] -eq $realAfter.Present[$p]) "HKLM\$p : présence inchangée ($($realBefore.Present[$p]))"
    }
    Assert-True ($realBefore.Task -eq $realAfter.Task) "tâches planifiées \OpticalVolume\ inchangées (« $($realBefore.Task) »)"
    $diff = Compare-ValueMaps $realBefore.Files $realAfter.Files
    Assert-True ($diff.Count -eq 0) 'fichiers réels de Program Files\OpticalVolume et ProgramData\OpticalVolume (hors Etat) inchangés' ($diff -join ' ; ')
}

Write-Host ''
$color = 'Green'
if ($script:Failures -gt 0) { $color = 'Red' }
Write-Host ("Résultat : {0} vérification(s), {1} échec(s)" -f $script:Checks, $script:Failures) -ForegroundColor $color
exit $script:Failures
