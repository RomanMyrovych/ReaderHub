using BookHub.Core.Search;
using Xunit;

namespace BookHub.Tests;

public class FtsQueryBuilderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildFtsMatchQuery_EmptyOrWhitespace_ReturnsEmpty(string? raw)
    {
        string result = FtsQueryBuilder.BuildFtsMatchQuery(raw);
        Assert.True(string.IsNullOrEmpty(result));
    }

    [Fact]
    public void BuildFtsMatchQuery_MultipleWords_ProducesNonEmptySafeQuery()
    {
        string result = FtsQueryBuilder.BuildFtsMatchQuery("архітектура систем python");
        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Contains("python", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NormalizeWhitespaceForIndex_CollapsesNewlinesAndSpaces()
    {
        string normalized = FtsQueryBuilder.NormalizeWhitespaceForIndex("  Hello\r\n\tworld   \n\n test  ");
        Assert.Equal("Hello world test", normalized);
    }

    [Fact]
    public void BuildHybridExpandedFtsQuery_IncludesExpandedTerms()
    {
        string query = FtsQueryBuilder.BuildHybridExpandedFtsQuery("design patterns", ["патерни", "проектування"]);
        Assert.False(string.IsNullOrWhiteSpace(query));
        Assert.Contains("design", query, StringComparison.OrdinalIgnoreCase);
    }
}
