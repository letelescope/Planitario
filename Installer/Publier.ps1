# Prépare une version de Planitario à diffuser :
#   1. compile l'installateur Inno Setup (si Inno Setup 6 est installé) ;
#   2. écrit manifest.json pour le dépôt des plugins NINA (somme SHA256 de la DLL comprise).
#
# Utilisation, après une compilation en Release (PowerShell, dans le dossier Installer) :
#   powershell -ExecutionPolicy Bypass -File .\Publier.ps1
#
# Ensuite, sur GitHub (fredM1968/Planitario) : créer une « release » nommée v<version> et y joindre
# Planitario.dll et Planitario-<version>-setup.exe (dossier Installer\Sortie). Le manifeste pointe vers
# la DLL de cette release : ne pas la renommer.

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$dll = Resolve-Path '..\bin\Release\net8.0-windows\Planitario.dll'
$version = [Version](Get-Item $dll).VersionInfo.FileVersion
$tag = "v$version"
$sortie = Join-Path $PSScriptRoot 'Sortie'
New-Item -ItemType Directory -Force -Path $sortie | Out-Null

Write-Host "Planitario $version ($dll)"

# 1. Installateur
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc /Q 'Planitario.iss'
    if ($LASTEXITCODE -ne 0) { throw "Échec de la compilation de l'installateur" }
    Write-Host "Installateur : $sortie\Planitario-$version-setup.exe"
} else {
    Write-Warning "Inno Setup 6 introuvable : installateur non généré (ouvre Planitario.iss dans Inno Setup)."
}

# 2. Copie de la DLL à joindre à la release, et manifeste pour le dépôt des plugins NINA
Copy-Item $dll (Join-Path $sortie 'Planitario.dll') -Force
$sha = (Get-FileHash -Algorithm SHA256 $dll).Hash

$manifest = [ordered]@{
    Name                      = 'Planitario'
    Identifier                = 'b6a3f1d2-7c4e-4a59-9e1b-3d52c8a0f417'   # = Guid de AssemblyInfo.cs
    Version                   = [ordered]@{ Major = "$($version.Major)"; Minor = "$($version.Minor)"; Patch = "$($version.Build)"; Build = "$($version.Revision)" }
    Author                    = 'Fred'
    Homepage                  = 'https://github.com/fredM1968/Planitario'
    Repository                = 'https://github.com/fredM1968/Planitario'
    License                   = 'MPL-2.0'
    LicenseURL                = 'https://www.mozilla.org/en-US/MPL/2.0/'
    ChangelogURL              = 'https://github.com/fredM1968/Planitario/releases'
    Tags                      = @('Planétarium', 'Cadrage', 'Stellarium', 'Carte du ciel')
    MinimumApplicationVersion = [ordered]@{ Major = '3'; Minor = '2'; Patch = '0'; Build = '0' }
    Descriptions              = [ordered]@{
        ShortDescription = "Planétarium léger intégré, remplace Stellarium pour l'import du cadrage."
        LongDescription  = "Planitario affiche une carte du ciel légère directement dans NINA, pensée pour les mini-PC où Stellarium est trop lourd. Il se fait passer pour Stellarium : le bouton Import de l'assistant de cadrage récupère l'objet, le centre du cadre et la rotation sans lancer Stellarium (le vrai Stellarium reste utilisable, au choix dans les options).`n`nFonctions : étoiles Hipparcos, objets du ciel profond de NINA, Voie lactée, Soleil, Lune et planètes ; cadre caméra et mosaïque synchronisés avec l'assistant de cadrage ; réticule du télescope, pointer / centrer, ajout aux séquenceurs ; horizon local .hrz ; trajectoire de la nuit avec méridien et retournement ; outils Sélection d'objets et Courbe de hauteur.`n`nCrédits : étoiles HYG v4.1 (David Nash, CC BY-SA 4.0), Voie lactée d3-celestial (Olaf Frohn, BSD-3-Clause), calculs d'après Jean Meeus et Paul Schlyter."
        FeaturedImageURL = ''
        ScreenshotURL    = ''
        AltScreenshotURL = ''
    }
    Installer                 = [ordered]@{
        URL          = "https://github.com/fredM1968/Planitario/releases/download/$tag/Planitario.dll"
        Type         = 'DLL'
        Checksum     = $sha
        ChecksumType = 'SHA256'
    }
}

$json = $manifest | ConvertTo-Json -Depth 5
# UTF-8 sans BOM (attendu par le dépôt des manifestes)
[System.IO.File]::WriteAllText((Join-Path $sortie 'manifest.json'), $json, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Manifeste : $sortie\manifest.json (SHA256 $sha)"
Write-Host "Release GitHub à créer : $tag, avec Planitario.dll et l'installateur."
