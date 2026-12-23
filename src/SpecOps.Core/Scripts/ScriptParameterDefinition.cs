namespace SpecOps.Core.Scripts;

public enum ParameterType
{
    Text,
    TextArea,
    Number,
    Range,
    Date,
    Time,
    DateTime,
    Email,
    Password,
    Select,
    Checkbox,

    /// <summary>A stored credential from the vault, passed to the script as a PSCredential. Options are the allowed credential ids.</summary>
    Credential,
}

public sealed class ScriptParameterDefinition
{
    /// <summary>Parameter name exactly as declared in the script's param() block.</summary>
    public string Name { get; set; } = "";

    /// <summary>Friendly label; defaults to <see cref="Name"/>.</summary>
    public string? Label { get; set; }

    public ParameterType Type { get; set; } = ParameterType.Text;

    public string? Description { get; set; }

    public string? Placeholder { get; set; }

    public bool Required { get; set; }

    /// <summary>Initial value shown in the form. For a Select with <see cref="Multiple"/>, one value per line.</summary>
    public string? Default { get; set; }

    /// <summary>Minimum for Number/Range; for a Select with <see cref="Multiple"/>, the fewest choices to pick.</summary>
    public double? Min { get; set; }

    /// <summary>Maximum for Number/Range; for a Select with <see cref="Multiple"/>, the most choices to pick.</summary>
    public double? Max { get; set; }

    /// <summary>Step for Number/Range.</summary>
    public double? Step { get; set; }

    /// <summary>Regex the whole value must match (text-like types).</summary>
    public string? Pattern { get; set; }

    /// <summary>Choices for Select; for Credential, the ids of the vault credentials users may pick.</summary>
    public IList<SelectOption> Options { get; init; } = [];

    /// <summary>
    /// For Select: a script (path relative to <c>ScriptsRoot</c>) whose output lists the choices when the form opens,
    /// instead of <see cref="Options"/>. Each output line is a choice (<c>value</c>, or <c>value&lt;TAB&gt;label</c>);
    /// objects with a Value property (and optionally Label) work too.
    /// </summary>
    public string? ChoicesFrom { get; set; }

    /// <summary>
    /// For Select: pick any number of the choices. PowerShell gets them as a string array, Python as a list, and Bash
    /// one per line.
    /// </summary>
    public bool Multiple { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsMultiSelect => Type == ParameterType.Select && Multiple;

    /// <summary>Splits a multi-select form value (one choice per line) into its choices.</summary>
    public static IReadOnlyList<string> SplitValues(string? value) =>
        string.IsNullOrEmpty(value)
            ? []
            : value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Joins choices into a multi-select form value.</summary>
    public static string? JoinValues(IEnumerable<string> values) =>
        string.Join('\n', values) is { Length: > 0 } joined ? joined : null;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasDynamicChoices => Type == ParameterType.Select && !string.IsNullOrWhiteSpace(ChoicesFrom);

    /// <summary>What the form starts with: the default, or for some types the obvious value.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? InitialValue =>
        Default
        ?? Type switch
        {
            ParameterType.Range => (Min ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ParameterType.Credential when Options.Count == 1 => Options[0].Value,
            _ => null,
        };

    /// <summary>Suggested values for free-text inputs (shown as an autocomplete list).</summary>
    public IList<string> Suggestions { get; init; } = [];

    /// <summary>Never log or store the value. Always true for Password.</summary>
    public bool Sensitive { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Name : Label;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSensitive => Sensitive || Type == ParameterType.Password;
}

public sealed class SelectOption
{
    public string Value { get; set; } = "";

    public string? Label { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Value : Label;
}
