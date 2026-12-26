using System;
using System.IO;
using BookHub.Core.Parsers;
using Xunit;

namespace BookHub.Tests;

public class BookFormatParserTests : IDisposable
{
    private readonly string _tempDir;

    public BookFormatParserTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"bookhub_parser_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Theory]
    [InlineData("book.pdf", true)]
    [InlineData("book.epub", true)]
    [InlineData("book.fb2", true)]
    [InlineData("notes.txt", true)]
    [InlineData("malware.exe", false)]
    [InlineData("archive.zip", false)]
    public void IsReaderExtensionSupported_ClassifiesExtensionsCorrectly(string fileName, bool expected)
    {
        bool actual = BookFormatParser.IsReaderExtensionSupported(fileName, out _);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ValidateReaderFileSignature_MissingFile_ReturnsFalseWithErrorMessage()
    {
        string missingPath = Path.Combine(_tempDir, "missing.pdf");
        bool valid = BookFormatParser.ValidateReaderFileSignature(missingPath, out string error);
        Assert.False(valid);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ValidateReaderFileSignature_CorruptedPdfHeader_ReturnsFalseWithErrorMessage()
    {
        string corruptPdf = Path.Combine(_tempDir, "corrupt.pdf");
        File.WriteAllText(corruptPdf, "NOT A VALID PDF FILE CONTENT");

        bool valid = BookFormatParser.ValidateReaderFileSignature(corruptPdf, out string error);
        Assert.False(valid);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ParseMetadataAndCover_MinimalFb2_ExtractsTitleAndAuthor()
    {
        string fb2Path = Path.Combine(_tempDir, "sample.fb2");
        File.WriteAllText(fb2Path, """
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0">
              <description>
                <title-info>
                  <author><first-name>Тарас</first-name><last-name>Шевченко</last-name></author>
                  <book-title>Кобзар</book-title>
                  <date value="1840">1840</date>
                </title-info>
              </description>
              <body>
                <section><p>Реве та стогне Дніпр широкий.</p></section>
              </body>
            </FictionBook>
            """);

        var parsed = BookFormatParser.ParseMetadataAndCover(fb2Path);
        Assert.Equal("Кобзар", parsed.Title);
        Assert.Contains("Шевченко", parsed.Author);
    }

    [Fact]
    public void ExtractIsbnDoiYear_FindsStandardIdentifiers()
    {
        var (isbn, doi, year) = BookFormatParser.ExtractIsbnDoiYear("ISBN 978-0-13-235088-4 DOI: 10.1000/xyz123 Published 2024");
        Assert.NotNull(isbn);
        Assert.NotNull(doi);
        Assert.Equal(2024, year);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // Ignore temp lock on Windows test runner teardown
        }
    }
}
