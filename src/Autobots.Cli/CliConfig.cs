using Autobots.Serialization;

namespace Autobots.Cli;

/// <summary>The server and the API key of the CLI, in <c>~/.autobots/cli.json</c>.</summary>
public sealed record CliConfig(string Server, string ApiKey)
{
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".autobots", "cli.json");

    public static CliConfig? Load(string path) =>
        File.Exists(path) ? Json.Deserialize<CliConfig>(File.ReadAllText(path)) : null;

    public static CliConfig Require(string path) =>
        Load(path) ?? throw new CliException("You are not signed in. Run: autobots login --server <address of the web app>");

    /// <summary>Writes the file so that only the user can read it. Windows keeps the file in the profile of the user.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.WriteAllText(temp, Json.Serialize(this));
        File.Move(temp, path, overwrite: true);
    }

    public static void Delete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
