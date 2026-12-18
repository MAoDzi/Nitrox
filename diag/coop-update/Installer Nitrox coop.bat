<# : Installe ou met a jour Nitrox coop sur Windows : double-clique sur ce fichier.
@echo off
rem Batch and PowerShell in one file: cmd runs these lines, PowerShell sees them as a comment and runs the rest.
set "NITROX_INSTALLER=%~f0"
rem Started from inside the Nitrox folder, cmd would keep it busy and Windows would refuse to rename it
cd /d "%TEMP%"
powershell -NoProfile -ExecutionPolicy Bypass -Command "iex ([IO.File]::ReadAllText($env:NITROX_INSTALLER, [Text.Encoding]::UTF8))"
exit /b
#>

# Installs the latest Nitrox coop release from GitHub in place of the previous Nitrox folder, adds a desktop shortcut and starts it.
# Later updates come from the launcher itself (CoopUpdateService). Run again, it reinstalls or repairs.
# Saves, logs and settings live in %APPDATA%\Nitrox, not in the Nitrox folder: replacing the folder keeps them.

$ErrorActionPreference = 'Stop'
# The download progress bar of Windows PowerShell makes downloads many times slower
$ProgressPreference = 'SilentlyContinue'
$host.UI.RawUI.WindowTitle = 'Installation de Nitrox coop'
$manifestUrl = 'https://github.com/MAoDzi/Nitrox/releases/latest/download/coop-update.json'
if ($env:NITROX_COOP_UPDATE_URL) { $manifestUrl = $env:NITROX_COOP_UPDATE_URL }
$stagingName = '.nitrox-coop-installation'

function Finish([string] $message) {
    Write-Host ''
    Write-Host $message
    Write-Host ''
    Read-Host 'Appuie sur Entrée pour fermer'
    exit
}

# An unexpected error shows its message instead of closing the window. The old folder is only deleted once the new one is in place.
trap {
    Write-Host ''
    Write-Host "Erreur : $_" -ForegroundColor Red
    Write-Host ''
    Write-Host "L'installation s'est arrêtée avant la fin : ton ancien Nitrox n'a pas été supprimé."
    Write-Host "Ferme les fenêtres de l'Explorateur ouvertes sur le dossier Nitrox, puis relance ce fichier. Si ça recommence, envoie une photo de cette fenêtre à Alexis."
    Write-Host ''
    Read-Host 'Appuie sur Entrée pour fermer'
    exit 1
}

function Get-InstalledVersion([string] $folder) {
    $readme = Join-Path $folder 'LISEZMOI.txt'
    if (Test-Path -LiteralPath $readme) {
        $match = Select-String -LiteralPath $readme -Pattern '\(([0-9a-f]{8})\)' | Select-Object -First 1
        if ($match) { return $match.Matches[0].Groups[1].Value }
    }
    return $null
}

# The antivirus often holds freshly unzipped files for a few seconds: renaming their folder fails meanwhile
function Invoke-WithRetry([scriptblock] $action) {
    for ($attempt = 1; ; $attempt++) {
        try {
            & $action
            return
        } catch {
            if ($attempt -ge 5) { throw }
            Start-Sleep -Seconds 3
        }
    }
}

function Find-NitroxFolders([string[]] $roots, [int] $depth) {
    $folders = @()
    foreach ($root in ($roots | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -Unique)) {
        $folders += Get-ChildItem -LiteralPath $root -Filter 'Nitrox.Launcher.exe' -Recurse -Depth $depth -ErrorAction SilentlyContinue |
            Where-Object { Test-Path -LiteralPath (Join-Path $_.DirectoryName 'lib\net472\NitroxPatcher.dll') } |
            Where-Object { $_.DirectoryName -notlike "*\$stagingName*" -and $_.DirectoryName -notlike '* (ancienne version)*' } |
            Select-Object -ExpandProperty DirectoryName
    }
    return @($folders | Where-Object { $_ } | Select-Object -Unique)
}

Write-Host 'Installation de Nitrox coop' -ForegroundColor Cyan
Write-Host ''

# 1. Latest version (GitHub needs TLS 1.2, which older Windows don't turn on by default)
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Write-Host 'Recherche de la dernière version...'
$client = New-Object Net.WebClient
$manifest = [Text.Encoding]::UTF8.GetString($client.DownloadData($manifestUrl)) | ConvertFrom-Json
$download = $manifest.downloads.'windows-x64'
if (-not $download) {
    Finish 'La dernière version publiée ne contient pas Windows : préviens Alexis. Rien n''a été modifié.'
}
$version = $manifest.commit.Substring(0, 8)
Write-Host "Dernière version : $($manifest.title) ($version)"

# 2. Subnautica is left to the player, who may be in a game; Nitrox is closed here, after noting where it runs from
while ($true) {
    $running = @(Get-Process -Name 'Subnautica', 'Nitrox.Server.Subnautica' -ErrorAction SilentlyContinue)
    if ($running.Count -eq 0) { break }
    Write-Host "Ferme d'abord : $(($running | Select-Object -ExpandProperty ProcessName -Unique) -join ', ')" -ForegroundColor Yellow
    Read-Host 'Puis appuie sur Entrée'
}
$runningDir = $null
$runningLauncher = @(Get-Process -Name 'Nitrox.Launcher' -ErrorAction SilentlyContinue)
if ($runningLauncher.Count -gt 0) {
    if ($runningLauncher[0].Path) { $runningDir = Split-Path $runningLauncher[0].Path -Parent }
    $runningLauncher | Stop-Process -Force
    Start-Sleep -Seconds 2
}

# 3. Where the previous Nitrox is
Write-Host 'Recherche de ton dossier Nitrox...'
$documents = [Environment]::GetFolderPath('MyDocuments')
$desktop = [Environment]::GetFolderPath('Desktop')
$found = @(Find-NitroxFolders @($documents, $desktop, (Join-Path $env:USERPROFILE 'Downloads'), (Join-Path $env:USERPROFILE 'OneDrive')) 4)
if ($found.Count -eq 0) {
    $found = @(Find-NitroxFolders @($env:USERPROFILE) 3)
}
$oldDir = $null
if ($runningDir -and (Test-Path -LiteralPath (Join-Path $runningDir 'lib\net472\NitroxPatcher.dll'))) {
    # The one that was open is the one in use
    $oldDir = $runningDir
} elseif ($found.Count -eq 1) {
    $oldDir = $found[0]
} elseif ($found.Count -gt 1) {
    Write-Host 'Plusieurs dossiers Nitrox trouvés :'
    for ($i = 0; $i -lt $found.Count; $i++) {
        Write-Host "  $($i + 1). $($found[$i]) (version $(Get-InstalledVersion $found[$i]))"
    }
    $index = 0
    while (-not ([int]::TryParse((Read-Host 'Numéro du dossier à remplacer'), [ref] $index) -and $index -ge 1 -and $index -le $found.Count)) { }
    $oldDir = $found[$index - 1]
}

# Only a folder of its own is replaced: never Documents, the Desktop or a folder that isn't named after Nitrox
$userFolders = @($env:USERPROFILE, $documents, $desktop, (Join-Path $env:USERPROFILE 'Downloads'), (Join-Path $env:USERPROFILE 'OneDrive')) | ForEach-Object { $_.TrimEnd('\') }
if ($oldDir -and (((Split-Path $oldDir -Leaf) -notlike '*Nitrox*') -or ($userFolders -contains $oldDir.TrimEnd('\')))) {
    Write-Host "Ancien Nitrox trouvé dans $oldDir, mais ce dossier contient peut-être autre chose : je n'y touche pas." -ForegroundColor Yellow
    Write-Host 'Tu pourras y supprimer les fichiers de Nitrox toi-même.'
    $oldDir = $null
}
if ($oldDir) {
    $installDir = $oldDir
    Write-Host "Dossier Nitrox : $installDir (version $(Get-InstalledVersion $installDir))"
} else {
    $installDir = Join-Path $documents 'Nitrox coop'
    if ((Test-Path -LiteralPath $installDir) -and -not (Test-Path -LiteralPath (Join-Path $installDir 'Nitrox.Launcher.exe'))) {
        Finish "Le dossier $installDir existe déjà et ne contient pas Nitrox : renomme-le, puis relance ce fichier. Rien n'a été modifié."
    }
    Write-Host "Nitrox sera installé dans : $installDir"
}

$launcher = Join-Path $installDir 'Nitrox.Launcher.exe'
if ((Get-InstalledVersion $installDir) -eq $version) {
    Write-Host 'Nitrox est déjà à jour.' -ForegroundColor Green
} else {
    # 4. Download and check it against the published fingerprint
    $zipPath = Join-Path $env:TEMP 'Nitrox-coop-installation.zip'
    Write-Host ("Téléchargement ({0:N0} Mo), ça peut prendre une ou deux minutes..." -f ($download.size / 1MB))
    $client.DownloadFile($download.url, $zipPath)
    if ((Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash -ne $download.sha256) {
        Remove-Item -LiteralPath $zipPath -Force
        Finish 'Le fichier téléchargé est abîmé : relance ce fichier. Rien n''a été modifié.'
    }

    # 5. Unzip next to the Nitrox folder: on the same disk, the swap below is just renaming folders
    $parent = Split-Path $installDir -Parent
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    $staging = Join-Path $parent $stagingName
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    Write-Host 'Décompression...'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $staging)
    Remove-Item -LiteralPath $zipPath -Force
    # The zip holds the Nitrox folder
    $newDir = Get-ChildItem -LiteralPath $staging -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'Nitrox.Launcher.exe') } |
        Select-Object -First 1 -ExpandProperty FullName
    if (-not $newDir) {
        Remove-Item -LiteralPath $staging -Recurse -Force
        Finish 'Le fichier téléchargé ne contient pas Nitrox : préviens Alexis. Rien n''a été modifié.'
    }

    # 6. The old folder steps aside, the new one takes its place, then the old one is deleted
    $oldBackup = $null
    if (Test-Path -LiteralPath $installDir) {
        $oldBackup = "$installDir (ancienne version)"
        if (Test-Path -LiteralPath $oldBackup) { Remove-Item -LiteralPath $oldBackup -Recurse -Force }
        Invoke-WithRetry { Rename-Item -LiteralPath $installDir -NewName (Split-Path $oldBackup -Leaf) }
    }
    try {
        Invoke-WithRetry { Move-Item -LiteralPath $newDir -Destination $installDir }
    } catch {
        if ($oldBackup) { Rename-Item -LiteralPath $oldBackup -NewName (Split-Path $installDir -Leaf) }
        throw
    }
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    if ($oldBackup) {
        try {
            Remove-Item -LiteralPath $oldBackup -Recurse -Force
            Write-Host 'Ancienne version supprimée.'
        } catch {
            Write-Host "L'ancienne version n'a pas pu être supprimée en entier : tu peux effacer le dossier $oldBackup." -ForegroundColor Yellow
        }
    }
    Write-Host "Nouvelle version installée ($version)." -ForegroundColor Green
}

# 7. Desktop shortcut: Nitrox works without it
try {
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $desktop 'Nitrox coop.lnk'))
    $shortcut.TargetPath = $launcher
    $shortcut.WorkingDirectory = $installDir
    $shortcut.Save()
} catch {
    Write-Host "Le raccourci sur le bureau n'a pas pu être créé : lance Nitrox avec $launcher" -ForegroundColor Yellow
}

# 8. Network traces of older versions could weigh several gigabytes
$logsDir = Join-Path $env:APPDATA 'Nitrox\logs'
if (Test-Path -LiteralPath $logsDir) {
    Get-ChildItem -LiteralPath $logsDir -Filter 'packets-*.tsv' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
}

try {
    Start-Process -FilePath $launcher -WorkingDirectory $installDir
} catch {
    Finish "Nitrox est installé dans $installDir, mais il n'a pas pu s'ouvrir tout seul : double-clique sur le raccourci « Nitrox coop » du bureau."
}
Finish "C'est fini ! Nitrox coop est installé dans :`n  $installDir`nUn raccourci « Nitrox coop » est sur ton bureau, et Nitrox s'ouvre.`nLes prochaines mises à jour se feront depuis Nitrox : il te les proposera au démarrage."
