/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;
using pwiz.Common.SystemUtil.PInvoke;
using System.Text;

namespace pwiz.Common.SystemUtil
{
    public static class PathEx
    {
        /// <summary>
        /// Name a per-test working directory, short enough that it does not push command lines run
        /// against it over the length limit: long test names become their capitals and digits plus the
        /// original length, e.g. "Foo7WithBar" to "F7WB11".
        /// <para>
        /// Shared so that anything needing to name or reason about one of these directories agrees on
        /// the name. In particular the parallel test runner locks them, and a lock keyed any differently
        /// would let two tests that shorten to the same thing into the same directory at once.
        /// </para>
        /// </summary>
        public static string GetTestDirectoryName(string testName, string cultureName)
        {
            var shortened = testName.Length > 10 // Arbitrary cutoff, but too little is likely to lead to ambiguous names
                ? string.Concat(testName.Replace(@"Test", string.Empty).Where(c => char.IsUpper(c) || char.IsDigit(c))) + testName.Length
                : testName;
            return $@"{shortened}_{cultureName}";
        }

        /// <summary>
        /// Determines whether the file name in the given path has a
        /// specific extension.  Because this is Windows, the comparison
        /// is case insensitive.  Note that ToLowerInvariant() is used to make
        /// sure it works for Turkish with extensions containing the letter i
        /// (e.g. .wiff).  This does, however, make this function only work
        /// for extenstions with only lower ASCII characters, which all of
        /// ours are.
        /// </summary>
        /// <param name="path">Path to check</param>
        /// <param name="ext">Extension to check for (only lower ASCII)</param>
        /// <returns>True if the path has the extension</returns>
        public static bool HasExtension(string path, string ext)
        {
            return path.ToLowerInvariant().EndsWith(ext.ToLowerInvariant());
        }

        /// <summary>
        /// Resolves the name of an executable that ships next to the running application (in
        /// <see cref="AppContext.BaseDirectory"/>) to a rooted path. .NET Framework's Process.Start
        /// searched the current working directory for a bare executable name; .NET 8 does not, so a
        /// bundled tool invoked by bare name (e.g. "msconvert") fails to launch on net8 unless it also
        /// happens to be on PATH. Rooting the path to the application directory makes the launch work on
        /// both frameworks. If the executable is not found next to the application, the original name is
        /// returned unchanged so a PATH-based lookup can still succeed.
        /// </summary>
        public static string ResolveBundledExe(string exeName)
        {
            if (string.IsNullOrEmpty(exeName) || Path.IsPathRooted(exeName))
            {
                return exeName;
            }
            var fileName = string.IsNullOrEmpty(Path.GetExtension(exeName)) ? exeName + @".exe" : exeName;
            var candidate = Path.Combine(AppContext.BaseDirectory, fileName);
            return File.Exists(candidate) ? candidate : exeName;
        }

        /// <summary>
        /// True if <paramref name="a"/> and <paramref name="b"/> refer to the same
        /// path on disk. Normalizes both sides (GetFullPath + trailing-separator trim)
        /// and compares case-insensitively, which is the right semantics on Windows.
        /// Null/empty paths compare equal only to each other.
        /// </summary>
        public static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return string.Equals(a, b);
            try
            {
                string Normalize(string p) => Path.GetFullPath(p)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // GetFullPath throws on paths with invalid characters — fall back to a
                // raw string comparison rather than masking that as "different".
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// The metadata (length, write time) of the file that opening <paramref name="path"/>
        /// would read, or null if there is no such file.
        /// <para>
        /// A <see cref="FileInfo"/> made from a path measures a symbolic link itself: its length
        /// is 0 on Windows and the length of the stored target path on Unix, and its write time
        /// is when the link was made. Workflow managers such as Nextflow stage every input as a
        /// link, so anything that sizes a file or decides whether it changed from that metadata
        /// must ask here instead. A chain of links is followed to its end. The name of the
        /// returned <see cref="FileInfo"/> is the target's: a caller that keys on the name it
        /// was given takes it from <paramref name="path"/>.
        /// </para>
        /// <para>
        /// Never throws for a path it cannot measure. A null, empty or malformed path, a
        /// missing file, a directory, a link whose target is gone, a link loop and a target
        /// that cannot be reached all return null.
        /// </para>
        /// </summary>
        public static FileInfo GetTargetFileInfo(string path)
        {
            return GetTargetInfo(path, p => new FileInfo(p));
        }

        /// <summary>
        /// The length in bytes of the file that opening <paramref name="path"/> would read,
        /// following symbolic links as <see cref="GetTargetFileInfo"/> does, or 0 if there is
        /// no such file.
        /// </summary>
        public static long GetTargetFileLength(string path)
        {
            return GetTargetFileInfo(path)?.Length ?? 0;
        }

        /// <summary>
        /// The local time of the last write to the file or directory that opening
        /// <paramref name="path"/> would read, following symbolic links to their end. Use it
        /// in place of <see cref="File.GetLastWriteTime(string)"/>, which reports when a link
        /// was made rather than when its target changed.
        /// <para>
        /// A path with nothing to measure answers as <see cref="File.GetLastWriteTime(string)"/>
        /// does, including the 1601 epoch for a missing file and its exceptions. So does a
        /// link whose target cannot be reached.
        /// </para>
        /// </summary>
        public static DateTime GetTargetLastWriteTime(string path)
        {
            // A vendor data folder (Bruker, Agilent, Waters) may be staged as a link to the folder.
            FileSystemInfo target = GetTargetFileInfo(path);
            target ??= GetTargetInfo(path, p => new DirectoryInfo(p));
            return target?.LastWriteTime ?? File.GetLastWriteTime(path);
        }

        /// <summary>
        /// The file or directory at the end of any chain of symbolic links from
        /// <paramref name="path"/>, or null if there is none of that kind to measure.
        /// </summary>
        private static T GetTargetInfo<T>(string path, Func<string, T> createInfo) where T : FileSystemInfo
        {
            if (string.IsNullOrEmpty(path))
                return null;
            try
            {
                var info = createInfo(path);
                if (!info.Exists)
                    return null;
                if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
                    return info;
                // Null for a reparse point that is not a link (a cloud placeholder, a
                // deduplicated file), whose own metadata already describes its content.
                var target = info.ResolveLinkTarget(true) as T;
                if (target == null)
                    return info;
                return target.Exists ? target : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                                      e is ArgumentException || e is NotSupportedException ||
                                      e is System.Security.SecurityException)
            {
                return null;
            }
        }

        public static string GetCommonRoot(IEnumerable<string> paths)
        {
            string rootPath = string.Empty;
            foreach (string path in paths)
            {
                string dirName = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dirName))
                {
                    return string.Empty;
                }
                if (dirName[dirName.Length - 1] != Path.DirectorySeparatorChar)
                {
                    dirName += Path.DirectorySeparatorChar;
                }
                rootPath = string.IsNullOrEmpty(rootPath)
                    ? dirName
                    : GetCommonRoot(rootPath, dirName);
            }
            return rootPath;
        }

        public static string GetCommonRoot(string path1, string path2)
        {
            int len = Math.Min(path1.Length, path2.Length);
            int lastSep = -1;
            for (int i = 0; i < len; i++)
            {
                if (char.ToLowerInvariant(path1[i]) != char.ToLowerInvariant(path2[i]))
                    return path1.Substring(0, lastSep + 1);

                if (path1[i] == Path.DirectorySeparatorChar)
                    lastSep = i;
            }
            return path1.Substring(0, len);
        }

        public static string ShortenPathForDisplay(string path)
        {
            var parts = new List<string>(path.Split(new[] { Path.DirectorySeparatorChar }));
            if (parts.Count < 2)
                return string.Empty;

            int iElipsis = parts.IndexOf(@"...");
            int iStart = (iElipsis != -1 ? iElipsis : parts.Count - 2);
            int iRemove = iStart - 1;
            if (iRemove < 1)
            {
                iRemove = iStart;
                if (iRemove == iElipsis)
                    iRemove++;
                if (iRemove >= parts.Count - 1)
                    return parts[parts.Count - 1];
            }
            parts.RemoveAt(iRemove);
            return string.Join(Path.DirectorySeparatorChar.ToString(CultureInfo.InvariantCulture), parts.ToArray());
        }

        /// <summary>
        /// Environment variable which can be used to override <see cref="GetDownloadsPath"/>.
        /// </summary>
        public const string SKYLINE_DOWNLOAD_PATH = @"SKYLINE_DOWNLOAD_PATH";

        // From http://stackoverflow.com/questions/3795023/downloads-folder-not-special-enough
        // Get the path for the Downloads directory, avoiding the assumption that it's under the 
        // user's personal directory (it's possible to relocate it under newer versions of Windows)
        public static string GetDownloadsPath()
        {
            string path = Environment.GetEnvironmentVariable(SKYLINE_DOWNLOAD_PATH);
            if (path != null)
            {
                return path;
            }
            else if (OperatingSystem.IsWindows() && Environment.OSVersion.Version.Major >= 6)
            {
                path = Shell32.GetDownloadsFolder();
                if (path != null)
                {
                    return path;
                }
            }
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(path)) // Keep multiple versions of ReSharper happy
                path = string.Empty;
            path = Path.Combine(path, @"Downloads");
            return path;
        }

        /// <summary>
        /// Returns true if the <see cref="GetDownloadsPath"/> is likely to be a folder
        /// which is shared with other users on the computer
        /// </summary>
        public static bool IsDownloadsPathShared()
        {
            // If the "SKYLINE_DOWNLOAD_PATH" environment variable has been set in a system environment
            // variable and not a user environment variable, then assume the folder is shared
            // with other users
            return null != Environment.GetEnvironmentVariable(SKYLINE_DOWNLOAD_PATH)
                   && null == Environment.GetEnvironmentVariable(SKYLINE_DOWNLOAD_PATH, EnvironmentVariableTarget.User);
        }

        /// <summary>
        /// Wrapper around <see cref="Path.GetDirectoryName(string)"/> which, if an error occurs, adds
        /// the path to the exception message.
        /// Eventually, this method might catch the exception and try to return something reasonable,
        /// but, for now, we are trying to figure out the source of invalid paths.
        /// </summary>
        public static String GetDirectoryName(String path)
        {
            try
            {
                return Path.GetDirectoryName(path);
            }
            catch (ArgumentException e)
            {
                throw AddPathToArgumentException(e, path);
            }
        }

        public const string PREFIX_LONG_PATH = @"\\?\";

        /// <summary>
        /// Returns a path with a long-path prefix. If the passed in path already has
        /// a long-path prefix it is returned as is. Otherwise, one is prepended.
        /// </summary>
        /// <param name="path">Path to convert to long-path syntax. This must be a fully qualified path.</param>
        public static string ToLongPath(this string path)
        {
            if (path != null && path.StartsWith(PREFIX_LONG_PATH))
                return path;

            // Note: Using this function requires an already
            // fully qualified path.
            if (!IsPathFullyQualified(path))
                throw new ArgumentException($@"Failed attempting to use long-path syntax for the path '{path}' which is not fully qualified.");

            // Avoid adding the long-path prefix to a path that already has it.
            return PREFIX_LONG_PATH + path;
        }

        public const string PREFIX_LONG_PATH_UNC = @"\\?\UNC\";

        /// <summary>
        /// Returns a path as it should be shown to a user: without long-path syntax, and with
        /// <see cref="DisplayPathRoot"/> shown as <see cref="DisplayPathRootShown"/> when both are set.
        /// </summary>
        public static string DisplayPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            if (path.StartsWith(PREFIX_LONG_PATH_UNC, StringComparison.OrdinalIgnoreCase))
                path = @"\\" + path.Substring(PREFIX_LONG_PATH_UNC.Length);
            else if (path.StartsWith(PREFIX_LONG_PATH))
                path = path.Substring(PREFIX_LONG_PATH.Length);

            var root = DisplayPathRoot?.TrimEnd(Path.DirectorySeparatorChar);
            if (!string.IsNullOrEmpty(root) && DisplayPathRootShown != null &&
                path.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                (path.Length == root.Length || path[root.Length] == Path.DirectorySeparatorChar))
            {
                path = DisplayPathRootShown.TrimEnd(Path.DirectorySeparatorChar) + path.Substring(root.Length);
            }
            return path;
        }

        /// <summary>
        /// Returns text, such as a message, with every path under <see cref="DisplayPathRoot"/>
        /// shown under <see cref="DisplayPathRootShown"/> when both are set.
        /// </summary>
        public static string DisplayPathsInText(string text)
        {
            var root = DisplayPathRoot?.TrimEnd(Path.DirectorySeparatorChar);
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(root) || DisplayPathRootShown == null)
                return text;

            // Only whole folder names, so C:\proj\pwiz-work3 does not match C:\proj\pwiz-work30
            return Regex.Replace(text, Regex.Escape(root) + @"(?![\w-])",
                DisplayPathRootShown.TrimEnd(Path.DirectorySeparatorChar).Replace(@"$", @"$$"), RegexOptions.IgnoreCase);
        }

        // Test framework can set these so tutorial screenshots show the same folder from any checkout
        public static string DisplayPathRoot { get; set; }
        public static string DisplayPathRootShown { get; set; }

        /// <summary>
        /// Returns true if the path specified is relative to the current drive or working directory.
        /// Returns false if the path is fixed to a specific drive or UNC path.  This method does no
        /// validation of the path (URIs will be returned as relative as a result).
        /// </summary>
        /// <remarks>
        /// Copied from .NET 8 source code
        /// Handles paths that use the alternate directory separator.  It is a frequent mistake to
        /// assume that rooted paths (Path.IsPathRooted) are not relative.  This isn't the case.
        /// "C:a" is drive relative- meaning that it will be resolved against the current directory
        /// for C: (rooted, but relative). "C:\a" is rooted and not relative (the current directory
        /// will not be used to modify the path).
        /// </remarks>
        public static bool IsPathFullyQualified(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 2)
            {
                // It isn't fixed, it must be relative.  There is no way to specify a fixed
                // path with one character (or less).
                return false;
            }

            if (IsDirectorySeparator(path[0]))
            {
                // There is no valid way to specify a relative path with two initial slashes or
                // \? as ? isn't valid for drive relative paths and \??\ is equivalent to \\?\
                return path[1] == '?' || IsDirectorySeparator(path[1]);
            }

            // The only way to specify a fixed path that doesn't begin with two slashes
            // is the drive, colon, slash format- i.e. C:\
            return path.Length >= 3
                   && path[1] == Path.VolumeSeparatorChar
                   && IsDirectorySeparator(path[2])
                   // To match old behavior we'll check the drive character for validity as the path is technically
                   // not qualified if you don't have a valid drive. "=:\" is the "=" file's default data stream.
                   && IsValidDriveChar(path[0]);
        }

        /// <summary>
        /// True if the given character is a directory separator.
        /// </summary>
        private static bool IsDirectorySeparator(char c)
        {
            return c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;
        }

        /// <summary>
        /// Returns true if the given character is a valid drive letter. (borrowed from .NET 8 code)
        /// </summary>
        private static bool IsValidDriveChar(char value)
        {
            return (uint)((value | 0x20) - 'a') <= 'z' - 'a';
        }

        private static ArgumentException AddPathToArgumentException(ArgumentException argumentException, string path)
        {
            string messageWithPath = string.Join(Environment.NewLine, argumentException.Message, path);
            return new ArgumentException(messageWithPath, argumentException);
        }

        /// <summary>
        /// Returns the file name at the end of a path saved on any system. A document saved on
        /// Windows holds paths like D:\Data\File.raw, and off Windows <see cref="Path.GetFileName(string)"/>
        /// does not split on a backslash.
        /// </summary>
        public static string GetFileNameFromAnyPath(string path)
        {
            if (path == null || Path.DirectorySeparatorChar == '\\')
                return Path.GetFileName(path);
            return path.Substring(path.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        }

        /// <summary>
        /// Given a path to an anchor file and a path where another file used to exist, the function
        /// tests for existence of the file in the same folder as the anchor and two parent folders up.
        /// </summary>
        /// <param name="relativeFilePath">Path to the anchor file</param>
        /// <param name="findFilePath">Outdated path to the file to find</param>
        /// <returns>The path to the file, if it exists, or null if it is not found</returns>
        public static string FindExistingRelativeFile(string relativeFilePath, string findFilePath)
        {
            string fileName = GetFileNameFromAnyPath(findFilePath);
            string searchDir = Path.GetDirectoryName(relativeFilePath);
            // Look in document directory and two parent directories up
            for (int i = 0; i <= 2; i++)
            {
                string filePath = Path.Combine(searchDir ?? string.Empty, fileName ?? string.Empty);
                if (File.Exists(filePath))
                    return filePath;
                // Look in parent directory
                searchDir = Path.GetDirectoryName(searchDir);
                // Stop if the root directory was checked last
                if (searchDir == null)
                    break;
            }
            return null;
        }

        /// <summary>
        /// Apparently this was added to Path in .NET 5 and later. Several places in the project have
        /// now implemented this with either RemovePrefix or some other method.
        /// </summary>
        /// <param name="relativePathTo">The base path to make the path relative to</param>
        /// <param name="path">The full path to make relative</param>
        /// <returns>The relative path from the base path to the given path</returns>
        public static string GetRelativePath(string relativePathTo, string path)
        {
            if (!relativePathTo.EndsWith(Path.DirectorySeparatorChar.ToString()))
                relativePathTo += Path.DirectorySeparatorChar;
            return RemovePrefix(path, relativePathTo);
        }

        /// <summary>
        /// If the path starts with the prefix, then skip over the prefix; 
        /// otherwise, return the original path. This works well as a method of getting a relative
        /// path in combination with <see cref="GetCommonRoot(System.Collections.Generic.IEnumerable{string})"/>, since
        /// it is guaranteed to return a directory path ending with a Path.DirectorySeparatorChar, but not in
        /// cases where a path to a directory lacks a terminating separator. In those cases, use <see cref="GetRelativePath"/>.
        /// </summary>
        public static string RemovePrefix(string path, string prefix)
        {
            if (path.ToLowerInvariant().StartsWith(prefix.ToLowerInvariant()))
            {
                return path.Substring(prefix.Length);
            }
            return path;
        }

        /// <summary>
        /// If path is null, throw an ArgumentException
        /// </summary>
        /// <param name="path"></param>
        /// <returns>path</returns>
        public static string SafePath(string path)
        {
            if (path == null)
            {
                throw new ArgumentException(@"null path name");
            }
            return path;
        }

        /// <summary>
        /// Puts escaped quotation marks before and after the text passed in if it contains any spaces
        /// Useful for constructing command lines with arguments needing nested quotes
        /// e.g. msconvert --filter "mzRefiner \"my input1.pepXML\" \"your input2.mzid\""
        ///
        /// </summary>
        public static string EscapedPathForNestedCommandLineQuotes(this string text)
        {
            if (text.Contains(@" "))
            {
                return @"\""" + text + @"\""";
            }
            return text;
        }

        // Matches every ampersand, capturing a predefined XML entity or a complete decimal or
        // hexadecimal character reference that follows it ([0-9] rather than \d, which matches
        // non-ASCII digits)
        private static readonly Regex REGEX_AMPERSAND =
            new Regex(@"&(?:(?<entity>apos|quot|[gl]t|amp);|#(?<dec>[0-9]+);|#x(?<hex>[0-9A-Fa-f]+);)?", RegexOptions.Compiled);

        // Inspect a file path for characters that must be escaped for use in XML (currently just "&")
        // Return a suitably escaped version of the string
        public static string EscapePathForXML(string path)
        {
            if (path.Contains(@"&")) // Valid windows filename character, may need escaping
            {
                // But it may also be in use as an escape character - don't mess with &quot; etc
                path = REGEX_AMPERSAND.Replace(path, match => IsValidXmlReference(match) ? match.Value : @"&amp;" + match.Value.Substring(1));
            }
            return path;
        }

        private static bool IsValidXmlReference(Match match)
        {
            if (match.Groups[@"entity"].Success)
                return true;
            long codePoint;
            if (match.Groups[@"dec"].Success)
            {
                if (!long.TryParse(match.Groups[@"dec"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out codePoint))
                    return false;
            }
            else if (match.Groups[@"hex"].Success)
            {
                if (!long.TryParse(match.Groups[@"hex"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out codePoint))
                    return false;
            }
            else
            {
                return false;   // A bare ampersand
            }
            // The XML 1.0 Char production
            return codePoint == 0x9 || codePoint == 0xA || codePoint == 0xD ||
                   (codePoint >= 0x20 && codePoint <= 0xD7FF) ||
                   (codePoint >= 0xE000 && codePoint <= 0xFFFD) ||
                   (codePoint >= 0x10000 && codePoint <= 0x10FFFF);
        }

        /// <summary>
        /// Returns true iff c is a valid filename character (e.g. isn't one of \/*:?&lt;>|" nor a non-printable chars).
        /// </summary>
        public static bool IsValidFilenameChar(char c)
        {
            const string illegalFilename = "\\/*:?<>|\"";
            return !(c < 0x20 || c == 0x7f || illegalFilename.Contains(c));
        }

        /// <summary>
        /// Replaces invalid filename characters (\/*:?&lt;>|" and non-printable chars) with a replacement character (default '_').
        /// </summary>
        public static string ReplaceInvalidFilenameCharacters(string filename, char replacementChar = '_')
        {
            return filename.All(IsValidFilenameChar) ? filename : new string(filename.Select(c => IsValidFilenameChar(c) ? c : '_').ToArray());
        }

        /// <summary>
        /// Like Path.GetRandomFileName(), but in test context adds some legal but unusual characters for robustness testing
        /// </summary>
        /// <returns>a random filename</returns>
        public static string GetRandomFileName()
        {
            var result = Path.GetRandomFileName();
            if (!string.IsNullOrEmpty(RandomFileNameDecoration))
            {
                // Introduce some potentially troublesome characters like space, caret, ampersand to test our handling
                // Adding Unicode here (e.g. 试验, means "test") breaks many 3rd party tools (e.g. msFragger), causes trouble
                // with mz5 reader, etc so we don't do it for certain tests
                result = RandomFileNameDecoration + result;
            }
            return result;
        }

        // Test framework can set this to something like  @""t^m&p 试验" to help check our handling of unusual filename characters
        public static string RandomFileNameDecoration { get; set; }

        // Like Path.GetTempFileName(), but allows you to set the extension of the created tempfile
        public static string GetTempFileNameWithExtension(string ext)
        {
            var fileName = Path.GetTempFileName();
            if (!string.IsNullOrWhiteSpace(ext))
            {
                var fileNameNew = Path.ChangeExtension(fileName, ext);
                if (!fileName.Equals(fileNameNew))
                {
                    File.Move(fileName, fileNameNew);
                    return fileNameNew;
                }
            }
            return fileName;
        }

        /// <summary>
        /// Replaces backslashes with forward slashes. Used when paths are sent over
        /// JSON/MCP protocols where forward slashes are the expected convention.
        /// </summary>
        public static string ToForwardSlashPath(this string path)
        {
            return path?.Replace('\\', '/');
        }

        /// <summary>
        /// We often encounter tools that can't deal with Unicode characters in file paths, this method
        /// will try to convert such paths to a non-Unicode version using the 8.3 format short path name.
        /// Converts only the segments that need it, to avoid trashing filename extensions.
        /// e.g. "C:\Program Files\Common Files\my files with ünicode\foo.mzml" (note the umlaut U) => ""C:\Program Files\Common Files\MYFILE~1\foo.mzml"
        ///
        /// Only works on NTFS volumes, with 8.3 support enabled. So, for example, not on Docker instances.
        ///
        /// N.B there is an equivalent function in pwiz CLI util.Filesystem, but not all uses of
        /// this capability necessarily want to depend on the CLI. The Skyline test system checks for
        /// identical performance of the two implementations.
        ///
        /// </summary>
        /// <param name="path">Path to an existing file</param>
        /// <returns>Path with unicode segments changed to 8.3 representation, if possible</returns>    
        public static string GetNonUnicodePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            // Check for non-printable or non-ASCII characters. Only Windows has 8.3 names.
            var hasNonAscii = path.Any(c => c < 32 || c > 126);
            if (!hasNonAscii || !OperatingSystem.IsWindows())
            {
                return path;
            }

            var fullPath = Path.GetFullPath(path);
            var segments = fullPath.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            var currentPath = segments[0] + Path.DirectorySeparatorChar; // Root directory

            foreach (var segment in segments.Skip(1))
            {
                var nextPath = Path.Combine(currentPath, segment);

                // Replace segment with 8.3 short name only if it contains non-ASCII
                var needsShort = segment.Any(c => c < 32 || c > 126);
                if (needsShort && (Directory.Exists(nextPath) || File.Exists(nextPath)))
                {
                    var sb = new StringBuilder(260);
                    var result = Kernel32.GetShortPathName(nextPath, sb, sb.Capacity);
                    if (result > 0)
                    {
                        var shortSegment = Path.GetFileName(sb.ToString());
                        nextPath = Path.Combine(currentPath, shortSegment);
                    }
                }

                currentPath = nextPath;
            }

            return currentPath;
        }

    }

    /// <summary>
    /// Sets the current directory for the duration of the object's lifetime (typically within a using() block),
    /// then restores it back to its original value
    /// </summary>
    public class CurrentDirectorySetter : IDisposable
    {
        private string PreviousDirectory { get; }

        public CurrentDirectorySetter(string directory)
        {
            PreviousDirectory = Directory.GetCurrentDirectory();
            Directory.SetCurrentDirectory(directory);
        }

        public void Dispose()
        {
            Directory.SetCurrentDirectory(PreviousDirectory);
        }
    }
}
