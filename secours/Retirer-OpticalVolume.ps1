<#
.SYNOPSIS
    Retire OpticalVolume de toutes les sorties audio, sans l'appli ni la DLL (script de secours).

.DESCRIPTION
    Compatible avec la v1 et la v2 (DESIGN-V2 § 3.3.1, 3.5 et 11.2).
    0. Supprime la tâche planifiée \OpticalVolume\Suivi (v2), qui remettrait sinon OpticalVolume
       en place dès le redémarrage du son.
    1. Pour chaque sortie audio : si l'emplacement « effet de sortie » contient OpticalVolume,
       restaure les valeurs d'origine sauvegardées à l'installation (ou supprime seulement
       cette valeur s'il n'y a pas de sauvegarde), puis retire OpticalVolume de toute autre
       valeur d'effet.
    2. Redémarre le service audio Windows (Audiosrv).
    3. Supprime l'enregistrement COM du module et la clé HKLM\SOFTWARE\OpticalVolume (avec,
       en v2, Endpoints, Settings, Pending, ModulePath, TraceLevel, FollowEnabled, Conserve).
    Les fichiers ne sont pas supprimés (inutile pour rétablir le son), ni ceux du dossier
    d'installation, ni %ProgramData%\OpticalVolume\Conserve.

    Premiers secours sans droits administrateur : Paramètres > Système > Son > la sortie >
    Améliorations audio > Désactivé.

.PARAMETER Simulation
    Travaille sous HKCU:\Software\OpticalVolumeSimulation\HKLM\... (arbre de test de
    « OpticalVolume.exe /simulate »), sans élévation et sans toucher au service audio.

.PARAMETER SimulationFolder
    Avec -Simulation : dossier de simulation du moteur (« /simulate <dossier> »). La tâche
    planifiée simulée <dossier>\TachePlanifiee\Suivi.xml y est supprimée.

.PARAMETER Pause
    Attend Entrée avant de fermer la fenêtre (utilisé par Retirer-OpticalVolume.cmd).
#>
[CmdletBinding()]
param(
    [switch]$Simulation,
    [string]$SimulationFolder,
    [switch]$Pause
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

# Constantes figées (docs/DESIGN.md, sections 4.2, 8.2, 8.3 et 9.5).
$OurClsid        = '{447372CA-F60F-4FCD-B086-E9778983C8D0}'
$FxPrefix        = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},'
$FxEndpoint      = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7'
$FxEndpointModes = '{d3993a3f-99c2-4402-b5ec-a92a0367664b},7'
$ManagedValues   = @($FxEndpoint, $FxEndpointModes)
$RenderKey       = 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render'
$ProductKey      = 'SOFTWARE\OpticalVolume'
$EndpointsKey    = 'SOFTWARE\OpticalVolume\Endpoints'
$ComKeys         = @(
    'SOFTWARE\Classes\CLSID\{447372CA-F60F-4FCD-B086-E9778983C8D0}',
    'SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{447372CA-F60F-4FCD-B086-E9778983C8D0}'
)
$SimulationRoot  = 'Software\OpticalVolumeSimulation\HKLM'
$ServiceName     = 'Audiosrv'
$FollowTask      = '\OpticalVolume\Suivi'

function Wait-Enter {
    if ($Pause) { [void](Read-Host 'Appuyez sur Entrée pour fermer') }
}

# --- Élévation (hors simulation) ----------------------------------------------------------
if (-not $Simulation) {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host 'Droits administrateur nécessaires : relance avec élévation…'
        $psExe = Join-Path $PSHOME 'powershell.exe'
        try {
            Start-Process -FilePath $psExe -Verb RunAs -ArgumentList @(
                '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $PSCommandPath + '"'), '-Pause')
            exit 0
        } catch {
            Write-Host 'Élévation refusée : rien n''a été modifié.' -ForegroundColor Red
            Wait-Enter
            exit 5
        }
    }
}

# --- Accès au registre (vue 64 bits ; arbre simulé sous HKCU en simulation) ----------------
if ($Simulation) {
    $Root   = [Microsoft.Win32.RegistryKey]::OpenBaseKey('CurrentUser', 'Registry64')
    $Prefix = $SimulationRoot + '\'
    Write-Host ('Mode simulation : HKCU\' + $SimulationRoot) -ForegroundColor Cyan
} else {
    $Root   = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    $Prefix = ''
}

function Open-Key([string]$Path) {
    return $Root.OpenSubKey($Prefix + $Path, $false)
}

# FxProperties : écriture de valeurs seulement (les Administrateurs n'ont pas le droit de créer
# de sous-clé : ne jamais demander KEY_WRITE complet).
function Open-FxWritable([string]$Guid) {
    $path = $Prefix + $RenderKey + '\' + $Guid + '\FxProperties'
    if ($Simulation) { return $Root.OpenSubKey($path, $true) }
    $rights = [System.Security.AccessControl.RegistryRights]::QueryValues -bor [System.Security.AccessControl.RegistryRights]::SetValue
    return $Root.OpenSubKey($path, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, $rights)
}

function Test-HasValue($Key, [string]$Name) {
    foreach ($n in $Key.GetValueNames()) { if ($n -ieq $Name) { return $true } }
    return $false
}

function Copy-RegValue($From, $To, [string]$Name) {
    $kind = $From.GetValueKind($Name)
    $data = $From.GetValue($Name, $null, 'DoNotExpandEnvironmentNames')
    if ($kind -eq [Microsoft.Win32.RegistryValueKind]::Unknown) { $kind = [Microsoft.Win32.RegistryValueKind]::None }
    $To.SetValue($Name, $data, $kind)
}

# Vrai si le CLSID (chaîne, ou première chaîne d'une liste) a une clé InprocServer32 dans le
# vrai HKLM (lecture seule, vue 64 bits ; aussi en simulation, les effets tiers n'étant
# enregistrés que là). Une valeur vide est considérée comme restaurable telle quelle.
function Test-ClsidRestorable($Data) {
    $text = $null
    if ($Data -is [string]) { $text = $Data }
    elseif ($Data -is [string[]] -and $Data.Count -gt 0) { $text = $Data[0] }
    if ($text -eq $null -or $text.Trim() -eq '') { return $true }
    $text = $text.Trim()
    if ($text -notmatch '^\{[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\}$') { return $false }
    $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    $k = $hklm.OpenSubKey('SOFTWARE\Classes\CLSID\' + $text + '\InprocServer32', $false)
    if ($k -eq $null) { return $false }
    $k.Close()
    return $true
}

function Test-ContainsOurs($Data) {
    if ($Data -is [string]) { return $Data.IndexOf($OurClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0 }
    if ($Data -is [string[]]) { foreach ($e in $Data) { if ($e.Trim() -ieq $OurClsid) { return $true } } }
    return $false
}

$actions = 0
$errors  = 0

# --- 0. Tâche planifiée de remise en place automatique (v2) ---------------------------------
Write-Host 'Étape 0 : suppression de la tâche planifiée de remise en place automatique…'
if ($Simulation) {
    $simTask = $null
    if ($SimulationFolder) { $simTask = Join-Path $SimulationFolder 'TachePlanifiee\Suivi.xml' }
    if ($simTask -and (Test-Path -LiteralPath $simTask)) {
        Remove-Item -LiteralPath $simTask -Force
        Write-Host ('  Simulation : ' + $simTask + ' supprimé.')
        $actions++
    } else {
        Write-Host '  Simulation : aucune tâche simulée.'
    }
} else {
    $schtasks = Join-Path $env:SystemRoot 'System32\schtasks.exe'
    # PowerShell 5.1 : la sortie d'erreur d'un outil natif ne doit pas devenir une exception.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & $schtasks /Query /TN $FollowTask 2>&1 | Out-Null
    $queryCode = $LASTEXITCODE
    $deleteCode = 0
    if ($queryCode -eq 0) {
        & $schtasks /Delete /TN $FollowTask /F 2>&1 | Out-Null
        $deleteCode = $LASTEXITCODE
    }
    $ErrorActionPreference = $previousPreference
    if ($queryCode -eq 0) {
        if ($deleteCode -eq 0) {
            Write-Host ('  Tâche ' + $FollowTask + ' supprimée.')
            $actions++
        } else {
            # Sans gravité pour le son : la tâche ne fait rien une fois le module désenregistré.
            Write-Host ('  ÉCHEC de la suppression de ' + $FollowTask + ' (code ' + $deleteCode + ').') -ForegroundColor Yellow
        }
    } else {
        Write-Host '  Aucune tâche planifiée.'
    }
}

# --- 1. Sorties audio -----------------------------------------------------------------------
Write-Host 'Étape 1 : recherche d''OpticalVolume sur les sorties audio…'
$render = Open-Key $RenderKey
$guids = @()
if ($render -ne $null) { $guids = $render.GetSubKeyNames(); $render.Close() }

foreach ($guid in $guids) {
    $fxRead = Open-Key ($RenderKey + '\' + $guid + '\FxProperties')
    if ($fxRead -eq $null) { continue }
    $found = $false
    foreach ($n in $fxRead.GetValueNames()) {
        if ($n.StartsWith($FxPrefix, [StringComparison]::OrdinalIgnoreCase) -and
            (Test-ContainsOurs $fxRead.GetValue($n, $null, 'DoNotExpandEnvironmentNames'))) { $found = $true }
    }
    $fxRead.Close()
    if (-not $found) { continue }

    $name = $guid
    $props = Open-Key ($RenderKey + '\' + $guid + '\Properties')
    if ($props -eq $null -and $Simulation) {
        $props = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64').OpenSubKey($RenderKey + '\' + $guid + '\Properties')
    }
    if ($props -ne $null) {
        $n1 = $props.GetValue('{a45c254e-df1c-4efd-8020-67d146a850e0},2')
        $n2 = $props.GetValue('{b3f8fa53-0004-438e-9003-51a46e139bfc},6')
        if ($n1) { $name = "$n1 ($n2) $guid" }
        $props.Close()
    }
    Write-Host ('  Sortie ' + $name)

    try {
        $fx = Open-FxWritable $guid
        if ($fx -eq $null) { throw 'FxProperties introuvable' }
        try {
            $current = $fx.GetValue($FxEndpoint, $null, 'DoNotExpandEnvironmentNames')
            if (Test-ContainsOurs $current) {
                $backup = Open-Key ($EndpointsKey + '\' + $guid.ToLowerInvariant() + '\Backup')
                if ($backup -ne $null) {
                    $absent = $backup.GetValue('AbsentValues')
                    if ($absent -eq $null) { $absent = @() }
                    foreach ($v in $ManagedValues) {
                        if ($absent -contains $v) {
                            $fx.DeleteValue($v, $false)
                            Write-Host ('    ' + $v + ' : supprimée (absente à l''origine)')
                        } elseif (($v -eq $FxEndpoint) -and (Test-HasValue $backup $v) -and
                                  -not (Test-ClsidRestorable ($backup.GetValue($v, $null, 'DoNotExpandEnvironmentNames')))) {
                            # Effet d'origine désinstallé depuis : ne pas pointer vers un CLSID non enregistré.
                            $fx.DeleteValue($v, $false)
                            Write-Host ('    ' + $v + ' : supprimée (effet d''origine ' + $backup.GetValue($v) + ' plus enregistré)')
                        } elseif (Test-HasValue $backup $v) {
                            Copy-RegValue $backup $fx $v
                            Write-Host ('    ' + $v + ' : valeur d''origine restaurée (' + (($backup.GetValue($v, $null, 'DoNotExpandEnvironmentNames')) -join ', ') + ')')
                        } elseif ($v -eq $FxEndpoint) {
                            $fx.DeleteValue($v, $false)
                            Write-Host ('    ' + $v + ' : supprimée (sauvegarde incomplète)')
                        }
                    }
                    $backup.Close()
                } else {
                    $fx.DeleteValue($FxEndpoint, $false)
                    Write-Host ('    ' + $FxEndpoint + ' : supprimée (pas de sauvegarde)')
                }
                $actions++
            }
            # Toute autre valeur d'effet qui contiendrait encore notre CLSID.
            foreach ($n in $fx.GetValueNames()) {
                if (-not $n.StartsWith($FxPrefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
                $data = $fx.GetValue($n, $null, 'DoNotExpandEnvironmentNames')
                if (-not (Test-ContainsOurs $data)) { continue }
                if ($data -is [string[]]) {
                    $kept = @($data | Where-Object { $_.Trim() -ine $OurClsid })
                    if ($kept.Count -eq 0) { $fx.DeleteValue($n, $false) }
                    else { $fx.SetValue($n, [string[]]$kept, [Microsoft.Win32.RegistryValueKind]::MultiString) }
                    Write-Host ('    ' + $n + ' : OpticalVolume retiré de la liste')
                } else {
                    $fx.DeleteValue($n, $false)
                    Write-Host ('    ' + $n + ' : supprimée')
                }
                $actions++
            }
        } finally {
            $fx.Close()
        }
    } catch {
        Write-Host ('    ÉCHEC : ' + $_.Exception.Message) -ForegroundColor Red
        $errors++
    }
}
if ($actions -eq 0 -and $errors -eq 0) { Write-Host '  Aucune sortie ne contient OpticalVolume.' }

# --- 2. Service audio -------------------------------------------------------------------------
Write-Host 'Étape 2 : redémarrage du service audio…'
if ($Simulation) {
    Write-Host '  Simulation : service audio non redémarré.'
} elseif ($errors -gt 0) {
    Write-Host '  Ignoré : des sorties n''ont pas pu être nettoyées.' -ForegroundColor Yellow
} else {
    try {
        $svc = Get-Service -Name $ServiceName
        $dependents = @($svc.DependentServices | Where-Object { $_.Status -eq 'Running' } | ForEach-Object { $_.Name })
        Restart-Service -Name $ServiceName -Force
        foreach ($d in $dependents) {
            if ((Get-Service -Name $d).Status -eq 'Stopped') { Start-Service -Name $d -ErrorAction SilentlyContinue }
        }
        Write-Host '  Service audio redémarré.'
    } catch {
        Write-Host ('  ÉCHEC : ' + $_.Exception.Message) -ForegroundColor Red
        Write-Host '  Redémarrez Windows pour terminer.' -ForegroundColor Yellow
        $errors++
    }
}

# --- 3. Clés de registre ----------------------------------------------------------------------
Write-Host 'Étape 3 : suppression de l''enregistrement du module…'
if ($errors -gt 0) {
    # Une sortie peut encore pointer vers le module : on garde son enregistrement COM.
    Write-Host '  Ignoré : des erreurs ont eu lieu, l''enregistrement est conservé.' -ForegroundColor Yellow
} else {
    foreach ($k in ($ComKeys + $ProductKey)) {
        $existing = Open-Key $k
        if ($existing -ne $null) {
            $existing.Close()
            $Root.DeleteSubKeyTree($Prefix + $k, $false)
            Write-Host ('  Supprimée : ' + $k)
            $actions++
        }
    }
}

# --- Résumé -----------------------------------------------------------------------------------
Write-Host ''
if ($errors -eq 0) {
    Write-Host ('Terminé : ' + $actions + ' modification(s). Les fichiers de C:\Program Files\OpticalVolume et de C:\ProgramData\OpticalVolume sont conservés.') -ForegroundColor Green
    $code = 0
} else {
    Write-Host ('Terminé avec ' + $errors + ' erreur(s) et ' + $actions + ' modification(s).') -ForegroundColor Red
    $code = 1
}
Wait-Enter
exit $code
