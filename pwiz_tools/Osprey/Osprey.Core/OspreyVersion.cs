/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.8) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using pwiz.Common.Pipeline;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Single source of truth for the logical "osprey version" -- the value
    /// stamped into the blib (<c>LibMetadata</c> key <c>osprey.version</c>), the parquet/sidecar score
    /// caches (<c>osprey.version</c>), and read back by
    /// <c>ParquetScoreCache.CheckParquetMetadata</c> to decide whether a cache is
    /// still compatible with the current binary. It follows the Skyline scheme
    /// (<c>YEAR.ORDINAL.BRANCH.DOY</c>); a cached score file is reused only when
    /// this version matches the current binary exactly. Any difference
    /// (release line or daily build) aborts cache reuse.
    ///
    /// By default this reflects the assembly version, which the Boost build (and
    /// the standalone build.ps1) stamp from the Osprey Jamfile constants.
    /// The <c>Directory.Build.props</c> placeholder is the fallback for ad-hoc
    /// `dotnet build` invocations that bypass those scripts.
    ///
    /// Bit-parity override: the regression harness needs the stamped version to be
    /// deterministic so the committed blib golden (which compares the
    /// <c>osprey.version</c> metadata cell exactly) does not go red on the
    /// daily-changing build version. Setting <c>OSPREY_VERSION_OVERRIDE</c> pins
    /// <see cref="Current"/> to a canonical constant for every invocation in the
    /// run. This is a diagnostic seam (mirroring the OSPREY_* env vars in
    /// <see cref="OspreyEnvironment"/>), not a production code path: the version
    /// stamp is pure provenance, so pinning it cannot mask any algorithmic drift.
    ///
    /// Lives in Osprey.Core so every project (the pipeline tasks, IO, FDR,
    /// ...) reads the same value without depending on the main exe.
    /// </summary>
    public static class OspreyVersion
    {
        /// <summary>The environment variable that pins <see cref="Current"/>.</summary>
        public const string ENV_OVERRIDE = @"OSPREY_VERSION_OVERRIDE";

        // What the build stamped into the assembly, read once.
        private static readonly string ASSEMBLY_VERSION = ResolveAssemblyVersion();
        private static readonly string ASSEMBLY_INFORMATIONAL_VERSION = ResolveAssemblyInformationalVersion();

        /// <summary>
        /// The build's logical version, or the OSPREY_VERSION_OVERRIDE pin when it is set:
        /// the regression harness pins it for a deterministic golden, and a developer pins it
        /// to reuse artifacts another day's build wrote (every artifact's stamp must match it).
        /// The pin is read through <see cref="OspreyEnvironment"/>'s variable seam on each
        /// access, so a test can run one in-process command as another build.
        /// </summary>
        public static string Current => VersionOverride ?? ASSEMBLY_VERSION;

        /// <summary>
        /// The full informational version stamped by the build:
        /// <c>YEAR.ORDINAL.BRANCH.DOY-&lt;shorthash&gt;[-dirty]</c>. Mirrors the
        /// Skyline <c>AssemblyInformationalVersion</c> scheme (see
        /// pwiz_tools/Skyline/SkylineCore/Model/Util/Install.cs) so a binary is always traceable to
        /// its source commit -- the defect that made a build-vs-build FDRBench
        /// attribution impossible. The hash is
        /// stamped on every build path by pwiz_tools/Osprey/Directory.Build.targets;
        /// falls back to the bare numeric <see cref="Current"/> for a non-git build
        /// or under the bit-parity <c>OSPREY_VERSION_OVERRIDE</c>.
        /// </summary>
        public static string InformationalVersion => VersionOverride ?? ASSEMBLY_INFORMATIONAL_VERSION;

        /// <summary>
        /// Git short hash parsed from <see cref="InformationalVersion"/> (empty for
        /// a non-git build). Follows the Skyline split convention: the token after
        /// the numeric version, without any trailing <c>-dirty</c> marker.
        /// </summary>
        public static string GitHash => ExtractGitHash(InformationalVersion);

        /// <summary>
        /// Human-facing version, Skyline-style <c>26.1.1.182 (b2373f9f9c)</c> (or
        /// <c>... (b2373f9f9c-dirty)</c>); the plain numeric version when no hash
        /// is stamped. Used by <c>--version</c> and the startup log.
        /// </summary>
        public static string DisplayVersion => FormatDisplay(InformationalVersion);

        /// <summary>
        /// The stamp a writer embeds in an artifact it is producing now: <paramref name="task"/>
        /// and <paramref name="key"/> under this build's <see cref="Current"/>.
        /// </summary>
        public static ArtifactStamp Stamp(string task, string key)
        {
            return new ArtifactStamp(task, Current, key);
        }

        /// <summary>
        /// True when <paramref name="stamp"/> says its artifact was written by <paramref name="task"/>,
        /// by this build (<see cref="Current"/>), with <paramref name="key"/> - the only case in
        /// which a run may reuse it instead of recomputing it.
        /// </summary>
        public static bool IsCurrent(this ArtifactStamp stamp, string task, string key)
        {
            return stamp.IsCurrent(task, Current, key);
        }

        /// <summary>
        /// The OSPREY_VERSION_OVERRIDE pin, or null when it is unset or empty. It replaces the
        /// informational version too, so --version and provenance stay deterministic under the
        /// regression harness (the pin carries no hash; DisplayVersion then renders it as-is).
        /// </summary>
        private static string VersionOverride
        {
            get
            {
                string overrideValue = OspreyEnvironment.VersionOverride;
                return string.IsNullOrEmpty(overrideValue) ? null : overrideValue;
            }
        }

        private static string ResolveAssemblyVersion()
        {
            // The assembly version carries the Skyline-scheme YEAR.ORDINAL.BRANCH.DOY
            // stamped by the build; Version.ToString() renders all four components.
            var version = typeof(OspreyVersion).Assembly.GetName().Version;
            return version != null ? version.ToString() : @"0.0.0.0";
        }

        private static string ResolveAssemblyInformationalVersion()
        {
            var attr = typeof(OspreyVersion).Assembly
                .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                .OfType<AssemblyInformationalVersionAttribute>().FirstOrDefault();
            string info = attr?.InformationalVersion;
            if (string.IsNullOrEmpty(info))
                return ASSEMBLY_VERSION;
            // Defensive: strip any SDK-appended source-revision metadata ("+<sha>").
            // We stamp the hash ourselves as a "-<hash>" suffix and disable the SDK
            // append (IncludeSourceRevisionInInformationalVersion=false).
            int plus = info.IndexOf('+');
            return plus >= 0 ? info.Substring(0, plus) : info;
        }

        /// <summary>
        /// Extracts the git short hash from an informational version such as
        /// <c>26.1.1.182-b2373f9f9c</c> or <c>26.1.1.182-b2373f9f9c-dirty</c>.
        /// Returns the empty string for a bare numeric version (no hash stamped).
        /// </summary>
        internal static string ExtractGitHash(string informational)
        {
            if (string.IsNullOrEmpty(informational))
                return string.Empty;
            // "26.1.1.182-b2373f9f9c[-dirty]".Split('-') -> the hash is element [1]
            // (Skyline Install.GitHash convention); a trailing "dirty" is element [2].
            var parts = informational.Split('-');
            return parts.Length > 1 ? parts[1] : string.Empty;
        }

        /// <summary>
        /// Renders an informational version Skyline-style: the numeric version
        /// followed by the hash (and any <c>-dirty</c> marker) in parentheses.
        /// A bare numeric version is returned unchanged.
        /// </summary>
        internal static string FormatDisplay(string informational)
        {
            if (string.IsNullOrEmpty(informational))
                return informational;
            // "26.1.1.182-b2373f9f9c[-dirty]" -> "26.1.1.182 (b2373f9f9c[-dirty])"
            return Regex.Replace(informational, @"^(\d+\.\d+\.\d+\.\d+)-(.+)$", @"$1 ($2)");
        }
    }
}
