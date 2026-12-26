/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using pwiz.Common.CommonResources;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// Finds out whether a newer version of a product than this one has been published. A
    /// product is published in a folder (its install URL) that holds a manifest named for it,
    /// ProductName.json, and the files of each version. The manifest's "version" property is
    /// the current version: <code>{ "version": "26.1.1.260" }</code>. A manifest that lists
    /// its releases names the commit each was built from, and then a release of the running
    /// version built from a later commit is newer too (see <see cref="PublishedRelease"/>).
    /// Whatever else the manifest holds is ignored here, so the file can grow without
    /// breaking installed copies. Nothing in this class depends on the product or on a user
    /// interface.
    /// </summary>
    public class PublishedVersionChecker
    {
        public const string MANIFEST_EXTENSION = ".json";
        public const string VERSION_PROPERTY = "version";
        public const string NO_NET_RUNTIME_INFIX = "-NoNetRuntime";
        public const string INSTALLER_INFIX = "-Setup-";
        public const string INSTALLER_EXTENSION = ".exe";

        public PublishedVersionChecker(string productName, string installUrl, Version currentVersion)
        {
            ProductName = productName;
            InstallUrl = installUrl;
            CurrentVersion = currentVersion;
        }

        /// <summary>
        /// The version that is running, or null when it is not known, in which case any
        /// published version counts as newer.
        /// </summary>
        public Version CurrentVersion { get; set; }

        /// <summary>
        /// The Git commit the running version was built from, as much of its hash as is
        /// known, or null. Two releases of one day have one version and differ only in this.
        /// </summary>
        public string CurrentCommit { get; set; }

        /// <summary>
        /// The folder the manifest and the files of each version are published in.
        /// </summary>
        public string InstallUrl { get; set; }

        public string ProductName { get; set; }

        public Uri ManifestUri
        {
            get { return GetPublishedUri(ProductName + MANIFEST_EXTENSION); }
        }

        /// <summary>
        /// The address of a file in the published folder. The file name is escaped as one path
        /// segment, since a product name can hold characters such as '#' and '%' that mean
        /// something else in a URL.
        /// </summary>
        public Uri GetPublishedUri(string fileName)
        {
            string folderUrl = InstallUrl.EndsWith(@"/") ? InstallUrl : InstallUrl + @"/";
            return new Uri(folderUrl + Uri.EscapeDataString(fileName));
        }

        /// <summary>
        /// For a check that failed because the folder has no manifest for this product, which
        /// is what a product with no release yet looks like: text that says so and where it
        /// looked. Null for any other failure.
        /// </summary>
        public string GetNotPublishedText(Exception exception)
        {
            if (!(exception is NetworkRequestException { StatusCode: HttpStatusCode.NotFound }))
                return null;
            return string.Format(MessageResources.PublishedVersionChecker_GetNotPublishedText_No_release_of__0__has_been_published_at__1_, ProductName, InstallUrl);
        }

        /// <summary>
        /// The published version when it is newer than this one, otherwise null. It is this
        /// one's own version when the current release is a later commit of the same day.
        /// </summary>
        public Version CheckForNewerVersion()
        {
            var published = DownloadManifest().Current;
            return IsNewer(published) ? published.Version : null;
        }

        public bool IsNewer(PublishedRelease published)
        {
            return published.IsNewerThan(CurrentVersion, CurrentCommit);
        }

        public Version DownloadPublishedVersion()
        {
            return DownloadManifest().Version;
        }

        /// <summary>
        /// What the manifest said when it was last downloaded, or null before that.
        /// </summary>
        public PublishedManifest LastManifest { get; private set; }

        public PublishedManifest DownloadManifest()
        {
            string json = DownloadManifestText();
            try
            {
                return LastManifest = PublishedManifest.Parse(json);
            }
            catch (Exception x)
            {
                throw new InvalidDataException(string.Format(
                    MessageResources.PublishedVersionChecker_DownloadPublishedVersion_The_update_information_at__0__could_not_be_read_,
                    ManifestUri), x);
            }
        }

        protected virtual string DownloadManifestText()
        {
            using var client = new HttpClientWithProgress();
            return client.DownloadString(ManifestUri);
        }

        /// <summary>
        /// Downloads a file of the published folder into the temporary folder and returns its path.
        /// The name must be a file name alone: one with a folder in it, as a name taken from a
        /// manifest could have, would be written outside the temporary folder.
        /// </summary>
        public virtual string DownloadPublishedFile(IProgressMonitor progressMonitor, string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !Equals(fileName, Path.GetFileName(fileName)))
                throw new ArgumentException($@"Not a file name: {fileName}", nameof(fileName));
            string filePath = Path.Combine(Path.GetTempPath(), fileName);
            using var httpClient = new HttpClientWithProgress(progressMonitor);
            // The size the manifest gives, since the server sends the file without saying
            // how long it is, and progress is a share of the whole
            httpClient.DownloadFile(GetPublishedUri(fileName), filePath, LastManifest?.GetSize(fileName));
            return filePath;
        }

        /// <summary>
        /// False when the manifest lists the file's SHA-256 and the downloaded file has
        /// another: it is not the file that was published, whoever signed it. True when the
        /// manifest has nothing to say about the file.
        /// </summary>
        public bool IsPublishedFile(string filePath)
        {
            string published = LastManifest?.GetSha256(Path.GetFileName(filePath));
            if (string.IsNullOrEmpty(published))
                return true;
            using var stream = File.OpenRead(filePath);
            string downloaded = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(published, downloaded, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether this installation runs on a .NET runtime installed on the machine, and so is
        /// offered the installer without one, keeping the kind of installation the user chose.
        /// </summary>
        public bool NoNetRuntime { get; set; }

        /// <summary>
        /// Whether this installation was installed "for me", rather than for everyone.
        /// </summary>
        public bool CurrentUserInstallation { get; set; }

        /// <summary>
        /// A version's installer is ProductName-Setup-version.exe, which carries its own .NET
        /// runtime, or ProductName-NoNetRuntime-Setup-version.exe, which needs one installed.
        /// The current release's installer is the one the manifest last downloaded names for
        /// it, since a second release of one day is published under another name.
        /// </summary>
        public string GetInstallerFileName(Version version)
        {
            var current = LastManifest?.Current;
            return current != null && Equals(current.Version, version)
                ? GetInstallerFileName(current)
                : GetVersionInstallerFileName(version);
        }

        /// <summary>
        /// The installer of a release, of the kind this installation was made by: as the
        /// release names it, or as its version does when the release lists no files.
        /// </summary>
        public string GetInstallerFileName(PublishedRelease release)
        {
            return release.GetFileName(PublishedFile.KIND_INSTALLER, null, NoNetRuntime) ??
                   GetVersionInstallerFileName(release.Version);
        }

        private string GetVersionInstallerFileName(Version version)
        {
            string variant = NoNetRuntime ? NO_NET_RUNTIME_INFIX : string.Empty;
            return ProductName + variant + INSTALLER_INFIX + version + INSTALLER_EXTENSION;
        }

        public Uri GetInstallerUri(Version version)
        {
            return GetPublishedUri(GetInstallerFileName(version));
        }

        /// <summary>
        /// True if a downloaded installer may be run: it is signed by the publisher that signed
        /// this program (see <see cref="AuthenticodeSignature.IsTrustedInstaller"/>).
        /// </summary>
        public virtual bool IsTrustedInstaller(string installerPath)
        {
            // The installers are for Windows, and so is the way their signatures are read
            if (!OperatingSystem.IsWindows())
                return false;
            using var process = Process.GetCurrentProcess();
            return AuthenticodeSignature.IsTrustedInstaller(installerPath, process.MainModule?.FileName);
        }

        /// <summary>
        /// Downloads the given version's installer into the temporary folder and returns its path.
        /// </summary>
        public virtual string DownloadInstaller(IProgressMonitor progressMonitor, Version version)
        {
            return DownloadPublishedFile(progressMonitor, GetInstallerFileName(version));
        }

        /// <summary>
        /// Starts a downloaded installer with no questions: /SILENT shows only its progress.
        /// The install mode is this installation's, so that the installer replaces it instead
        /// of putting a second one beside it; an installation for everyone needs the
        /// administrator rights its owner already has.
        /// </summary>
        public virtual void RunInstaller(string installerPath)
        {
            StartInstaller(installerPath);
        }

        protected void StartInstaller(string installerPath, string moreArguments = null)
        {
            string arguments = @"/SILENT /SUPPRESSMSGBOXES /NORESTART " +
                               (CurrentUserInstallation ? @"/CURRENTUSER" : @"/ALLUSERS");
            if (!string.IsNullOrEmpty(moreArguments))
                arguments += @" " + moreArguments;
            Process.Start(new ProcessStartInfo(installerPath, arguments) { UseShellExecute = true });
        }
    }

    /// <summary>
    /// What a product's manifest says is published: the current release, which is only a
    /// version in an older manifest, and for each file of each release still published its
    /// size and SHA-256.
    /// </summary>
    public class PublishedManifest
    {
        private const string COMMIT_PROPERTY = "commit";
        private const string RELEASES_PROPERTY = "releases";
        private const string FILES_PROPERTY = "files";

        private readonly Dictionary<string, PublishedFile> _filesByName;

        private PublishedManifest(PublishedRelease current, Dictionary<string, PublishedFile> filesByName,
            IEnumerable<PublishedRelease> releases)
        {
            Current = current;
            _filesByName = filesByName;
            Releases = releases.ToArray();
        }

        public Version Version { get { return Current.Version; } }

        /// <summary>
        /// The release the manifest names as current. Never null.
        /// </summary>
        public PublishedRelease Current { get; }

        /// <summary>
        /// Every release the manifest lists with its files, in the order it lists them. Empty
        /// for an older manifest, which names only a version.
        /// </summary>
        public IList<PublishedRelease> Releases { get; }

        /// <summary>
        /// The release of a version still published: the current one when it is of that
        /// version, else the first one the manifest lists, or null when it lists none.
        /// </summary>
        public PublishedRelease FindRelease(Version version)
        {
            if (Equals(Current.Version, version))
                return Current;
            return Releases.FirstOrDefault(release => Equals(release.Version, version));
        }

        /// <summary>
        /// The SHA-256 the manifest gives for a file, in hexadecimal, or null when it lists
        /// no such file or no hash for it.
        /// </summary>
        public string GetSha256(string fileName)
        {
            return FindFile(fileName)?.Sha256;
        }

        /// <summary>
        /// The size in bytes the manifest gives for a file, or null when it lists no such
        /// file or no size for it.
        /// </summary>
        public long? GetSize(string fileName)
        {
            return FindFile(fileName)?.Size;
        }

        private PublishedFile FindFile(string fileName)
        {
            return fileName != null && _filesByName.TryGetValue(fileName, out var file) ? file : null;
        }

        /// <summary>
        /// Throws when the text is not a manifest with a version. Whatever else is in it and
        /// not understood is ignored, as the manifest's readers are asked to.
        /// </summary>
        public static PublishedManifest Parse(string json)
        {
            var manifest = JObject.Parse(json);
            var version = Version.Parse(manifest.Value<string>(PublishedVersionChecker.VERSION_PROPERTY));
            string commit = ReadString(manifest, COMMIT_PROPERTY);
            var filesByName = new Dictionary<string, PublishedFile>(StringComparer.OrdinalIgnoreCase);
            IList<PublishedFile> currentFiles = null;
            var earlierCommits = new List<string>();
            var releases = new List<PublishedRelease>();
            foreach (var release in (manifest[RELEASES_PROPERTY] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                var files = ((release[FILES_PROPERTY] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    .Select(PublishedFile.FromJson).Where(file => file != null).ToList();
                foreach (var file in files)
                    filesByName[file.Name] = file;
                if (Version.TryParse(ReadString(release, PublishedVersionChecker.VERSION_PROPERTY), out var listedVersion))
                    releases.Add(new PublishedRelease(listedVersion, ReadString(release, COMMIT_PROPERTY), null, files));
                // The releases of the current version: the current one, which the manifest
                // names by its commit or else lists first, and those it took the place of
                if (!Version.TryParse(ReadString(release, PublishedVersionChecker.VERSION_PROPERTY), out var releaseVersion) ||
                    !Equals(releaseVersion, version))
                {
                    continue;
                }
                string releaseCommit = ReadString(release, COMMIT_PROPERTY);
                bool isCurrent = currentFiles == null &&
                                 (commit == null || PublishedRelease.IsSameCommit(commit, releaseCommit));
                if (isCurrent)
                    currentFiles = files;
                else if (!string.IsNullOrEmpty(releaseCommit))
                    earlierCommits.Add(releaseCommit);
            }
            return new PublishedManifest(new PublishedRelease(version, commit, earlierCommits, currentFiles), filesByName, releases);
        }

        internal static string ReadString(JObject json, string property)
        {
            return json[property]?.Type == JTokenType.String ? json.Value<string>(property) : null;
        }
    }

    /// <summary>
    /// A release as its manifest lists it: the version, the Git commit it was built from and
    /// its files. The commit is what tells two releases of one day apart, since the version
    /// counts days. A release is newer than a running copy of its own version only when the
    /// manifest also lists the commit that copy was built from, as one this release took
    /// the place of. A copy the manifest does not list, such as a build of a developer or a
    /// release that was withdrawn, is left as it is.
    /// </summary>
    public class PublishedRelease
    {
        public const int SHORT_COMMIT_LENGTH = 10;
        private const int MIN_COMMIT_LENGTH = 7;

        public PublishedRelease(Version version, string commit = null, IEnumerable<string> earlierCommits = null,
            IEnumerable<PublishedFile> files = null)
        {
            Version = version;
            Commit = string.IsNullOrEmpty(commit) ? null : commit;
            EarlierCommits = (earlierCommits ?? Enumerable.Empty<string>()).ToArray();
            Files = (files ?? Enumerable.Empty<PublishedFile>()).ToArray();
        }

        public Version Version { get; }

        /// <summary>
        /// The hash of the commit, or null in a manifest that names none.
        /// </summary>
        public string Commit { get; }

        /// <summary>
        /// The commits of the other releases of this version the manifest lists.
        /// </summary>
        public IList<string> EarlierCommits { get; }

        public IList<PublishedFile> Files { get; }

        public bool IsNewerThan(Version currentVersion, string currentCommit)
        {
            if (currentVersion == null)
                return true;
            int compare = Version.CompareTo(currentVersion);
            if (compare != 0)
                return compare > 0;
            return !IsSameCommit(Commit, currentCommit) &&
                   EarlierCommits.Any(earlier => IsSameCommit(earlier, currentCommit));
        }

        /// <summary>
        /// The name of the file of a kind, for a platform when one is given, that carries
        /// its own .NET runtime or needs one installed, or null when no such file is listed.
        /// </summary>
        public string GetFileName(string kind, string platform, bool noNetRuntime)
        {
            return Files.FirstOrDefault(file => Equals(file.Kind, kind) &&
                                                (platform == null || Equals(file.Platform, platform)) &&
                                                file.NoNetRuntime == noNetRuntime)?.Name;
        }

        /// <summary>
        /// The version, followed by the short hash of the commit when the version alone would
        /// not tell this release from the other one in a sentence.
        /// </summary>
        public static string GetVersionText(Version version, string commit, bool withCommit)
        {
            if (!withCommit || string.IsNullOrEmpty(commit))
                return version.ToString();
            return version + @"-" + (commit.Length > SHORT_COMMIT_LENGTH ? commit.Substring(0, SHORT_COMMIT_LENGTH) : commit);
        }

        /// <summary>
        /// Whether two hashes name one commit, either of which may be only the start of it.
        /// </summary>
        public static bool IsSameCommit(string commit, string otherCommit)
        {
            if (string.IsNullOrEmpty(commit) || string.IsNullOrEmpty(otherCommit))
                return false;
            if (Math.Min(commit.Length, otherCommit.Length) < MIN_COMMIT_LENGTH)
                return false;
            return commit.StartsWith(otherCommit, StringComparison.OrdinalIgnoreCase) ||
                   otherCommit.StartsWith(commit, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// A file of a release as its manifest lists it.
    /// </summary>
    public class PublishedFile
    {
        public const string KIND_INSTALLER = "installer";
        public const string KIND_ZIP = "zip";
        private const string NAME_PROPERTY = "name";
        private const string KIND_PROPERTY = "kind";
        private const string PLATFORM_PROPERTY = "platform";
        private const string RUNTIME_PROPERTY = "runtime";
        private const string RUNTIME_NONE = "none";
        private const string SIZE_PROPERTY = "size";
        private const string SHA256_PROPERTY = "sha256";

        public PublishedFile(string name, string kind, string platform, bool noNetRuntime, string sha256 = null, long? size = null)
        {
            Name = name;
            Kind = kind;
            Platform = platform;
            NoNetRuntime = noNetRuntime;
            Sha256 = sha256;
            Size = size;
        }

        public string Name { get; }
        public string Kind { get; }
        public string Platform { get; }
        /// <summary>
        /// Whether the file needs a .NET runtime installed on the machine.
        /// </summary>
        public bool NoNetRuntime { get; }
        public string Sha256 { get; }
        /// <summary>
        /// The size of the file in bytes, or null when the manifest does not give it.
        /// </summary>
        public long? Size { get; }

        /// <summary>
        /// Null for an entry without a name.
        /// </summary>
        public static PublishedFile FromJson(JObject json)
        {
            string name = PublishedManifest.ReadString(json, NAME_PROPERTY);
            if (string.IsNullOrEmpty(name))
                return null;
            return new PublishedFile(name, PublishedManifest.ReadString(json, KIND_PROPERTY),
                PublishedManifest.ReadString(json, PLATFORM_PROPERTY),
                Equals(PublishedManifest.ReadString(json, RUNTIME_PROPERTY), RUNTIME_NONE),
                PublishedManifest.ReadString(json, SHA256_PROPERTY),
                json[SIZE_PROPERTY]?.Type == JTokenType.Integer ? json.Value<long>(SIZE_PROPERTY) : null);
        }

        public JObject ToJson()
        {
            var json = new JObject { { NAME_PROPERTY, Name } };
            if (Kind != null)
                json.Add(KIND_PROPERTY, Kind);
            if (Platform != null)
                json.Add(PLATFORM_PROPERTY, Platform);
            if (NoNetRuntime)
                json.Add(RUNTIME_PROPERTY, RUNTIME_NONE);
            if (Size.HasValue)
                json.Add(SIZE_PROPERTY, Size.Value);
            if (Sha256 != null)
                json.Add(SHA256_PROPERTY, Sha256);
            return json;
        }
    }
}
