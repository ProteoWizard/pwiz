# Quasar documentation

| Document | Covers |
|---|---|
| [01-candidate-search.md](01-candidate-search.md) | What Quasar does and why: the raw-scan candidate search, the label-blind pairs, the `.qsr` file, how Osprey uses it, and the measurements (speed, recall, sweeps, the comparison with whole-FASTA searches, entrapment, search-space sizes) |
| [02-quasar-search.md](02-quasar-search.md) | Quasar Search, the search engine underneath: the C# port of Sage's digestion, fragment index and scoring, and its validation against Rust Sage |

Quasar began as a spectrum-centric search of deconvoluted pseudo-spectra (Hardklor features, co-elution
clusters, Percolator). That pipeline and its documents were removed on 2026-12-01 (pwiz cf8cc5593c);
they are in the git history before that commit.
