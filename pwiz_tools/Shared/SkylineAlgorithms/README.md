# ProteoWizard.Skyline.Algorithms

Algorithms from [Skyline](https://skyline.ms), in a library with no UI and no document model,
for programs that need the same numbers Skyline gives:

* Calibration curves (linear, linear through zero, quadratic, linear in log space, bilinear)
  with Skyline's weighting, and limits of detection
* Reading the chromatograms in a Skyline results file (`.skyd`), every format version Skyline
  has written, and interpolating them the way Skyline does
* The ratio of two chromatograms by correlating them, as RelEx did (MacCoss et al., Anal. Chem.
  2003, 75, 6912)

For reading a `.sky` document, see
[ProteoWizard.Skyline.RemoteReports](https://www.nuget.org/packages/ProteoWizard.Skyline.RemoteReports).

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
