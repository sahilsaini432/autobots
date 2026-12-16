namespace Autobots.Web.Models;

/// <param name="Group">A heading above the option. Options with the same group sit together in the order given.</param>
public sealed record PickerOption(string Value, string Label, string Hint = "", string Group = "");

/// <param name="Name">The form field that carries the chosen value.</param>
public sealed record PickerModel(string Id, string Name, string Label, string? Value, IReadOnlyList<PickerOption> Options, string Placeholder = "Select");
