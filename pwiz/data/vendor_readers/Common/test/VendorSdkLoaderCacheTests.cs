using System.Diagnostics;
using System.Security.Cryptography;

namespace Pwiz.Vendor.Common.Tests;

/// <summary>
/// The on-disk cache <see cref="VendorSdkLoader.EnsureExtracted(VendorSdkPin)"/> maintains.
/// Every test places the archive in the cache itself, where a download would have put it, so
/// nothing here touches the network.
/// </summary>
[TestClass]
[DoNotParallelize] // the loader's cache root is process-wide
public class VendorSdkLoaderCacheTests
{
    // The fixed licence-agreement password the loader extracts with.
    private const string ARCHIVE_PASSWORD = "i-agree-to-the-vendor-licenses";
    // Never fetched; .invalid cannot resolve, so a test that did try would fail at once.
    private const string UNREACHABLE_URL = "https://vendor-sdk.invalid/never-downloaded.7z";

    private string _scratch = null!;
    private string _cacheRoot = null!;

    [TestInitialize]
    public void Setup()
    {
        _scratch = Path.Combine(Path.GetTempPath(), "VendorSdkLoaderCacheTests-" + Guid.NewGuid().ToString("N"));
        _cacheRoot = Path.Combine(_scratch, "cache");
        Directory.CreateDirectory(_cacheRoot);
        VendorSdkLoader.ResetForTests(_cacheRoot);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort; it is under the temp directory.
        }
    }

    /// <summary>
    /// The downloaded archive used to stay beside its extracted copy for good, doubling the
    /// cache. Once the marker is written nothing reads it again, so it goes.
    /// </summary>
    [TestMethod]
    public void EnsureExtracted_DeletesTheArchiveOnceExtracted()
    {
        var pin = PlaceArchive("TestVendor", "0123456789ab", "TestVendor.Sdk.dll");

        string dir = VendorSdkLoader.EnsureExtracted(pin);

        Assert.AreEqual(Path.Combine(_cacheRoot, "TestVendor-0123456789ab"), dir);
        Assert.IsTrue(File.Exists(Path.Combine(dir, "TestVendor.Sdk.dll")), "the SDK should be extracted and flattened");
        Assert.IsTrue(File.Exists(Path.Combine(dir, ".ok")), "the extraction marker should be written");
        Assert.IsFalse(File.Exists(dir + ".7z"), "the archive should be deleted once extracted");

        // A later process finds the marker and needs neither the archive nor the network.
        VendorSdkLoader.ResetForTests(_cacheRoot);
        Assert.AreEqual(dir, VendorSdkLoader.EnsureExtracted(pin));
    }

    /// <summary>
    /// Archives earlier runs and other versions left behind go too, but only those whose
    /// extraction finished: one without its marker may be mid-extraction in another process.
    /// Extracted directories themselves are never pruned, because a side-by-side install may
    /// still use them.
    /// </summary>
    [TestMethod]
    public void EnsureExtracted_DeletesOnlyTheArchivesWhoseExtractionFinished()
    {
        string finished = PlaceLeftover("Thermo-111111111111", withMarker: true);
        string unfinished = PlaceLeftover("Waters-222222222222", withMarker: false);
        string orphan = Path.Combine(_cacheRoot, "Agilent-333333333333.7z");
        File.WriteAllText(orphan, "no directory beside this one");

        VendorSdkLoader.EnsureExtracted(PlaceArchive("TestVendor", "0123456789ab", "TestVendor.Sdk.dll"));

        Assert.IsFalse(File.Exists(finished + ".7z"), "an archive whose extraction finished should be deleted");
        Assert.IsTrue(Directory.Exists(finished), "an extracted directory should never be pruned");
        Assert.IsTrue(File.Exists(unfinished + ".7z"), "an archive with no marker may still be in use");
        Assert.IsTrue(File.Exists(orphan), "an archive with no directory may still be in use");
    }

    /// <summary>
    /// Another process extracting the same version holds its lock file. EnsureExtracted has to
    /// wait for it and then use its result: by the time it gets the lock the archive is gone,
    /// so reading it, or trying to download it again, would fail.
    /// </summary>
    [TestMethod]
    public void EnsureExtracted_WaitsForAnotherProcessExtractingTheSameVersion()
    {
        var pin = PlaceArchive("TestVendor", "0123456789ab", "TestVendor.Sdk.dll");
        string dir = Path.Combine(_cacheRoot, "TestVendor-0123456789ab");

        Task<string> waiting;
        using (new FileStream(dir + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            waiting = Task.Run(() => VendorSdkLoader.EnsureExtracted(pin));
            Assert.IsFalse(waiting.Wait(TimeSpan.FromSeconds(1)), "EnsureExtracted should wait while the lock is held");

            // What the other process does before it lets go.
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, ".ok"), "extracted by the other process");
            File.Delete(dir + ".7z");
        }

        Assert.AreEqual(dir, waiting.Result);
    }

    /// <summary>Simultaneous first uses of one SDK from several threads extract it once.</summary>
    [TestMethod]
    public void EnsureExtracted_FromManyThreadsAtOnce_ExtractsOnce()
    {
        var pin = PlaceArchive("TestVendor", "0123456789ab", "TestVendor.Sdk.dll");
        const int threads = 8;
        using var start = new Barrier(threads);

        var results = Enumerable.Range(0, threads)
            .Select(_ => Task.Factory.StartNew(() =>
            {
                start.SignalAndWait();
                return VendorSdkLoader.EnsureExtracted(pin);
            }, TaskCreationOptions.LongRunning))
            .ToArray();
        Task.WaitAll(results);

        string dir = Path.Combine(_cacheRoot, "TestVendor-0123456789ab");
        Assert.IsTrue(results.All(t => t.Result == dir), "every thread should get the extracted directory");
        Assert.IsTrue(File.Exists(Path.Combine(dir, "TestVendor.Sdk.dll")));
        Assert.IsFalse(File.Exists(dir + ".7z"), "the archive should be deleted once extracted");
    }

    /// <summary>Creates <c>&lt;name&gt;-&lt;version&gt;.7z</c> in the cache, laid out like a
    /// vendor archive, and returns a pin for it.</summary>
    private VendorSdkPin PlaceArchive(string name, string version, string dllName)
    {
        string payload = Path.Combine(_scratch, "payload-" + name);
        string sdkDir = Path.Combine(payload, "vendor_api", name, "x64");
        Directory.CreateDirectory(sdkDir);
        File.WriteAllText(Path.Combine(sdkDir, dllName), "not really a DLL");

        string archive = Path.Combine(_cacheRoot, $"{name}-{version}.7z");
        string sevenZip = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "7za.exe" : "7zz");
        Assert.IsTrue(File.Exists(sevenZip), $"{sevenZip} should be copied beside the tests by Vendor.Common");
        var psi = new ProcessStartInfo(sevenZip)
        {
            WorkingDirectory = payload,
            ArgumentList = { "a", "-t7z", $"-p{ARCHIVE_PASSWORD}", archive, "vendor_api" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using (var proc = Process.Start(psi)!)
        {
            var stderr = proc.StandardError.ReadToEndAsync();
            string stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            Assert.AreEqual(0, proc.ExitCode, $"7-Zip could not build the test archive: {stdout} {stderr.Result}");
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
        return new VendorSdkPin(name, version, UNREACHABLE_URL, sha256, new[] { name + "." });
    }

    /// <summary>A cache entry from an earlier run: an archive and its directory.</summary>
    private string PlaceLeftover(string entryName, bool withMarker)
    {
        string dir = Path.Combine(_cacheRoot, entryName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(dir + ".7z", "an earlier download");
        if (withMarker)
            File.WriteAllText(Path.Combine(dir, ".ok"), "extracted");
        return dir;
    }
}
