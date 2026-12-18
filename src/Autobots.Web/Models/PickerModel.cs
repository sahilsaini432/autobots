namespace Autobots.Web.Models;

/// <param name="Group">A heading above the option. Options with the same group sit together in the order given.</param>
/// <param name="Color">A bot color. The option then shows a round mark of that color with the first letter of the label.</param>
public sealed record PickerOption(string Value, string Label, string Hint = "", string Group = "", string Color = "");

/// <param name="Name">The form field that carries the chosen value.</param>
/// <param name="Source">Marks a picker whose options a page script loads when it opens. Empty when the script finds the address itself.</param>
/// <param name="AllowCustom">The search text can be the value, for a name that is not in the list.</param>
/// <param name="Form">The id of the form that the value belongs to, when the picker sits inside another form.</param>
public sealed record PickerModel(
    string Id, string Name, string Label, string? Value, IReadOnlyList<PickerOption> Options, string Placeholder = "Select", string? Source = null, bool AllowCustom = false,
    string? Form = null);
