using System.Buffers;
using System.IO;
using System.Xml;
using Pwiz.Data.MsData.Mzml;

namespace Pwiz.Data.MsData.Tests.Mzml;

/// <summary>
/// <c>MzmlXml.ReadElementChars</c> reads the base64 text of a <c>&lt;binary&gt;</c> element
/// into a rented buffer instead of a string. It stands in for
/// <see cref="XmlReader.ReadElementContentAsString()"/>, so it must return the same text and
/// leave the reader on the same node, for every shape of content that method accepts.
/// </summary>
[TestClass]
public class MzmlBinaryTextTests
{
    [TestMethod]
    public void ReadElementChars_MatchesReadElementContentAsString()
    {
        string[] contents =
        {
            "QUJD",
            "  QUJD\n  REVG  ",
            "   ",
            "<![CDATA[QUJD]]>REVG",
            "QUJD<!-- a comment -->REVG<?pi data?>R0hJ",
            "QUJD&#10;REVG&amp;",
            // Longer than the reader's own buffer, and than any hint given below.
            new string('A', 70_000) + "QUJD",
        };
        var documents = new List<string> { "<a><binary/><next/></a>", "<a><binary></binary><next/></a>" };
        foreach (string content in contents)
            documents.Add($"<a><binary>{content}</binary><next/></a>");

        foreach (string document in documents)
        foreach (bool ignoreWhitespace in new[] { true, false })
        // The hint comes from the file (encodedLength), so a wrong one must do no harm.
        foreach (int hint in new[] { 0, 3, 100_000, -5, int.MaxValue })
        {
            string what = $"{document[..Math.Min(document.Length, 60)]}, ignoreWhitespace {ignoreWhitespace}, hint {hint}";
            using var expectedReader = OpenAtBinary(document, ignoreWhitespace);
            string expected = expectedReader.ReadElementContentAsString();

            using var reader = OpenAtBinary(document, ignoreWhitespace);
            char[] buffer = MzmlXml.ReadElementChars(reader, hint, out int length);
            try
            {
                Assert.AreEqual(expected, new string(buffer, 0, length), what);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer);
            }
            Assert.AreEqual(expectedReader.NodeType, reader.NodeType, $"{what}: node after");
            Assert.AreEqual(expectedReader.LocalName, reader.LocalName, $"{what}: node after");
        }

        // What ReadElementContentAsString refuses is refused: a child element, and input that
        // ends inside the element.
        foreach (string document in new[] { "<a><binary>QUJD<x/>REVG</binary></a>", "<a><binary>QUJD" })
        {
            Assert.ThrowsException<XmlException>(() =>
            {
                using var r = OpenAtBinary(document, true);
                r.ReadElementContentAsString();
            }, document);
            Assert.ThrowsException<XmlException>(() =>
            {
                using var r = OpenAtBinary(document, true);
                ArrayPool<char>.Shared.Return(MzmlXml.ReadElementChars(r, 0, out _));
            }, document);
        }
    }

    // The settings SpectrumList_Mzml reads a spectrum with.
    private static XmlReader OpenAtBinary(string document, bool ignoreWhitespace)
    {
        var settings = new XmlReaderSettings
        {
            IgnoreWhitespace = ignoreWhitespace,
            ConformanceLevel = ConformanceLevel.Fragment,
        };
        var reader = XmlReader.Create(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(document)), settings);
        Assert.IsTrue(reader.ReadToFollowing("binary"));
        return reader;
    }
}
