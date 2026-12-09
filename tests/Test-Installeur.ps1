<#
.SYNOPSIS
    Contrôle statique de l'installeur d'OpticalVolume (docs/DESIGN-V2.md § 8.1).

.DESCRIPTION
    N'installe rien et ne lance jamais le setup produit. Vérifie :
      - version.txt (format x.y.z) ;
      - les gardes du script Inno : ISCC rend 2 sans OvVersion ni OvModuleDir ;
      - le setup build\installer\OpticalVolume-<version>-setup.exe : présent, plus récent que ce
        qu'il embarque, ressource de version égale à version.txt, éditeur, icône ;
      - la publication build\app : OpticalVolume.exe (version), *.pri, Assets\ (icône, logos),
        aucun fichier manquant pour l'installeur ;
      - le moteur et le module de build\x64\<Configuration> : ressource de version ;
      - le contenu de installer\OpticalVolume.iss : décisions du § 7 et du § 12.

    Code de sortie : nombre de vérifications en échec (0 = tout bon).

.PARAMETER Configuration
    Configuration du module et du moteur embarqués (Release par défaut).

.PARAMETER IsccPath
    Chemin de ISCC.exe (sinon cherché comme dans build.ps1).

.EXAMPLE
    .\tests\Test-Installeur.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$IsccPath
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$script:Failures = 0
$script:Count = 0

function Assert-True([bool]$Condition, [string]$Name, [string]$Detail = '') {
    $script:Count++
    if ($Condition) {
        Write-Host "  OK    $Name" -ForegroundColor Green
    } else {
        $script:Failures++
        if ($Detail) { $Name = "$Name ($Detail)" }
        Write-Host "  ÉCHEC $Name" -ForegroundColor Red
    }
}

function Find-Iscc {
    $candidates = @()
    if ($IsccPath) { $candidates += $IsccPath }
    $candidates += @((Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
                     (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
                     (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'))
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

# Lance ISCC et rend son code de sortie (sortie console ignorée).
function Invoke-Iscc([string]$Iscc, [string[]]$Arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Iscc @Arguments 2>&1 | Out-Null
        return $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
}

Add-Type -Namespace OvTest -Name Shell -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public static extern uint ExtractIconExW(string file, int index, System.IntPtr[] large, System.IntPtr[] small, uint count);
'@

$iss = Join-Path $Root 'installer\OpticalVolume.iss'
$appDir = Join-Path $Root 'build\app'
$outDir = Join-Path $Root "build\x64\$Configuration"

Write-Host "Version"
$versionFile = Join-Path $Root 'version.txt'
$version = ''
if (Test-Path $versionFile) { $version = (Get-Content $versionFile -Raw).Trim() }
Assert-True ($version -match '^\d+\.\d+\.\d+$') "version.txt au format x.y.z" "lu « $version »"
$quad = "$version.0"
$setup = Join-Path $Root "build\installer\OpticalVolume-$version-setup.exe"

Write-Host "Script Inno ($iss)"
Assert-True (Test-Path $iss) 'installer\OpticalVolume.iss présent'
$text = ''
if (Test-Path $iss) {
    $bytes = [IO.File]::ReadAllBytes($iss)
    Assert-True ($bytes.Length -gt 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) 'encodé en UTF-8 avec BOM'
    $text = [IO.File]::ReadAllText($iss, [Text.Encoding]::UTF8)
}
$expected = @(
    @('#define OvAppId   "{683A153D-C844-4D66-BA82-0B39E1922CEE}"', 'AppId identique à celui que lit l''appli'),
    @('AppId={{#OvAppId}', 'AppId tiré de OvAppId'),
    @('AppPublisher=NeySlim', 'éditeur NeySlim (§ 12, point 7)'),
    @('PrivilegesRequired=admin', 'installeur élevé'),
    @('DefaultDirName={autopf}\OpticalVolume', 'dossier fixe Program Files\OpticalVolume'),
    @('DisableDirPage=yes', 'pas de choix de dossier'),
    @('ArchitecturesInstallIn64BitMode=x64compatible', 'mode 64 bits'),
    @('WizardStyle=modern dynamic', 'style modern dynamic'),
    @('Name: "en"; MessagesFile: "compiler:Default.isl"', 'anglais, langue par défaut'),
    @('MessagesFile: "compiler:Languages\French.isl"', 'français'),
    @('LanguageDetectionMethod=uilanguage', 'langue choisie d''après celle de Windows'),
    @('ShowLanguageDialog=no', 'pas de page de choix de la langue'),
    @('Comment: "{cm:OvCommentaire}"', 'commentaire du raccourci traduit'),
    @('SetupIconFile={#OvLogo}\OpticalVolume.ico', 'icône du setup'),
    @('Inno-145.png', 'images de l''assistant selon le DPI'),
    @('AppMutex=OpticalVolume.Interface,Global\OpticalVolume.Moteur', 'AppMutex : appli et moteur'),
    @('Excludes: "*.pdb"', 'les .pdb ne sont pas installés'),
    @('DestDir: "{app}\Module\{#OvModuleDir}"; Flags: onlyifdoesntexist uninsrestartdelete', 'module dans Module\<version>-<sha8>'),
    @('/register "', 'enregistrement par le moteur après la copie'),
    @('"restartAudioRecommended":true', 'lecture du résultat JSON'),
    @('Flags: postinstall runascurrentuser runhidden waituntilterminated skipifsilent; Check: OvRedemarrageRecommande', 'case « Redémarrer le son » si recommandé'),
    @('CurUninstallStep = usUninstall', 'désinstallation : moteur à l''étape usUninstall'),
    @('''/uninstall /quiet''', 'désinstallation : /uninstall'),
    @(';secours;sauvegardes;', 'Secours et Sauvegardes conservés (§ 12, point 5)'),
    @('''conserve;''', 'Conserve gardé si le moteur rend 10'),
    @('Source: "{#OvRoot}\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"', 'LICENSE installé (LICENSE.txt)'),
    @('Source: "{#OvRoot}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"', 'THIRD-PARTY-NOTICES.txt installé'),
    @('Source: "{#OvRoot}\licenses\*"; DestDir: "{app}\licenses"', 'dossier licenses installé')
)
foreach ($e in $expected) {
    Assert-True ($text.Contains($e[0])) $e[1] "attendu : $($e[0])"
}
# Code 8 à /uninstall : sorties rétablies, son non redémarré. Nettoyage normal et message
# « redémarrez Windows », pas le message d'échec.
$code8 = "(?s)else if Code = 8 then begin\s*\{[^}]*\}\s*NettoyerDonnees\(DossiersGardes\);\s*" +
         "if not UninstallSilent then\s*MsgBox\(CustomMessage\('OvDesinstRedemarrer'\), mbInformation, MB_OK\);\s*end else if Code = 10"
Assert-True ($text -match $code8) 'désinstallation : code 8 traité à part (nettoyage normal, « redémarrez Windows »)'
Assert-True (-not $text.Contains('RegDeleteKeyIncludingSubkeys')) 'aucune suppression de clé de registre par Inno'
# Langues : « en » en premier (langue par défaut), chaque message propre au script dans les deux
# langues, et tout message cité par {cm:…} ou CustomMessage('…') défini.
$langues = @([regex]::Matches($text, '(?m)^Name: "(\w+)"; MessagesFile:') | ForEach-Object { $_.Groups[1].Value })
Assert-True (($langues -join ',') -eq 'en,fr') '[Languages] : en puis fr' ($langues -join ',')
$messagesEn = @([regex]::Matches($text, '(?m)^en\.(\w+)=') | ForEach-Object { $_.Groups[1].Value } | Sort-Object)
$messagesFr = @([regex]::Matches($text, '(?m)^fr\.(\w+)=') | ForEach-Object { $_.Groups[1].Value } | Sort-Object)
Assert-True ($messagesEn.Count -gt 0 -and (($messagesEn -join ',') -eq ($messagesFr -join ','))) "CustomMessages : mêmes noms en anglais et en français ($($messagesEn.Count))" ("en : " + ($messagesEn -join ',') + " ; fr : " + ($messagesFr -join ','))
$cites = @([regex]::Matches($text, '\{cm:(\w+)\}|CustomMessage\(''(\w+)''\)') | ForEach-Object { "$($_.Groups[1].Value)$($_.Groups[2].Value)" } | Sort-Object -Unique)
$absents = @($cites | Where-Object { $messagesEn -notcontains $_ })
Assert-True ($cites.Count -gt 0 -and $absents.Count -eq 0) "messages cités par le script tous définis ($($cites.Count))" ($absents -join ', ')
$enLignes = @([regex]::Matches($text, '(?m)^en\.\w+=(.*)$') | ForEach-Object { $_.Groups[1].Value })
$accents = @($enLignes | Where-Object { $_ -match '[àâçéèêëîïôûùüÿœÀÂÇÉÈÊËÎÏÔÛÙÜ«»]' })
Assert-True ($accents.Count -eq 0) 'messages anglais sans accent ni guillemet français' ($accents -join ' | ')
foreach ($nom in $messagesEn) {
    $en = [regex]::Match($text, "(?m)^en\.$nom=(.*)$").Groups[1].Value
    $fr = [regex]::Match($text, "(?m)^fr\.$nom=(.*)$").Groups[1].Value
    $pe = (@([regex]::Matches($en, '%\d') | ForEach-Object Value | Sort-Object -Unique)) -join ''
    $pf = (@([regex]::Matches($fr, '%\d') | ForEach-Object Value | Sort-Object -Unique)) -join ''
    Assert-True ($pe -eq $pf) "$nom : mêmes paramètres %1, %2… dans les deux langues" "en « $pe », fr « $pf »"
}
# Une ligne de [Code] qui commence par « [ » serait prise pour une section par ISCC.
$codePart = ''
$i = $text.IndexOf('[Code]')
if ($i -ge 0) { $codePart = $text.Substring($i + 6) }
Assert-True (-not ($codePart -match '(?m)^\s*\[')) '[Code] : aucune ligne ne commence par « [ »'

$iscc = Find-Iscc
Assert-True ($null -ne $iscc) 'ISCC.exe trouvé'
if ($iscc) {
    Write-Host "Gardes du préprocesseur ($iscc)"
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('OvTestInstalleur-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $code = Invoke-Iscc $iscc @('/Q', "/DOvModuleDir=$version-00000000", "/DOvRoot=$Root", "/O$tmp", $iss)
        Assert-True ($code -eq 2) 'sans OvVersion : ISCC rend 2' "code $code"
        $code = Invoke-Iscc $iscc @('/Q', "/DOvVersion=$version", "/DOvRoot=$Root", "/O$tmp", $iss)
        Assert-True ($code -eq 2) 'sans OvModuleDir : ISCC rend 2' "code $code"
        Assert-True (@(Get-ChildItem $tmp -File).Count -eq 0) 'aucun setup produit par ces essais'
    } finally {
        Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
    }
}

Write-Host "Setup ($setup)"
Assert-True (Test-Path $setup) 'setup présent'
if (Test-Path $setup) {
    $item = Get-Item $setup
    $vi = $item.VersionInfo
    Assert-True ($item.Length -gt 5MB) 'taille plausible (> 5 Mo)' "$($item.Length) octets"
    Assert-True ($vi.FileMajorPart -eq [int]($version.Split('.')[0]) -and $vi.FileMinorPart -eq [int]($version.Split('.')[1]) -and
                 $vi.FileBuildPart -eq [int]($version.Split('.')[2]) -and $vi.FilePrivatePart -eq 0) "version de fichier $quad" "$($vi.FileMajorPart).$($vi.FileMinorPart).$($vi.FileBuildPart).$($vi.FilePrivatePart)"
    Assert-True ("$($vi.ProductVersion)".Trim() -eq $version) "ProductVersion = $version" "« $($vi.ProductVersion) »"
    Assert-True ("$($vi.FileVersion)".Trim() -eq $version) "FileVersion = $version" "« $($vi.FileVersion) »"
    Assert-True ("$($vi.ProductName)".Trim() -eq 'OpticalVolume') 'ProductName = OpticalVolume' "« $($vi.ProductName) »"
    Assert-True ("$($vi.CompanyName)".Trim() -eq 'NeySlim') 'CompanyName = NeySlim' "« $($vi.CompanyName) »"
    $icons = [OvTest.Shell]::ExtractIconExW($setup, -1, $null, $null, 0)
    Assert-True ($icons -ge 1) 'icône présente dans le setup' "$icons icône(s)"
    # Le setup doit être plus récent que ce qu'il embarque (sinon il est périmé).
    $inputs = @((Join-Path $outDir 'OpticalVolumeApo.dll'), (Join-Path $outDir 'OpticalVolumeMoteur.exe'),
                (Join-Path $appDir 'OpticalVolume.exe'), $iss)
    $stale = @($inputs | Where-Object { (Test-Path $_) -and (Get-Item $_).LastWriteTimeUtc -gt $item.LastWriteTimeUtc })
    Assert-True ($stale.Count -eq 0) 'setup plus récent que le module, le moteur, l''appli et le script' ($stale -join ', ')
}

Write-Host "Publication de l'appli ($appDir)"
$appExe = Join-Path $appDir 'OpticalVolume.exe'
Assert-True (Test-Path $appExe) 'OpticalVolume.exe présent'
if (Test-Path $appExe) {
    $vi = (Get-Item $appExe).VersionInfo
    Assert-True ("$($vi.FileVersion)".Trim() -eq $quad) "OpticalVolume.exe : FileVersion $quad" "« $($vi.FileVersion) »"
    Assert-True ("$($vi.ProductVersion)".Trim() -eq $version) "OpticalVolume.exe : ProductVersion $version" "« $($vi.ProductVersion) »"
}
$pri = @(Get-ChildItem -Path $appDir -Filter '*.pri' -File -ErrorAction SilentlyContinue)
Assert-True ($pri.Count -ge 1) 'au moins un *.pri' (($pri | ForEach-Object Name) -join ', ')
Assert-True (Test-Path (Join-Path $appDir 'OpticalVolume.pri')) 'OpticalVolume.pri (ressources de l''appli)'
foreach ($a in @('Assets\OpticalVolume.ico', 'Assets\Logo-32.png', 'Assets\Logo-64.png')) {
    Assert-True (Test-Path (Join-Path $appDir $a)) "$a présent"
}
Assert-True (-not (Test-Path (Join-Path $appDir 'OpticalVolumeMoteur.exe'))) 'pas de moteur périmé dans la publication (il vient de build\x64)'

Write-Host "Moteur et module (build\x64\$Configuration)"
$moteur = Join-Path $outDir 'OpticalVolumeMoteur.exe'
Assert-True (Test-Path $moteur) 'OpticalVolumeMoteur.exe présent'
if (Test-Path $moteur) {
    $vi = (Get-Item $moteur).VersionInfo
    Assert-True ("$($vi.FileVersion)".Trim() -eq $quad) "moteur : FileVersion $quad" "« $($vi.FileVersion) »"
    Assert-True ("$($vi.ProductVersion)".Trim() -eq $version) "moteur : ProductVersion $version" "« $($vi.ProductVersion) »"
    Assert-True ("$($vi.FileDescription)".Trim() -eq 'OpticalVolume') 'moteur : FileDescription OpticalVolume (texte de l''UAC)' "« $($vi.FileDescription) »"
    $icons = [OvTest.Shell]::ExtractIconExW($moteur, -1, $null, $null, 0)
    Assert-True ($icons -ge 1) 'moteur : icône présente' "$icons icône(s)"
}
$dll = Join-Path $outDir 'OpticalVolumeApo.dll'
Assert-True (Test-Path $dll) 'OpticalVolumeApo.dll présente'
if (Test-Path $dll) {
    $vi = (Get-Item $dll).VersionInfo
    Assert-True ("$($vi.FileVersion)".Trim() -eq $version -and $vi.FileMajorPart -eq [int]($version.Split('.')[0]) -and
                 $vi.FileMinorPart -eq [int]($version.Split('.')[1]) -and $vi.FileBuildPart -eq [int]($version.Split('.')[2])) "module : version $version" "« $($vi.FileVersion) »"
    $sha8 = (Get-FileHash -Path $dll -Algorithm SHA256).Hash.Substring(0, 8).ToLowerInvariant()
    Write-Host "  (dossier du module attendu dans le setup : Module\$version-$sha8)"
}
foreach ($f in @('secours\Retirer-OpticalVolume.ps1', 'secours\Retirer-OpticalVolume.cmd', 'assets\logo\genere\OpticalVolume.ico',
                 'LICENSE', 'THIRD-PARTY-NOTICES.txt')) {
    Assert-True (Test-Path (Join-Path $Root $f)) "$f présent"
}

Write-Host "Mentions des composants tiers"
$notices = Join-Path $Root 'THIRD-PARTY-NOTICES.txt'
$licDir = Join-Path $Root 'licenses'
if (Test-Path $notices) {
    $nt = [IO.File]::ReadAllText($notices)
    # Chaque fichier licenses\… cité existe, et chaque fichier de licenses\ est cité.
    $cites = @([regex]::Matches($nt, 'licenses\\([\w.-]+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    $presents = @(Get-ChildItem -Path $licDir -File -ErrorAction SilentlyContinue | ForEach-Object Name | Sort-Object)
    Assert-True ($cites.Count -gt 0 -and (($cites -join ',') -eq ($presents -join ','))) "licenses\ : fichiers cités = fichiers présents ($($presents.Count))" ("cités : " + ($cites -join ',') + " ; présents : " + ($presents -join ','))
    # Composants livrés : leur nom et leur version figurent dans les mentions.
    foreach ($c in @('Windows App SDK', 'WebView2', '.NET 10 runtime', 'Windows SDK for .NET', 'MSVC', 'Inno Setup')) {
        Assert-True ($nt.Contains($c)) "THIRD-PARTY-NOTICES.txt cite $c"
    }
    $assets = Join-Path $Root 'build\obj\app\project.assets.json'
    if (Test-Path $assets) {
        $libs = (Get-Content $assets -Raw | ConvertFrom-Json).libraries.PSObject.Properties.Name
        foreach ($p in @('Microsoft.WindowsAppSDK.WinUI', 'Microsoft.Web.WebView2', 'Microsoft.DotNet.ILCompiler')) {
            $v = @($libs | Where-Object { $_ -like "$p/*" } | ForEach-Object { $_.Split('/')[1] })
            Assert-True ($v.Count -eq 1 -and $nt.Contains($v[0])) "THIRD-PARTY-NOTICES.txt : version de $p à jour" ($v -join ',')
        }
    }
    if (Test-Path $setup) {
        $recents = @(@($notices, (Join-Path $Root 'LICENSE')) + @(Get-ChildItem $licDir -File | ForEach-Object FullName) |
                     Where-Object { (Get-Item $_).LastWriteTimeUtc -gt (Get-Item $setup).LastWriteTimeUtc })
        Assert-True ($recents.Count -eq 0) 'setup plus récent que LICENSE et les mentions' ($recents -join ', ')
    }
}

Write-Host ""
if ($script:Failures -eq 0) {
    Write-Host "Test-Installeur : $script:Count vérifications, toutes réussies." -ForegroundColor Green
} else {
    Write-Host "Test-Installeur : $script:Failures échec(s) sur $script:Count vérifications." -ForegroundColor Red
}
exit $script:Failures
