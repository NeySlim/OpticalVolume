<#
.SYNOPSIS
    Régénère le logo d'OpticalVolume : PNG et icône multi-résolution (docs/DESIGN-V2.md § 6.4).

.DESCRIPTION
    1. Rend assets\logo\OpticalVolume.svg et assets\logo\OpticalVolume-petit.svg à 1024 × 1024,
       sur fond transparent, avec Edge sans fenêtre (profil temporaire, jamais celui de
       l'utilisateur).
    2. Réduit ces rendus avec System.Drawing (inclus dans .NET Framework 4.8) :
       16 à 32 depuis la variante petite ; 40 à 256 et les images d'Inno depuis le logo
       principal.
    3. Assemble assets\logo\genere\OpticalVolume.ico : entrées DIB 32 bits jusqu'à 128 px,
       entrée PNG pour 256 px (forme la plus compatible avec rc, csc /win32icon et Windows).
    4. Contrôle l'icône (System.Drawing.Icon à chaque taille) et affiche le SHA-256 de chaque
       fichier produit.

    Rien n'est installé ni écrit hors du dépôt, à part un dossier temporaire supprimé à la fin.
    Les fichiers de assets\logo\genere\ sont versionnés : la compilation n'a besoin ni d'Edge
    ni de ce script, qui ne sert que si le logo change.

.PARAMETER EdgePath
    Chemin de msedge.exe. Par défaut : recherche dans Program Files (x86), puis Program Files.

.PARAMETER Apercu
    Produit aussi build\logo\apercu.png : toutes les tailles sur fond clair et sur fond sombre,
    à l'échelle 1 et agrandies (pixels visibles), pour la relecture visuelle.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\Build-Logo.ps1 -Apercu
#>
[CmdletBinding()]
param(
    [string]$EdgePath,

    [switch]$Apercu
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

$Root = Split-Path -Parent $PSScriptRoot
$LogoDir = Join-Path $Root 'assets\logo'
$OutDir = Join-Path $LogoDir 'genere'
$SvgPrincipal = Join-Path $LogoDir 'OpticalVolume.svg'
$SvgPetit = Join-Path $LogoDir 'OpticalVolume-petit.svg'

# Taille du rendu vectoriel, avant réduction.
$RenduTaille = 1024
# Tailles produites depuis la variante petite (arc épais, gros bouton, lumière de 2 × 2 px à 16 px).
$TaillesPetites = @(16, 20, 24, 32)
# Tailles produites depuis le logo principal.
$TaillesPrincipales = @(40, 48, 64, 96, 128, 256)
# Images de l'assistant Inno (WizardSmallImageFile, choix selon le DPI).
$TaillesInno = @(58, 72, 87, 116, 145)
# Contenu de l'icône, dans l'ordre des entrées.
$TaillesIco = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)

function Write-Step([string]$Message) {
    Write-Host "==> $Message" -ForegroundColor Cyan
}

# Trouve msedge.exe.
function Find-Edge {
    if ($EdgePath) {
        if (-not (Test-Path -LiteralPath $EdgePath -PathType Leaf)) { throw "Edge introuvable : $EdgePath" }
        return $EdgePath
    }
    $candidats = @()
    if (${env:ProgramFiles(x86)}) { $candidats += Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe' }
    if ($env:ProgramFiles) { $candidats += Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe' }
    foreach ($c in $candidats) {
        if (Test-Path -LiteralPath $c -PathType Leaf) { return $c }
    }
    throw 'Edge (msedge.exe) introuvable ; indiquez-le avec -EdgePath.'
}

# Rend un SVG en PNG carré de $RenduTaille pixels, fond transparent, avec Edge sans fenêtre.
function Invoke-RenduSvg([string]$Edge, [string]$Svg, [string]$Png, [string]$Profil) {
    if (-not (Test-Path -LiteralPath $Svg -PathType Leaf)) { throw "SVG introuvable : $Svg" }
    if (Test-Path -LiteralPath $Png) { Remove-Item -LiteralPath $Png -Force }
    $url = ([Uri](Resolve-Path -LiteralPath $Svg).ProviderPath).AbsoluteUri
    $arguments = @(
        '--headless=new', '--disable-gpu', '--hide-scrollbars', '--no-first-run',
        '--no-default-browser-check', '--disable-extensions', '--disable-sync',
        "--user-data-dir=`"$Profil`"",
        '--force-device-scale-factor=1',
        '--default-background-color=00000000',
        "--window-size=$RenduTaille,$RenduTaille",
        "--screenshot=`"$Png`"",
        "`"$url`""
    )
    # Edge écrit des messages sans gravité sur la sortie d'erreur : ils vont dans un fichier.
    $journal = Join-Path $Profil 'edge-sortie.txt'
    $p = Start-Process -FilePath $Edge -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden `
        -RedirectStandardError $journal -RedirectStandardOutput "$journal.out"
    # Le fichier peut apparaître un peu après la fin du processus principal.
    for ($i = 0; $i -lt 50 -and -not (Test-Path -LiteralPath $Png); $i++) { Start-Sleep -Milliseconds 100 }
    if (-not (Test-Path -LiteralPath $Png)) {
        throw "Edge n'a pas produit $Png (code $($p.ExitCode)). Voir $journal."
    }
    $b = [System.Drawing.Bitmap]::FromFile($Png)
    try {
        if ($b.Width -ne $RenduTaille -or $b.Height -ne $RenduTaille) {
            throw "Rendu de $Svg : $($b.Width) × $($b.Height) au lieu de $RenduTaille × $RenduTaille."
        }
        # Un coin doit être transparent : sinon le fond n'a pas été retiré.
        if ($b.GetPixel(0, 0).A -ne 0) { throw "Rendu de $Svg : le fond n'est pas transparent." }
    } finally {
        $b.Dispose()
    }
}

# Réduit une image source carrée à $Taille pixels (ARGB 32 bits).
function New-Reduction([System.Drawing.Bitmap]$Source, [int]$Taille) {
    $dest = New-Object System.Drawing.Bitmap($Taille, $Taille, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($dest)
    $attributs = New-Object System.Drawing.Imaging.ImageAttributes
    try {
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        # Évite l'assombrissement des bords par échantillonnage hors de l'image.
        $attributs.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
        $rect = New-Object System.Drawing.Rectangle(0, 0, $Taille, $Taille)
        $g.DrawImage($Source, $rect, 0, 0, $Source.Width, $Source.Height, [System.Drawing.GraphicsUnit]::Pixel, $attributs)
    } finally {
        $attributs.Dispose()
        $g.Dispose()
    }
    return $dest
}

# Octets BGRA d'une image 32 bits, lignes de haut en bas.
function Get-Octets([System.Drawing.Bitmap]$Image) {
    $rect = New-Object System.Drawing.Rectangle(0, 0, $Image.Width, $Image.Height)
    $data = $Image.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $ligne = $Image.Width * 4
        $octets = New-Object byte[] ($ligne * $Image.Height)
        for ($y = 0; $y -lt $Image.Height; $y++) {
            [System.Runtime.InteropServices.Marshal]::Copy([IntPtr]($data.Scan0.ToInt64() + [int64]$y * $data.Stride), $octets, $y * $ligne, $ligne)
        }
        return , $octets
    } finally {
        $Image.UnlockBits($data)
    }
}

# Entrée d'icône au format DIB : BITMAPINFOHEADER (hauteur doublée), pixels BGRA de bas en
# haut, puis masque AND (1 = pixel entièrement transparent), lignes alignées sur 32 bits.
function Get-EntreeDib([System.Drawing.Bitmap]$Image) {
    $n = $Image.Width
    $pixels = Get-Octets $Image
    $ligneMasque = [int]([Math]::Ceiling($n / 32.0) * 4)
    $masque = New-Object byte[] ($ligneMasque * $n)
    $flux = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter($flux)
    $w.Write([int]40)                 # biSize
    $w.Write([int]$n)                 # biWidth
    $w.Write([int]($n * 2))           # biHeight : couleur + masque
    $w.Write([int16]1)                # biPlanes
    $w.Write([int16]32)               # biBitCount
    $w.Write([int]0)                  # biCompression = BI_RGB
    $w.Write([int]($n * $n * 4 + $masque.Length)) # biSizeImage
    $w.Write([int]0); $w.Write([int]0) # résolution
    $w.Write([int]0); $w.Write([int]0) # couleurs utilisées, importantes
    for ($y = $n - 1; $y -ge 0; $y--) {
        $w.Write($pixels, $y * $n * 4, $n * 4)
        $ligneDib = $n - 1 - $y
        for ($x = 0; $x -lt $n; $x++) {
            if ($pixels[($y * $n + $x) * 4 + 3] -eq 0) {
                $i = $ligneDib * $ligneMasque + [int][Math]::Floor($x / 8)
                $masque[$i] = $masque[$i] -bor (0x80 -shr ($x % 8))
            }
        }
    }
    $w.Write($masque)
    $w.Flush()
    return , $flux.ToArray()
}

# Octets PNG d'une image.
function Get-OctetsPng([System.Drawing.Bitmap]$Image) {
    $flux = New-Object System.IO.MemoryStream
    $Image.Save($flux, [System.Drawing.Imaging.ImageFormat]::Png)
    return , $flux.ToArray()
}

# Écrit le fichier ICO : en-tête ICONDIR, entrées ICONDIRENTRY, puis les images à la suite.
function Write-Ico([string]$Chemin, [object[]]$Entrees) {
    $flux = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter($flux)
    $w.Write([int16]0)                # réservé
    $w.Write([int16]1)                # type : icône
    $w.Write([int16]$Entrees.Count)
    $decalage = 6 + 16 * $Entrees.Count
    foreach ($e in $Entrees) {
        $cote = if ($e.Taille -ge 256) { 0 } else { $e.Taille }
        $w.Write([byte]$cote)         # largeur (0 = 256)
        $w.Write([byte]$cote)         # hauteur (0 = 256)
        $w.Write([byte]0)             # couleurs de palette
        $w.Write([byte]0)             # réservé
        $w.Write([int16]1)            # plans
        $w.Write([int16]32)           # bits par pixel
        $w.Write([int]$e.Octets.Length)
        $w.Write([int]$decalage)
        $decalage += $e.Octets.Length
    }
    foreach ($e in $Entrees) { $w.Write([byte[]]$e.Octets) }
    $w.Flush()
    [System.IO.File]::WriteAllBytes($Chemin, $flux.ToArray())
}

# Contrôle d'une icône chargée : taille exacte, centre opaque, coin transparent.
function Test-Icone([System.Drawing.Icon]$Icone, [int]$Taille, [string]$Lecteur) {
    if ($Icone.Width -ne $Taille -or $Icone.Height -ne $Taille) {
        throw "OpticalVolume.ico ($Lecteur) : taille $Taille demandée, $($Icone.Width) × $($Icone.Height) obtenue."
    }
    $b = $Icone.ToBitmap()
    try {
        if ($b.Width -ne $Taille) { throw "OpticalVolume.ico ($Lecteur) : image de $($b.Width) px pour l'entrée $Taille." }
        if ($b.GetPixel([int]($Taille / 2), [int]($Taille / 2)).A -ne 255) {
            throw "OpticalVolume.ico ($Lecteur) : le centre de l'entrée $Taille n'est pas opaque."
        }
        if ($b.GetPixel(0, 0).A -ne 0) { throw "OpticalVolume.ico ($Lecteur) : le coin de l'entrée $Taille n'est pas transparent." }
    } finally {
        $b.Dispose()
    }
}

# Vérifie que l'icône se lit à chaque taille :
# - par le chargeur de Windows (LoadImage, LR_LOADFROMFILE), pour toutes les tailles ;
# - par System.Drawing.Icon, jusqu'à 128 px : celui de .NET Framework 4.8 ne sait pas choisir
#   une entrée de 256 px (largeur codée 0 dans l'ICONDIRENTRY) et rend celle de 128.
function Test-Ico([string]$Chemin) {
    if (-not ('OpticalVolumeLogo.Natif' -as [type])) {
        Add-Type -Namespace OpticalVolumeLogo -Name Natif -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern IntPtr LoadImage(IntPtr hinst, string name, uint type, int cx, int cy, uint flags);
[DllImport("user32.dll")]
public static extern bool DestroyIcon(IntPtr hicon);
'@
    }
    foreach ($t in $TaillesIco) {
        # IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10
        $h = [OpticalVolumeLogo.Natif]::LoadImage([IntPtr]::Zero, $Chemin, 1, $t, $t, 0x10)
        if ($h -eq [IntPtr]::Zero) { throw "OpticalVolume.ico : LoadImage refuse l'entrée $t." }
        try {
            $icone = [System.Drawing.Icon]::FromHandle($h)
            try { Test-Icone $icone $t 'LoadImage' } finally { $icone.Dispose() }
        } finally {
            [void][OpticalVolumeLogo.Natif]::DestroyIcon($h)
        }
        if ($t -le 128) {
            $icone = New-Object System.Drawing.Icon($Chemin, $t, $t)
            try { Test-Icone $icone $t 'System.Drawing.Icon' } finally { $icone.Dispose() }
        }
    }
}

# Planche de relecture : chaque taille à l'échelle 1, puis 16 à 48 agrandies (plus proche voisin),
# sur fond clair puis sur fond sombre.
function Write-Apercu([string]$Chemin, [hashtable]$Images) {
    $fonds = @([System.Drawing.Color]::FromArgb(255, 243, 243, 243), [System.Drawing.Color]::FromArgb(255, 32, 32, 32))
    $tailles = @($Images.Keys | Sort-Object { [int]$_ })
    $agrandies = @(16, 20, 24, 32, 40, 48)
    $facteur = 8
    $marge = 16
    $largeur1 = $marge
    foreach ($t in $tailles) { $largeur1 += [int]$t + $marge }
    $largeur2 = $marge
    foreach ($t in $agrandies) { $largeur2 += $t * $facteur + $marge }
    $bande = 256 + 2 * $marge + 48 * $facteur + $marge
    $largeur = [Math]::Max($largeur1, $largeur2)
    $hauteur = $bande * $fonds.Count
    $planche = New-Object System.Drawing.Bitmap($largeur, $hauteur, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($planche)
    try {
        for ($f = 0; $f -lt $fonds.Count; $f++) {
            $haut = $f * $bande
            $pinceau = New-Object System.Drawing.SolidBrush($fonds[$f])
            $g.FillRectangle($pinceau, 0, $haut, $largeur, $bande)
            $pinceau.Dispose()
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
            $x = $marge
            foreach ($t in $tailles) {
                $g.DrawImage($Images[$t], $x, $haut + $marge, [int]$t, [int]$t)
                $x += [int]$t + $marge
            }
            $x = $marge
            foreach ($t in $agrandies) {
                $g.DrawImage($Images["$t"], $x, $haut + 256 + 2 * $marge, $t * $facteur, $t * $facteur)
                $x += $t * $facteur + $marge
            }
        }
    } finally {
        $g.Dispose()
    }
    $planche.Save($Chemin, [System.Drawing.Imaging.ImageFormat]::Png)
    $planche.Dispose()
}

$edge = Find-Edge
Write-Step "Edge : $edge"

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('OpticalVolume-logo-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
$images = @{}
$sources = @()
try {
    Write-Step 'Rendu des SVG par Edge'
    $profil = Join-Path $temp 'profil'
    New-Item -ItemType Directory -Path $profil | Out-Null
    $rendus = @{}
    foreach ($nom in @('principal', 'petit')) {
        $svg = if ($nom -eq 'principal') { $SvgPrincipal } else { $SvgPetit }
        $png = Join-Path $temp "$nom.png"
        Invoke-RenduSvg $edge $svg $png $profil
        # Copie en mémoire : le fichier reste libre et le dossier temporaire peut être supprimé.
        $f = [System.Drawing.Bitmap]::FromFile($png)
        $rendus[$nom] = New-Object System.Drawing.Bitmap($f)
        $f.Dispose()
        $sources += $rendus[$nom]
    }

    Write-Step 'Réduction'
    if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }
    $produits = @()
    foreach ($t in ($TaillesPetites + $TaillesPrincipales)) {
        $source = if ($TaillesPetites -contains $t) { $rendus['petit'] } else { $rendus['principal'] }
        $images["$t"] = New-Reduction $source $t
        $chemin = Join-Path $OutDir "Logo-$t.png"
        $images["$t"].Save($chemin, [System.Drawing.Imaging.ImageFormat]::Png)
        $produits += $chemin
    }
    foreach ($t in $TaillesInno) {
        $img = New-Reduction $rendus['principal'] $t
        try {
            $chemin = Join-Path $OutDir "Inno-$t.png"
            $img.Save($chemin, [System.Drawing.Imaging.ImageFormat]::Png)
            $produits += $chemin
        } finally {
            $img.Dispose()
        }
    }

    Write-Step 'Assemblage de OpticalVolume.ico'
    $entrees = @()
    foreach ($t in $TaillesIco) {
        $octets = if ($t -ge 256) { Get-OctetsPng $images["$t"] } else { Get-EntreeDib $images["$t"] }
        $entrees += New-Object PSObject -Property @{ Taille = $t; Octets = $octets }
    }
    $ico = Join-Path $OutDir 'OpticalVolume.ico'
    Write-Ico $ico $entrees
    Test-Ico $ico
    $produits = @($ico) + $produits

    if ($Apercu) {
        $dossierApercu = Join-Path $Root 'build\logo'
        if (-not (Test-Path -LiteralPath $dossierApercu)) { New-Item -ItemType Directory -Path $dossierApercu | Out-Null }
        $cheminApercu = Join-Path $dossierApercu 'apercu.png'
        Write-Apercu $cheminApercu $images
        Write-Step "Aperçu : $cheminApercu"
    }

    Write-Step 'SHA-256 des fichiers produits'
    foreach ($p in $produits) {
        $h = (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host ("{0}  {1}" -f $h, $p.Substring($Root.Length + 1))
    }
} finally {
    foreach ($i in $images.Values) { $i.Dispose() }
    foreach ($s in $sources) { $s.Dispose() }
    # Edge peut garder le profil ouvert un court instant après sa sortie.
    for ($essai = 0; $essai -lt 60 -and (Test-Path -LiteralPath $temp); $essai++) {
        try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Milliseconds 250 }
    }
    if (Test-Path -LiteralPath $temp) { Write-Warning "Dossier temporaire non supprimé : $temp" }
}
