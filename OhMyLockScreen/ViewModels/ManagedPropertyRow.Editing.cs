using System.Reflection;
using OhMyLockScreen.Core.Properties;

namespace OhMyLockScreen.ViewModels;

public sealed partial class ManagedPropertyRow
{
    public bool HasTemporaryValue => _property.HasTemporaryValue(_owner);

    internal void RefreshPresence() => OnPropertyChanged(nameof(HasTemporaryValue));

    private Type InputType => Nullable.GetUnderlyingType(_property.ValueType) ?? _property.ValueType;

    public bool CanUseNull => Nullable.GetUnderlyingType(_property.ValueType) != null ||
        (!_property.ValueType.IsValueType &&
         new NullabilityInfoContext().Create(_property.PropertyInfo).WriteState == NullabilityState.Nullable);

    public bool HasChoices => InputType == typeof(bool) || InputType.IsEnum;
    public bool HasTextInput => !HasChoices;
    public bool IsMultiline => InputType == typeof(string);
    public string Placeholder => ManagedPropertyInput.Placeholder(InputType);

    public string[] Choices
    {
        get => field ??= InputType == typeof(bool)
            ? ["true", "false"] : InputType.IsEnum ? Enum.GetNames(InputType) : [];
    }

    public int ChoiceIndex
    {
        get => Array.IndexOf(Choices, TemporaryInput);
        set
        {
            if (value >= 0 && value < Choices.Length) TemporaryInput = Choices[value];
        }
    }

    public bool UseNull
    {
        get;
        set
        {
            if (SetProperty(ref field, value)) TemporaryError = "";
        }
    }

    public string TemporaryInput
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                TemporaryError = "";
                if (HasChoices) OnPropertyChanged(nameof(ChoiceIndex));
            }
        }
    } = "";

    public string TemporaryError
    {
        get;
        private set
        {
            if (SetProperty(ref field, value)) OnPropertyChanged(nameof(HasError));
        }
    } = "";

    public bool HasError => TemporaryError.Length != 0;

    internal void BeginEdit()
    {
        var current = _property.PropertyInfo.GetValue(_owner);
        UseNull = current == null && HasTemporaryValue && CanUseNull;
        TemporaryInput = current == null ? "" : ManagedPropertyInput.Format(current, _property.ValueType);
        TemporaryError = "";
    }

    public void ApplyTemporary()
    {
        if (_owner is not ITemporaryValueTarget target) return;
        try
        {
            var value = UseNull && CanUseNull ? null : ManagedPropertyInput.Parse(TemporaryInput, _property);
            _property.SetTemporaryValue(target, value);
            BeginEdit();
        }
        catch (FormatException exception)
        {
            TemporaryError = exception.Message;
        }
        catch (ArgumentException)
        {
            TemporaryError = $"请输入有效的 {ValueType} 值。";
        }
    }

    public void ClearTemporary()
    {
        if (_owner is not ITemporaryValueTarget target) return;
        _property.ClearTemporaryValue(target);
        BeginEdit();
    }
}
