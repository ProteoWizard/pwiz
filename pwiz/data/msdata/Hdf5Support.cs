using System.Runtime.InteropServices;

namespace Pwiz.Data.MsData;

/// <summary>
/// Whether this build can read and write the HDF5-backed formats, mzMLb and mz5.
/// </summary>
/// <remarks>
/// HDF.PInvoke bundles libhdf5 only for x64 and x86, so a build for any other processor
/// ($(PwizHdf5Processors) in MsData.csproj) defines NO_HDF5. The readers then still recognize
/// both formats, so the user is told which format cannot be read instead of getting an
/// unknown-file error, but they refuse to read them and the mzMLb writer refuses to write.
/// Without it, the first HDF5 call fails inside HDF.PInvoke's static constructor, which the
/// readers' identify step would report as an unknown file.
/// </remarks>
public static class Hdf5Support
{
    /// <summary>True when libhdf5 ships with this build, so mzMLb and mz5 work.</summary>
    public static bool IsAvailable =>
#if NO_HDF5
        false;
#else
        true;
#endif

    /// <summary>The exception to throw when asked to read or write <paramref name="formatName"/> without HDF5.</summary>
    public static NotSupportedException CreateNotSupportedException(string formatName)
    {
        return new NotSupportedException(
            $"{formatName} files are not supported on {RuntimeInformation.ProcessArchitecture} processors: this build has no HDF5 library for them.");
    }
}
