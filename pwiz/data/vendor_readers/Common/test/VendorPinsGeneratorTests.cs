using System.Diagnostics;
using System.Text.RegularExpressions;
using Pwiz.TestHarness;

namespace Pwiz.Vendor.Common.Tests;

/// <summary>
/// build/VendorPinsGenerator, run as the built tool against throwaway git repositories.
/// </summary>
/// <remarks>
/// The pin's Version names the loader's cache directory, so it has to change exactly when the
/// archive's bytes do. It used to be the commit that last touched the archive, which TeamCity's
/// depth-1 checkouts turned into the commit being built: every build re-keyed every vendor and
/// extracted all of them again, until one agent's cache held 49 GB of identical copies.
/// </remarks>
[TestClass]
public class VendorPinsGeneratorTests
{
    private const string ARCHIVE = "vendor-archives/vendor_api_Test.7z";
    private const string GENERATED = "pwiz/data/vendor_readers/Common/VendorSdkPins.generated.cs";

    private string _scratch = null!;

    [TestInitialize]
    public void Setup()
    {
        _scratch = Path.Combine(Path.GetTempPath(), "VendorPinsGeneratorTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_scratch);
    }

    [TestCleanup]
    public void Cleanup()
    {
        // git writes its objects read-only, which Directory.Delete refuses on Windows.
        try
        {
            foreach (string file in Directory.EnumerateFiles(_scratch, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort; it is under the temp directory.
        }
    }

    [TestMethod]
    public void Version_IsTheArchiveBlobId_AndUrlNamesTheCommitThatAddedIt()
    {
        string repo = CreateRepo();

        var result = RunGenerator(repo);

        Assert.AreEqual(Git(repo, "rev-parse", "HEAD:" + ARCHIVE)[..12], result.Version);
        // With full history the URL still names the archive's own commit, not HEAD.
        StringAssert.Contains(result.Url, $"/{Git(repo, "rev-parse", "HEAD~1")}/{ARCHIVE}");
        Assert.IsFalse(result.StdOut.Contains("shallow", StringComparison.Ordinal), result.StdOut);
    }

    [TestMethod]
    public void Version_IsTheSameInAShallowClone()
    {
        string repo = CreateRepo();
        string fullVersion = RunGenerator(repo).Version;
        string shallow = Path.Combine(_scratch, "shallow");
        // file:// because a plain path makes a local clone, which ignores --depth.
        Git(_scratch, "clone", "-q", "--depth", "1", new Uri(repo).AbsoluteUri, shallow);

        var result = RunGenerator(shallow);

        Assert.AreEqual(fullVersion, result.Version);
        // The archive's own commit is not in the clone, so the URL can only name the boundary,
        // and the generator says so.
        StringAssert.Contains(result.Url, $"/{Git(shallow, "rev-parse", "HEAD")}/");
        StringAssert.Contains(result.StdOut, "clone is shallow");
    }

    [TestMethod]
    public void Version_SurvivesMovingTheArchive()
    {
        string repo = CreateRepo();
        string before = RunGenerator(repo).Version;
        const string moved = "relocated/vendor_api_Test.7z";
        Directory.CreateDirectory(Path.Combine(repo, "relocated"));
        Git(repo, "mv", ARCHIVE, moved);
        WritePinsJson(repo, moved);
        Git(repo, "commit", "-q", "-am", "moved the archive");

        var result = RunGenerator(repo);

        Assert.AreEqual(before, result.Version);
        StringAssert.Contains(result.Url, $"/{Git(repo, "rev-parse", "HEAD")}/{moved}");
    }

    [TestMethod]
    public void ModifiedArchive_WarnsInADevBuild_AndFailsAnInstallerBuild()
    {
        string repo = CreateRepo();
        File.WriteAllBytes(Path.Combine(repo, ARCHIVE), ArchiveBytes(seed: 2));

        var dev = RunGenerator(repo);
        StringAssert.Contains(dev.StdOut, $"{ARCHIVE} differs from HEAD");

        var installer = RunGenerator(repo, "--require-all-pins", expectedExitCode: 1);
        StringAssert.Contains(installer.StdErr, "Test: " + ARCHIVE);
    }

    /// <summary>
    /// A repository holding one pinned archive, added by HEAD~1, with an unrelated commit after
    /// it so HEAD is not the archive's commit.
    /// </summary>
    private string CreateRepo()
    {
        string repo = Path.Combine(_scratch, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "vendor-archives"));
        Git(repo, "init", "-q", "-b", "master");
        Git(repo, "config", "user.name", "VendorPinsGeneratorTests");
        Git(repo, "config", "user.email", "tests@example.invalid");
        Git(repo, "config", "commit.gpgsign", "false");
        Git(repo, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.7z binary\n");
        File.WriteAllBytes(Path.Combine(repo, ARCHIVE), ArchiveBytes(seed: 1));
        WritePinsJson(repo, ARCHIVE);
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "added the archive");
        File.WriteAllText(Path.Combine(repo, "unrelated.txt"), "a later commit that leaves the archive alone\n");
        Git(repo, "add", "unrelated.txt");
        Git(repo, "commit", "-q", "-m", "unrelated change");
        return repo;
    }

    private static void WritePinsJson(string repo, string archivePath)
    {
        Directory.CreateDirectory(Path.Combine(repo, "build"));
        File.WriteAllText(Path.Combine(repo, "build", "vendor-sdk-pins.json"),
            "{ \"repo\": \"ProteoWizard/pwiz\", \"vendors\": [ " +
            $"{{ \"name\": \"Test\", \"path\": \"{archivePath}\", \"prefixes\": [ \"Test.\" ] }} ] }}\n");
    }

    /// <summary>The generator only hashes the archive, so any bytes will do.</summary>
    private static byte[] ArchiveBytes(int seed)
    {
        var bytes = new byte[4096];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private sealed record GeneratorResult(string Version, string Url, string StdOut, string StdErr);

    private static GeneratorResult RunGenerator(string repo, string? flag = null, int expectedExitCode = 0)
    {
        // Built by Vendor.Common, which runs it before every compile; see VendorPinsGenerator.csproj.
        string generator = Path.Combine(PwizSharpPaths.Root, "build", "VendorPinsGenerator", "bin", "Release",
                                        "net10.0", "VendorPinsGenerator.dll");
        if (!File.Exists(generator))
            Assert.Inconclusive($"{generator} not found; building Vendor.Common builds it.");

        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var args = new List<string> { generator, repo };
        if (flag != null)
            args.Add(flag);
        var (exitCode, stdout, stderr) = Run(dotnet, repo, args);
        Assert.AreEqual(expectedExitCode, exitCode, $"VendorPinsGenerator exit code.\nstdout: {stdout}\nstderr: {stderr}");
        if (exitCode != 0)
            return new GeneratorResult(string.Empty, string.Empty, stdout, stderr);

        string generated = File.ReadAllText(Path.Combine(repo, GENERATED));
        return new GeneratorResult(
            Regex.Match(generated, "Version: \"([^\"]+)\"").Groups[1].Value,
            Regex.Match(generated, "Url: \"([^\"]+)\"").Groups[1].Value,
            stdout, stderr);
    }

    private static string Git(string workingDirectory, params string[] args)
    {
        var (exitCode, stdout, stderr) = Run("git", workingDirectory, args);
        Assert.AreEqual(0, exitCode, $"git {string.Join(' ', args)} failed: {stderr}");
        return stdout.Trim();
    }

    private static (int ExitCode, string StdOut, string StdErr) Run(string fileName, string workingDirectory,
        IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi)!;
        var stderr = proc.StandardError.ReadToEndAsync();
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, stdout, stderr.Result);
    }
}
