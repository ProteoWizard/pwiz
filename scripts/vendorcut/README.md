# VendorCut - small vendor files cut from large ones

Tools that write a smaller copy of a vendor data file, for test fixtures and perf-test data, by
keeping part of the acquisition and rewriting everything that describes the whole run.

| Tool | Format | Keeps |
|---|---|---|
| `RawCut` | Thermo `.raw` | the first N scans |
| `WiffCut` | Sciex `.wiff2` + `.wiff.scan` | a contiguous range of cycles |

Both need the vendor's DLLs, and find them in the ProteoWizard vendor SDK cache
(`%LOCALAPPDATA%\ProteoWizard\vendor\<Vendor>-<hash>`), which any pwiz-sharp build with vendor
support fills. Neither is part of the pwiz build: both opt out of the repo's `Directory.Build.props`
and `.targets`, and nothing builds or tests them.

**Always check a cut against the original** before committing it as a fixture: convert both with
msconvert and compare the spectra, binary arrays included. Matching metadata alone proves nothing;
an earlier RawCut wrote empty spectra whose ids and precursors all matched.

## RawCut

```
dotnet build -c Release RawCut            (or -p:ThermoSdkDir=<folder with the CommonCore DLLs>)
dotnet RawCut/bin/Release/net8.0/RawCut.dll <input.raw> <output.raw> <lastScan>
```

Writes the first `lastScan` scans through Thermo's own CommonCore writer. Only a prefix: scan
numbers are kept, so an SPS-MS3's "Master Scan Number:" still names a scan that exists. Profile FT
survey scans come out centroided (the writer cannot rebuild an FT profile packet), and some packet
types are not supported (an ion-trap-only file fails in `WriteInstData`).

## WiffCut

```
dotnet build -c Release WiffCut
dotnet WiffCut/bin/Release/net10.0/WiffCut.dll [--sdk <dir>] cut <in.wiff2> <out.wiff2> <firstCycle> <cycleCount> [--min-intensity <counts>] [--strip-method] [--strip-scan-data]
dotnet WiffCut/bin/Release/net10.0/WiffCut.dll [--sdk <dir>] hashes <in.wiff2>
```

`--sdk` (or `WIFFCUT_SDK_DIR`) names a folder with `SCIEX.Apis.Data.v1.dll` and Sciex's
`SQLite.Interop.dll`; by default the newest `ABI-*` vendor cache. The tool loads the SDK at run
time and holds no key: the database is decrypted and re-encrypted by Sciex's own SEE-capable
System.Data.SQLite with the password the SDK builds for itself, which is never printed or stored.

What a cut changes, and why it works:

- `.wiff.scan` is a 44-byte header (a 20-byte file header with the file length at byte 4, then the
  sample's 24 bytes with `0x11111111` at byte 20 and the payload length at byte 32) followed by
  every scan's bytes, back to back in `scanIndex` order. `scanItems.offset` counts from byte 44.
  A range of cycles is one contiguous stretch, which the tool checks before cutting.
- In the database: `scanItems` loses the other cycles and is renumbered from cycle 0 and scan 0
  with offsets rebased; `sample.end_scan_index` and each `experimentRunInfo`'s
  `start_cycle`/`stop_cycle`/`startTime`/`stopTime` follow the kept scans. Retention times stay as
  acquired.
- `header.scan_size` and `header.scan_hash` are recomputed. The hashes are CRC32C (format version
  2200 and up; MD5 before 2100, not supported here) over the same regions as the original's, written
  as the hex of the checksum's little-endian bytes. `hashes` verifies a file's against its
  `.wiff.scan`. The SDK checks them only when asked to validate a sample, not when reading.
- Single-sample files only.

Three options shrink a cut further, for test fixtures:

- `--min-intensity <counts>` re-encodes every scan, keeping only the points at or above the
  threshold, plus each scan's base peak, so that no scan becomes empty (an empty scan drops out of
  the spectrum index when zero-length spectra are skipped). The TOF scan record is a protobuf `ScanFileRecordHeader` with a base-128 length prefix
  (field 1 the TOF calibration, kept; field 2 a seek index of time bin to stream offset, dropped,
  which makes the SDK decode the scan from its start), then the stream `DecompressionAlgorithmTof`
  reads: an optional `FF FF FF FF` + starting time bin, one entry per time-bin step - a value, or with
  the high bit set a run of empty steps (0-123 inline; 124/125/126 for a 1/2/4-byte number after
  it) - ended by `FF` and padded to 4 bytes. Low values become empty steps and runs merge; each
  scan's `offset`, `size`, and (when it lost points) `tic` and `bpc` follow. On a ZT Scan run,
  points below ~300 counts are baseline: ~94% of the points.
- `--strip-method` keeps only the method parameters pwiz reads (`ScanGroupName`, `CERampStart`,
  `CERampStop`) in every experiment's method record (`experimentRun_info`, gzipped JSON), and empties
  the saved acquisition methods (`device_method`). The SDK serves polarity, precursors, mass ranges
  and windows from the database's own columns, not from these.
- `--strip-scan-data` clears each scan's `scanItem_Data` blob, which pwiz does not read.

Verified on the ZT Scan run: `--min-intensity 1` (every scan re-encoded, nothing dropped) converts
to spectra identical to an unfiltered cut's; with a threshold, each spectrum is exactly the
unfiltered one's points at or above it; and `--strip-method` leaves the whole msconvert output,
metadata included, unchanged, as does `--strip-scan-data`.

The ZT Scan fixture `pwiz/data/vendor_readers/Sciex/Reader_Sciex_Test.data/ZTScan_3cycles.wiff2`
(977,222 bytes with its `.wiff.scan`) was made with:

```
WiffCut cut 250814_ZTScan_100spd_A_3_G1.wiff2 ZTScan_3cycles.wiff2 0 3 --min-intensity 1200 --strip-method --strip-scan-data
```

Verified on `250814_ZTScan_100spd_A_3_G1` (8.6 GB, 430 experiments x 699 cycles): cycles 0-2
(7.7 MB) and 432-457 (520 MB) convert to spectra identical to the original's same cycles, profile
and vendor-centroided, apart from ids and indexes, which the renumbering changes.
