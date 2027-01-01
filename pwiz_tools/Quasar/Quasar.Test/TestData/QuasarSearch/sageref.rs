// Reference values from Rust Sage (sage-core, maccoss fork f55630c) for the Quasar Search tests.
// Usage: sageref <section> [args]; see README.md. Build as a binary crate depending on
// sage-core = { path = "<sage>/crates/sage" } and serde_json = "1.0".
// lnfact is copied from Sage's scoring.rs, Copyright (c) 2022 Michael Lazear, MIT License.
use sage_core::database::{Builder, IndexedDatabase};
use sage_core::enzyme::{Enzyme, EnzymeParameters};
use sage_core::fasta::Fasta;
use sage_core::mass::{composition, monoisotopic, Composition, Tolerance, H2O, NEUTRON, NH3, PROTON, VALID_AA};
use sage_core::modification::ModificationSpecificity;
use sage_core::spectrum::{Precursor, ProcessedSpectrum};

const CRLF: &str = "\r\n";

fn main() {
    let args: Vec<String> = std::env::args().collect();
    match args.get(1).map(|s| s.as_str()).unwrap_or("") {
        "format" => format(),
        "tolerance" => tolerance(),
        "mass" => mass(),
        "fasta" => fasta(),
        "chunks" => chunks(&args[2]),
        "specificity" => specificity(),
        "spectrum" => spectrum(),
        "pagesearch" => page_search(&args[2]),
        "database" => database(),
        "enzyme" => enzyme(),
        "hyperscore" => hyperscore(),
        "process" => process(),
        other => panic!("unknown section {other}"),
    }
}

/// Both hyperscore flavors for fixed edge cases and 1000 seeded random inputs, as a TSV of bit
/// patterns (exact) followed by readable values.
fn hyperscore() {
    use sage_core::scoring::ScoreType;
    let mut inputs: Vec<(u16, u16, f32, f32)> = vec![
        (0, 0, 0.0, 0.0),
        (1, 0, 1.0, 0.0),
        (0, 1, 0.0, 1.0),
        (3, 5, 1000.0, 2000.0),
        (12, 17, 4.5e6, 9.25e5),
        (60, 60, 3.0e9, 2.0e9),
        (4, 4, 1e-8, 3e-9),
        (2, 2, 1e-30, 0.0),
        (2, 3, f32::INFINITY, 5.0),
        (2, 3, 5.0, f32::NAN),
        (2, 3, -1.0, 5.0),
        (2, 3, -0.5, -0.5),
        (2, 3, f32::MAX, f32::MAX),
        (1000, 2000, 1.0, 1.0),
        (65535, 0, 1.0, 1.0),
    ];
    let mut state: u64 = 0x5eed_2026_1127;
    let mut next = || {
        state = state.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
        (state >> 33) as u32
    };
    for _ in 0..1000 {
        let mb = (next() % 40) as u16;
        let my = (next() % 40) as u16;
        // Log-uniform intensities from 1e-12 to 1e12, a tenth of them exactly zero.
        let intensity = |n: u32| -> f32 {
            if n % 10 == 0 {
                0.0
            } else {
                10f32.powf((n % 2_400_000) as f32 / 100_000.0 - 12.0)
            }
        };
        let sb = intensity(next());
        let sy = intensity(next());
        inputs.push((mb, my, sb, sy));
    }
    print!(
        "matched_b\tmatched_y\tsummed_b_bits\tsummed_y_bits\tsage_bits\topenms_bits\tln_1p_bits\tln_1p_f64_bits\topenms_f64_bits\tsummed_b\tsummed_y\tsage\topenms{}",
        CRLF
    );
    for (mb, my, sb, sy) in inputs {
        let sage = ScoreType::SageHyperScore.score(mb, my, sb, sy);
        let openms = ScoreType::OpenMSHyperScore.score(mb, my, sb, sy);
        // f32::ln_1p is the C runtime's log1pf (here the Windows UCRT's, which is not always
        // correctly rounded); the f64 ln_1p rounded to f32 is, but near ties. OpenMS with that one:
        let summed = sb + sy;
        let ln_1p = summed.ln_1p();
        let ln_1p_f64 = (summed as f64).ln_1p() as f32;
        let mut openms_f64 = ln_1p_f64 as f64 + lnfact(mb) + lnfact(my);
        if !openms_f64.is_finite() {
            openms_f64 = 255.0;
        }
        print!(
            "{}\t{}\t{:08x}\t{:08x}\t{:016x}\t{:016x}\t{:08x}\t{:08x}\t{:016x}\t{:?}\t{:?}\t{:?}\t{:?}{}",
            mb,
            my,
            sb.to_bits(),
            sy.to_bits(),
            sage.to_bits(),
            openms.to_bits(),
            ln_1p.to_bits(),
            ln_1p_f64.to_bits(),
            openms_f64.to_bits(),
            sb,
            sy,
            sage,
            openms,
            CRLF
        );
    }
}

/// Sage's lnfact (scoring.rs, private there).
fn lnfact(n: u16) -> f64 {
    if n == 0 {
        1.0
    } else {
        let n = n as f64;
        n * n.ln() - n + 0.5 * n.ln() + 0.5 * (std::f64::consts::PI * 2.0 * n).ln()
    }
}

fn format() {
    let f32s: Vec<f32> = vec![
        0.0, -0.0, 1.0, -1.0, 0.1, 0.3, 1.0 / 3.0, 2.0 / 3.0, 15.9949, -17.026549, 57.021464, 42.010565,
        229.1629, 0.984016, 100.0, 1234567.0, 9999999.0, 1e7, 1.5e7, 16777216.0, 16777217.0, 123456789.0, 1e20,
        f32::MAX, -f32::MAX, 1e-3, 1e-4, 1.5e-4, 1e-5, 1.5e-7, -2.5e-6, 1e-10, f32::MIN_POSITIVE, f32::from_bits(1),
        f32::EPSILON, 98.06004, 1932.1074, 0.000123, 12345.678, f32::NAN, f32::INFINITY, f32::NEG_INFINITY,
    ];
    for v in f32s {
        println!("f32\t{:08x}\t{:?}\t{}\t{:+}", v.to_bits(), v, v, v);
    }
    let f64s: Vec<f64> = vec![
        0.0, -0.0, 1.0, -1.0, 0.1, 0.1 + 0.2, 1.0 / 3.0, 38.530890849918734, -12.759617773957203, 255.0,
        1e15, 1e16, 123456789012345680000.0, 9007199254740993.0, 1e-4, 1e-5, 1.5e-7, -2.5e-12, 1e300, f64::MAX,
        f64::MIN_POSITIVE, f64::from_bits(1), f64::EPSILON, f64::NAN, f64::INFINITY, f64::NEG_INFINITY,
        1234567890123456.7, -4503599627370495.5,
    ];
    for v in f64s {
        println!("f64\t{:016x}\t{:?}\t{}", v.to_bits(), v, v);
    }
}

fn tolerance() {
    let cases: Vec<(Tolerance, f32)> = vec![
        (Tolerance::Ppm(-10.0, 20.0), 1000.0),
        (Tolerance::Ppm(-10.0, 10.0), 487.0),
        (Tolerance::Ppm(-20.0, 20.0), 1932.1074),
        (Tolerance::Ppm(5.0, 15.0), 800.4),
        (Tolerance::Ppm(-15.0, -5.0), 800.4),
        (Tolerance::Ppm(10.0, -10.0), 800.4),
        (Tolerance::Da(-0.5, 0.5), 500.25),
        (Tolerance::Da(-1.6, 1.6), 1932.1074),
        (Tolerance::Da(0.2, 0.6), 1000.0),
        (Tolerance::Da(-0.6, -0.2), 1000.0),
        (Tolerance::Da(-0.02, 0.05), 98.06004),
        (Tolerance::Pct(-1.0, 1.0), 1000.0),
        (Tolerance::Pct(-0.5, 2.5), 750.3),
        (Tolerance::Pct(-3.0, -1.0), 750.3),
    ];
    for (tol, center) in cases {
        let (lo, hi) = tol.bounds(center);
        let below = f32::from_bits(lo.to_bits() - 1);
        let above = f32::from_bits(hi.to_bits() + 1);
        let scaled = tol * 3.0;
        let (slo, shi) = scaled.bounds(center);
        println!(
            "{:?}\t{:?}\tbounds={:?},{:?}\tcontains lo={} hi={} below={} above={} center={}\tx3={:?} bounds={:?},{:?}",
            tol,
            center,
            lo,
            hi,
            tol.contains(center, lo),
            tol.contains(center, hi),
            tol.contains(center, below),
            tol.contains(center, above),
            tol.contains(center, center),
            scaled,
            slo,
            shi
        );
    }
    for (center, ppm) in [(1000.0f32, 10.0f32), (800.9, 5.0), (1932.1074, -20.0), (487.0, 0.0)] {
        println!("ppm_to_delta_mass({:?}, {:?}) = {:?}", center, ppm, Tolerance::ppm_to_delta_mass(center, ppm));
    }
}

fn mass() {
    println!("H2O={:?} PROTON={:?} NEUTRON={:?} NH3={:?}", H2O, PROTON, NEUTRON, NH3);
    println!("VALID_AA={}", std::str::from_utf8(&VALID_AA).unwrap());
    for b in 0u16..=255 {
        let aa = b as u8;
        let m = monoisotopic(aa);
        let c = composition(aa);
        if m != 0.0 || c.carbon != 0 || c.sulfur != 0 {
            println!("{}\t{:?}\tC={}\tS={}", aa as char, m, c.carbon, c.sulfur);
        }
    }
    let sum: Composition = b"MCPEPTIDEKWUO".iter().map(|r| composition(*r)).sum();
    println!("sum(MCPEPTIDEKWUO) C={} S={}", sum.carbon, sum.sulfur);
}

const FASTA_TEXT: &str = ">sp|P1|ONE_HUMAN Protein one OS=Homo sapiens\r\nMKWVTFISLLFLFSSAYSR\r\n  GVFRRDAHK  \r\n\r\nSEVAHRFK\n>rev_sp|P1|ONE_HUMAN\nKFRHAVESKHADRRFVGRSYAS\n\n>sp|rev_P2\tdecoy inside\nLLKAAEKPEPTIDEK\n>Cont_P3 keratin\nMSKGPAVGIDLGTTYSCVGVFQHGK\n>  CON__P4   leading spaces\nAAAKLLLR\n>decoy_P5\nPEPTIDERK\n>REV_P6 upper case tag\nMKLLLKPPPR\n>sp|P7\nMEEPQSDPSVEPPLSQETFSDLWKLLPENNVLSPLPSQAMDDLMLSPDDIEQWFTEDPGPDEAPR\n";

fn fasta() {
    for (tag, generate) in [("rev_", true), ("rev_", false), ("decoy_", true), ("decoy_", false)] {
        let fasta = Fasta::parse(FASTA_TEXT.to_string(), tag, generate);
        println!("== tag={} generate={}", tag, generate);
        for (acc, seq) in &fasta.targets {
            println!("target\t{}\t{}", acc, seq);
        }
        let enzyme = EnzymeParameters {
            missed_cleavages: 0,
            min_len: 4,
            max_len: 30,
            enzyme: Enzyme::new("KR", "P", true, false),
        };
        for d in fasta.digest(&enzyme) {
            println!("digest\t{}\t{}\t{}", d.sequence, d.protein, d.decoy);
        }
    }
}

fn chunks(path: &str) {
    let text = std::fs::read_to_string(path).unwrap();
    let fasta = Fasta::parse(FASTA_TEXT.to_string(), "rev_", false);
    for size in [1usize, 2, 3, 8, 9] {
        let accessions: Vec<String> = fasta
            .iter_chunks(size)
            .map(|c| c.targets.iter().map(|(a, _)| a.to_string()).collect::<Vec<_>>().join(","))
            .collect();
        println!("chunks({})\t{}", size, accessions.join(" | "));
    }

    let big = Fasta::parse(text, "rev_", true);
    println!("proteins={}", big.targets.len());
    let configs = [
        r#"{"fasta": "x"}"#,
        r#"{"fasta": "x", "prefilter_chunk_size": 7}"#,
        r#"{"fasta": "x", "variable_mods": {"M": [15.9949]}, "max_variable_mods": 16}"#,
        r#"{"fasta": "x", "variable_mods": {"M": [15.9949], "^Q": [-17.026549]}, "max_variable_mods": 12, "enzyme": {"missed_cleavages": 2}}"#,
        r#"{"fasta": "x", "variable_mods": {"M": [15.9949], "^Q": [-17.026549]}, "max_variable_mods": 12, "max_combinations": 3000, "enzyme": {"missed_cleavages": 2}}"#,
        r#"{"fasta": "x", "variable_mods": {"M": [15.9949]}, "max_variable_mods": 20}"#,
        r#"{"fasta": "x", "variable_mods": {"M": [15.9949]}, "max_variable_mods": 64}"#,
        r#"{"fasta": "x", "variable_mods": {"M": [15.9949]}, "max_variable_mods": 64, "max_combinations": 500000}"#,
    ];
    for config in configs {
        let builder: Builder = serde_json::from_str(config).unwrap();
        let mut parameters = builder.make_parameters().unwrap();
        let unmodified = big.digest(&parameters.enzyme.clone().into()).len();
        parameters.auto_calculate_prefilter_chunk_size(&big);
        println!("auto\t{}\tdigests={}\tchunk_size={}", config, unmodified, parameters.prefilter_chunk_size);
    }
}

fn specificity() {
    let inputs = [
        "", "^", "$", "[", "]", "^Q", "$K", "[M", "]K", "M", "C", "U", "O", "B", "X", "Z", "J", "m", "MM", "^QQ",
        "^B", "[m", "1", " ", "^ ", "Cx", "]]", "^$", "\u{e9}", "^\u{e9}",
    ];
    for s in inputs {
        match s.parse::<ModificationSpecificity>() {
            Ok(spec) => println!("parse\t{:?}\tOk\t{}\t{:?}", s, spec, spec),
            Err(e) => println!("parse\t{:?}\tErr\t{}\t{:?}", s, e, e),
        }
    }
    let mut sorted: Vec<ModificationSpecificity> =
        ["M", "]", "^Q", "C", "[", "$", "^", "]K", "[M", "$K", "A"].iter().map(|s| s.parse().unwrap()).collect();
    sorted.sort();
    println!("sorted\t{}", sorted.iter().map(|s| s.to_string()).collect::<Vec<_>>().join(" "));
}

fn spectrum() {
    let mut spectra = vec![ProcessedSpectrum::default()];
    let mut precursor = Precursor::default();
    precursor.mz = 800.4;
    precursor.charge = Some(2);
    spectra.push(ProcessedSpectrum { precursors: vec![precursor], ..Default::default() });
    let mut windowed = Precursor::default();
    windowed.mz = 652.3349;
    windowed.isolation_window = Some(Tolerance::Da(-1.5, 1.5));
    spectra.push(ProcessedSpectrum { precursors: vec![windowed], ..Default::default() });
    let mut both = Precursor::default();
    both.mz = 1001.002;
    both.charge = Some(3);
    both.isolation_window = Some(Tolerance::Da(-0.7, 0.7));
    spectra.push(ProcessedSpectrum { precursors: vec![both], ..Default::default() });
    let probes = [650.0f32, 649.8276, 649.82764, 651.3276, 652.8276, 652.82764, 652.9, 999.29, 999.995, 1000.7, 1000.71];
    for (i, s) in spectra.iter().enumerate() {
        println!("spectrum {} extract={:?}", i, s.extract_ms1_precursor());
        for p in probes {
            println!("  in_isolation_window({:?})={:?}", p, s.in_isolation_window(p));
        }
    }
}

/// TestData/QuasarSearch/pagesearch.tsv: a small database (Sage's test protein, 16 fragments per
/// bucket) queried at the middle peptide's mass with five precursor and fragment tolerances.
fn page_search(path: &str) {
    let text = std::fs::read_to_string(path).unwrap();
    let builder: Builder = serde_json::from_str(
        r#"{"bucket_size": 16, "enzyme": {"missed_cleavages": 1, "min_len": 5, "max_len": 30, "cleave_at": "KR", "restrict": "P"},
            "static_mods": {"C": 57.021464}, "variable_mods": {"M": [15.9949]}, "fasta": "x", "peptide_min_mass": 400.0}"#,
    )
    .unwrap();
    let parameters = builder.make_parameters().unwrap();
    let db: IndexedDatabase = parameters.build(Fasta::parse(text, "rev_", true));
    let mid = db.peptides.len() / 2;
    let precursor_mass = db.peptides[mid].monoisotopic;
    print!(
        "# peptides={} fragments={} buckets={} precursor_index={} precursor_mass={:?} precursor={}{}",
        db.peptides.len(),
        db.fragments.len(),
        db.min_value.len(),
        mid,
        precursor_mass,
        db.peptides[mid].display(&db.modifications),
        CRLF
    );
    print!("case\tprecursor_tol\tfragment_tol\tmass\tpre_idx_lo\tpre_idx_hi\tcount\thits{}", CRLF);
    let mut probes: Vec<f32> = db.fragments.iter().filter(|f| f.peptide_index.0 as usize == mid).map(|f| f.fragment_mz).collect();
    probes.truncate(2);
    probes.extend([400.0f32, 555.5, 700.0, 147.11281, 3000.0]);
    let cases = [
        (Tolerance::Da(-25.0, 25.0), Tolerance::Ppm(-10.0, 10.0)),
        (Tolerance::Da(-25.0, 25.0), Tolerance::Da(-0.5, 0.5)),
        (Tolerance::Ppm(-10.0, 10.0), Tolerance::Da(-0.02, 0.02)),
        (Tolerance::Da(-500.0, 500.0), Tolerance::Da(-30.0, 30.0)),
        (Tolerance::Ppm(-50000.0, 20000.0), Tolerance::Ppm(-20000.0, 50000.0)),
    ];
    for (case, (ptol, ftol)) in cases.iter().enumerate() {
        let query = db.query(precursor_mass, *ptol, *ftol);
        for mass in &probes {
            let mut hits: Vec<String> = query
                .page_search(*mass)
                .map(|f| {
                    let p = &db.peptides[f.peptide_index.0 as usize];
                    format!("{}:{}:{:?}", p.display(&db.modifications), p.decoy, f.fragment_mz)
                })
                .collect();
            hits.sort();
            print!(
                "{}\t{:?}\t{:?}\t{:?}\t{}\t{}\t{}\t{}{}",
                case,
                ptol,
                ftol,
                mass,
                query.pre_idx_lo,
                query.pre_idx_hi,
                hits.len(),
                hits.join(" "),
                CRLF
            );
        }
    }
}

const DATABASE_FASTA: &str =
    ">sp|N1\nMQKCPEPTIDEKQAAXAKBELVISKUOMSTERK\n>sp|N2\nmixedCASEKAPEPTIDEQK\n>sp|N3\nQCMMKGGGGGGK\n>sp|N4\nQPEPTIDEKMR\n";

/// TestData/QuasarSearch/terminal-mods.peptides.tsv: every peptide of a small database, for two
/// configurations of terminal modifications with and without a residue.
fn database() {
    let configs = [
        r#"{"enzyme": {"missed_cleavages": 1, "min_len": 3, "max_len": 30, "cleave_at": "KR", "restrict": "P"},
            "static_mods": {"C": 57.021464, "]K": 8.014199},
            "variable_mods": {"^Q": [-17.026549], "[M": [42.010565], "$K": [{"mass": 14.01565, "name": "Methyl"}], "M": [{"mass": 15.9949, "max_count": 1}]},
            "max_variable_mods": 2, "fasta": "x", "peptide_min_mass": 100.0, "generate_decoys": true}"#,
        r#"{"enzyme": {"missed_cleavages": 0, "min_len": 3, "max_len": 30, "cleave_at": "KR", "restrict": "P"},
            "static_mods": {"[": 42.010565, "$": 0.5},
            "variable_mods": {"]": [0.984016], "^": [28.0313], "$R": [-0.984016]},
            "max_variable_mods": 2, "fasta": "x", "peptide_min_mass": 100.0, "generate_decoys": false}"#,
    ];
    print!("config\tpeptide\tdecoy\tproteins\tmonoisotopic\tmissed_cleavages{}", CRLF);
    for (config_index, config) in configs.iter().enumerate() {
        let builder: Builder = serde_json::from_str(config).unwrap();
        let parameters = builder.make_parameters().unwrap();
        let fasta = Fasta::parse(DATABASE_FASTA.to_string(), "rev_", true);
        let peptides = parameters.digest(&fasta);
        let db = parameters.clone().build_from_peptides(peptides.clone());
        for p in &peptides {
            print!(
                "{}\t{}\t{}\t{}\t{:?}\t{}{}",
                config_index + 1,
                p.display(&db.modifications),
                p.decoy,
                p.proteins.iter().map(|s| s.to_string()).collect::<Vec<_>>().join(";"),
                p.monoisotopic,
                p.missed_cleavages,
                CRLF
            );
        }
    }
}

/// Top-N selection with tied intensities, with and without deisotoping, and N = 0.
fn process() {
    use sage_core::spectrum::{RawSpectrum, Representation, SpectrumProcessor};
    let mz = vec![100.0f32, 200.0, 300.0, 400.0, 500.0, 600.0, 700.0, 700.0 + NEUTRON];
    let intensity = vec![5.0f32, 7.0, 7.0, 3.0, 7.0, 1.0, 6.0, 2.0];
    for deisotope in [false, true] {
        for n in [0usize, 1, 2, 3, 4, 100] {
            let mut raw = RawSpectrum::default_with_file_id(0);
            raw.ms_level = 2;
            raw.representation = Representation::Centroid;
            raw.mz = mz.clone();
            raw.intensity = intensity.clone();
            let p = SpectrumProcessor::new(n, deisotope, 0.0).process(raw);
            println!(
                "deisotope={} n={} masses={:?} intensities={:?} charges={:?} tic={:?}",
                deisotope, n, p.masses, p.intensities, p.charges, p.total_ion_current
            );
        }
    }
}

fn enzyme() {
    let nonspecific = EnzymeParameters { missed_cleavages: 2, min_len: 5, max_len: 10, enzyme: None };
    for seq in ["PEP", "PEPTI", "PEPTIDE", "PEPTIDEKR"] {
        let d: Vec<String> = nonspecific.digest(seq, "P".into()).into_iter().map(|d| format!("{}:{:?}", d.sequence, d.position)).collect();
        println!("nonspecific({})\t{}", seq, d.join(" "));
    }
    let trypsin = EnzymeParameters { missed_cleavages: 1, min_len: 1, max_len: 50, enzyme: Enzyme::new("KR", "P", true, false) };
    for seq in ["", "K", "KR", "PEPKPEPK", "MKRPK"] {
        let d: Vec<String> = trypsin.digest(seq, "P".into()).into_iter().map(|d| format!("{}:{:?}:{}", d.sequence, d.position, d.missed_cleavages)).collect();
        println!("trypsin({})\t{}", seq, d.join(" "));
    }
    let endonly = EnzymeParameters { missed_cleavages: 0, min_len: 1, max_len: 50, enzyme: Enzyme::new("$", "", false, true) };
    let d: Vec<String> = endonly.digest("PEPTIDEK", "P".into()).into_iter().map(|d| format!("{}:{:?}:{}", d.sequence, d.position, d.semi_enzymatic)).collect();
    println!("endonly(PEPTIDEK)\t{}", d.join(" "));
}
