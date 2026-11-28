# 10. The In-Source Fragment Rule and the Blib

> Pipeline stage: after first-pass FDR (the in-source rule) and Stage 6e (the blib). Spec:
> [6e](00-spec.md#6e-blib-contents). Status: Harness, to port.

Two steps sit between the competition and the output. The **in-source fragment rule** removes
semi-tryptic identifications that are fragments of a co-eluting identified peptide, made in the ion
source and selected at their own m/z: reversed decoys cannot imitate them, so the target-decoy
competition cannot control them, and they are removed after it. The **blib** then reports each
passing precursor with one fixed set of fragments chosen from its predicted spectrum, the same set in
every run, measured on the raw XICs inside the peptide's own median-CWT boundaries. No fragment is
ever dropped for interference: across hundreds of replicates a per-run drop would leave some
replicates with few or none, and interference is handled after Skyline by Skyline-PRISM's rollups.

---

## The in-source fragment rule

**Status: Harness, to port** (`InSourceFragments.cs`; `--isf on`, the default).

Applied per run, after the per-run scoring, to the run-passing peptides:

1. A passing **semi-tryptic at the N-terminus** peptide is flagged when a passing peptide of any class
   **ends** with it (a y-type fragment of the parent); a passing **semi-tryptic at the C-terminus**
   peptide when one **starts** with it (b-type).
2. The fragment must be at least 6 residues (`MIN_FRAGMENT_LENGTH`).
3. The nearest such parent by apex must be within the tolerance: half the run's median cluster width
   (`end_rt - start_rt` of its passing pseudo-spectra, read from the mzML userParams); 4.1 s on run 55.
   That is where the excess of shadow-parent apex differences over random pairs saturates on run 55.
   `--isf-tolerance` overrides it.
4. Flagged peptides keep their rows (with `in_source_parent` in the entries TSV) and are left out of
   the reported counts ("experiment, without in-source fragments") and the blib.

`--isf-tryptic on` also tests fully tryptic peptides against a parent with a missed cleavage at either
end; it only counts and is off by default.

**It is not a Percolator feature.** A decoy never has an identified co-eluting parent, so as a feature
it would separate targets from decoys by construction.

**Why it is needed** (Astral run 55, semi-tryptic, 2026-11-27): 36% of passing semi-N PSMs were more
than 2 min from their predicted RT; 63.5% of those co-elute within 0.2 min with a passing,
N-terminally longer tryptic peptide sharing their C-terminus (for example DGQVITIGNER under
SYELPDGQVITIGNER). They are in-source fragments (Mike's reading): 98.6% sit in a different isolation
window from their parent (selected at their own m/z), 94% are 2+ from mostly 3+ parents, a median 3
residues shorter, and only 14% have a Quasar MS1 candidate at their own mass.

## The blib

**Status: Harness, to port** (`BlibExport.cs`). Two exporters share the measurement:

- `--blib <path>` (`BlibExport.Write`): per run, every precursor passing the run precursor q (in-source
  fragments removed) gets one peak, from its best-scoring pseudo-spectrum; the precursor's other
  passing pseudo-spectra in the run are counted as merged into it.
- `--reconciled-blib <path>` (`BlibExport.WriteReconciled`): every target peak at the reconciled run q
  and experiment q of at most 1%, kept, moved or gap-filled ([11](11-consensus-and-reconciliation.md)).

### Step 1: The fixed fragment set

`BlibExport.SelectFragments`, from the predicted spectrum alone ([07](07-prediction-rt-and-spectra.md#step-3-ms2-prediction),
keyed by form and charge and predicted once for all runs):

```text
fragments = predicted b/y ions (charge 1-2, m/z 200-1800, ion number >= 2, top 20)
            with intensity >= 10% of the strongest           (MIN_PREDICTED_FRACTION)
            clamped to 6..12 (all of them when fewer than 6)  (MIN_FRAGMENTS, MAX_FRAGMENTS)
            most intense first, ties by m/z
```

No run enters, so every replicate reports the same fragments; nothing is chosen by observed signal and
nothing is dropped. Why 10%: on run 55 it spreads precursors over the whole 6-to-12 range (6: 9,913 ...
12: 13,329), where 5% puts 53% of them at 12 and 20% puts 53% at 6, and predicted ions below a tenth of
the base peak are the ones a weaker replicate loses to noise.

### Step 2: XICs and boundaries

1. **XICs** of the selected fragments in the raw scans of the precursor's isolation window: the closest
   peak within the fragment tolerance (10 ppm), over the cluster's boundaries widened by their width on
   each side and at least 10 scans either side of the apex (`MIN_HALF_SCANS`).
2. **Boundaries**, per run: Osprey's `CwtPeakDetector.DetectConsensusPeaks` on those XICs, keeping the
   consensus peak whose apex is nearest the cluster apex; the cluster's boundaries when there is none.
   These are the peptide's own boundaries, from its selected fragments, not from every member of the
   cluster ([05](05-boundaries-areas-and-pseudo-spectra.md#boundaries)). In the reconciled blib, kept
   and moved peaks get their own CWT boundaries near the planned apex, and gap fills and forced
   integrations are measured at their planned boundaries as they are.

### Step 3: Areas

Each selected fragment's XIC less the straight line between its values at the two boundaries
(Quasar's `LinearBaseline.Interpolate`), integrated by trapezoids within the boundaries and clamped at
0. Every selected fragment is reported, zero or not. The side file `<blib>.precursors.tsv` gives, per
precursor and run, each fragment's ion, m/z, area and observed-to-predicted ratio over the precursor's
median ratio, as a diagnostic only.

### Step 4: Writing

Through `OspreyBlibWriter` (the shared `BiblioSpec.IO` schema):

| Table and column | Value |
|---|---|
| `RefSpectra` peaks | the fixed fragments at their calculated m/z (at the predicted ion's charge), sorted by m/z, areas as intensities, from the precursor's best run (lowest run q, then best score) |
| `RefSpectra.retentionTime`, `startTime`, `endTime` | apex and boundaries in that run |
| `RefSpectra.copies` | the merged pseudo-spectra count |
| `RefSpectra.score` | that run's q |
| `RefSpectraPeakAnnotations` | the fragment ion of each peak, written through the writer's connection by reflection (`OspreyBlibWriter` has no annotation parameter) |
| `RetentionTimes` | one row per passing run: apex, boundaries, run q |
| `SpectrumSourceFiles.fileName` | the raw file's name, so Skyline matches ID lines to replicates |
| Proteins | from the search |
| `LibMetadata` | `sagesharp_percolator.content` |

The blib is read back with Quasar's `OspreyRunReader` and the counts checked.

---

## Validation

| Measurement | Result | Source |
|---|---|---|
| In-source rule, run 55 semi-tryptic tiered+rt (2026-11-27) | 31,419 to 29,691 stripped peptides; 1,743 semi-N and 24 semi-C flagged; semi-N peptides more than 2 min off their predicted RT 37% to 21% (550 of 2,587). A Python replica agreed with the C# on 165 of 165 on the small-FASTA semi run | `C:\temp\quasar-runs\cmp55\sagesharp-rt\semi`; TODO 2026-11-27 night |
| In-source rule, tryptic with `--isf-tryptic on` | 156 y-type and 23 b-type flagged; 36,890 to 36,762 stripped (0.4%) | same, tryptic |
| Per-run blib, run 55 tryptic tiered+rt | 43,732 spectra, all read back; fragments 6 to 12, median 9 (6: 9,913; 7: 4,370; 8: 4,400; 9: 4,276; 10: 3,933; 11: 3,511; 12: 13,329); 401,651 areas, 13,638 zero (3.4%), 9,164 of them clamped from below 0; 16 peaks with every area 0; 74 peaks on the cluster boundaries | `C:\temp\quasar-runs\cmp55\sagesharp-final\tryptic\run55-tiered-rt.blib` |
| Own against cluster boundaries | start median 0.00 s (IQR -1.12 to 0.66), end 0.00 s (0.00 to 1.12), width 8.39 s against 8.18 s | same |
| Determinism | two window-81 exports in separate processes identical in fragments and areas for 258 of 258 precursors; the window-81 export and the full export choose the same fragments for all 258 | TODO 2026-11-27 night |
| Reconciled blib, three runs, human (2026-11-28) | 58,929 spectra; `RetentionTimes` 58,159 / 58,293 / 57,876 rows; read back; about 190 s | `C:\temp\quasar-runs\recon\full\human` |
| Reconciled blib, entrapment search | 56,192 spectra, 166,152 run peaks, 334 s | `C:\temp\quasar-runs\recon\full\entrap` |
| Reconciled blib, windows 78-84, human | 2,743 spectra; 6.0% zero areas (3,670 clamped) | `C:\temp\quasar-runs\recon\subset` |

The first export (2026-11-27) chose fragments by observed area and dropped ratio outliers; Mike's
correction replaced it with the prediction-only, never-drop rule above.

## Known limitations and open items

1. Not yet as spec 6e has it: `RefSpectra.score` is the best run's q, not the experiment q with score
   type 19; `LibMetadata` lacks `quasar.command`, `quasar.version`, the FDR threshold, the features mode
   and the resolution mode; the fragment m/z is the predicted ion's at its predicted charge, where the
   spec asks for the observed charge.
2. Port onto a `QuasarBlibWriter` adapter of `BlibWriter`, with peak annotations as a parameter instead
   of reflection.
3. Gap fills and forced integrations are measured by trapezoids at the planned boundaries; the spec's
   fixed-shape consensus-EMG fit for gap-fill areas is not done ([11](11-consensus-and-reconciliation.md)).
4. The full semi-tryptic run with the in-source rule was never finished (the 53 GB database of the time
   was stopped by the memory guard); repeat it on the low-memory Quasar Search.
5. The add-on library for Osprey (spec Stage 7) is **Planned**.
