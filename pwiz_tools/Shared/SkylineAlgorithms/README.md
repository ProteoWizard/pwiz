# ProteoWizard.SkylineAlgorithms

Algorithms from [Skyline](https://skyline.ms), in a library with no UI and no document model,
for programs that need the same numbers Skyline gives:

* Calibration curves (linear, linear through zero, quadratic, linear in log space, bilinear)
  with Skyline's weighting, and limits of detection
* Reading the chromatograms in a Skyline results file (`.skyd`), every format version Skyline
  has written, and interpolating them the way Skyline does
* The ratio of two chromatograms by correlating them, as RelEx did (MacCoss et al., Anal. Chem.
  2003, 75, 6912)
* Reading a Skyline document (`.sky`) one peptide at a time: replicates and their annotations,
  proteins, peptides, precursors, transitions and their peak areas, in either way Skyline saves
  transitions
* Finding the files in a zip (such as a `.sky.zip`) from only the parts of it they need, so a
  program can read the `.sky` out of a `.sky.zip` on a web server without downloading the `.skyd`.
  The library says which bytes to read; the program reads them, from disk or with HTTP Range
  requests

Targets .NET 10. The library uses no reflection or dynamic code, so it works with trimming
and Native AOT.

## Fitting a calibration curve

```csharp
using pwiz.SkylineAlgorithms.Quantification;

var points = new[]
{
    new WeightedPoint(1, 1020, 1),     // concentration, peak area ratio, weight
    new WeightedPoint(10, 9870, 0.1),
    new WeightedPoint(100, 101300, 0.01),
};
CalibrationCurve curve = CalibrationCurveFitting.FitLinear(points);
double? concentration = curve.GetX(50000);
```

## Reading chromatograms from a .skyd file

```csharp
using pwiz.SkylineAlgorithms.Formats.Skyd;

using var stream = File.OpenRead("MyDocument.skyd");
var skyd = SkydFile.Read(stream);
var groupIds = skyd.GetGroupIds();
foreach (var header in skyd.GroupHeaders)
{
    SkydGroupId id = header.TextIdIndex >= 0 ? groupIds[header.TextIdIndex] : null;
    SkydChromatogramGroup group = skyd.ReadChromatograms(stream, header).Interpolate();
}
```

## Reading peak areas from a .sky file

```csharp
using pwiz.SkylineAlgorithms.Formats.Sky;

using var reader = new SkyDocumentReader(File.OpenRead("MyDocument.sky"));
IReadOnlyList<SkyReplicate> replicates = reader.Settings.Replicates;
foreach (var entry in reader.ReadPeptides())
{
    SkyPeptide peptide = entry.Parse();     // may be called on other threads
    foreach (var precursor in peptide.Precursors)
    foreach (var peak in precursor.Peaks)
    {
        string replicate = replicates[peak.Key.ReplicateIndex].Name;
        double? area = peak.Area;
    }
}
```

## Reading the .sky out of a .sky.zip on a web server

```csharp
using pwiz.SkylineAlgorithms.Formats.Zip;

var directory = new ZipDirectoryReader(fileLength);
while (directory.NextRange.HasValue)
    directory.Supply(directory.NextRange.Value.Offset, ReadRange(directory.NextRange.Value));
ZipEntry sky = directory.Entries.First(entry => entry.Name.EndsWith(".sky"));
byte[] header = ReadRange(sky.GetLocalHeaderRange(0));
Stream data = OpenRange(sky.GetDataRange(header));     // for example, HTTP Range requests
using var reader = new SkyDocumentReader(sky.OpenDecompressed(data));
```

`ReadRange` and `OpenRange` are the program's own: the library does no I/O.

## The ratio of a peptide to its labeled standard

```csharp
using pwiz.SkylineAlgorithms.Chromatograms;

var calculator = new IonCurrentRatioCalculator { MaxShift = 3 };
IonCurrentRatio result = calculator.Calculate(lightIntensities, heavyIntensities);
double? ratio = result.Ratio;   // null when the peaks do not correlate
double? r = result.Correlation?.CorrelationCoefficient;
```

## Versions

A package has the version of the Skyline built from the same source.
