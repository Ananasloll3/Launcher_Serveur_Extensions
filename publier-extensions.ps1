# ─────────────────────────────────────────────────────────────────────────────
#  Publie les extensions du launcher et met à jour le catalogue.
#
#  Ce dossier « Extensions » est le dépôt GitHub « Launcher_Serveur_Extensions ».
#  Le launcher lit https://raw.githubusercontent.com/<compte>/Launcher_Serveur_Extensions/main/catalogue.json
#
#  Utilisation (dans PowerShell, depuis ce dossier) :
#      .\publier-extensions.ps1          (compte Ananasloll3 par défaut)
#
#  Ce que fait le script :
#    1. fabrique chaque extension (.lsx) et chaque thème ;
#    2. écrit catalogue.json (versions, liens de téléchargement, empreintes SHA-256) ;
#    3. si GitHub CLI (« gh ») est installé : crée la release avec les .lsx,
#       puis envoie catalogue.json sur GitHub (git commit + push).
#
#  Les dossiers qui commencent par « _ » (ex : _Modele) ne sont pas publiés.
#  Les extensions d'autres auteurs ajoutées à la main dans catalogue.json sont gardées.
# ─────────────────────────────────────────────────────────────────────────────
param(
    [string]$Compte = "Ananasloll3",
    [string]$Depot = "Launcher_Serveur_Extensions",
    [string]$Tag
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

if (-not $Tag) { $Tag = "v" + (Get-Date -Format "yyyy.MM.dd-HHmm") }
$dist = Join-Path $PSScriptRoot "dist"
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Path $dist | Out-Null

function Read-Manifest([string]$lsx) {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($lsx)
    try {
        $entry = $zip.GetEntry("extension.json")
        $reader = New-Object System.IO.StreamReader($entry.Open(), [System.Text.Encoding]::UTF8)
        try { return $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
}

# ───────── 1. Extensions avec du code ─────────
$projets = Get-ChildItem -Directory | Where-Object { -not $_.Name.StartsWith("_") -and -not $_.Name.StartsWith(".") -and $_.Name -ne "Themes" -and $_.Name -ne "dist" } |
    Where-Object { Get-ChildItem $_.FullName -Filter *.csproj }
foreach ($p in $projets) {
    Write-Host "Compilation : $($p.Name)…" -ForegroundColor Cyan
    dotnet build (Get-ChildItem $p.FullName -Filter *.csproj | Select-Object -First 1).FullName -c Release -v q
    if ($LASTEXITCODE -ne 0) { throw "La compilation de $($p.Name) a échoué." }
    Get-ChildItem (Join-Path $p.FullName "bin") -Filter *.lsx | Copy-Item -Destination $dist
}

# ───────── 2. Thèmes (extension.json + theme.css) ─────────
$themes = Join-Path $PSScriptRoot "Themes"
if (Test-Path $themes) {
    foreach ($t in Get-ChildItem $themes -Directory | Where-Object { -not $_.Name.StartsWith("_") }) {
        $m = Get-Content (Join-Path $t.FullName "extension.json") -Raw -Encoding UTF8 | ConvertFrom-Json
        $out = Join-Path $dist ($m.id + ".lsx")
        [System.IO.Compression.ZipFile]::CreateFromDirectory($t.FullName, $out)
        Write-Host "Thème : $($m.id)" -ForegroundColor Cyan
    }
}

# ───────── 3. Catalogue ─────────
$catalogFile = Join-Path $PSScriptRoot "catalogue.json"
$ancien = @()
if (Test-Path $catalogFile) { $ancien = @((Get-Content $catalogFile -Raw -Encoding UTF8 | ConvertFrom-Json).extensions) }

$entrees = New-Object System.Collections.ArrayList
$publies = @{}
foreach ($lsx in Get-ChildItem $dist -Filter *.lsx | Sort-Object Name) {
    $m = Read-Manifest $lsx.FullName
    $publies[$m.id] = $true
    $sha = (Get-FileHash $lsx.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $games = @(); if ($m.games) { $games = @($m.games) }
    [void]$entrees.Add([ordered]@{
        id          = $m.id
        name        = $m.name
        description = $m.description
        author      = $m.author
        version     = $m.version
        api         = $(if ($m.api) { $m.api } else { 1 })
        type        = $(if ($m.type) { $m.type } else { "code" })
        icon        = $m.icon
        repo        = "https://github.com/$Compte/$Depot"
        download    = "https://github.com/$Compte/$Depot/releases/download/$Tag/$($lsx.Name)"
        sha256      = $sha
        official    = $true
        games       = $games
    })
}
# Extensions d'autres auteurs ajoutées à la main : gardées telles quelles
foreach ($e in $ancien) { if ($e -and -not $publies.ContainsKey($e.id)) { [void]$entrees.Add($e) } }

$json = [ordered]@{ format = 1; extensions = $entrees } | ConvertTo-Json -Depth 6
[System.IO.File]::WriteAllText($catalogFile, $json, (New-Object System.Text.UTF8Encoding $false))
Write-Host ""
Write-Host "catalogue.json : $($entrees.Count) extension(s)." -ForegroundColor Green

# ───────── 4. Envoi sur GitHub ─────────
# git et gh écrivent leurs messages sur la sortie d'erreur : on ne veut pas que PowerShell les prenne pour des erreurs
$ErrorActionPreference = "Continue"
$gh = Get-Command gh -ErrorAction SilentlyContinue
$git = Get-Command git -ErrorAction SilentlyContinue
if (-not $gh -or -not $git) {
    Write-Host ""
    Write-Host "Il manque GitHub CLI ou Git. Installe-les puis relance le script :" -ForegroundColor Yellow
    if (-not $gh)  { Write-Host "  winget install GitHub.cli" }
    if (-not $git) { Write-Host "  winget install Git.Git" }
    Write-Host "(ferme et rouvre PowerShell après l'installation)"
    exit 1
}

gh auth status *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Host "Connexion à GitHub (une seule fois)…" -ForegroundColor Cyan
    gh auth login --hostname github.com --git-protocol https --web
    if ($LASTEXITCODE -ne 0) { throw "Connexion à GitHub annulée." }
}
gh auth setup-git *> $null

# Premier lancement : relie ce dossier au dépôt GitHub sans rien écraser ici
$remote = "https://github.com/$Compte/$Depot.git"
if (-not (Test-Path (Join-Path $PSScriptRoot ".git"))) {
    Write-Host "Liaison du dossier au dépôt $Compte/$Depot…" -ForegroundColor Cyan
    git init -b main | Out-Null
    git remote add origin $remote
    git fetch origin main 2>$null
    if ($LASTEXITCODE -eq 0) { git reset --mixed origin/main | Out-Null }
}
if (-not (git config user.email)) {
    git config user.name $Compte
    git config user.email "$Compte@users.noreply.github.com"
}

# La release d'abord (les fichiers .lsx), le catalogue ensuite : il ne pointe jamais vers un fichier absent
Write-Host "Création de la release $Tag…" -ForegroundColor Cyan
# Chemins courts (dist/…) : gh coupe un chemin au premier « # », et le dossier parent peut en contenir (C#)
gh release create $Tag (Get-ChildItem $dist -Filter *.lsx | ForEach-Object { "dist/" + $_.Name }) --repo "$Compte/$Depot" --title "Extensions $Tag" --notes "Extensions du launcher (voir catalogue.json)."
if ($LASTEXITCODE -ne 0) { throw "La création de la release a échoué." }

git add -A
git commit -m "Extensions $Tag" | Out-Null
git push -u origin main
if ($LASTEXITCODE -ne 0) { throw "L'envoi sur GitHub a échoué (la release existe déjà : relance simplement le script)." }

Write-Host ""
Write-Host "Terminé ! Les launchers verront les nouvelles versions d'ici 10 minutes (ou tout de suite avec « Actualiser »)." -ForegroundColor Green
