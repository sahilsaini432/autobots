using Autobots.Supervisor;
using Microsoft.Extensions.Configuration;

namespace Autobots.Supervisor.Tests;

public class SupervisorOptionsTests
{
    [Theory]
    [InlineData("2g", 2L * 1024 * 1024 * 1024)]
    [InlineData("2G", 2L * 1024 * 1024 * 1024)]
    [InlineData("512m", 512L * 1024 * 1024)]
    [InlineData("1024k", 1024L * 1024)]
    [InlineData("1024", 1024L)]
    [InlineData(" 2g ", 2L * 1024 * 1024 * 1024)]
    public void ParseSize_reads_gigabytes_megabytes_kilobytes_and_bytes(string value, long expected)
    {
        Assert.Equal(expected, SupervisorOptions.ParseSize(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("2x")]
    [InlineData("g")]
    public void ParseSize_refuses_what_it_cannot_read(string? value)
    {
        Assert.Null(SupervisorOptions.ParseSize(value));
    }

    [Fact]
    public void From_reads_the_token_and_the_url()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SANDBOX_SUPERVISOR_TOKEN"] = "secret",
                ["SUPERVISOR_PORT"] = "8091",
                ["Sandbox:Image"] = "autobots-computer:latest, autobots-computer-basic:latest",
                ["SANDBOX_COMPUTER_EGRESS"] = "restricted",
            })
            .Build();

        var options = SupervisorOptions.From(configuration);

        Assert.Equal("secret", options.Token);
        Assert.Equal(8091, options.Port);
        Assert.Equal(["autobots-computer:latest", "autobots-computer-basic:latest"], options.Images);
        Assert.Equal("restricted", options.Egress);
    }

    [Theory]
    [InlineData(null, "host:5000/a/computer:2")]
    [InlineData("host:5000/a/computer-basic:1", "host:5000/a/computer-basic:2")]
    [InlineData("host:5000/a/renamed:1", "host:5000/a/renamed:1")]
    [InlineData("multi:basic", "multi:basic")]
    public void A_bot_keeps_its_image_and_gets_the_new_tag_of_it(string? image, string expected)
    {
        var options = new SupervisorOptions { Images = ["host:5000/a/computer:2", "host:5000/a/computer-basic:2", "multi:dev", "multi:basic"] };

        Assert.Equal(expected, options.ResolveImage(image));
    }

    [Fact]
    public void From_keeps_the_defaults_when_nothing_is_set()
    {
        var options = SupervisorOptions.From(new ConfigurationBuilder().Build());

        Assert.Equal("", options.Token);
        Assert.Equal("127.0.0.1", options.Host);
        Assert.Equal(7091, options.Port);
        Assert.Equal("/home/autobots", options.WorkspacePath);
        Assert.Equal("open", options.Egress);
        Assert.Equal(1L << 30, options.MemoryBytes);
        Assert.Equal(1, options.Cpus);
        Assert.Equal(512, options.PidsLimit);
    }
}
