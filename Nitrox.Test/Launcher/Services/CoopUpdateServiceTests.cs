using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Nitrox.Launcher.Models.Services;

namespace Nitrox.Launcher.Services;

[TestClass]
public class CoopUpdateServiceTests
{
    /// <summary>
    ///     Same layout as the manifest written by diag/coop-update/publish-release.sh.
    /// </summary>
    private const string MANIFEST = """
                                    {
                                      "commit": "0123456789abcdef0123456789abcdef01234567",
                                      "publishedAt": "2026-12-18T10:30:00+01:00",
                                      "title": "Nitrox 1.9 coop du 18/12/2026",
                                      "notes": "- Cyclope : le PRAWN amarré pendant un chargement ne le fait plus plonger",
                                      "downloads": {
                                        "windows-x64": {
                                          "url": "https://github.com/MAoDzi/Nitrox/releases/download/coop-2075-01234567/Nitrox-coop-Windows-01234567.zip",
                                          "sha256": "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08",
                                          "size": 108306214
                                        }
                                      }
                                    }
                                    """;

    [TestMethod]
    public void ParseVerified_AcceptsManifestSignedWithTheKey()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] manifest = Encoding.UTF8.GetBytes(MANIFEST);

        CoopRelease release = CoopUpdateService.ParseVerified(manifest, Sign(key, manifest), PublicKeyOf(key));

        release.Commit.Should().Be("0123456789abcdef0123456789abcdef01234567");
        release.PublishedAt.Should().Be(new DateTimeOffset(2026, 12, 18, 10, 30, 0, TimeSpan.FromHours(1)));
        release.Title.Should().Be("Nitrox 1.9 coop du 18/12/2026");
        release.Notes.Should().StartWith("- Cyclope");
        CoopDownload download = release.Downloads!["windows-x64"];
        download.Url.Should().EndWith("Nitrox-coop-Windows-01234567.zip");
        download.Sha256.Should().HaveLength(64);
        download.Size.Should().Be(108306214);
    }

    [TestMethod]
    public void ParseVerified_RejectsChangedManifest()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] manifest = Encoding.UTF8.GetBytes(MANIFEST);
        byte[] signature = Sign(key, manifest);
        byte[] changed = Encoding.UTF8.GetBytes(MANIFEST.Replace("github.com/MAoDzi", "example.com/someone"));

        Invoking(() => CoopUpdateService.ParseVerified(changed, signature, PublicKeyOf(key))).Should().Throw<CryptographicException>();
    }

    [TestMethod]
    public void ParseVerified_RejectsOtherKey()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] manifest = Encoding.UTF8.GetBytes(MANIFEST);

        Invoking(() => CoopUpdateService.ParseVerified(manifest, Sign(otherKey, manifest), PublicKeyOf(key))).Should().Throw<CryptographicException>();
    }

    [TestMethod]
    public void IsNewer_OnlyForAnotherCommitPublishedAfterThisBuild()
    {
        CoopRelease release = new()
        {
            Commit = "0123456789abcdef0123456789abcdef01234567",
            PublishedAt = new DateTimeOffset(2026, 12, 18, 10, 30, 0, TimeSpan.Zero),
            Title = "test"
        };
        DateTimeOffset before = release.PublishedAt.AddDays(-5);
        DateTimeOffset after = release.PublishedAt.AddMinutes(10);

        CoopUpdateService.IsNewer(release, "bfd99653aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", before).Should().BeTrue();
        CoopUpdateService.IsNewer(release, "0123456789ABCDEF0123456789ABCDEF01234567", before).Should().BeFalse("it is this build");
        CoopUpdateService.IsNewer(release, "bfd99653aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", after).Should().BeFalse("this build is more recent than the release");
    }

    [TestMethod]
    public async Task HasExpectedHash_ComparesSha256OfTheFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "test");
            CoopDownload download = new() { Url = "https://example.com/a.zip", Sha256 = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", Size = 4 };

            (await CoopUpdateService.HasExpectedHashAsync(path, download)).Should().BeTrue();
            (await CoopUpdateService.HasExpectedHashAsync(path, download with { Sha256 = new string('0', 64) })).Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    ///     Checks a manifest made by the publishing script against the key built into the launcher. Runs only when
    ///     <c>NITROX_COOP_TEST_MANIFEST_DIR</c> names a folder with <c>coop-update.json</c> and <c>coop-update.json.sig</c>.
    /// </summary>
    [TestMethod]
    public void PublishedManifest_IsSignedWithTheLauncherKey()
    {
        string? directory = Environment.GetEnvironmentVariable("NITROX_COOP_TEST_MANIFEST_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            Assert.Inconclusive("NITROX_COOP_TEST_MANIFEST_DIR isn't set");
        }
        byte[] manifest = File.ReadAllBytes(Path.Combine(directory, "coop-update.json"));
        byte[] signature = File.ReadAllBytes(Path.Combine(directory, "coop-update.json.sig"));
        string publicKey = (string)typeof(CoopUpdateService).GetField("PUBLIC_KEY", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        CoopRelease release = CoopUpdateService.ParseVerified(manifest, signature, publicKey);

        release.Downloads.Should().ContainKey("windows-x64");
    }

    private static byte[] Sign(ECDsa key, byte[] data) => key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    private static string PublicKeyOf(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
}
