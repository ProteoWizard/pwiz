using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

/// <summary>
/// Regenerates pwiz/data/vendor_readers/Common/VendorSdkPins.generated.cs from the vendor 7z archives
/// currently in the pwiz repo. Cross-platform replacement for the former
/// installer/Refresh-VendorPins.ps1 -- the compile path runs on Linux build agents that have
/// no pwsh, so this cannot be a PowerShell script.
///
/// For each vendor in build/vendor-sdk-pins.json, finds the most-recent commit that touched
/// its archive (git log -1 -- path), builds a raw.githubusercontent.com URL pinned to that
/// commit, and records the file's SHA-256 and git blob ID. Pins are self-contained:
///   - the commit SHA is in the URL, so GitHub serves byte-immutable content forever
///   - the SHA-256 is recorded, so VendorSdkLoader rejects + re-downloads on mismatch
///   - the short blob ID is the Version, which names the cache directory
///
/// <para>Why the cache key is the blob ID and not the commit. The commit that last touched an
/// archive is not a property of the archive's bytes. A move gives the same bytes a new one (the
/// 2026-10-07 relayout re-keyed every vendor's cache without changing a byte), and so does a
/// cherry-pick onto another branch. Worse, a shallow clone cannot see that commit at all: its
/// oldest commit has no parents as far as git knows, so it looks like the commit that added
/// every file, and git log -1 returns it for every archive. TeamCity checks out at depth 1, so
/// every build pinned every vendor to the commit being built, and each build extracted a fresh
/// copy of all of them into the cache - 49 GB of identical folders on one agent. The blob ID
/// (git rev-parse HEAD:path) is git's own hash of the content: the same at any clone depth, on
/// any branch, after any move, and `git log --find-object=&lt;id&gt;` still finds the commits
/// that introduced it.</para>
///
/// <para>The URL keeps the commit, because raw.githubusercontent.com serves by commit. In a
/// shallow clone that is the shallow boundary rather than the archive's real commit. It serves
/// the same bytes only while GitHub keeps that commit: indefinitely for a branch commit (master,
/// a release branch, which is what the published installers are built from), but not for the
/// refs/pull/N/merge commit a PR build checks out, which GitHub recomputes and eventually drops.
/// So an installer built from a PR build is only good for testing in that build. The generator
/// says so on stdout rather than as an MSBuild warning, because every TeamCity build is shallow
/// and tcinspect.ps1 fails its status on any build warning.</para>
///
/// Usage: VendorPinsGenerator &lt;pwizRootPath&gt; [--require-all-pins]
///
/// <para><c>--require-all-pins</c> turns a skipped vendor into a build failure. The installer
/// build passes it, because a skipped pin there is unshippable: <c>installer/build.ps1</c>
/// strips every vendor SDK from the payload (it filters on exactly these prefixes) and relies
/// on <c>VendorSdkLoader</c> fetching the archive from the pinned URL at run time. With no pin
/// there is no URL, so the installed application simply has no support for that vendor - which
/// surfaces only as an opaque "Unable to load DLL 'timsdata'" at the point of use. Ordinary
/// <c>dotnet build</c> does NOT pass it: a warning is right there, because vendor DLLs are
/// copied app-local in a dev build and an uncommitted archive is the normal state while an SDK
/// is being swapped in.</para>
///
/// <para>It also fails on an archive whose working copy differs from HEAD. The URL and Version
/// name the committed archive but the SHA-256 is of the working copy, so such a pin can never
/// verify: VendorSdkLoader rejects every download of it. A dev build only warns, for the same
/// reason as above.</para>
/// </summary>
internal static class Program
{
    private const string PINS_JSON = "build/vendor-sdk-pins.json";
    private const string OUTPUT_CS = "pwiz/data/vendor_readers/Common/VendorSdkPins.generated.cs";

    internal static int Main(string[] args)
    {
        bool requireAllPins = args.Any(a => a.Equals("--require-all-pins", StringComparison.Ordinal));
        var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (positional.Length != 1)
        {
            Console.Error.WriteLine("usage: VendorPinsGenerator <pwizRootPath> [--require-all-pins]");
            return 2;
        }

        string pwizRoot = Path.GetFullPath(positional[0]);
        string jsonPath = Path.Combine(pwizRoot, PINS_JSON.Replace('/', Path.DirectorySeparatorChar));
        string outPath = Path.Combine(pwizRoot, OUTPUT_CS.Replace('/', Path.DirectorySeparatorChar));

        if (!File.Exists(jsonPath))
        {
            Console.Error.WriteLine($"VendorPinsGenerator: {jsonPath} not found");
            return 1;
        }

        // Pins are derived from git history, so a source tree without usable git history cannot
        // regenerate them. That is a normal situation, not a broken one: a distribution building
        // from a source tarball has no .git at all, and a git worktree whose gitdir points at a
        // path the current OS cannot see (a Windows worktree entered from WSL) fails the same
        // way. Keep an existing generated file and carry on; only fail when there is nothing to
        // fall back to, because then the build really would produce a binary with no pins.
        if (!IsGitUsable(pwizRoot))
        {
            if (File.Exists(outPath))
            {
                Console.WriteLine($"VendorPinsGenerator: git unusable in {pwizRoot}; " +
                                  $"keeping the existing {OUTPUT_CS}");
                return 0;
            }
            Console.Error.WriteLine($"VendorPinsGenerator: git unusable in {pwizRoot} and no " +
                                    $"previously generated {OUTPUT_CS} to fall back on");
            return 1;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        string repo = doc.RootElement.GetProperty("repo").GetString();

        var body = new List<string>();
        var skipped = new List<string>();
        var modified = new List<string>();
        var pinnedToShallowBoundary = new List<string>();
        var shallowBoundaries = ReadShallowBoundaries(pwizRoot);
        foreach (var vendor in doc.RootElement.GetProperty("vendors").EnumerateArray())
        {
            string name = vendor.GetProperty("name").GetString();
            string relPath = vendor.GetProperty("path").GetString();
            string[] prefixes = vendor.GetProperty("prefixes").EnumerateArray()
                                      .Select(p => p.GetString()).ToArray();
            // Optional. Only vendors that need a separate archive per OS set it (Bruker), so
            // that a prefix match can be narrowed - see VendorSdkPin.Os.
            string os = vendor.TryGetProperty("os", out var osProp) ? osProp.GetString() : null;

            string absPath = Path.Combine(pwizRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(absPath))
            {
                Console.WriteLine($"WARNING: {relPath} not found, skipping");
                skipped.Add($"{name}: {relPath} not found");
                continue;
            }

            string commit = ResolvePinningCommit(pwizRoot, relPath);
            if (commit.Length == 0)
            {
                // Present but never committed: the normal state while a vendor SDK is being
                // swapped in. There is no commit to pin to yet, so skip rather than fail the
                // build; the pin appears as soon as the archive is committed.
                Console.WriteLine($"WARNING: {relPath} has no git history yet (uncommitted?), skipping pin");
                skipped.Add($"{name}: {relPath} has no git history yet (uncommitted?)");
                continue;
            }
            // The archive as committed at HEAD, which is what the URL serves. Empty when the
            // path has history but is not in HEAD (deleted there, back as an untracked file).
            string blob = ResolveCommittedBlob(pwizRoot, relPath);
            if (blob.Length == 0)
            {
                Console.WriteLine($"WARNING: {relPath} is not committed at HEAD, skipping pin");
                skipped.Add($"{name}: {relPath} is not committed at HEAD");
                continue;
            }
            if (!MatchesHead(pwizRoot, relPath))
            {
                Console.WriteLine($"WARNING: {relPath} differs from HEAD. Its pin names the committed " +
                                  "archive but records the working copy's SHA-256, so the loader will " +
                                  "reject every download of it. Commit and push the archive.");
                modified.Add($"{name}: {relPath} differs from HEAD (uncommitted change)");
            }
            if (shallowBoundaries.Contains(commit))
                pinnedToShallowBoundary.Add(name);

            string sha256 = Sha256Hex(absPath);
            string url = $"https://raw.githubusercontent.com/{repo}/{commit}/{relPath}";

            body.Add(FormatPin(name, blob, sha256, url, prefixes, os));
            Console.WriteLine($"{name,-10}  blob {blob.AsSpan(0, 12)}  commit {commit.AsSpan(0, 12)}  " +
                              $"sha256 {sha256.AsSpan(0, 16)}...");
        }

        if (pinnedToShallowBoundary.Count > 0)
        {
            // Not a warning: every TeamCity checkout is shallow (see the class remarks).
            Console.WriteLine(
                $"\nNOTE: this clone is shallow, so git cannot see the commit that last changed " +
                $"the archives of: {string.Join(", ", pinnedToShallowBoundary)}. Their URLs name " +
                "the shallow boundary instead, which serves the same bytes only while GitHub keeps " +
                "that commit (a PR merge commit is eventually dropped). Their Versions (cache keys) " +
                "are blob IDs and do not depend on clone depth.");
        }

        // A skipped vendor is only tolerable for a dev build, where the vendor DLLs sit
        // app-local next to the binaries. Anything that ships (the installer) strips them and
        // depends entirely on these pins, so refuse to produce a pin table that would silently
        // yield an application with no support for that vendor - or one whose pin can never
        // verify, which fails the same way one download later.
        if (requireAllPins && (skipped.Count > 0 || modified.Count > 0))
        {
            Console.Error.WriteLine(
                "VendorPinsGenerator: --require-all-pins was requested but these vendors " +
                "produced no usable pin:");
            foreach (string s in skipped.Concat(modified))
                Console.Error.WriteLine($"    {s}");
            Console.Error.WriteLine(
                "A shipped build resolves vendor SDKs ONLY through this pin table, so an " +
                "unpinned vendor means that vendor is unsupported in the built artifact.\n" +
                "Commit AND push the archive (the pin URL is a commit-pinned " +
                "raw.githubusercontent.com fetch, so an unpushed commit still 404s at run time), " +
                "then re-run.");
            return 1;
        }

        var lines = new List<string>
        {
            "// <auto-generated>",
            "// Generated by build/VendorPinsGenerator.",
            "// Do not edit by hand - rerun the generator when a vendor SDK archive is updated.",
            "// (No timestamp: git history is authoritative; embedding one would dirty the",
            "// file on every installer build and pollute diffs.)",
            "// </auto-generated>",
            "",
            "namespace Pwiz.Vendor.Common;",
            "",
            "/// <summary>Hardcoded vendor SDK pins baked in at installer-build time.</summary>",
            "internal static class VendorSdkPins",
            "{",
            "    /// <summary>The pin table consumed by <see cref=\"VendorSdkLoader\"/>.",
            "    /// One entry per vendor; URL contains the commit SHA so the fetch is byte-immutable.",
            "    /// </summary>",
            "    internal static readonly VendorSdkPin[] All =",
            "    {",
        };
        lines.AddRange(body);
        lines.Add("    };");
        lines.Add("}");
        lines.Add("");

        // Write only when content changed - keeps msbuild incrementality clean.
        string newContent = string.Join("\r\n", lines);
        string prev = File.Exists(outPath) ? File.ReadAllText(outPath) : string.Empty;
        if (!string.Equals(newContent, prev, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, newContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Console.WriteLine($"\nwrote {OUTPUT_CS}");
        }
        else
        {
            Console.WriteLine($"\n(unchanged) {OUTPUT_CS}");
        }
        return 0;
    }

    /// <summary>
    /// True when git can actually read history for <paramref name="pwizRoot"/>. Checks by asking
    /// for HEAD rather than by looking for a .git entry, because the failure this guards against
    /// is a .git that exists but cannot be followed.
    /// </summary>
    private static bool IsGitUsable(string pwizRoot)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = pwizRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("rev-parse");
            psi.ArgumentList.Add("HEAD");
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            proc.StandardOutput.ReadToEnd();
            proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            return proc.ExitCode == 0;
        }
        catch (Exception)
        {
            // git not on PATH at all.
            return false;
        }
    }

    /// <summary>
    /// The commit the pin URL points at: the most recent one that touched this archive, so the
    /// URL stays valid and byte-immutable even as the branch moves on. In a shallow clone it can
    /// be the shallow boundary instead (see the class remarks).
    /// </summary>
    private static string ResolvePinningCommit(string pwizRoot, string relPath)
    {
        var (exitCode, stdout, stderr) = RunGit(pwizRoot, "log", "-1", "--format=%H", "--", relPath);
        if (exitCode != 0)
            throw new InvalidOperationException($"git log failed for {relPath}: {stderr.Trim()}");

        // Empty means "tracked path with no commits touching it" -- caller decides what to do.
        return stdout.Trim();
    }

    /// <summary>
    /// The git blob ID of the archive as committed at HEAD: the pin's Version. Empty when HEAD
    /// does not contain the path.
    /// </summary>
    private static string ResolveCommittedBlob(string pwizRoot, string relPath)
    {
        // "./" resolves the path against the working directory, as git log's pathspec does,
        // rather than against the top of the repository.
        var (exitCode, stdout, _) = RunGit(pwizRoot, "rev-parse", "--verify", "--quiet", $"HEAD:./{relPath}");
        return exitCode == 0 ? stdout.Trim() : string.Empty;
    }

    /// <summary>True when the working copy (and index) of the archive match HEAD.</summary>
    private static bool MatchesHead(string pwizRoot, string relPath)
    {
        var (exitCode, _, stderr) = RunGit(pwizRoot, "diff", "--quiet", "--no-ext-diff", "HEAD", "--", relPath);
        if (exitCode > 1)
            throw new InvalidOperationException($"git diff failed for {relPath}: {stderr.Trim()}");
        return exitCode == 0;
    }

    /// <summary>
    /// The commits git treats as parentless because the clone is shallow; empty for a full clone.
    /// <c>git log -1 -- path</c> returns one of these for every path not changed since.
    /// </summary>
    private static HashSet<string> ReadShallowBoundaries(string pwizRoot)
    {
        var boundaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // --git-path, not .git/shallow: in a worktree the file lives in the common git dir.
        var (exitCode, stdout, _) = RunGit(pwizRoot, "rev-parse", "--git-path", "shallow");
        if (exitCode != 0)
            return boundaries;
        string shallowFile = Path.GetFullPath(Path.Combine(pwizRoot, stdout.Trim()));
        if (!File.Exists(shallowFile))
            return boundaries;
        foreach (string line in File.ReadAllLines(shallowFile))
        {
            if (line.Trim().Length > 0)
                boundaries.Add(line.Trim());
        }
        return boundaries;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunGit(string pwizRoot, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = pwizRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        // Read stderr on another thread: reading the pipes one after the other deadlocks once
        // the unread one fills its buffer.
        var stderrTask = proc.StandardError.ReadToEndAsync();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = stderrTask.GetAwaiter().GetResult();
        proc.WaitForExit();
        return (proc.ExitCode, stdout, stderr);
    }

    private static string Sha256Hex(string absPath)
    {
        using var stream = File.OpenRead(absPath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// Formats one vendor entry as a C# array-initializer element. Layout is kept aligned with
    /// the runtime source so diffs stay readable.
    /// </summary>
    private static string FormatPin(string name, string blob, string sha256, string url,
        string[] prefixes, string os)
    {
        string prefixCsv = string.Join(", ", prefixes.Select(p => $"\"{p}\""));
        var sb = new StringBuilder();
        sb.Append("    new VendorSdkPin(\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"        Name: \"{name}\",\r\n");
        // scripts/installer/build.ps1 reads Version back out of this file (Name then Version, on
        // consecutive lines) to name its pre-extracted cache directories.
        sb.Append(CultureInfo.InvariantCulture, $"        Version: \"{blob.AsSpan(0, 12)}\",\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"        Url: \"{url}\",\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"        Sha256: \"{sha256}\",\r\n");
        // Os is optional on the record, so emit it only when the vendor declares one - that
        // keeps the generated file unchanged for the vendors that need a single archive.
        if (!string.IsNullOrEmpty(os))
        {
            sb.Append(CultureInfo.InvariantCulture, $"        AssemblyPrefixes: new[] {{ {prefixCsv} }},\r\n");
            sb.Append(CultureInfo.InvariantCulture, $"        Os: \"{os}\"),");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"        AssemblyPrefixes: new[] {{ {prefixCsv} }}),");
        }
        return sb.ToString();
    }
}
