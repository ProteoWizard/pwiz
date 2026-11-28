# 03. Hardklor Features and Traces

> Pipeline stage: Stage 1 (traces). Spec: [Stage 1](00-spec.md#stage-1-feature-input-and-traces),
> [Unit resolution data](00-spec.md#unit-resolution-data-stellar). Status: Quasar.exe.

Stage 1 turns one isolation window's MS2 scans into **traces**: a fragment followed across the
window's scans, zero where it is absent. On HRAM data the traces come in two kinds. An **anchor
trace** is a **Hardklor feature**: Hardklor finds isotope envelopes in each scan, Kronik links an
envelope across scans into a persistent feature, and the feature's summed envelope intensity
scan by scan is the trace, placed at its singly charged monoisotopic m/z. This is the
deconvolution: the isotopes and charge states of one fragment become one trace at one m/z. A
**centroid trace** is everything else: the peaks no envelope claims (singly charged fragments
without a resolvable envelope, y1 and y2 ions, immonium ions), linked across scans by m/z. Only
anchors seed templates ([04](04-clustering.md)); centroid traces can only join them.

Terminology: an **isotope envelope** is one charge state's isotope peaks in one scan; a
**Hardklor feature** is that envelope persisting across scans, made by Hardklor and Kronik
together.

Units (2026-11-28): trace values are **ion rates**, ions per second (intensity x `RatePerIntensity`,
1 / alpha, [02](02-reading-and-peak-shape.md#step-3-ion-rates-and-exposures)). Until then they were the
ions each scan counted, which carried every scan's injection time into every profile. Hardklor and
Kronik work on each scan's raw intensities, as before; only the trace values are converted. Each
scan's exposure (injection time, s) stays with the window and reaches the fits through the noise
model ([04](04-clustering.md#how-exposures-reach-every-fit)).

---

## Inputs and outputs

| | What | Where |
|---|---|---|
| Reads | The window's scans (`RunData`, [02](02-reading-and-peak-shape.md)) | |
| Holds | Per scan, Hardklor's envelopes (`WindowScan`); per window, the `Trace` list | `Quasar.Core/Traces/WindowScan.cs`, `Quasar.Core/Clustering/Trace.cs` |
| Writes | With `--save-traces <dir>`, `<stem>.wNNN.traces.bin` per window (window target and offsets, scan times, each scan's exposure, traces in ion rates; version 2 since 2026-11-28, version 1 files held ions per scan and no exposures and are refused); `--traces-only` stops here | `TraceFile` (`Quasar.Core/Traces/TraceFile.cs`) |

A `Trace` stores only the span from its first to its last non-zero scan (`First` plus values),
with its id, anchor flag, m/z and charge (0 for a centroid trace). Most traces cover a few of a
window's thousand-odd scans; a full-axis array for each of about 200,000 traces was most of the
memory of a run on 8 threads.

---

## Step 1: Hardklor isotope envelopes

`AnalyzerEnvelopeFinder.Find` runs Hardklor on each centroided MS2 scan with the peak width of the
scan's analyzer (`Quasar.Features/AnalyzerEnvelopeFinder.cs`, `Quasar.Features/Hardklor/HardklorFinder.cs`).
The finder is Hardklor's Version2 algorithm with the Quick charge algorithm, ported from Skyline's
Hardklor (`CHardklor2.cpp`) through Glimpse, with isotope distributions from ProteoWizard's
averagine model (`PwizEnvelopeModel`) instead of Mercury, so results are close to, not identical
with, Hardklor.exe's.

The settings are Skyline's feature-detection configuration (`HardklorSettings.Default`):

| Setting | Value |
|---|---|
| Charges | 1 to 7 |
| Correlation | 0.98769: Skyline's minimum idotp 0.9 converted to a cosine, cos((1 - 0.9) x pi / 2); `--hardklor-correlation` overrides it |
| Depth | 2 (most envelopes kept with base peaks within 0.5 m/z of each other) |
| Envelope intensity | base peak times the model's summed relative abundance (`DistributionArea`) |
| Peak width | Astral: time-of-flight model at a constant 80,000; Orbitrap and unknown analyzers: Orbitrap model, 60,000 at m/z 400; ion trap: not searched |

## Step 2: Kronik linking into Hardklor features

`Kronik.Link` (`Quasar.Features/Kronik.cs`, ported from BullseyeSharp's `CKronik2`; Hoopmann,
Hsieh, MacCoss) links the window's envelopes across scans: take the most intense unused envelope,
look in the scans before and after it for the most intense envelope of the same charge within
10 ppm of the seed's mass, stop a direction after more than one scan in a row without one, and
keep the feature when it was found in at least 3 scans (`KronikSettings`: 10 ppm, gap 1, 3 scans).
A kept feature uses up its envelopes; a rejected seed uses up only itself.

## Step 3: Anchor traces

`TraceBuilder.AddAnchorTraces` (`Quasar.Core/Traces/TraceBuilder.cs`) makes one trace per Kronik
feature: its value at each scan is the sum of its envelopes' intensities there, as an ion rate
(times the scan's `RatePerIntensity`); its m/z is
the feature's monoisotopic mass plus a proton (1.007276467), whatever its charge; its charge is
kept. Every peak an envelope of a kept feature uses is **claimed**, so the centroid traces do not
count it a second time.

## Step 4: Centroid traces

`TraceBuilder.AddCentroidTraces` walks the scans in time order. Each unclaimed peak with positive
intensity extends the open trace whose last m/z is nearest, within 10 ppm (`PpmTolerance`; on
unit resolution, within `MzTolerance` Th), and which has not yet taken a peak from this scan;
otherwise it starts a new trace. A trace not extended for more than one scan in a row
(`GapTolerance` 1) is closed. A closed trace is kept when:

- it was seen in at least 3 scans (`MinScans`; 2 on unit resolution), and
- its highest point is at least the **intensity floor**: the 20th percentile (`IntensityFloorQuantile`
  0.2) of all the window's unclaimed centroids, both in the ions their scans counted (rate x
  exposure).

Its m/z is the rate-weighted mean of its points. The floor stays a count of ions while the values are
rates (2026-11-28): it drops traces too weak to carry evidence through the counting-noise fits, and
one ion in a 0.1 ms injection is a high rate but still one ion. With every exposure equal it keeps the
same traces a floor on rates would. The floor and the minimum scan count apply to
centroid traces only; anchors are filtered by Kronik's 3 scans. The floor is a setting because the
low-abundance tail is where unassigned peptides are likely to be.

## Unit-resolution elution-peak anchors

Unit-resolution MS2 has no resolved isotope envelopes, so there are no Hardklor features. A trace
becomes an anchor when it **changes over time and forms a peak** (`ElutionPeaks.HasSignalPeak`,
`Quasar.Core/Traces/ElutionPeaks.cs`; settings in `ElutionPeakSettings`):

1. a local maximum (neither neighbor higher), with
2. at least one of its two neighboring scans present at 0.2 of the apex or more (Kronik's 2 of 3,
   `MinNeighbors` 1, `NeighborFraction` 0.2), and
3. an apex at least 3 times (`Prominence`) the median of the trace's own values 1.5 to 3 peak
   widths away on both sides, plus a floor at the 1st percentile of the window's centroid
   rates (`FloorQuantile` 0.01), so a trace with empty flanks still has to rise above the
   weakest values.

All three are ratios or quantiles of the trace's own values, so they apply to rates unchanged. The
Stellar's ion trap fills to an AGC target, so its injection time varies scan to scan too; in rates
an elution peak is no longer flattened, or a flat trace bumped, by it (`UnitResolutionTraceTest`
links and tests traces whose scans each have their own exposure).

The peak width is the run's FWHM in scans of a window, from [02](02-reading-and-peak-shape.md#step-4-the-runs-peak-shape).
Centroids are linked within 0.2 Th (`--mz-tolerance`), the run's scan-to-scan m/z precision rather
than its absolute accuracy. **Planned**: profile spectra through Centrix instead, whose centroids are
already the above-noise signal, and measuring the linking tolerance per run (2.5 times the core
spread of nearest-neighbor differences between consecutive scans).

---

## Validation

| Measurement | Result | Source |
|---|---|---|
| Hardklor and Kronik port | 20 of Glimpse's test classes' assertions ported | `HardklorTest`, `KronikTest`, `HkFileTest`, `PeptideLike*Test` |
| Trace building | anchors from linked envelopes, claimed peaks removed, linking at 10 ppm with one missed scan, the 3-scan minimum and the floor | `TraceBuilderTest.TestTraceBuilding` |
| Unit-resolution anchors and linking | | `UnitResolutionTraceTest` |
| Cost on Astral run 55 (cmp55, 16 threads, idle machine, 2026-11-27) | Hardklor envelope search 1,678 s and Kronik plus centroid traces 597 s of thread time, summed over the 167 windows' "time: Hardklor ... s, traces ... s" log lines; the run took 13.3 min wall | `C:\temp\quasar-runs\cmp55\quasar\quasar.stderr.log` |
| Sparse traces (2026-11-26, 8dbdb47811) | window 81's clusters identical (109,430 member pairs); full run 55 at 8 threads 40.4 GB to 19.2 GB peak, 1,764 s to 1,551 s, both mzML outputs byte-identical apart from version lines | `C:\temp\quasar-runs\r9` |
| Hardklor correlation, Astral window 81 against Osprey (2026-11-27) | 0.98769: 358 peptides, 328 Osprey's, 49% of precursors with at least 6 fragments in their best cluster, 98 s; 0.85: 335 / 303 / 46%, 188 s; 0.75: 356 / 322 / 46%, 203 s. More templates and clusters, no gain; the default stays | TODO, 2026-11-27 |
| Stellar linking tolerance (run 21, top 30 centroids per spectrum) | core spread of scan-to-scan m/z differences 0.07 to 0.09 Th (0.073 Th for the most intense fifth, about 0.24 Th for the weakest); 0.2 Th keeps 87% of the real links at a 6% chance rate (0.5 Th: 100% at 9%); against all of a spectrum's ~940 centroids the chance rate at 0.2 Th is 55%, so signal is chosen before linking | `C:\temp\quasar-runs\stellar21-precision-*.txt` |
| Stellar signal peaks (run 21, 10 windows, 941 centroids per scan, FWHM 1.9 scans) | 22.6 peak-shaped maxima per scan per window with both neighbors required, about 4 centroids each; against time-shifted nulls, at most about 6 peaks per scan beyond chance co-elute, so single peaks cannot be confirmed by apex counting and whole-profile co-elution is left to the template fit | `C:\temp\quasar-runs\stellar21-coelution*.txt` |

The Stellar measurement used both neighbors at 0.2 of the apex; the implemented default asks for
one (Kronik's 2 of 3, Mike's choice), which keeps a peak 1.6 scans wide that missed a scan. On
Stellar run 21, Quasar with these anchors made 173,310
pseudo-spectra in 1,615 s on 16 threads (r11); a variant that tripled the anchors (40,475 in window
7, 1,425 s of grouping per window) was stopped ([06](06-quasar-search.md#unit-resolution) for the search).

## Known limitations and open items

1. Osprey's MS2 m/z calibration is not applied before linking. **Planned**.
2. The spec's `<stem>.traces.parquet` cache does not exist; the traces file is a session format
   for the clustering harness.
3. Hardklor's correlation threshold is strict (Glimpse used 0.85), but looser values added
   templates without identifications, likely as near-duplicate templates ([04](04-clustering.md)).
4. Hardklor and Kronik on MS1 found too few precursors for tier 1, which now uses MS1 centroid
   traces explained by the cluster's template instead ([05](05-boundaries-areas-and-pseudo-spectra.md#tier-1-ms1)).
5. Isotope peaks are removed only inside a kept envelope; isotopes of a fragment without a
   resolvable envelope become centroid traces of their own.
6. On unit resolution the noise level for the variances is open, and Centrix for profile spectra is
   not wired in.
