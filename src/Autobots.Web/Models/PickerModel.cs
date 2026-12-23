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

/// <summary>The provider and model pickers of one model choice, as the roles page and the bot form show them.</summary>
/// <param name="Id">An id prefix for the two pickers. The model picker gets this prefix with -model.</param>
/// <param name="ConnectionName">The form field that carries the chosen connection id.</param>
/// <param name="ModelName">The form field that carries the chosen model id.</param>
/// <param name="ConnectionId">The chosen connection. Null hides the model picker until a connection is chosen.</param>
/// <param name="ModelId">The chosen model, or null.</param>
/// <param name="Providers">The options of the provider picker.</param>
/// <param name="ProviderPlaceholder">The text of the provider picker while no option matches.</param>
/// <param name="Defaults">The default model of each connection, keyed by the connection id.</param>
public sealed record ModelChoiceModel(
    string Id, string ConnectionName, string ModelName, Guid? ConnectionId, string? ModelId,
    IReadOnlyList<PickerOption> Providers, string ProviderPlaceholder, IReadOnlyDictionary<string, string> Defaults);
