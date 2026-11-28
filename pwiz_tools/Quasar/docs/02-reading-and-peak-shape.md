# 02. Reading the Run and Measuring Its Peak Shape

> Pipeline stage: Stage 1 (input) and Stage 2a (run-level shape prior). Spec:
> [Stage 1](00-spec.md#stage-1-feature-input-and-traces), [2a](00-spec.md#2a-run-level-shape-priors),
> [2b](00-spec.md#2b-noise-model), [Unit resolution data](00-spec.md#unit-resolution-data-stellar).
> Status: Quasar.exe, except where a step says otherwise.

Before any trace is built, Quasar reads the run's MS2 spectra window by window, decides whether
the MS2 analyzer resolves isotopes (HRAM) or not (unit resolution), converts intensities to ion
counts, and measures the run's typical peak: its width at half height and the time between two
scans of one window. That one measurement sets the scale of everything downstream: the Mexican hat
scale that finds anchor peaks, the provisional template shape, the apex tolerance for grouping,
and the prior that keeps weak template fits from collapsing.

---

## Inputs and outputs

| | What | Where |
|---|---|---|
| Reads | The vendor raw file or an mzML | `RunReader.ReadWindowTargets`, `RunReader.Read` (`Quasar.IO/RunReader.cs`) |
| Holds | `RunData`: the MS1 spectra (for the precursor tiers) and, per isolation window, every MS2 spectrum as `double[]` m/z and intensity with its retention time, injection time and analyzer | `Quasar.Features/Data/SpectrumData.cs`, `ScanHeader.cs` |
| Produces (in memory) | The run's `EmgShapePrior` (sigma, tau), the cycle time and the FWHM; the HRAM or unit-resolution decision | `QuasarPipeline.MeasureRunShape`, `QuasarPipeline.Run` |
| Writes | Nothing; the shape is logged ("Run shape: FWHM ... s, sigma ... min, tau ... min, ... s between scans of a window") | |

---

## Step 1: The isolation scheme, then only the windows needed

`RunReader.ReadWindowTargets` reads the first 2,000 spectra (`SCHEME_SPECTRA`, several DIA cycles)
and returns the isolation window targets in increasing m/z; targets within 0.01 m/z
(`WINDOW_TARGET_TOLERANCE`) are one window. Window indices everywhere else, including the spectrum
ids of the output, follow this order (`QuasarPipeline.WithSchemeIndices`), so a run processed with
`--windows 78-84` numbers its windows the same as a full run.

`RunReader.Read` then reads the MS2 spectra whose target is selected, and the MS1 spectra unless
the run is unit resolution or `--traces-only` is given. Spectra not kept are never held. Files are
opened the way Osprey opens them: vendor centroiding for raw files
(`requireVendorCentroidedMS1/MS2`), SIM scans as spectra, ion mobility not combined. All
mass-spectrometry file I/O goes through ProteoWizard (pwiz-sharp).

**Staggered windows** are not demultiplexed by Quasar. **Status: Planned**: the spec reads
overlapping-window runs after Osprey's demultiplexer ([Osprey 23](../../Osprey/docs/23-demultiplexing.md)).

## Step 2: Analyzer and resolution

`RunReader.AnalyzerOf` maps each scan's instrument-configuration analyzer name to
`MassAnalyzer` (`Quasar.Features/Data/MassAnalyzer.cs`):

| Name contains | Analyzer | Hardklor model ([03](03-hardklor-features-and-traces.md)) |
|---|---|---|
| "astral" or "asymmetric track lossless" | `astral` | time of flight, constant resolution 80,000 |
| "orbitrap" | `orbitrap` | Orbitrap, 60,000 at m/z 400 |
| "ion trap" or "iontrap" | `ion_trap` | not searched |
| anything else | `other` | Orbitrap |

ProteoWizard names the Astral by its CV term, "asymmetric track lossless time-of-flight analyzer"
(MS:1003379), which does not contain "Astral". Until 2026-11-27 Quasar read Astral scans as
`other`: Hardklor used the Orbitrap model and the ion conversion used alpha 1 instead of 1.53 on
every Astral run measured before then (the night of 2026-11-26), so those benchmarks predate the
fix ([12](12-validation.md#which-numbers-predate-which-fixes)).

**The resolution decision** (`QuasarPipeline.Run`): the first known analyzer among the run's MS2
scans decides (`unknown` is read as Orbitrap). With `--resolution auto` the run is treated as unit
resolution when Hardklor cannot search that analyzer (`AnalyzerEnvelopeFinder.CanSearch`: an ion
trap, as on the Stellar). `--resolution hram|unit` forces it. Unit resolution changes Stage 1 and
the clustering settings:

| Setting | HRAM | Unit resolution | Where |
|---|---|---|---|
| Centroid linking | 10 ppm | 0.2 Th (`--mz-tolerance`) | `TraceBuilderSettings` |
| Fewest scans per trace | 3 | 2 (Kronik's 2 of 3) | `QuasarPipeline.UNIT_MIN_TRACE_SCANS` |
| Anchors | Hardklor features | elution peaks ([03](03-hardklor-features-and-traces.md#unit-resolution-elution-peak-anchors)) | `ElutionPeaks` |
| Members per cluster | 6 | 8 | `WindowClusterSettings.DEFAULT_MIN_MEMBERS_UNIT_RESOLUTION` |
| Support points of a member's template | 4 | 3 | `DEFAULT_MIN_SUPPORT_POINTS_UNIT_RESOLUTION` |
| A trace's points inside a template | 3 | 2 | `DEFAULT_MIN_MEMBER_POINTS_UNIT_RESOLUTION` |
| Precursor tiers | 1 and 2 | none | `QuasarPipeline.Run` |

## Step 3: Ion counts

Every intensity is converted to ions as Glimpse converts it (`IonCalibration`,
`Quasar.Features/Data/IonCalibration.cs`):

```text
ions = intensity x injection time (ms) / 1000 / alpha
```

alpha is the signal per ion of the scan's analyzer on the instrument model (Hsu et al.,
J. Proteome Res. 2025, 24, 5742, Table 1): 1.53 for the Orbitrap Astral's Astral analyzer, 1.31
on the Astral Zoom, about 10 to 15 for Orbitraps, 0.97 for the Stellar's ion trap. An unknown model
uses alpha 1 (Skyline's uncalibrated ions). A scan without an injection time keeps its
intensities (ions per intensity 1.0) and is counted in the log line "Scans without injection
time"; no ion count is guessed. Traces, templates, fits and pseudo-spectrum areas are all in ions.

## Step 4: The run's peak shape

`QuasarPipeline.MeasureRunShape` samples six windows evenly across the scheme
(`PriorWindowCount`, window `(i + 0.5) x N / 6` for i = 0..5) and, in parallel:

1. Builds each sampled window's scans (Hardklor on HRAM data) and its traces, exactly as Stage 1
   does ([03](03-hardklor-features-and-traces.md)).
2. Collects every spacing between consecutive scans of the window.
3. Measures the half-height width of the highest peak of each **anchor** trace on HRAM data, or of
   each window's **1,000 most intense traces** on unit-resolution data (`UNIT_WIDTH_TRACES`;
   unit-resolution anchors need the width before they can be found). `HalfHeightWidth` needs at
   least 5 non-zero scans (`MIN_WIDTH_SCANS`) and both half-height crossings inside the trace, and
   interpolates linearly between scans.

Then:

```text
cycle = median scan spacing                      (no spacing: the run cannot be processed)
FWHM  = median width                             (no width: 4 x cycle, FALLBACK_FWHM_SCANS)
sigma = FWHM / 2.3548
tau   = 0.5 x sigma                              (PRIOR_TAU_OVER_SIGMA)
prior = EmgShapePrior(sigma, tau, log spread 0.4)
```

tau over sigma is a fixed 0.5, not measured. The prior's log spread of 0.4 is about a factor of
1.5 either way at one standard deviation (`EmgShapePrior.DEFAULT_LOG_SPREAD`).

### What the shape sets downstream

`WindowClusterSettings` derives the rest from the prior and the cycle
(`Quasar.Core/Clustering/WindowClusterSettings.cs`):

| Derived value | Rule | Used by |
|---|---|---|
| Typical shape | EMG(0, sigma, tau) | every new template, placed at its anchors' apex; known templates without a fit ([04](04-clustering.md)) |
| `ApexTolerance` | 0.5 x the typical shape's FWHM | grouping anchors, residual-pass duplicates, tier 1 apex match |
| `CwtScaleScans` | sigma / cycle | the Mexican hat that finds anchor peaks |
| Prior | log-normal on sigma and tau | the pooled fit of known templates and of `--refit-templates` |

## Step 5: The noise model

**Status: Quasar.exe with fixed values; estimating it from data is Planned.** Each point's variance
is its expected ion count plus a baseline term (`NoiseModel`, `Quasar.Core/Elution/NoiseModel.cs`):

```text
variance(expected) = intensityPerIon x max(0, expected) + baselineVariance
```

Quasar.exe uses `new NoiseModel(1.0, 1.0)`: traces are already in ions, so the counting term is
the expected count itself, and the baseline variance is 1 ion squared. The spec's per-window
baseline measured outside peaks and the per-run scaling to unit weighted residual variance
([2b](00-spec.md#2b-noise-model)) are not implemented; `NoiseModel.Scaled` exists for the latter.
On unit-resolution data the counting model is used too, since Glimpse's table covers the Stellar
(alpha 0.97).

---

## Validation

| Measurement | Result | Source |
|---|---|---|
| Astral run 55, first full read (2026-11-26) | 202,221 MS2 and 1,211 MS1 spectra in 167 windows, 173 s, about 20 GB resident | TODO, 2026-11-26 |
| Astral run 55 shape | median anchor FWHM 2.55 s; 1.14 s between a window's scans, so 2 to 3 points per FWHM | TODO, 2026-11-26 |
| Stellar run 21 shape (r11) | FWHM 2.84 s at 1.84 s per window scan | TODO, 2026-11-27 |
| Runs too small to measure | `MeasureRunShape` crashed on runs with one scan per window and with no MS2 window; fixed 2026-11-27 with the fallback and an explicit error | `PipelineEndToEndTest`, `PipelineHelpersTest` |
| Analyzer naming | Astral read as `other` until 2026-11-27 | `FileIoRunReaderTest` |
| Ion conversion | the alpha table and the no-injection-time rule | `FileIoIonCalibrationTest` |

## Known limitations and open items

1. Every MS2 spectrum of the selected windows is held as `double[]` for the whole run; this is most
   of Quasar.exe's resident memory ([01](01-architecture.md#what-each-step-holds-reads-and-writes)).
2. Osprey's mass calibration is not applied. **Planned** ([Running with Osprey](00-spec.md#running-with-osprey)):
   correct every centroid with Osprey's `<stem>.calibration.json` before linking, take the peak
   width from Osprey's run-level CWT scale, and set SageSharp's tolerances from the calibrated
   error spread.
3. tau over sigma is fixed at 0.5. A tail measured from the anchors' median half-height asymmetry
   was tried on run 55 (2026-11-28) and identified fewer peptides ([04](04-clustering.md#rejected-experiments)).
4. The noise model is fixed (counting plus 1 ion squared); the data-driven baseline and per-run
   scale are open.
5. One analyzer decides the resolution for the whole run; a run that mixes MS2 analyzers is not
   handled.
6. Staggered windows need Osprey's demultiplexer first.
