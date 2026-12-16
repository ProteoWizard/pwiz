# ProteoWizard.Skyline.RemoteReports

Reads report rows from a [Skyline](https://skyline.ms) document without Skyline. The document is
read as a stream, so memory does not grow with its size, and it can stay where it is: from a
`.sky.zip` on a web server such as Panorama, only the `.sky` is downloaded, not the much larger
chromatograms and spectral libraries.

This is not Skyline's report engine. It reads the `.sky` file in its own way and supports only the
columns in `TransitionReportColumn.All`, one row for each transition and replicate.

Targets .NET 10. The library uses no reflection or dynamic code, so it works with trimming
and Native AOT.

## A report from a document on Panorama

```csharp
using pwiz.Skyline.RemoteReports;
using pwiz.Skyline.RemoteReports.Sky;
using pwiz.Skyline.RemoteReports.Zip;

using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
// To sign in, set client.DefaultRequestHeaders.Authorization
using var stream = HttpRangeStream.Open(client, uri);
var archive = new SkyArchive(stream, "MyDocument.sky.zip");
using var sky = archive.OpenSky();
using var document = new SkyDocumentReader(sky);
foreach (var rows in new TransitionReportReader(document).ReadPeptideRows())
{
    foreach (var row in rows)
        Console.WriteLine($"{row.Peptide} {row.FragmentIon} {row.ReplicateName} {row.Area}");
}
```

* For a file on disk, use `File.OpenRead` in place of `HttpRangeStream.Open`. `SkyArchive` also
  takes a `.sky` that is not in a zip.
* If the server refuses access, `HttpRangeStream.Open` throws an `HttpRequestException` whose
  `StatusCode` is 401 or 403.
* `SkypFile` reads the `.skyp` files that Panorama offers, which hold the address of a `.sky.zip`.
* `document.Settings` has the replicates, with their sample types and annotations.

## Columns

`TransitionReportColumn.All` has each column's name, its property path in a Skyline report
definition (`.skyr`), and its values.

```csharp
foreach (var column in TransitionReportColumn.All)
{
    if (column is TransitionReportColumn<double?> numberColumn)
        Console.WriteLine($"{column.Name}: {numberColumn.GetValue(row)}");
}
```

## Differences from Skyline's report

* `AcquiredTime` is as the `.sky` has it, in the time zone of the computer that saved it, which
  the `.sky` does not record. Skyline reads the exact time from the `.skyd`.
* Small molecules are left out, and so are the linked peptides and crosslinkers of crosslinked
  peptides.

## Reading the document yourself

`SkyDocumentReader` gives the proteins, peptides, precursors, transitions and their peaks. A
program that cannot read synchronously, such as one in a browser, can use `ZipDirectoryReader`,
which says which bytes of a zip to read and leaves the reading to the program.

## Versions

A package has the version of the Skyline built from the same source.
