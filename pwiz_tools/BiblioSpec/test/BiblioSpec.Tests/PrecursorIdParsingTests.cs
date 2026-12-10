namespace Pwiz.Tools.BiblioSpec.Tests;

/// <summary>
/// <see cref="DiaNNSpecLibReader.ParseSequenceAndMods"/> over the modified-sequence spellings the
/// readers meet. Mods are read from the library's Modified_Sequence column, which spells them as
/// Unimod ids, Unimod titles or a delta mass. DIA-NN's binary speclib has no such column, so its
/// entries fall back to the precursor id, which a Spectronaut export wraps in underscores and
/// follows with the charge and, in newer exports, Spectronaut's own precursor id.
/// </summary>
[TestClass]
public class PrecursorIdParsingTests
{
    private const double CARBAMIDOMETHYL = 57.021464;   // UniMod:4
    private const double OXIDATION = 15.994915;         // UniMod:35
    private const double ACETYL = 42.010565;            // UniMod:1
    private const double LYS8 = 8.014199;               // UniMod:259, Spectronaut's "Lys8"

    [TestMethod]
    public void ParsesTheModifiedSequenceSpellings()
    {
        // (modified sequence, expected unmodified sequence, expected (position, delta mass) pairs)
        var cases = new (string Sequence, string Unmodified, (int Position, double Mass)[] Mods)[]
        {
            // DIA-NN: parenthesised Unimod id, no underscores.
            ("AAAAKR", "AAAAKR", Array.Empty<(int, double)>()),
            ("AAC(UniMod:4)LCFR", "AACLCFR", new[] { (3, CARBAMIDOMETHYL) }),

            // Spectronaut: underscore-wrapped, mods as bracketed Unimod ids.
            ("_AAC[UniMod:4]LC[UniMod:4]FR_", "AACLCFR",
                new[] { (3, CARBAMIDOMETHYL), (5, CARBAMIDOMETHYL) }),
            // A SILAC label. The precursor id spells it "Lys8", which is no Unimod title.
            ("_VGVETTK[UniMod:259]PSK[UniMod:259]_", "VGVETTKPSK", new[] { (7, LYS8), (10, LYS8) }),

            // Spectronaut: mods as Unimod titles.
            ("_AAM[Oxidation (M)]K_", "AAMK", new[] { (3, OXIDATION) }),
            // An N-terminal mod merges with one on residue 1.
            ("_[Acetyl (Protein N-term)]M[Oxidation (M)]QPQESHVHYSR_", "MQPQESHVHYSR",
                new[] { (1, ACETYL + OXIDATION) }),

            // Spectronaut: mods as a signed delta mass, rounded in the exports that predate the
            // higher-precision spelling.
            ("_AAC[+57]LC[+57]FR_", "AACLCFR", new[] { (3, 57.0), (5, 57.0) }),
            ("_AAC[+57.021464]LCFR_", "AACLCFR", new[] { (3, CARBAMIDOMETHYL) }),
            // The same from an exporter running in a comma-decimal locale.
            ("_AAC[+57,021464]LCFR_", "AACLCFR", new[] { (3, CARBAMIDOMETHYL) }),
            ("_AAM[-17.026549]K_", "AAMK", new[] { (3, -17.026549) }),

            // The precursor-id fallback: the charge suffix, and the precursor id newer exports
            // append after it. That id is all digits and would otherwise read as a mod on the
            // last residue.
            ("_AAAAAAALQAK_.2", "AAAAAAALQAK", Array.Empty<(int, double)>()),
            ("_AAAAAAALQAK_.2 [1869893500]", "AAAAAAALQAK", Array.Empty<(int, double)>()),
            ("_AAC[UniMod:4]LCFR_.2 [1869359426]", "AACLCFR", new[] { (3, CARBAMIDOMETHYL) }),
        };

        foreach (var (sequence, unmodified, expectedMods) in cases)
        {
            var mods = new List<SeqMod>();
            string actual = DiaNNSpecLibReader.ParseSequenceAndMods(sequence, mods);

            Assert.AreEqual(unmodified, actual, $"sequence of '{sequence}'");

            string got = string.Join(", ", mods.Select(m => $"({m.Position}, {m.DeltaMass})"));
            Assert.AreEqual(expectedMods.Length, mods.Count, $"mod count of '{sequence}', got {got}");
            for (int i = 0; i < expectedMods.Length; i++)
            {
                Assert.AreEqual(expectedMods[i].Position, mods[i].Position,
                    $"mod {i} position of '{sequence}', got {got}");
                // The table carries the Unimod masses to 6 places; the reader's are full precision.
                Assert.AreEqual(expectedMods[i].Mass, mods[i].DeltaMass, 1e-5,
                    $"mod {i} mass of '{sequence}', got {got}");
            }
        }
    }
}
