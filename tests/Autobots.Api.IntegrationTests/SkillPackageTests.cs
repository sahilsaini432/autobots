using System.IO.Compression;
using System.Text;
using Autobots.Agent.Skills;
using Autobots.Auth;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

/// <summary>Reads skill packages in memory. This class needs no server and no database.</summary>
public sealed class SkillPackageTests
{
    private static readonly string[] TopFolderFiles = ["SKILL.md", "ref.txt"];
    private static readonly string[] TwoSkillNames = ["alpha", "beta"];

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Zip(params (string Path, byte[] Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (path, content) in files)
            {
                var entry = archive.CreateEntry(path);
                using var entryStream = entry.Open();
                entryStream.Write(content, 0, content.Length);
            }
        }

        return stream.ToArray();
    }

    [Fact]
    public void RootLayout()
    {
        var zip = Zip(
            ("SKILL.md", Text("---\nname: root skill\ndescription: root description\n---\n\nSteps here.")),
            ("notes.md", Text("note")));
        var skill = Assert.Single(SkillPackage.ReadZip(new MemoryStream(zip)));
        Assert.Equal("root skill", skill.Name);
        Assert.Equal("root description", skill.Description);
        Assert.Equal("Steps here.", skill.Instructions);
        Assert.Equal(2, skill.Files.Count);
    }

    [Fact]
    public void SkillMdIsInFiles()
    {
        var zip = Zip(("SKILL.md", Text("---\nname: root skill\n---\n\nSteps here.")));
        var skill = Assert.Single(SkillPackage.ReadZip(new MemoryStream(zip)));
        var file = Assert.Single(skill.Files.OfType<JObject>());
        Assert.Equal("SKILL.md", (string?)file["path"]);
        Assert.Equal("---\nname: root skill\n---\n\nSteps here.", Encoding.UTF8.GetString(SkillPackage.ContentOf(file)));
    }

    [Fact]
    public void OneTopFolder()
    {
        var zip = Zip(
            ("my-skill/SKILL.md", Text("---\nname: top\ndescription: d\n---\n\nSteps.")),
            ("my-skill/ref.txt", Text("ref")));
        var skill = Assert.Single(SkillPackage.ReadZip(new MemoryStream(zip)));
        Assert.Equal("top", skill.Name);
        Assert.Equal(TopFolderFiles, skill.Files.OfType<JObject>().Select(f => (string?)f["path"]));
    }

    [Fact]
    public void SkillsFolderWithTwoSkills()
    {
        var zip = Zip(
            ("skills/beta/SKILL.md", Text("---\nname: beta\ndescription: b\n---\n\nB steps.")),
            ("skills/alpha/SKILL.md", Text("---\nname: alpha\ndescription: a\n---\n\nA steps.")),
            ("skills/alpha/extra.md", Text("extra")));
        var packages = SkillPackage.ReadZip(new MemoryStream(zip));
        Assert.Equal(TwoSkillNames, packages.Select(p => p.Name));
        Assert.Equal(2, packages[0].Files.Count);
        Assert.Single(packages[1].Files);
    }

    [Fact]
    public void FoldedDescription()
    {
        var header = "---\nname: folded\ndescription: >\n  This is a folded\n  description block.\n---\n\nSteps here.";
        var skill = Assert.Single(SkillPackage.Read([new SkillFile("SKILL.md", Text(header))], "skill"));
        Assert.Equal("This is a folded description block.", skill.Description);
        Assert.Equal("Steps here.", skill.Instructions);
    }

    [Fact]
    public void FileWithoutHeader()
    {
        var zip = Zip(("plain/SKILL.md", Text("# Steps\nDo the thing.")));
        var skill = Assert.Single(SkillPackage.ReadZip(new MemoryStream(zip)));
        Assert.Equal("plain", skill.Name);
        Assert.Equal("", skill.Description);
        Assert.Equal("# Steps\nDo the thing.", skill.Instructions);
    }

    [Fact]
    public void NameComesFromHeaderThenFolderThenFallback()
    {
        var fromFolder = Assert.Single(SkillPackage.Read([new SkillFile("alpha/SKILL.md", Text("Body."))], "fallback"));
        Assert.Equal("alpha", fromFolder.Name);
        var fromFallback = Assert.Single(SkillPackage.Read([new SkillFile("SKILL.md", Text("---\ndescription: d\n---\nBody."))], "fallback"));
        Assert.Equal("fallback", fromFallback.Name);
    }

    [Fact]
    public void BinaryFileKeepsItsBytes()
    {
        var bytes = new byte[] { 0x00, 0x41, 0x00, 0xFE };
        var zip = Zip(
            ("my-skill/SKILL.md", Text("---\nname: bin\n---\n\nSteps.")),
            ("my-skill/data.bin", bytes));
        var skill = Assert.Single(SkillPackage.ReadZip(new MemoryStream(zip)));
        var file = skill.Files.OfType<JObject>().Single(f => (string?)f["path"] == "data.bin");
        Assert.Equal("base64", (string?)file["encoding"]);
        Assert.Equal(bytes, SkillPackage.ContentOf(file));
    }

    [Fact]
    public void BackslashPathsBecomeCleanPaths()
    {
        var zip = Zip(
            ("my-skill\\SKILL.md", Text("---\nname: backslash\n---\n\nSteps.")),
            ("my-skill\\ref.txt", Text("ref")));
        var skill = Assert.Single(SkillPackage.ReadZip(new MemoryStream(zip)));
        Assert.Equal("backslash", skill.Name);
        Assert.Equal(["SKILL.md", "ref.txt"], skill.Files.OfType<JObject>().Select(f => (string?)f["path"]));
    }

    [Fact]
    public void DuplicateCleanPathsAreRefused()
    {
        var files = new[]
        {
            new SkillFile("my-skill\\SKILL.md", Text("---\nname: dup\n---\n\nSteps.")),
            new SkillFile("my-skill/SKILL.md", Text("---\nname: dup\n---\n\nSteps.")),
        };
        Assert.Throws<InvalidRequestException>(() => SkillPackage.Read(files, "skill"));
    }

    [Fact]
    public void UnsafePathsAreRefused()
    {
        Assert.Throws<InvalidRequestException>(() => SkillPackage.ValidPath(".."));
        Assert.Throws<InvalidRequestException>(() => SkillPackage.ValidPath("a/../b"));
        Assert.Throws<InvalidRequestException>(() => SkillPackage.ValidPath("/etc/passwd"));
        Assert.Throws<InvalidRequestException>(() => SkillPackage.ValidPath("C:evil"));
        Assert.Throws<InvalidRequestException>(() => SkillPackage.ValidPath("a\\..\b"));
        Assert.Equal("a/b", SkillPackage.ValidPath("a\\b"));
    }

    [Fact]
    public void LinkIsRefused()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            var entry = archive.CreateEntry("my-skill/link.md");
            // Unix mode 0o120777 (a link) in the high 16 bits.
            entry.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var entryStream = entry.Open();
            entryStream.Write(Text("target"), 0, 6);
        }

        Assert.Throws<InvalidRequestException>(() => SkillPackage.ReadZip(new MemoryStream(stream.ToArray())));
    }

    [Fact]
    public void NotAZip()
    {
        var error = Assert.Throws<InvalidRequestException>(() => SkillPackage.ReadZip(new MemoryStream(new byte[] { 1, 2, 3, 4 })));
        Assert.Equal("This file is not a zip file.", error.Message);
    }

    [Fact]
    public void OversizedEntryIsRefused()
    {
        var zip = Zip(
            ("my-skill/SKILL.md", Text("---\nname: big\n---\n\nSteps.")),
            ("my-skill/big.bin", new byte[SkillPackage.MaxFileBytes + 1]));
        var error = Assert.Throws<InvalidRequestException>(() => SkillPackage.ReadZip(new MemoryStream(zip)));
        Assert.Contains(SkillPackage.MaxFileBytes.ToString(), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoSkillMd()
    {
        var zip = Zip(("readme.md", Text("hello")), ("docs/guide.md", Text("g")));
        var error = Assert.Throws<InvalidRequestException>(() => SkillPackage.ReadZip(new MemoryStream(zip)));
        Assert.Equal("There is no SKILL.md file. A skill is a folder with a SKILL.md file in it.", error.Message);
    }
}
