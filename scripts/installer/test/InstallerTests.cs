using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using Pwiz.TestHarness;

namespace Pwiz.Installer.Tests;

/// <summary>
/// End-to-end tests for the Inno Setup-built <c>ProteoWizard-Setup.exe</c>.
/// Each test runs silent installs of both install types, verifies file deployment +
/// registry state, converts one real fixture per vendor through the installed
/// <c>msconvert.exe</c>, then silently uninstalls and verifies cleanup.
///
/// Test policy:
/// <list type="bullet">
///   <item>Skip with Inconclusive when the installer hasn't been built - these
///   tests are opt-in for contributors who've already run <c>build.ps1</c>.</item>
///   <item>The version-specific install (<c>/INSTALLTYPE=versioned</c>) has an AppId
///   of its own, so it is always safe to run beside a developer's real install; the
///   standard install would upgrade a real standard install in place, so that leg
///   skips when one exists. We'd rather the user uninstall first manually than
///   have CI silently replace + uninstall their working copy.</item>
///   <item>Skip the per-machine test when not elevated. Setup.iss has
///   <c>PrivilegesRequired=lowest</c> + overrides allowed via command line, so
///   <c>/ALLUSERS</c> triggers UAC from a non-elevated process. We don't want
///   to prompt during a test run; require the user run from an elevated shell
///   if they want per-machine coverage.</item>
/// </list>
/// </summary>
[TestClass]
public class InstallerTests
{
    // The stable AppId from Setup.iss. A standard install is keyed on exactly this, a
    // version-specific one on `{guid}_{version}` (common\InstallType.iss). Inno appends
    // `_is1` to form the uninstall subkey name.
    private const string AppIdBase = "{E4F1A2B3-5C6D-7E8F-9A0B-1C2D3E4F5A6B}";
    private const string AppName = "ProteoWizard";
    private const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>
    /// One installed instance: which hive it registers in and, for a version-specific
    /// install, the version that is baked into its AppId and directory name.
    /// </summary>
    private readonly record struct InstallKey(bool PerMachine, string? Version)
    {
        public bool IsVersioned => Version is not null;
        public string AppId => IsVersioned ? $"{AppIdBase}_{Version}_is1" : $"{AppIdBase}_is1";
        public string UninstallKeyPath => $@"{UninstallRoot}\{AppId}";
        public string InstallType => IsVersioned ? "versioned" : "standard";
        public string ExpectedDirName => IsVersioned ? $"{AppName} {Version}" : AppName;
        public string ExpectedDisplayName => ExpectedDirName;
        public string Scope => PerMachine ? "per-machine" : "per-user";
    }

    // Files that MUST land in the install dir for the install to be considered successful.
    // Keep small + load-bearing: the three EXEs that ship plus the vendor SDK loader assembly.
    private static readonly string[] RequiredFiles = new[]
    {
        "MSConvertGUI.exe",
        "msconvert.exe",
        "seems.exe",
        "Pwiz.Vendor.Common.dll",
    };

    // The executables scripts/installer/build.ps1 signs in a signing build. Inno's uninstaller
    // and the Setup.exe are signed too, by Setup.iss's SignTool.
    private static readonly string[] SignedFiles = new[]
    {
        "MSConvertGUI.exe",
        "msconvert.exe",
        "seems.exe",
        "msdiff.exe",
    };

    /// <summary>
    /// The public certificate a release's installers are signed with, set by the monthly release
    /// job. Setting it makes the run a release check: the signatures are verified, and anything
    /// these tests would otherwise skip fails instead, since a release must not pass untested.
    /// </summary>
    private static readonly string? SigningCertPath = Environment.GetEnvironmentVariable("PWIZ_INSTALLER_SIGNING_CERT");

    private static bool IsReleaseCheck => !string.IsNullOrEmpty(SigningCertPath);

    /// <summary>Skips a test with Inconclusive, or fails it in a release check.</summary>
    private static void Skip(string reason)
    {
        if (IsReleaseCheck)
            Assert.Fail("Release check (PWIZ_INSTALLER_SIGNING_CERT is set) cannot skip: " + reason);
        Assert.Inconclusive(reason);
    }

    [TestMethod]
    public void Install_PerUser_DeploysAndConvertsVendorFile()
    {
        InstallBothTypes(perMachine: false);
    }

    [TestMethod]
    public void Install_PerMachine_DeploysAndConvertsVendorFile()
    {
        // Inconclusive even in a release check: the signing agent does not run elevated, so the
        // release job runs only the per-user test, which covers the same files and signatures
        if (!IsElevated())
        {
            Assert.Inconclusive(
                "Per-machine install requires elevation. Rerun from an elevated shell " +
                "to exercise this test (it would otherwise trigger a UAC prompt).");
            return;
        }
        InstallBothTypes(perMachine: true);
    }

    /// <summary>
    /// The version-specific leg first: it can never collide with a real install of another
    /// version, and it carries the (slow, network-touching) msconvert smoke. The standard leg
    /// then checks only what differs - AppId, directory and display name without a version -
    /// and is skipped when a real standard install is present. Each leg looks in BOTH hives:
    /// the same-scope case would be upgraded in place, and Inno marks the other-scope case by
    /// suffixing the new install's DisplayName with "(All users)" / "(Current user)", which
    /// the exact-name assertion would then report as a failure rather than a skip.
    /// </summary>
    private static void InstallBothTypes(bool perMachine)
    {
        if (!TryFindSetup(out string setupPath, out string skipReason))
        {
            Skip(skipReason);
            return;
        }
        string version = ReadInstallerVersion(setupPath);

        var versioned = new InstallKey(perMachine, version);
        if (IsInstalledInEitherScope(versioned, out string versionedScope))
        {
            Skip($"Version {version} of pwiz-sharp is already installed {versionedScope} as a " +
                 "version-specific install; uninstall it (or bump the installer version) before running this test.");
            return;
        }
        InstallVerifyUninstall(setupPath, versioned, smoke: true);

        var standard = new InstallKey(perMachine, null);
        if (IsInstalledInEitherScope(standard, out string standardScope))
        {
            Skip($"A standard {standardScope} install of pwiz-sharp already exists; the standard-install " +
                 "leg would upgrade it in place or be marked as a second copy of it. " +
                 "Uninstall it before running this test (the version-specific leg passed).");
            return;
        }
        InstallVerifyUninstall(setupPath, standard, smoke: false);
    }

    private static void InstallVerifyUninstall(string setupPath, InstallKey key, bool smoke)
    {
        RunInstaller(setupPath, key);
        try
        {
            string installDir = ReadInstallDir(key);
            Assert.AreEqual(key.ExpectedDirName, Path.GetFileName(installDir.TrimEnd('\\')),
                $"Unexpected install directory name for a {key.InstallType} install.");
            Assert.AreEqual(key.ExpectedDisplayName, ReadDisplayName(key),
                $"Unexpected Programs and Features name for a {key.InstallType} install.");
            AssertRequiredFiles(installDir);
            AssertRuntime(installDir, setupPath);
            if (IsReleaseCheck)
            {
                string uninstaller = ReadUninstallValue(key, "UninstallString").Trim('"');
                AssertSignedWithReleaseCertificate(
                    SignedFiles.Select(f => Path.Combine(installDir, f)).Append(uninstaller).Append(setupPath));
            }
            if (smoke)
                AssertMsconvertSmokes(installDir);
        }
        finally
        {
            RunUninstaller(key);
        }

        Assert.IsFalse(IsInstalled(key),
            $"Uninstall finished but the {key.Scope} {key.InstallType} uninstall registry key is still present.");
    }

    // ----------------- Helpers -----------------

    /// <summary>
    /// Try to locate the built Setup.exe. Search order: <c>PWIZ_INSTALLER_PATH</c>
    /// env var (absolute path), then the newest
    /// <c>scripts/installer/build/ProteoWizard-Setup-*.exe</c> (newest
    /// by file mtime, so the most recent build wins when older versioned
    /// installers are sitting alongside it). The NoNetRuntime variant is
    /// excluded — these tests target the bundled installer; the lightweight
    /// variant is the same payload minus the runtime and would just duplicate
    /// the coverage. Returns false + a human-readable reason if not found.
    /// </summary>
    private static bool TryFindSetup(out string setupPath, out string reason)
    {
        string? overridePath = Environment.GetEnvironmentVariable("PWIZ_INSTALLER_PATH");
        if (!string.IsNullOrEmpty(overridePath))
        {
            if (File.Exists(overridePath))
            {
                setupPath = overridePath;
                reason = string.Empty;
                return true;
            }
            setupPath = string.Empty;
            reason = $"PWIZ_INSTALLER_PATH={overridePath} but that file doesn't exist.";
            return false;
        }

        string buildDir = PwizSharpPaths.InstallerBuildDir;
        if (Directory.Exists(buildDir))
        {
            // Versioned bundled-variant filename: ProteoWizard-Setup-<ver>.exe
            // Exclude the NoNetRuntime variant by name; pick the newest by mtime so
            // a fresh build wins over older artifacts in the same folder.
            var candidates = new DirectoryInfo(buildDir)
                .GetFiles("ProteoWizard-Setup-*.exe")
                .Where(f => !f.Name.Contains("NoNetRuntime", StringComparison.Ordinal))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
            if (candidates.Length > 0)
            {
                setupPath = candidates[0].FullName;
                reason = string.Empty;
                return true;
            }
        }

        setupPath = string.Empty;
        reason = $"No ProteoWizard-Setup-*.exe found in {buildDir}. " +
                 "Run `pwsh -File scripts/installer/build.ps1` first, " +
                 "or set PWIZ_INSTALLER_PATH to its absolute path.";
        return false;
    }

    private static bool IsInstalled(InstallKey key)
    {
        using RegistryKey? regKey = OpenUninstallKey(key);
        return regKey is not null;
    }

    private static bool IsInstalledInEitherScope(InstallKey key, out string scope)
    {
        foreach (bool perMachine in new[] { key.PerMachine, !key.PerMachine })
        {
            var candidate = key with { PerMachine = perMachine };
            if (IsInstalled(candidate))
            {
                scope = candidate.Scope;
                return true;
            }
        }
        scope = string.Empty;
        return false;
    }

    private static string ReadInstallDir(InstallKey key)
    {
        return ReadUninstallValue(key, "InstallLocation");
    }

    private static string ReadDisplayName(InstallKey key)
    {
        return ReadUninstallValue(key, "DisplayName");
    }

    private static string ReadUninstallValue(InstallKey key, string valueName)
    {
        using RegistryKey? regKey = OpenUninstallKey(key);
        Assert.IsNotNull(regKey, $"Uninstall key {key.AppId} missing right after installer reported success.");
        string? value = regKey.GetValue(valueName) as string;
        Assert.IsFalse(string.IsNullOrWhiteSpace(value),
            $"Uninstall key {key.AppId} exists but {valueName} is empty.");
        return value!;
    }

    private static RegistryKey? OpenUninstallKey(InstallKey key)
    {
        // Setup.iss has ArchitecturesInstallIn64BitMode=x64compatible, so Inno
        // writes its uninstall entries into the 64-bit registry view. Open the
        // matching view explicitly - running tests from a 32-bit host would
        // otherwise see the WOW6432Node copy and miss our key.
        RegistryHive hive = key.PerMachine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        using RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        return root.OpenSubKey(key.UninstallKeyPath, writable: false);
    }

    /// <summary>
    /// Returns the version the installer was built with. build.ps1 writes the
    /// resolved version (4.0.YYDOY-gitsha — the same value passed to ISCC as
    /// /DMyAppVersion=...) into <c>installer-version.txt</c> beside the .exe.
    /// We can't reliably parse it back from <c>Setup.iss</c> because the .iss
    /// only carries the local-debug fallback (`4.0.0-dev`); build.ps1's CLI
    /// override is what the installer actually registers under.
    /// </summary>
    private static string ReadInstallerVersion(string setupExePath)
    {
        string versionTxt = Path.Combine(
            Path.GetDirectoryName(setupExePath) ?? "",
            "installer-version.txt");
        if (File.Exists(versionTxt))
        {
            string v = File.ReadAllText(versionTxt).Trim();
            if (!string.IsNullOrWhiteSpace(v)) return v;
        }

        // Fallback: parse the Setup.iss fallback #define. Used only when the
        // test runs against an installer compiled directly via ISCC (no
        // build.ps1) — uncommon, but keeps local debugging painless.
        string iss = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(setupExePath) ?? "",
            "..",
            "Setup.iss"));
        Assert.IsTrue(File.Exists(iss),
            $"installer-version.txt missing at {versionTxt} and Setup.iss missing at {iss} — was build.ps1 run?");
        foreach (string line in File.ReadAllLines(iss))
        {
            string trimmed = line.TrimStart();
            if (!trimmed.StartsWith("#define ")) continue;
            if (!trimmed.Contains("MyAppVersion")) continue;
            int firstQuote = trimmed.IndexOf('"');
            int lastQuote = trimmed.LastIndexOf('"');
            if (firstQuote < 0 || lastQuote <= firstQuote) continue;
            return trimmed.Substring(firstQuote + 1, lastQuote - firstQuote - 1);
        }
        throw new InvalidOperationException(
            $"Could not determine installer version from {versionTxt} or {iss}.");
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// Run Setup.exe silently. <c>/CURRENTUSER</c> picks per-user (no UAC),
    /// <c>/ALLUSERS</c> picks per-machine (assumes already-elevated host), and
    /// <c>/INSTALLTYPE</c> the standard or version-specific install.
    /// <c>/TASKS=""</c> disables every optional task — crucially the
    /// context-menu and Start-Menu / Desktop shortcut tasks. The context-menu
    /// verbs are SHARED across versions by design (last-installed-wins, no
    /// cleanup on uninstall), so enabling them in an automated test would
    /// leave orphan entries pointing at the deleted test install dir every
    /// run, breaking the user's real installation's right-click menu. Manual
    /// verification of those tasks is fine; the automated installer test
    /// covers everything else (file deployment, msconvert conversion smoke,
    /// uninstall accounting).
    /// </summary>
    private static void RunInstaller(string setupPath, InstallKey key)
    {
        string scope = key.PerMachine ? "/ALLUSERS" : "/CURRENTUSER";
        var psi = new ProcessStartInfo(setupPath)
        {
            Arguments = $"{scope} /INSTALLTYPE={key.InstallType} /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=\"\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start Setup.exe");
        if (!proc.WaitForExit(milliseconds: 5 * 60_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* best-effort */ }
            Assert.Fail("Installer did not exit within 5 minutes.");
        }
        Assert.AreEqual(0, proc.ExitCode,
            $"Installer returned non-zero exit code {proc.ExitCode}.");
    }

    /// <summary>
    /// Locate the uninstaller via the registry's UninstallString, invoke it
    /// silently, and poll until the install dir is gone. Inno's uninstaller
    /// copies itself to %TEMP% and re-execs, so the parent process exits
    /// almost immediately — polling for the directory's disappearance is the
    /// reliable completion signal.
    /// </summary>
    private static void RunUninstaller(InstallKey key)
    {
        using RegistryKey? regKey = OpenUninstallKey(key);
        if (regKey is null) return; // already uninstalled
        string? uninstallString = regKey.GetValue("UninstallString") as string;
        if (string.IsNullOrWhiteSpace(uninstallString)) return;
        string? installDir = regKey.GetValue("InstallLocation") as string;

        // UninstallString is quoted: `"C:\path\to\unins000.exe"`
        string trimmed = uninstallString.Trim('"');
        var psi = new ProcessStartInfo(trimmed)
        {
            Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start uninstaller.");
        proc.WaitForExit(milliseconds: 2 * 60_000);

        // Poll for completion. Inno's uninstaller spawns a child copy of itself
        // from %TEMP% and the parent exits — so proc.HasExited is not the real
        // signal. Watch for the uninstall key to be deleted instead.
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            if (!IsInstalled(key)) return;
            Thread.Sleep(500);
        }
        Assert.Fail($"Uninstaller did not complete within 3 minutes; install dir still at {installDir}.");
    }

    /// <summary>
    /// Asserts each file has a valid Authenticode signature by the release certificate
    /// (<see cref="SigningCertPath"/>), with a timestamp, so it stays valid after the certificate
    /// expires. .NET has no API that verifies a file's signature (WinVerifyTrust), so this asks
    /// Windows PowerShell's Get-AuthenticodeSignature, which checks the file hash and the chain.
    /// </summary>
    private static void AssertSignedWithReleaseCertificate(IEnumerable<string> files)
    {
        string expected = X509CertificateLoader.LoadCertificateFromFile(SigningCertPath!).Thumbprint;
        List<string> paths = files.ToList();
        // One line per file: status|signer thumbprint|timestamped. Paths go in as single-quoted
        // literals; the script is passed encoded so no quoting survives the command line.
        string script = "foreach ($f in @(" +
                        string.Join(",", paths.Select(p => "'" + p.Replace("'", "''") + "'")) +
                        ")) { $s = Get-AuthenticodeSignature -LiteralPath $f; " +
                        "'{0}|{1}|{2}' -f $s.Status, $s.SignerCertificate.Thumbprint, [bool]$s.TimeStamperCertificate }";
        var psi = new ProcessStartInfo("powershell.exe")
        {
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " +
                        Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
            UseShellExecute = false,
            // Windows PowerShell waits for its input to end when stdin is an inherited pipe (as
            // under the test host), so give it a stdin of its own and close it
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // A PSModulePath inherited from PowerShell 7 (a dotnet test started from pwsh) points
        // Windows PowerShell at modules it cannot load, Get-AuthenticodeSignature's among them;
        // without it, Windows PowerShell uses its own
        psi.Environment.Remove("PSModulePath");
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start powershell.exe");
        proc.StandardInput.Close();
        // Both streams at once, so neither can fill and block the other
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        bool exited = proc.WaitForExit(milliseconds: 60_000);
        if (!exited)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* best-effort */ }
        }
        string stdout = stdoutTask.Result;
        string stderr = stderrTask.Result;
        Assert.IsTrue(exited, $"Get-AuthenticodeSignature did not finish within a minute. stdout=<{stdout}> stderr=<{stderr}>");
        Assert.AreEqual(0, proc.ExitCode, $"Get-AuthenticodeSignature failed: {stderr}");

        string[] results = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.AreEqual(paths.Count, results.Length, $"Expected one signature result per file. stdout=<{stdout}> stderr=<{stderr}>");
        var problems = new List<string>();
        for (int i = 0; i < paths.Count; i++)
        {
            string[] parts = results[i].Split('|');
            string name = Path.GetFileName(paths[i]);
            if (parts[0] != "Valid")
                problems.Add($"{name}: signature status {parts[0]}");
            else if (!string.Equals(parts[1], expected, StringComparison.OrdinalIgnoreCase))
                problems.Add($"{name}: signed by certificate {parts[1]}, not the release certificate {expected}");
            else if (parts[2] != "True")
                problems.Add($"{name}: signed but not timestamped");
        }
        Assert.AreEqual(0, problems.Count, "Installed files not signed for release:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>
    /// ProteoWizard-Setup carries the .NET runtime in a dotnet folder beside the programs, so
    /// that installing needs no runtime on the machine and no administrator rights. A test
    /// machine has a machine-wide runtime, so msconvert would run either way; the .NET host's
    /// own trace is what says which one it used.
    /// </summary>
    /// <remarks>
    /// The NoNetRuntime installer (reachable here through PWIZ_INSTALLER_PATH) is the same
    /// payload without the runtime, and must not leave one.
    /// </remarks>
    private static void AssertRuntime(string installDir, string setupPath)
    {
        string runtimeDir = Path.Combine(installDir, "dotnet");
        if (Path.GetFileName(setupPath).Contains("NoNetRuntime", StringComparison.Ordinal))
        {
            Assert.IsFalse(Directory.Exists(runtimeDir),
                $"The NoNetRuntime installer left a .NET runtime in {runtimeDir}.");
            return;
        }
        Assert.IsTrue(Directory.Exists(Path.Combine(runtimeDir, "host", "fxr")),
            $"The install has no private .NET runtime in {runtimeDir}.");
        string traceFile = Path.Combine(Path.GetTempPath(), $"pwiz-installer-hosttrace-{Guid.NewGuid():N}.txt");
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(installDir, "msconvert.exe"))
            {
                Arguments = "--help",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.Environment["COREHOST_TRACE"] = "1";
            psi.Environment["COREHOST_TRACEFILE"] = traceFile;
            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start {psi.FileName}");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            bool exited = proc.WaitForExit(milliseconds: 60_000);
            if (!exited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* best-effort */ }
            }
            string output = stdoutTask.Result + stderrTask.Result;
            Assert.IsTrue(exited, $"msconvert.exe --help did not exit within a minute. output=<{output}>");
            // The host names the runtime folder before it starts the runtime, so the exit code
            // and the usage text are what show the runtime in that folder is complete.
            Assert.AreEqual(0, proc.ExitCode, $"msconvert.exe --help exited with code {proc.ExitCode}. output=<{output}>");
            StringAssert.Contains(output, "Usage: msconvert", "msconvert.exe --help did not print its usage.");
            Assert.IsTrue(File.Exists(traceFile), $"msconvert.exe --help wrote no host trace. output=<{output}>");
            string trace = File.ReadAllText(traceFile);
            StringAssert.Contains(trace, "app-relative location",
                $"The installed msconvert.exe did not look for its runtime in {runtimeDir}.");
            StringAssert.Contains(trace, runtimeDir,
                $"The installed msconvert.exe did not run on the runtime in {runtimeDir}.");
        }
        finally
        {
            try { File.Delete(traceFile); } catch { /* best-effort */ }
        }
    }

    private static void AssertRequiredFiles(string installDir)
    {
        Assert.IsTrue(Directory.Exists(installDir),
            $"Install directory {installDir} does not exist after install.");
        foreach (string file in RequiredFiles)
        {
            string full = Path.Combine(installDir, file);
            Assert.IsTrue(File.Exists(full),
                $"Required file missing from install: {full}");
        }
    }

    /// <summary>
    /// End-to-end smoke: run the installed msconvert against a real vendor
    /// fixture (smallest Thermo .raw in the test corpus, ~78 KB) and verify
    /// it produces a non-empty mzML containing at least one spectrum. This
    /// exercises the full installed stack:
    /// <list type="bullet">
    ///   <item>the .NET runtime beside the programs is found and the deps.json resolves cleanly</item>
    ///   <item>VendorSdkLoader's AssemblyLoadContext hook fires and lazily fetches
    ///   ThermoFisher.CommonCore.* from raw.githubusercontent.com (first run only)</item>
    ///   <item>Reader_Thermo + SpectrumList_Thermo open the .raw and walk its scans</item>
    ///   <item>MzmlWriter serializes a valid mzML to disk</item>
    /// </list>
    /// Skips with Inconclusive if the Thermo test data isn't available — keeps
    /// the test usable on machines without the full vendor data tree.
    /// </summary>
    /// <summary>
    /// Converts one fixture per vendor SDK resolution path the installed product has.
    /// </summary>
    /// <remarks>
    /// The MSI deliberately ships without vendor binaries - <c>installer/build.ps1</c> strips
    /// every <c>.dll</c>/<c>.exe</c> whose name matches a prefix in
    /// <c>build/vendor-sdk-pins.json</c> - so each conversion here is really a test that
    /// <c>VendorSdkLoader</c> fetches and loads the right SDK at runtime.
    /// <para>Covering more than one vendor matters because the two halves of that loader are
    /// separate mechanisms. Thermo is a <b>managed</b> SDK, resolved through
    /// <c>AssemblyLoadContext.Resolving</c>. Waters (<c>MassLynxRaw</c>) and Bruker
    /// (<c>timsdata</c>, <c>baf2sql_c</c>) are <b>native</b>, resolved through
    /// <c>NativeLibrary.SetDllImportResolver</c> - a hook that did not exist while this test
    /// only ever ran a Thermo fixture, which is exactly why the native gap went unnoticed. Both
    /// Bruker fixtures are needed: a TSF file exercises timsdata, a BAF file baf2sql_c, and the
    /// prefix table strips both.</para>
    /// </remarks>
    private static void AssertMsconvertSmokes(string installDir)
    {
        // One fixture per vendor the installer can read, smallest available in each case.
        // Every vendor has to be here: an installed build resolves its SDKs out of the
        // VendorSdkLoader cache, a path no dev or CI build takes (those keep the vendor
        // DLLs app-local, which the resolver prefers). A vendor missing from this list is
        // therefore a vendor whose installed-from-a-package behaviour nothing checks.
        var fixtures = new[]
        {
            ("Thermo",   "FT-HCD-MSX.raw"),                   // managed SDK
            ("Waters",   "Minimal_DDA.raw"),                  // native: MassLynxRaw
            ("Bruker",   "20percLaser_100fold_1_0_H6_MS.d"),  // native: timsdata (TSF)
            ("Bruker",   "CsI_Pos_0_G1_000003.d"),            // native: baf2sql_c (BAF)
            ("Agilent",  "Neg_MS_002_1scan.d"),               // managed MHDAC + mixed-mode BaseTof
            ("Sciex",    "swath.api.wiff2"),                  // managed Clearcore2 / SCIEX.Apis
            ("Shimadzu", "10nmol_Negative_MS_ID_ON_055.lcd"), // native: IOModuleQTFL (MFC140)
            ("Mobilion", "ExampleTuneMix_binned5.mbi"),       // native: MBI_SDK via MobilionShim
            ("UIMF",     "BSA_10ugml_CID.UIMF"),              // managed UIMFLibrary + SQLite
        };

        var skipped = new List<string>();
        var failures = new List<string>();
        int converted = 0;
        foreach ((string vendor, string name) in fixtures)
        {
            if (!TryFindVendorFixture(vendor, name, out string path, out string reason))
            {
                skipped.Add(reason);
                continue;
            }
            // Keep going after a failure and report every broken vendor at once. Throwing on
            // the first one hides the rest behind whichever happens to be listed earliest,
            // and these failures are per-vendor independent — one broken SDK resolution says
            // nothing about the next.
            try
            {
                AssertMsconvertConverts(installDir, path);
                converted++;
            }
            catch (AssertFailedException ex)
            {
                failures.Add($"{vendor}/{name}: {ex.Message}");
            }
        }

        // Inconclusive only when nothing at all could run. Skipping an individual vendor whose
        // data is not checked out must not silently pass off the others as unverified.
        if (converted == 0 && failures.Count == 0)
            Skip("No vendor fixtures available:\n  " + string.Join("\n  ", skipped));
        // A release is checked against every vendor: a missing fixture is a failure there
        if (IsReleaseCheck)
            failures.AddRange(skipped);

        if (failures.Count > 0)
            Assert.Fail($"{failures.Count} of {failures.Count + converted} vendor fixtures failed " +
                        $"to convert from the installed build:\n\n" + string.Join("\n\n", failures));
    }

    private static void AssertMsconvertConverts(string installDir, string fixturePath)
    {
        string exe = Path.Combine(installDir, "msconvert.exe");
        string outDir = Path.Combine(
            Path.GetTempPath(),
            $"pwiz-sharp-installer-smoke-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outDir);
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                // --mzML is the default, but explicit is clearer. -o picks the output dir,
                // --outfile pins the filename so we know what to look for.
                Arguments = $"\"{fixturePath}\" --mzML -o \"{outDir}\" --outfile out.mzML",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start {exe}");
            // Both streams at once, so a full stderr pipe cannot block msconvert while stdout is read,
            // and the timeout below bounds the whole run rather than coming after it
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            // 3 min wall-clock: cold-cache vendor SDK fetch + extract usually finishes in
            // ~3-10s but we leave headroom for slow networks on CI.
            string what = Path.GetFileName(fixturePath.TrimEnd('/', '\\'));
            bool exited = proc.WaitForExit(milliseconds: 3 * 60_000);
            if (!exited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* best-effort */ }
            }
            string stdout = stdoutTask.Result;
            string stderr = stderrTask.Result;
            Assert.IsTrue(exited,
                $"msconvert.exe did not exit within 3 minutes converting {what}. " +
                $"stdout=<{stdout}> stderr=<{stderr}>");
            Assert.AreEqual(0, proc.ExitCode,
                $"msconvert.exe exited with code {proc.ExitCode} converting {what}. " +
                $"stdout=<{stdout}> stderr=<{stderr}>");

            string outFile = Path.Combine(outDir, "out.mzML");
            Assert.IsTrue(File.Exists(outFile),
                $"msconvert reported success but no mzML was written at {outFile} for {what}. " +
                $"stdout=<{stdout}> stderr=<{stderr}>");
            string mzml = File.ReadAllText(outFile);
            StringAssert.Contains(mzml, "<mzML",
                $"Output for {what} exists but doesn't contain an <mzML> root element.");
            StringAssert.Contains(mzml, "<spectrum ",
                $"Output mzML for {what} has no <spectrum> elements — the conversion produced an empty file.");
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch { /* best-effort */ }
        }
    }

    /// <summary>
    /// Locate <paramref name="fixtureName"/> under
    /// <c>pwiz/data/vendor_readers/&lt;vendor&gt;/Reader_&lt;vendor&gt;_Test.data/</c>. The
    /// pwiz-sharp checkout sits beside the <c>pwiz/</c> checkout that holds vendor test data;
    /// point <c>PWIZ_&lt;VENDOR&gt;_TEST_DATA</c> at that <c>.data</c> directory for
    /// non-standard layouts.
    /// </summary>
    /// <remarks>
    /// Checks for a directory as well as a file: Waters <c>.raw</c> and Bruker <c>.d</c>
    /// fixtures are directories, only Thermo's is a single file.
    /// </remarks>
    private static bool TryFindVendorFixture(string vendor, string fixtureName,
        out string fixturePath, out string reason)
    {
        string envVar = $"PWIZ_{vendor.ToUpperInvariant()}_TEST_DATA";
        string? overrideDir = Environment.GetEnvironmentVariable(envVar);
        string candidate = string.IsNullOrEmpty(overrideDir)
            ? PwizSharpPaths.CppVendorTestData(vendor, fixtureName)
            : Path.Combine(overrideDir, fixtureName);

        if (File.Exists(candidate) || Directory.Exists(candidate))
        {
            fixturePath = candidate;
            reason = string.Empty;
            return true;
        }

        fixturePath = string.Empty;
        reason = $"{vendor} fixture {fixtureName} not found at {candidate}. " +
                 $"Set {envVar} to the directory holding it, or check out the " +
                 "pwiz repo as a sibling of pwiz-sharp.";
        return false;
    }
}
