using System;
using Xunit;

namespace AiSniProxy.Core.Tests;

public class DomainListTests
{
    [Fact]
    public void Parse_RemovesCommentsBlanksAndDuplicates()
    {
        var list = DomainList.Parse(new[]
        {
            "# group ai",
            "claude.ai",
            "chatgpt.com   ",
            "",
            "CLAUDE.AI",
            "chatgpt.com # inline comment",
            "api.anthropic.com",
        });

        Assert.Equal(3, list.Count);
        Assert.Contains("claude.ai", list.ExactEntries);
        Assert.Contains("chatgpt.com", list.ExactEntries);
        Assert.Contains("api.anthropic.com", list.ExactEntries);
        Assert.Equal(7, list.TotalLines);
    }

    [Theory]
    [InlineData("bad name.com")]
    [InlineData("-bad.com")]
    [InlineData("bad.com-")]
    [InlineData("bad_.com")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("")]
    public void Parse_RejectsInvalidNames(string invalid)
    {
        var filler = BuildFiller(25);
        var list = DomainList.Parse(filler.Append(invalid));

        Assert.Equal(25, list.Count);
    }

    [Fact]
    public void Parse_KeepsWildcardEntries()
    {
        var list = DomainList.Parse(new[] { ".google.com", "google.com", ".bad..com" });

        Assert.Single(list.Wildcards);
        Assert.Equal("google.com", list.Wildcards[0]);
        Assert.Contains("google.com", list.ExactEntries);
    }

    [Fact]
    public void IsValid_RequiresAtLeastTwentyNames()
    {
        Assert.False(DomainList.Parse(new[] { "a.com", "b.com" }).IsValid);
        Assert.True(DomainList.Parse(BuildFiller(DomainList.MinDomains)).IsValid);
    }

    [Fact]
    public void Matches_ExactName()
    {
        var list = DomainList.Parse(new[] { "claude.ai" });

        Assert.True(list.Matches("claude.ai"));
        Assert.True(list.Matches("CLAUDE.AI"));
        Assert.True(list.Matches("claude.ai."));
        Assert.False(list.Matches("www.claude.ai"));
        Assert.False(list.Matches("notclaude.ai"));
        Assert.False(list.Matches(""));
    }

    [Fact]
    public void Matches_WildcardCoversSubdomainsOnly()
    {
        var list = DomainList.Parse(new[] { ".google.com" });

        Assert.True(list.Matches("google.com"));
        Assert.True(list.Matches("a.b.google.com"));
        Assert.False(list.Matches("notgoogle.com"));
        Assert.False(list.Matches("google.com.evil.io"));
    }

    [Fact]
    public void HostsEntries_ExcludesWildcards()
    {
        var list = DomainList.Parse(new[] { "claude.ai", ".google.com" });

        Assert.Single(list.HostsEntries());
        Assert.Equal("claude.ai", Assert.Single(list.HostsEntries()));
    }

    [Fact]
    public void Parse_TruncatesOverlongNames()
    {
        var filler = BuildFiller(25);
        var list = DomainList.Parse(filler.Append(new string('a', 300) + ".com"));

        Assert.Equal(25, list.Count);
    }

    private static string[] BuildFiller(int count)
    {
        var result = new string[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = $"example{i}.com";
        }

        return result;
    }
}
