namespace Pwiz.Tools.BiblioSpec.Tests;

/// <summary>
/// <see cref="DiaNNSpecLibReader.ParseSequenceAndMods"/> over the precursor-id spellings the
/// readers meet. DIA-NN's Precursor.Id is the modified sequence itself; Spectronaut's wraps it in
/// underscores and appends the charge, and newer exports append their own precursor id after that.
/// </summary>
[TestClass]
public class PrecursorIdParsingTests
{
    private const double CARBAMIDOMETHYL = 57.021464;
    private const double OXIDATION = 15.994915;

    [TestMethod]
    public void ParsesPrecursorIdsOfBothReaders()
    {
        // (precursor id, expected unmodified sequence, expected (position, delta mass) pairs)
        var cases = new (string Id, string Sequence, (int Position, double Mass)[] Mods)[]
        {
            // DIA-NN: the id is the modified sequence, no underscores.
            ("AAAAKR", "AAAAKR", Array.Empty<(int, double)>()),
            ("AAC(UniMod:4)LCFR", "AACLCFR", new[] { (3, CARBAMIDOMETHYL) }),

            // Spectronaut: underscore-wrapped, charge appended, mods as Unimod titles.
            ("_AAAAAAALQAK_.2", "AAAAAAALQAK", Array.Empty<(int, double)>()),
            ("_AAC[Carbamidomethyl (C)]LCFR_.2", "AACLCFR", new[] { (3, CARBAMIDOMETHYL) }),

            // Spectronaut, newer: its own precursor id follows the charge. It is all digits, so
            // parsing past the closing underscore reads it as a delta mass on the last residue.
            ("_AAAAAAALQAK_.2 [1869893500]", "AAAAAAALQAK", Array.Empty<(int, double)>()),
            ("_AAC[Carbamidomethyl (C)]LC[Carbamidomethyl (C)]FR_.2 [1869359426]", "AACLCFR",
                new[] { (3, CARBAMIDOMETHYL), (5, CARBAMIDOMETHYL) }),
            ("_AAM[Oxidation (M)]K_.3 [1869359426]", "AAMK", new[] { (3, OXIDATION) }),
        };

        foreach (var (id, sequence, expectedMods) in cases)
        {
            var mods = new List<SeqMod>();
            string actual = DiaNNSpecLibReader.ParseSequenceAndMods(id, mods);

            Assert.AreEqual(sequence, actual, $"sequence of '{id}'");

            string got = string.Join(", ", mods.Select(m => $"({m.Position}, {m.DeltaMass})"));
            Assert.AreEqual(expectedMods.Length, mods.Count, $"mod count of '{id}', got {got}");
            for (int i = 0; i < expectedMods.Length; i++)
            {
                Assert.AreEqual(expectedMods[i].Position, mods[i].Position,
                    $"mod {i} position of '{id}', got {got}");
                // The table carries the Unimod masses to 6 places; the reader's are full precision.
                Assert.AreEqual(expectedMods[i].Mass, mods[i].DeltaMass, 1e-5,
                    $"mod {i} mass of '{id}', got {got}");
            }
        }
    }
}
