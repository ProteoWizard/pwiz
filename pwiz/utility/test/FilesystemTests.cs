// AI assistance: Claude <noreply .at. anthropic.com>
using Pwiz.Util.Misc;

namespace Pwiz.Util.Tests;

/// <summary>
/// Controls for <see cref="Filesystem.GetLinkTargetPath"/>: the path a vendor reader hands an
/// SDK that would otherwise measure a symbolic link instead of the file behind it.
/// </summary>
[TestClass]
public class FilesystemTests
{
    [TestMethod]
    public void GetLinkTargetPath_ReturnsFinalTargetForLinksAndTheInputOtherwise()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"linktarget-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "data.raw");
            File.WriteAllText(file, "content");

            // Not a link: the supplied spelling comes back, not a full path made from it.
            Assert.AreEqual(file, Filesystem.GetLinkTargetPath(file));
            Assert.AreEqual(string.Empty, Filesystem.GetLinkTargetPath(string.Empty));
            string missing = Path.Combine(dir, "missing.raw");
            Assert.AreEqual(missing, Filesystem.GetLinkTargetPath(missing));

            string link = Path.Combine(dir, "staged.raw");
            if (!TryCreateSymbolicLink(link, "data.raw"))
                return; // Windows without Developer Mode or elevation: the link cases cannot run.

            // A relative target resolves against the link's own directory.
            Assert.AreEqual(file, Filesystem.GetLinkTargetPath(link));

            // A chain of links is followed to its end.
            string chained = Path.Combine(dir, "chained.raw");
            File.CreateSymbolicLink(chained, link);
            Assert.AreEqual(file, Filesystem.GetLinkTargetPath(chained));

            // A link whose target is gone still names that target, for the open to report.
            string dangling = Path.Combine(dir, "dangling.raw");
            File.CreateSymbolicLink(dangling, missing);
            Assert.AreEqual(missing, Filesystem.GetLinkTargetPath(dangling));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static bool TryCreateSymbolicLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return false;
        }
    }
}
