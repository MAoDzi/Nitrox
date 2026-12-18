using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nitrox.Launcher.Models.Design;
using Nitrox.Launcher.Models.Services;
using Nitrox.Launcher.Models.Utils;
using Nitrox.Launcher.ViewModels.Abstract;
using Nitrox.Model;
using Nitrox.Model.Constants;
using Nitrox.Model.Core;
using Nitrox.Model.Helper;
using Nitrox.Model.Logger;
using Nitrox.Model.Platforms.OS.Shared;

namespace Nitrox.Launcher.ViewModels;

internal partial class UpdatesViewModel(NitroxWebsiteApiService nitroxWebsiteApi, CoopUpdateService coopUpdateService, DialogService dialogService, ServerService serverService, Func<Window> mainWindowProvider, BackupService backupService) : RoutableViewModelBase
{
    private readonly CoopUpdateService coopUpdateService = coopUpdateService;
    private readonly DialogService dialogService = dialogService;
    private readonly ServerService serverService = serverService;
    private readonly Func<Window> mainWindowProvider = mainWindowProvider;
    private readonly NitroxWebsiteApiService nitroxWebsiteApi = nitroxWebsiteApi;
    private readonly BackupService backupService = backupService;
    private CancellationTokenSource? downloadCts;
    private CoopRelease? coopRelease;

    [ObservableProperty]
    public partial double DownloadProgress { get; set; }

    [ObservableProperty]
    public partial string? DownloadStatus { get; set; }

    [ObservableProperty]
    public partial bool NewUpdateAvailable { get; set; }

    [ObservableProperty]
    public partial AvaloniaList<NitroxChangelog> NitroxChangelogs { get; set; } = [];

    [ObservableProperty]
    public partial string? OfficialVersion { get; set; }

    [ObservableProperty]
    public partial bool UsingOfficialVersion { get; set; }

    [ObservableProperty]
    public partial AvaloniaList<BackupInfo> AvailableBackups { get; set; } = [];

    [ObservableProperty]
    public partial string? Version { get; set; }
    /// <remarks>
    ///     coop-build: compares with the releases of the coop fork, never with the official version, which would replace the coop build.
    /// </remarks>
    public async Task<bool> IsNitroxUpdateAvailableAsync()
    {
        try
        {
            coopRelease = await coopUpdateService.GetLatestReleaseAsync();
            NewUpdateAvailable = CoopUpdateService.IsNewerThanThisBuild(coopRelease) && CoopUpdateService.GetDownloadForThisMachine(coopRelease) != null;
            if (NewUpdateAvailable)
            {
                Log.Info($"Coop update available: {coopRelease.Title} ({coopRelease.Commit})");
                LauncherNotifier.Warning($"Nouvelle version de Nitrox coop disponible : {coopRelease.Title}");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not check for coop updates: {ex.Message}");
            coopRelease = null;
            NewUpdateAvailable = false;
        }

        Version = $"{NitroxEnvironment.Version} coop {NitroxEnvironment.GitShortHash} ({NitroxEnvironment.BuildDate.LocalDateTime:g})";
        OfficialVersion = coopRelease?.Title ?? "-";
        // The page then says "no update" or "new update" instead of "unofficial version"
        UsingOfficialVersion = true;
        return NewUpdateAvailable;
    }

    internal override async Task ViewContentLoadAsync(CancellationToken cancellationToken = default)
    {
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try
            {
                NitroxChangelogs.Clear();
                NitroxChangelogs.AddRange(await nitroxWebsiteApi.GetChangeLogsAsync(cancellationToken)! ?? []);

                // Load available backups
                RefreshBackups();
            }
            catch (OperationCanceledException)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    LauncherNotifier.Error("Failed to fetch Nitrox changelogs");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error while trying to display Nitrox changelogs");
            }
        });
    }

    private static async Task<string> CreateUpdaterScriptAsync(string sourcePath, string destinationPath, string tempDir)
    {
        // Safety check: ensure destination path is rooted to prevent accidental file deletion
        if (!Path.IsPathRooted(destinationPath))
        {
            throw new ArgumentException("Destination path must be an absolute path", nameof(destinationPath));
        }

        string scriptPath;
        string scriptContent;
        string launcherFilePath = Path.Combine(destinationPath, Path.GetFileName(NitroxUser.ExecutableFilePath) ?? throw new Exception("Failed to get executable file name"));

        if (OperatingSystem.IsWindows())
        {
            scriptPath = Path.Combine(tempDir, "update.bat");
            scriptContent = $"""
                             @echo off
                             echo Waiting for Nitrox Launcher to close...
                             :waitloop
                             tasklist /FI "IMAGENAME eq Nitrox.Launcher.exe" 2>NUL | find /I /N "Nitrox.Launcher.exe">NUL
                             if "%ERRORLEVEL%"=="0" (
                                 timeout /t 1 /nobreak >nul
                                 goto waitloop
                             )
                             echo Cleaning old installation...
                             for %%F in ("{destinationPath}\*.dll") do del /Q "%%F" 2>nul
                             for %%F in ("{destinationPath}\*.exe") do del /Q "%%F" 2>nul
                             for %%F in ("{destinationPath}\*.json") do del /Q "%%F" 2>nul
                             for %%F in ("{destinationPath}\*.config") do del /Q "%%F" 2>nul
                             for %%F in ("{destinationPath}\*.txt") do del /Q "%%F" 2>nul
                             if exist "{destinationPath}\lib" rmdir /S /Q "{destinationPath}\lib" 2>nul
                             if exist "{destinationPath}\runtimes" rmdir /S /Q "{destinationPath}\runtimes" 2>nul
                             if exist "{destinationPath}\Resources" rmdir /S /Q "{destinationPath}\Resources" 2>nul
                             echo Installing update...
                             xcopy /E /Y /I "{sourcePath}\*" "{destinationPath}\" > "{tempDir}\update.log" 2>&1
                             if errorlevel 1 (
                                 echo. >> "{tempDir}\update.log"
                                 echo La mise a jour de Nitrox a echoue. Une copie de l'ancienne version est dans {BackupService.BackupsDirectory} >> "{tempDir}\update.log"
                                 start "" notepad "{tempDir}\update.log"
                                 exit /b 1
                             )
                             echo Starting Nitrox Launcher...
                             start "" "{launcherFilePath}"
                             exit
                             """;
        }
        else
        {
            scriptPath = Path.Combine(tempDir, "update.sh");
            scriptContent = $"""
                             #!/bin/bash
                             echo "Waiting for Nitrox Launcher to close..."
                             while pgrep -x "{NitroxConstants.LAUNCHER_APP_NAME}" > /dev/null; do
                                 sleep 1
                             done
                             echo "Cleaning old installation..."
                             rm -f "{destinationPath}"/*.dll 2>/dev/null
                             rm -f "{destinationPath}"/*.exe 2>/dev/null
                             rm -f "{destinationPath}"/*.json 2>/dev/null
                             rm -f "{destinationPath}"/*.config 2>/dev/null
                             rm -f "{destinationPath}"/*.txt 2>/dev/null
                             rm -rf "{destinationPath}/lib" 2>/dev/null
                             rm -rf "{destinationPath}/runtimes" 2>/dev/null
                             rm -rf "{destinationPath}/Resources" 2>/dev/null
                             echo "Installing update..."
                             cp -rf "{sourcePath}/"* "{destinationPath}/"
                             echo "Starting Nitrox Launcher..."
                             chmod +x "{launcherFilePath}"
                             nohup "{launcherFilePath}" >/dev/null 2>&1 &
                             """;
        }

        await File.WriteAllTextAsync(scriptPath, scriptContent);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return scriptPath;
    }

    [RelayCommand(CanExecute = nameof(CanDownloadUpdate), AllowConcurrentExecutions = false)]
    private async Task DownloadUpdate()
    {
        if (coopRelease is not { } release || CoopUpdateService.GetDownloadForThisMachine(release) is not { } download)
        {
            LauncherNotifier.Error("Aucune mise à jour coop disponible pour cet ordinateur.");
            return;
        }
        // The game loads Nitrox from this folder: its files can't be replaced while it runs
        if (ProcessEx.ProcessExists(GameInfo.Subnautica.ExeName))
        {
            await dialogService.ShowAsync<DialogBoxViewModel>(model =>
            {
                model.Title = "Ferme Subnautica d'abord";
                model.Description = "Nitrox ne peut pas se mettre à jour pendant que Subnautica est ouvert. Ferme le jeu, puis relance la mise à jour depuis la page Updates.";
                model.ButtonOptions = ButtonOptions.Ok;
            });
            return;
        }
        DialogBoxViewModel confirmResult = await dialogService.ShowAsync<DialogBoxViewModel>(model =>
        {
            model.Title = $"Installer {release.Title} ({download.Size / 1024.0 / 1024.0:F0} Mo) ?";
            model.Description = string.IsNullOrWhiteSpace(release.Notes) ? "" : $"{release.Notes.Trim()}\n\n";
            model.Description += "Nitrox va se fermer, remplacer ses fichiers puis se relancer. Une copie de la version actuelle est gardée dans les sauvegardes, en bas de la page Updates.\n\nInstaller maintenant ?";
            model.ButtonOptions = ButtonOptions.YesNo;
        });
        if (!confirmResult)
        {
            return;
        }

        DownloadProgress = 0;
        DownloadStatus = "Creating backup...";

        // Create backup before updating
        string? backupPath = await backupService.CreateBackupAsync(
            includeSaves: true,
            progress: new Progress<(int Progress, string Status)>(p =>
            {
                DownloadProgress = p.Progress * 0.1; // Backup is 10% of total progress
                DownloadStatus = p.Status;
            })
        );

        if (backupPath == null)
        {
            DialogBoxViewModel backupFailedResult = await dialogService.ShowAsync<DialogBoxViewModel>(model =>
            {
                model.Title = "Backup failed";
                model.Description = "Failed to create a backup of your current installation. Do you want to continue with the update anyway?";
                model.ButtonOptions = ButtonOptions.YesNo;
            });
            if (!backupFailedResult)
            {
                DownloadProgress = 0;
                DownloadStatus = null;
                return;
            }
        }
        else
        {
            LauncherNotifier.Success($"Backup created: {Path.GetFileName(backupPath)}");
        }

        DownloadStatus = "Starting download...";
        using (downloadCts = new CancellationTokenSource())
        {
            try
            {
                string currentDir = NitroxUser.LauncherPath ?? AppDomain.CurrentDomain.BaseDirectory;
                string tempDir = Path.Combine(Path.GetTempPath(), $"NitroxUpdate {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
                string zipPath = Path.Combine(tempDir, $"Nitrox_coop_{release.Commit[..Math.Min(8, release.Commit.Length)]}.zip");
                string extractPath = Path.Combine(tempDir, "extract");

                Directory.CreateDirectory(tempDir);

                // Download the update
                DownloadStatus = "Downloading...";
                using (HttpFileService.FileDownloader downloader = await coopUpdateService.DownloadAsync(download, downloadCts.Token))
                {
                    await foreach (long bytesRead in downloader.DownloadToFileInStepsAsync(zipPath))
                    {
                        if (downloader.SizeFromServer < 1)
                        {
                            continue;
                        }
                        DownloadProgress = (double)bytesRead / downloader.SizeFromServer * 100;
                        DownloadStatus = $"Downloading... {bytesRead / 1024.0 / 1024.0:F1} / {downloader.SizeFromServer / 1024.0 / 1024.0:F1} MB";
                    }
                }

                // The hash comes from the signed manifest: this is the zip that was published
                DownloadStatus = "Verifying download...";
                DownloadProgress = 100;
                if (!await CoopUpdateService.HasExpectedHashAsync(zipPath, download, downloadCts.Token))
                {
                    throw new Exception("The downloaded file doesn't match the published one (SHA-256 differs)");
                }

                // Extract the update
                DownloadStatus = "Extracting...";
                TryDeleteDirectory(extractPath, true);
                await ZipFile.ExtractToDirectoryAsync(zipPath, extractPath);

                // Find the Nitrox folder inside the extracted content
                string nitroxFolder = extractPath;
                string[] subDirs = Directory.GetDirectories(extractPath);
                if (subDirs.Length == 1)
                {
                    nitroxFolder = subDirs[0];
                }

                // Create the updater batch script
                string scriptFilePath = await CreateUpdaterScriptAsync(nitroxFolder, currentDir, tempDir);

                DownloadStatus = "Installing update...";
                LauncherNotifier.Success("Update downloaded successfully. Restarting to apply update...");

                // Start the updater script and exit
                using Process? script = ProcessEx.StartProcessDetached(new ProcessStartInfo
                {
                    FileName = scriptFilePath,
                    CreateNoWindow = true
                });
                mainWindowProvider().CloseByCode();
            }
            catch (OperationCanceledException)
            {
                DownloadProgress = 0;
                DownloadStatus = "Download cancelled";
                LauncherNotifier.Info("Update download cancelled.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to download or install update");
                DownloadProgress = 0;
                DownloadStatus = "Download failed";
                await dialogService.ShowErrorAsync(ex, "Update Failed", "Failed to download or install the update.");
            }
        }
    }

    private bool CanDownloadUpdate() => !CanCancelDownload() && serverService.Servers.All(s => !s.IsOnline);

    [RelayCommand(CanExecute = nameof(CanCancelDownload))]
    private void CancelDownload()
    {
        downloadCts?.Cancel();
    }

    private bool CanCancelDownload() => downloadCts is { IsCancellationRequested: false };

    [RelayCommand]
    private void RefreshBackups()
    {
        AvailableBackups.Clear();
        AvailableBackups.AddRange(backupService.GetAvailableBackups());
    }

    [RelayCommand]
    private async Task DeleteBackup(BackupInfo? backup)
    {
        if (backup == null)
        {
            return;
        }

        DialogBoxViewModel confirmResult = await dialogService.ShowAsync<DialogBoxViewModel>(model =>
        {
            model.Title = "Delete backup?";
            model.Description = $"Are you sure you want to delete the backup '{backup.FileName}'?\nThis action cannot be undone.";
            model.ButtonOptions = ButtonOptions.YesNo;
        });

        if (confirmResult && backupService.DeleteBackup(backup.FilePath))
        {
            AvailableBackups.Remove(backup);
            LauncherNotifier.Success("Backup deleted");
        }
    }

    [RelayCommand]
    private async Task RestoreBackup(BackupInfo? backup)
    {
        if (backup == null)
        {
            return;
        }

        DialogBoxViewModel confirmResult = await dialogService.ShowAsync<DialogBoxViewModel>(model =>
        {
            model.Title = "Restore backup?";
            model.Description = $"This will restore Nitrox to version {backup.Version} and overwrite your current installation.";
            if (backup.IncludesSaves)
            {
                model.Description += "\n\nThis backup includes save files which will also be restored, potentially overwriting your current saves.";
            }
            model.Description += "\n\nThe launcher will close and restart after the restore is complete.\n\nDo you want to continue?";
            model.ButtonOptions = ButtonOptions.YesNo;
        });

        if (!confirmResult)
        {
            return;
        }

        string? scriptPath = await backupService.CreateRestoreScriptAsync(backup.FilePath);
        if (scriptPath == null)
        {
            LauncherNotifier.Error("Failed to create restore script");
            return;
        }

        LauncherNotifier.Success("Restoring backup... The launcher will restart.");

        // Start the restore script and exit
        using Process? script = ProcessEx.StartProcessDetached(new ProcessStartInfo
        {
            FileName = scriptPath,
            CreateNoWindow = true
        });
        mainWindowProvider().CloseByCode();
    }

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        string backupsDir = BackupService.BackupsDirectory;
        Directory.CreateDirectory(backupsDir);

        try
        {
            OpenPath(backupsDir);
        }
        catch (Exception ex)
        {
            LauncherNotifier.Error($"Failed to open backups folder: {ex.Message}");
        }
    }
}
