using Autobots.Web.Services;

namespace Autobots.Web.Tests;

public sealed class CommandLineTests
{
    [Fact]
    public void Split_separates_on_spaces()
    {
        Assert.True(CommandLine.TrySplit("npx -y @playwright/mcp@latest", out var program, out var args, out var error));

        Assert.Equal("npx", program);
        Assert.Equal(["-y", "@playwright/mcp@latest"], args);
        Assert.Null(error);
    }

    [Fact]
    public void Split_keeps_quoted_text_together()
    {
        Assert.True(CommandLine.TrySplit("run \"arg with space\" 'other text' next", out var program, out var args, out _));

        Assert.Equal("run", program);
        Assert.Equal(["arg with space", "other text", "next"], args);
    }

    [Fact]
    public void Split_keeps_a_quote_inside_a_token()
    {
        Assert.True(CommandLine.TrySplit("run a\"b c\"d", out _, out var args, out _));

        Assert.Equal(["ab cd"], args);
    }

    [Fact]
    public void Split_keeps_an_empty_quoted_argument()
    {
        Assert.True(CommandLine.TrySplit("run \"\" x", out _, out var args, out _));

        Assert.Equal(["", "x"], args);
    }

    [Theory]
    [InlineData("run it\\\"s", "it\"s")]
    [InlineData("run it\\'s", "it's")]
    [InlineData("run C:\\\\path", "C:\\path")]
    public void Split_keeps_an_escaped_character(string input, string expected)
    {
        Assert.True(CommandLine.TrySplit(input, out _, out var args, out _));

        Assert.Equal([expected], args);
    }

    [Fact]
    public void Split_keeps_an_escaped_space()
    {
        Assert.True(CommandLine.TrySplit("run one\\ two three", out _, out var args, out _));

        Assert.Equal(["one two", "three"], args);
    }

    [Theory]
    [InlineData("run C:\\new")]
    [InlineData("run a\\nb")]
    [InlineData("run \\$home")]
    public void Split_keeps_a_backslash_before_other_characters(string input)
    {
        Assert.True(CommandLine.TrySplit(input, out _, out var args, out _));

        Assert.Equal([input["run ".Length..]], args);
    }

    [Theory]
    [InlineData("run \"open")]
    [InlineData("run 'open")]
    [InlineData("\"open")]
    public void Split_rejects_a_quote_without_an_end(string input)
    {
        Assert.False(CommandLine.TrySplit(input, out var program, out _, out var error));

        Assert.Null(program);
        Assert.Equal("The command has a quote without an end.", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Split_accepts_empty_input(string input)
    {
        Assert.True(CommandLine.TrySplit(input, out var program, out var args, out var error));

        Assert.Null(program);
        Assert.Empty(args);
        Assert.Null(error);
    }

    [Fact]
    public void Environment_reads_name_value_pairs()
    {
        Assert.True(CommandLine.TryReadEnvironment("API_KEY=secret\nTOKEN=a=b=c", out var values, out var error));

        Assert.Equal("secret", values["API_KEY"]);
        Assert.Equal("a=b=c", values["TOKEN"]);
        Assert.Null(error);
    }

    [Fact]
    public void Environment_skips_empty_lines_and_allows_empty_values()
    {
        Assert.True(CommandLine.TryReadEnvironment("\n  \nEMPTY=\nNAME=value\n", out var values, out _));

        Assert.Equal(["EMPTY", "NAME"], values.Keys.ToArray());
        Assert.Equal("", values["EMPTY"]);
        Assert.Equal("value", values["NAME"]);
    }

    [Theory]
    [InlineData("JUST_A_NAME")]
    [InlineData("=value")]
    [InlineData("  =value")]
    [InlineData("NAME=value\nBROKEN")]
    public void Environment_rejects_a_line_without_a_name_or_an_equals(string input)
    {
        Assert.False(CommandLine.TryReadEnvironment(input, out _, out var error));

        Assert.Equal("Write each variable as NAME=value.", error);
    }

    [Fact]
    public void Environment_accepts_empty_input()
    {
        Assert.True(CommandLine.TryReadEnvironment("", out var values, out var error));

        Assert.Empty(values);
        Assert.Null(error);
    }
}
