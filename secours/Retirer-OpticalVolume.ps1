<#
.SYNOPSIS
    Retire OpticalVolume de toutes les sorties audio, sans l'appli ni la DLL (script de secours).

.DESCRIPTION
    DESIGN-V2 § 3.3.1, 3.5 et 11.2.
    0. Supprime la tâche planifiée \OpticalVolume\Suivi, qui remettrait sinon OpticalVolume
       en place dès le redémarrage du son.
    1. Pour chaque sortie audio : si l'emplacement « effet de sortie » contient OpticalVolume,
       restaure les valeurs d'origine sauvegardées à l'installation (ou supprime seulement
       cette valeur s'il n'y a pas de sauvegarde), puis retire OpticalVolume de toute autre
       valeur d'effet.
    2. Redémarre le service audio Windows (Audiosrv).
    3. Supprime l'enregistrement COM du module et la clé HKLM\SOFTWARE\OpticalVolume (avec
       Endpoints, Settings, Pending, ModulePath, TraceLevel, FollowEnabled, Conserve).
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

.PARAMETER Language
    fr ou en : langue des messages. Par défaut, le français si Windows est en français (toute
    variante), l'anglais sinon.
#>
[CmdletBinding()]
param(
    [switch]$Simulation,
    [string]$SimulationFolder,
    [switch]$Pause,
    [ValidateSet('fr', 'en')]
    [string]$Language
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

# Langue des messages : celle de -Language, sinon celle de l'affichage de Windows.
if (-not $Language) {
    if ((Get-UICulture).Name -match '^fr(-|$)') { $Language = 'fr' } else { $Language = 'en' }
}
$Fr = $Language -eq 'fr'

# Texte dans la langue choisie : T 'français' 'English'.
function T([string]$Francais, [string]$English) {
    if ($Fr) { return $Francais }
    return $English
}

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
    if ($Pause) { [void](Read-Host (T 'Appuyez sur Entrée pour fermer' 'Press Enter to close')) }
}

# --- Élévation (hors simulation) ----------------------------------------------------------
if (-not $Simulation) {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host (T 'Droits administrateur nécessaires : relance avec élévation…' 'Administrator rights required: restarting with elevation…')
        $psExe = Join-Path $PSHOME 'powershell.exe'
        try {
            Start-Process -FilePath $psExe -Verb RunAs -ArgumentList @(
                '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $PSCommandPath + '"'), '-Pause', '-Language', $Language)
            exit 0
        } catch {
            Write-Host (T 'Élévation refusée : rien n''a été modifié.' 'Elevation was declined: nothing was changed.') -ForegroundColor Red
            Wait-Enter
            exit 5
        }
    }
}

# --- Accès au registre (vue 64 bits ; arbre simulé sous HKCU en simulation) ----------------
if ($Simulation) {
    $Root   = [Microsoft.Win32.RegistryKey]::OpenBaseKey('CurrentUser', 'Registry64')
    $Prefix = $SimulationRoot + '\'
    Write-Host ((T 'Mode simulation : HKCU\' 'Simulation mode: HKCU\') + $SimulationRoot) -ForegroundColor Cyan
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

# --- 0. Tâche planifiée de remise en place automatique ---------------------------------------
Write-Host (T 'Étape 0 : suppression de la tâche planifiée de remise en place automatique…' 'Step 0: deleting the scheduled task that reapplies OpticalVolume automatically…')
if ($Simulation) {
    $simTask = $null
    if ($SimulationFolder) { $simTask = Join-Path $SimulationFolder 'TachePlanifiee\Suivi.xml' }
    if ($simTask -and (Test-Path -LiteralPath $simTask)) {
        Remove-Item -LiteralPath $simTask -Force
        Write-Host (T ('  Simulation : ' + $simTask + ' supprimé.') ('  Simulation: ' + $simTask + ' deleted.'))
        $actions++
    } else {
        Write-Host (T '  Simulation : aucune tâche simulée.' '  Simulation: no simulated task.')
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
            Write-Host (T ('  Tâche ' + $FollowTask + ' supprimée.') ('  Task ' + $FollowTask + ' deleted.'))
            $actions++
        } else {
            # Sans gravité pour le son : la tâche ne fait rien une fois le module désenregistré.
            Write-Host (T ('  ÉCHEC de la suppression de ' + $FollowTask + ' (code ' + $deleteCode + ').') ('  FAILED to delete ' + $FollowTask + ' (code ' + $deleteCode + ').')) -ForegroundColor Yellow
        }
    } else {
        Write-Host (T '  Aucune tâche planifiée.' '  No scheduled task.')
    }
}

# --- 1. Sorties audio -----------------------------------------------------------------------
Write-Host (T 'Étape 1 : recherche d''OpticalVolume sur les sorties audio…' 'Step 1: looking for OpticalVolume on audio outputs…')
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
    Write-Host ((T '  Sortie ' '  Output ') + $name)

    try {
        $fx = Open-FxWritable $guid
        if ($fx -eq $null) { throw (T 'FxProperties introuvable' 'FxProperties not found') }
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
                            Write-Host ('    ' + $v + (T ' : supprimée (absente à l''origine)' ': deleted (not present originally)'))
                        } elseif (($v -eq $FxEndpoint) -and (Test-HasValue $backup $v) -and
                                  -not (Test-ClsidRestorable ($backup.GetValue($v, $null, 'DoNotExpandEnvironmentNames')))) {
                            # Effet d'origine désinstallé depuis : ne pas pointer vers un CLSID non enregistré.
                            $fx.DeleteValue($v, $false)
                            Write-Host ('    ' + $v + (T (' : supprimée (effet d''origine ' + $backup.GetValue($v) + ' plus enregistré)') (': deleted (original effect ' + $backup.GetValue($v) + ' is no longer registered)')))
                        } elseif (Test-HasValue $backup $v) {
                            Copy-RegValue $backup $fx $v
                            $origine = ($backup.GetValue($v, $null, 'DoNotExpandEnvironmentNames')) -join ', '
                            Write-Host ('    ' + $v + (T (' : valeur d''origine restaurée (' + $origine + ')') (': original value restored (' + $origine + ')')))
                        } elseif ($v -eq $FxEndpoint) {
                            $fx.DeleteValue($v, $false)
                            Write-Host ('    ' + $v + (T ' : supprimée (sauvegarde incomplète)' ': deleted (incomplete backup)'))
                        }
                    }
                    $backup.Close()
                } else {
                    $fx.DeleteValue($FxEndpoint, $false)
                    Write-Host ('    ' + $FxEndpoint + (T ' : supprimée (pas de sauvegarde)' ': deleted (no backup)'))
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
                    Write-Host ('    ' + $n + (T ' : OpticalVolume retiré de la liste' ': OpticalVolume removed from the list'))
                } else {
                    $fx.DeleteValue($n, $false)
                    Write-Host ('    ' + $n + (T ' : supprimée' ': deleted'))
                }
                $actions++
            }
        } finally {
            $fx.Close()
        }
    } catch {
        Write-Host ((T '    ÉCHEC : ' '    FAILED: ') + $_.Exception.Message) -ForegroundColor Red
        $errors++
    }
}
if ($actions -eq 0 -and $errors -eq 0) { Write-Host (T '  Aucune sortie ne contient OpticalVolume.' '  No output contains OpticalVolume.') }

# --- 2. Service audio -------------------------------------------------------------------------
Write-Host (T 'Étape 2 : redémarrage du service audio…' 'Step 2: restarting the audio service…')
if ($Simulation) {
    Write-Host (T '  Simulation : service audio non redémarré.' '  Simulation: audio service not restarted.')
} elseif ($errors -gt 0) {
    Write-Host (T '  Ignoré : des sorties n''ont pas pu être nettoyées.' '  Skipped: some outputs couldn''t be cleaned up.') -ForegroundColor Yellow
} else {
    try {
        $svc = Get-Service -Name $ServiceName
        $dependents = @($svc.DependentServices | Where-Object { $_.Status -eq 'Running' } | ForEach-Object { $_.Name })
        Restart-Service -Name $ServiceName -Force
        foreach ($d in $dependents) {
            if ((Get-Service -Name $d).Status -eq 'Stopped') { Start-Service -Name $d -ErrorAction SilentlyContinue }
        }
        Write-Host (T '  Service audio redémarré.' '  Audio service restarted.')
    } catch {
        Write-Host ((T '  ÉCHEC : ' '  FAILED: ') + $_.Exception.Message) -ForegroundColor Red
        Write-Host (T '  Redémarrez Windows pour terminer.' '  Restart Windows to finish.') -ForegroundColor Yellow
        $errors++
    }
}

# --- 3. Clés de registre ----------------------------------------------------------------------
Write-Host (T 'Étape 3 : suppression de l''enregistrement du module…' 'Step 3: removing the module registration…')
if ($errors -gt 0) {
    # Une sortie peut encore pointer vers le module : on garde son enregistrement COM.
    Write-Host (T '  Ignoré : des erreurs ont eu lieu, l''enregistrement est conservé.' '  Skipped: errors occurred, so the registration is kept.') -ForegroundColor Yellow
} else {
    foreach ($k in ($ComKeys + $ProductKey)) {
        $existing = Open-Key $k
        if ($existing -ne $null) {
            $existing.Close()
            $Root.DeleteSubKeyTree($Prefix + $k, $false)
            Write-Host ((T '  Supprimée : ' '  Deleted: ') + $k)
            $actions++
        }
    }
}

# --- Résumé -----------------------------------------------------------------------------------
Write-Host ''
if ($errors -eq 0) {
    Write-Host (T ('Terminé : ' + $actions + ' modification(s). Les fichiers de C:\Program Files\OpticalVolume et de C:\ProgramData\OpticalVolume sont conservés.') ('Done: ' + $actions + ' change(s). The files in C:\Program Files\OpticalVolume and C:\ProgramData\OpticalVolume are kept.')) -ForegroundColor Green
    $code = 0
} else {
    Write-Host (T ('Terminé avec ' + $errors + ' erreur(s) et ' + $actions + ' modification(s).') ('Finished with ' + $errors + ' error(s) and ' + $actions + ' change(s).')) -ForegroundColor Red
    $code = 1
}
Wait-Enter
exit $code
