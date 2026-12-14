using GreedyUSB.Core;

namespace GreedyUSB.Core.Tests;

public class IgnoreMatcherTests
{
    private static bool Excluded(string path, bool isDir, params string[] patterns) =>
        new IgnoreMatcher(patterns).IsExcluded(path, isDir);

    [Theory]
    [InlineData("a.tmp", true)]
    [InlineData("dir/b.tmp", true)]
    [InlineData("deep/er/c.TMP", true)]
    [InlineData("a.tmpx", false)]
    [InlineData("tmp", false)]
    public void Extension_wildcard_matches_at_any_depth(string path, bool expected) =>
        Assert.Equal(expected, Excluded(path, false, "*.tmp"));

    [Fact]
    public void Trailing_slash_matches_directories_only()
    {
        Assert.True(Excluded("build", true, "build/"));
        Assert.True(Excluded("src/build", true, "build/"));
        Assert.False(Excluded("build", false, "build/"));
    }

    [Fact]
    public void Contents_of_excluded_directory_are_excluded()
    {
        Assert.True(Excluded("build/out/x.bin", false, "build/"));
        Assert.True(Excluded("System Volume Information/IndexerVolumeGuid", false, "System Volume Information/"));
    }

    [Fact]
    public void Leading_slash_anchors_to_root()
    {
        Assert.True(Excluded("notes.txt", false, "/notes.txt"));
        Assert.False(Excluded("sub/notes.txt", false, "/notes.txt"));
    }

    [Fact]
    public void Inner_slash_anchors_to_root()
    {
        Assert.True(Excluded("docs/a.md", false, "docs/*.md"));
        Assert.False(Excluded("x/docs/a.md", false, "docs/*.md"));
        Assert.False(Excluded("docs/sub/a.md", false, "docs/*.md"));
    }

    [Fact]
    public void Leading_double_star_matches_any_depth()
    {
        Assert.True(Excluded("logs", true, "**/logs"));
        Assert.True(Excluded("a/b/logs", true, "**/logs"));
    }

    [Fact]
    public void Inner_double_star_matches_zero_or_more_directories()
    {
        Assert.True(Excluded("a/b", false, "a/**/b"));
        Assert.True(Excluded("a/x/y/b", false, "a/**/b"));
        Assert.False(Excluded("c/a/b", false, "a/**/b"));
    }

    [Fact]
    public void Trailing_double_star_matches_everything_inside()
    {
        Assert.True(Excluded("cache/x", false, "cache/**"));
        Assert.True(Excluded("cache/x/y", false, "cache/**"));
        Assert.False(Excluded("cache", true, "cache/**"));
    }

    [Fact]
    public void Negation_reincludes_and_last_match_wins()
    {
        Assert.False(Excluded("keep.log", false, "*.log", "!keep.log"));
        Assert.True(Excluded("other.log", false, "*.log", "!keep.log"));
        Assert.True(Excluded("keep.log", false, "!keep.log", "*.log"));
    }

    [Fact]
    public void Cannot_reinclude_file_inside_excluded_directory()
    {
        Assert.True(Excluded("build/keep.txt", false, "build/", "!build/keep.txt"));
    }

    [Fact]
    public void Question_mark_and_character_classes()
    {
        Assert.True(Excluded("a1.txt", false, "a?.txt"));
        Assert.False(Excluded("a12.txt", false, "a?.txt"));
        Assert.True(Excluded("b.txt", false, "[ab].txt"));
        Assert.False(Excluded("c.txt", false, "[ab].txt"));
        Assert.True(Excluded("c.txt", false, "[!ab].txt"));
    }

    [Fact]
    public void Comments_and_blank_lines_are_ignored()
    {
        var m = new IgnoreMatcher(["# comment", "", "   ", "*.bak"]);
        Assert.Equal(1, m.RuleCount);
    }

    [Fact]
    public void Matching_is_case_insensitive_and_accepts_backslashes()
    {
        Assert.True(Excluded("THUMBS.DB", false, "thumbs.db"));
        Assert.True(Excluded(@"Docs\Old\x.txt", false, @"docs\old\"));
    }

    [Fact]
    public void Special_regex_characters_are_literal()
    {
        Assert.True(Excluded("$RECYCLE.BIN", true, "$RECYCLE.BIN/"));
        Assert.False(Excluded("$RECYCLEXBIN", true, "$RECYCLE.BIN/"));
        Assert.True(Excluded("a+b (1).txt", false, "a+b (1).txt"));
    }

    [Fact]
    public void Default_exclusions_are_valid() =>
        Assert.All(BackupConfig.DefaultExclusions(), line => Assert.True(IgnoreMatcher.TryValidate(line, out _)));
}
