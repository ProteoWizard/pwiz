namespace Pwiz.Data.MsData;

/// <summary>
/// Version string for the pwiz-sharp MSData assembly. Port of pwiz.CLI's
/// <c>pwiz.CLI.msdata.Version.ToString()</c>, used by consumers that want to
/// display the underlying pwiz version.
/// </summary>
public static class ProteoWizardVersion
{
    /// <summary>Returns <see cref="MSData.PwizVersion"/>, e.g. "4.0.26327".</summary>
    public new static string ToString() => MSData.PwizVersion;
}
