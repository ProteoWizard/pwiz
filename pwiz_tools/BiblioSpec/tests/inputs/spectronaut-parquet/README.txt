Spectronaut "Skyline" parquet export (Biognosys, September 2026) of the SWATH Gold Standard
sample 1 runs (B_D140314_SGSDSsample1_R01..R03_MHRM_T0), cut down to 27 precursors.

The two files keep Spectronaut's exact schema, which is DIA-NN's report-lib.parquet /
report.parquet column set with underscores instead of dots plus these differences:
File_Name for Run, RT_End for RT.Stop, no Fragment_Charge or Flags, Proteotypic and the
results' Q_Value as strings, Decoy as bool, IM NaN in the results. The footer was written by
parquet-cpp-arrow 24 (stock Parquet.Net 4.25.0 cannot parse it). Mods are Unimod titles:
[Carbamidomethyl (C)], [Oxidation (M)], [Acetyl (Protein N-term)].

Precursors were chosen to cover charges 1-4, each mod alone, N-terminal Acetyl merged with
Oxidation and with Carbamidomethyl on residue 1, a non-proteotypic precursor, all three runs,
and two precursors present in the results but not in the library.

sgs-sample1.sn-report.zip holds the same two files, stored uncompressed, the way Spectronaut
ships a report export. The loose pair is the same data outside a container, so between the two
tests both input shapes are covered.

hela-ttultra.sn-report.zip is a 57-precursor subset of a Spectronaut timsTOF Ultra export of
HeLa (November 2026), kept because its precursor ids are spelled differently: Spectronaut
appends its own precursor id after the charge - _PEPTIDE_.2 [1869359426]. That id is all
digits, so reading past the closing underscore takes it for a delta mass on the last residue
of every precursor, merging with any real modification there. The sgs-sample1 files above
cannot show this; they came from an export that writes no id.

The subset covers charges 1-6, measured ion mobility, all three runs, 12 precursors modified
on their last residue, N-terminal Acetyl merged with Oxidation and with Carbamidomethyl on
residue 1 (58.005479 and 99.032028), and 3 precursors absent from the search file. Both
parquet files are written in several row groups, as the exports are, so a precursor whose
fragments straddle a row-group boundary is exercised.

silac-edge600.sn-report.zip is a 48-precursor subset of a Spectronaut SILAC export (December
2026). Its precursor ids spell the labels with Spectronaut's own aliases - [Lys8], [Arg10] -
which are not Unimod titles and resolve to nothing, so a reader that takes its mod masses from
the precursor id fails on it outright. Modified_Sequence spells the same mods as bracketed
Unimod ids, [UniMod:259] and [UniMod:267], and is where the masses come from; the precursor id
is only the key matching a library entry to its report rows.

It also covers charges 1-6, ion mobility, 28 precursors modified on their last residue, 4
absent from the search file, and q-values written with a comma decimal separator, which the
exporting locale decides. Two of its q-values are below the smallest float32 denormal and so
read as zero.
