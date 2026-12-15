# Mise à jour de Nitrox coop (version compilée par Alexis) sur Windows.
# Copie les fichiers modifiés du dossier "fichiers" à côté de ce script dans le dossier Nitrox installé.
# Les deux versions ci-dessous sont remplies par make-windows-zips.sh.

$ErrorActionPreference = 'Stop'
$fromVersion = '__FROM__'
$toVersion = '__TO__'
$filesDir = Join-Path $PSScriptRoot 'fichiers'

function Finish([string] $message) {
    Write-Host ''
    Write-Host $message
    Write-Host ''
    Read-Host 'Appuie sur Entrée pour fermer'
    exit
}

# Une erreur imprévue affiche son message au lieu de fermer la fenêtre
trap {
    Write-Host ''
    Write-Host "Erreur : $_"
    Read-Host 'Appuie sur Entrée pour fermer'
    exit 1
}

function Get-InstalledVersion([string] $folder) {
    $readme = Join-Path $folder 'LISEZMOI.txt'
    if (Test-Path -LiteralPath $readme) {
        $match = Select-String -Path $readme -Pattern '\(([0-9a-f]{8})\)' | Select-Object -First 1
        if ($match) { return $match.Matches[0].Groups[1].Value }
    }
    return $null
}

Write-Host "Mise à jour de Nitrox coop : $fromVersion -> $toVersion"
Write-Host ''

# 1. Nitrox et Subnautica doivent être fermés
while ($true) {
    $running = Get-Process -Name 'Nitrox.Launcher', 'Nitrox.Server.Subnautica', 'Subnautica' -ErrorAction SilentlyContinue
    if (-not $running) { break }
    Write-Host "Ferme d'abord : $(($running | Select-Object -ExpandProperty ProcessName -Unique) -join ', ')"
    Read-Host 'Puis appuie sur Entrée'
}

# 2. Trouver le dossier Nitrox installé
function Find-NitroxFolders([string[]] $roots, [int] $depth) {
    $folders = @()
    foreach ($root in ($roots | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -Unique)) {
        $folders += Get-ChildItem -LiteralPath $root -Filter 'Nitrox.Launcher.exe' -Recurse -Depth $depth -ErrorAction SilentlyContinue |
            Where-Object { Test-Path -LiteralPath (Join-Path $_.DirectoryName 'lib\net472\NitroxPatcher.dll') } |
            Where-Object { $_.DirectoryName -notlike "$PSScriptRoot*" } |
            Select-Object -ExpandProperty DirectoryName
    }
    return @($folders | Where-Object { $_ } | Select-Object -Unique)
}

Write-Host 'Recherche du dossier Nitrox...'
# @(...) : une seule réponse serait sinon un simple texte, et $found[0] sa première lettre
$found = @(Find-NitroxFolders @(
    [Environment]::GetFolderPath('MyDocuments'),
    [Environment]::GetFolderPath('Desktop'),
    (Join-Path $env:USERPROFILE 'Downloads'),
    (Join-Path $env:USERPROFILE 'OneDrive')
) 4)
if ($found.Count -eq 0) {
    $found = @(Find-NitroxFolders @($env:USERPROFILE) 3)
}

$installDir = $null
if ($found.Count -eq 1) {
    $installDir = $found[0]
} elseif ($found.Count -gt 1) {
    Write-Host 'Plusieurs dossiers Nitrox trouvés :'
    for ($i = 0; $i -lt $found.Count; $i++) {
        Write-Host "  $($i + 1). $($found[$i]) (version $(Get-InstalledVersion $found[$i]))"
    }
    $choice = Read-Host 'Numéro du dossier à mettre à jour'
    $index = 0
    if ([int]::TryParse($choice, [ref] $index) -and $index -ge 1 -and $index -le $found.Count) {
        $installDir = $found[$index - 1]
    }
} else {
    Add-Type -AssemblyName System.Windows.Forms
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = 'Choisis le dossier Nitrox (celui qui contient Nitrox.Launcher.exe)'
    if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $installDir = $dialog.SelectedPath
    }
}
if (-not $installDir -or -not (Test-Path -LiteralPath (Join-Path $installDir 'Nitrox.Launcher.exe'))) {
    Finish 'Dossier Nitrox introuvable : rien n''a été modifié.'
}
Write-Host "Dossier Nitrox : $installDir"

# 3. Vérifier la version installée
$installed = Get-InstalledVersion $installDir
if (-not $installed) { $installed = 'inconnue' }
if ($installed -eq $toVersion) {
    Finish "Nitrox est déjà à jour (version $toVersion)."
}
if ($installed -ne $fromVersion) {
    Finish "Cette mise à jour s'applique à la version $fromVersion, mais le dossier contient la version $installed. Demande le zip complet à Alexis : rien n'a été modifié."
}

# 4. Copier les fichiers modifiés
$count = 0
Get-ChildItem -LiteralPath $filesDir -Recurse -File | ForEach-Object {
    $relative = $_.FullName.Substring($filesDir.Length + 1)
    $target = Join-Path $installDir $relative
    New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
    Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    $count++
}
Write-Host "$count fichiers mis à jour."

# 5. Supprimer les journaux réseau des versions précédentes (ils pouvaient peser plusieurs gigaoctets)
$logsDir = Join-Path $env:APPDATA 'Nitrox\logs'
if (Test-Path -LiteralPath $logsDir) {
    $traces = @(Get-ChildItem -LiteralPath $logsDir -Filter 'packets-*.tsv' -File -ErrorAction SilentlyContinue)
    if ($traces.Count -gt 0) {
        $size = ($traces | Measure-Object -Property Length -Sum).Sum
        $traces | Remove-Item -Force -ErrorAction SilentlyContinue
        Write-Host ("{0} journaux réseau supprimés ({1:N0} Mo libérés)." -f $traces.Count, ($size / 1MB))
    }
}

Finish "Mise à jour terminée : Nitrox est en version $toVersion. Relance Nitrox.Launcher.exe, le haut du lanceur doit afficher $toVersion."
