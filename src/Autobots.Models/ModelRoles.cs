namespace Autobots.Models;

/// <summary>The jobs that a model does. Each role has its own connection and model.</summary>
public static class ModelRoles
{
    public const string Main = "main";
    public const string Approval = "approval";
    public const string ComputerUse = "computer-use";

    public static readonly IReadOnlyList<string> All = [Main, Approval, ComputerUse];
}
