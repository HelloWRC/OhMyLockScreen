namespace OhMyLockScreen.Shared.Attributes.Editing;

[AttributeUsage(AttributeTargets.Property)]
public sealed class EditorPropertyAttribute(string? name = null) : Attribute
{
    public string? Name { get; } = name;
    public string? Description { get; init; }
    public string? Section { get; init; }
    public int Order { get; init; } = int.MaxValue;
    public bool Hidden { get; init; }
    public string? Template { get; init; }
    public string[]? FileTypes { get; init; }
    public Type? OptionsProvider { get; init; }
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class NumberEditorAttribute : Attribute
{
    public double Minimum { get; init; } = double.NaN;
    public double Maximum { get; init; } = double.NaN;
    public double SliderMinimum { get; init; } = double.NaN;
    public double SliderMaximum { get; init; } = double.NaN;
    public double Step { get; init; } = 1;
    public double Sensitivity { get; init; } = double.NaN;
    public int Precision { get; init; } = 3;
    public int DragPrecision { get; init; } = -1;
    public double Multiplier { get; init; } = 1;
    public string? Unit { get; init; }
}

[AttributeUsage(AttributeTargets.Property)]
public abstract class EditorConditionAttribute(string property, object? value) : Attribute
{
    public string Property { get; } = property;
    public object? Value { get; } = value;
    public bool NotEqual { get; init; }
}

public sealed class EditorVisibleWhenAttribute(string property, object? value) : EditorConditionAttribute(property, value);
public sealed class EditorEnabledWhenAttribute(string property, object? value) : EditorConditionAttribute(property, value);
