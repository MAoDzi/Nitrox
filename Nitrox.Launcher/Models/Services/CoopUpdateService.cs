using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Nitrox.Launcher.Models.Attributes;
using Nitrox.Launcher.Models.Serialization;
using Nitrox.Model.Core;

namespace Nitrox.Launcher.Models.Services;

/// <summary>
///     coop-build: updates come from the releases of the coop fork on GitHub instead of the Nitrox website, so an official release never
///     replaces the coop build. Each release carries a manifest (<c>coop-update.json</c>) signed with a key that only the person building the
///     coop version has; it gives the commit, the publication time and the SHA-256 of the zip for each platform. Releases are made by
///     <c>diag/coop-update/publish-release.sh</c>.
/// </summary>
[HttpService]
internal sealed class CoopUpdateService
{
    public const string DEFAULT_MANIFEST_URL = "https://github.com/MAoDzi/Nitrox/releases/latest/download/coop-update.json";

    /// <summary>
    ///     Overrides the manifest address, to test with a local server.
    /// </summary>
    public const string MANIFEST_URL_ENV_KEY = "NITROX_COOP_UPDATE_URL";

    /// <summary>
    ///     ECDSA P-256 public key (SubjectPublicKeyInfo, base64) of the key that signs the manifests.
    /// </summary>
    private const string PUBLIC_KEY = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE5rmFrFSusfRxP32R0gyHj/iP5Yl2p36tVoDZmc/ti3NSf37qj3zAIKgxjrRDaYUpQsXPito6CLz9m/xIgBv+RQ==";

    private readonly HttpClient httpClient;
    private readonly HttpFileService httpFileService;

    public CoopUpdateService(HttpClient httpClient, HttpFileService httpFileService)
    {
        this.httpClient = httpClient;
        this.httpFileService = httpFileService;
        // The launcher's default caches GET responses on disk for a day: a new release would show up a day late
        this.httpClient.DefaultRequestHeaders.CacheControl = null;
    }

    public static string ManifestUrl => Environment.GetEnvironmentVariable(MANIFEST_URL_ENV_KEY) is { Length: > 0 } url ? url : DEFAULT_MANIFEST_URL;

    /// <summary>
    ///     Key of this machine in <see cref="CoopRelease.Downloads" />, like <c>windows-x64</c>.
    /// </summary>
    public static string PlatformKey => $"{NitroxEnvironment.PlatformName}-{NitroxEnvironment.ArchitectureName}";

    /// <summary>
    ///     Gets the latest release, or throws if it can't be fetched or its signature is wrong.
    /// </summary>
    public async Task<CoopRelease> GetLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        string manifestUrl = ManifestUrl;
        byte[] manifest = await httpClient.GetByteArrayAsync(manifestUrl, cancellationToken);
        byte[] signature = await httpClient.GetByteArrayAsync($"{manifestUrl}.sig", cancellationToken);
        return ParseVerified(manifest, signature, PUBLIC_KEY);
    }

    public Task<HttpFileService.FileDownloader> DownloadAsync(CoopDownload download, CancellationToken cancellationToken = default) => httpFileService.GetFileAsync(download.Url, cancellationToken);

    /// <summary>
    ///     True if the release is another build than this one and was published after this one was built: a build made on the publishing
    ///     machine after the release isn't offered an older version.
    /// </summary>
    public static bool IsNewerThanThisBuild(CoopRelease release) => IsNewer(release, NitroxEnvironment.GitHash, NitroxEnvironment.BuildDate);

    internal static bool IsNewer(CoopRelease release, string currentCommit, DateTimeOffset currentBuildDate) =>
        !string.Equals(release.Commit, currentCommit, StringComparison.OrdinalIgnoreCase) && release.PublishedAt > currentBuildDate;

    public static CoopDownload? GetDownloadForThisMachine(CoopRelease release) => release.Downloads?.GetValueOrDefault(PlatformKey);

    internal static CoopRelease ParseVerified(byte[] manifest, byte[] signature, string publicKey)
    {
        using ECDsa key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        if (!key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
        {
            throw new CryptographicException("The update information isn't signed with the coop key");
        }
        return JsonSerializer.Deserialize(manifest, LauncherJsonSerializerContext.Default.CoopRelease) ?? throw new InvalidDataException("The update information is empty");
    }

    public static async Task<bool> HasExpectedHashAsync(string filePath, CoopDownload download, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(filePath);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return string.Equals(Convert.ToHexString(hash), download.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record CoopRelease
{
    [JsonPropertyName("commit")]
    public required string Commit { get; init; }

    [JsonPropertyName("publishedAt")]
    public required DateTimeOffset PublishedAt { get; init; }

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("notes")]
    public string? Notes { get; init; }

    /// <summary>
    ///     Zip of the whole Nitrox folder for each platform, by <see cref="CoopUpdateService.PlatformKey" />.
    /// </summary>
    [JsonPropertyName("downloads")]
    public Dictionary<string, CoopDownload>? Downloads { get; init; }
}

public sealed record CoopDownload
{
    [JsonPropertyName("url")]
    public required string Url { get; init; }

    [JsonPropertyName("sha256")]
    public required string Sha256 { get; init; }

    [JsonPropertyName("size")]
    public required long Size { get; init; }
}
