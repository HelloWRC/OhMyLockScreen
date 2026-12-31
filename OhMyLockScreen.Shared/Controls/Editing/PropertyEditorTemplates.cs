using System.Numerics;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Core.Properties;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Controls.Editing;

[Windows.UI.Xaml.Data.Bindable]
public record EditorOption(string Label, object Value);

public interface IEditorOptionsProvider
{
    IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property);
}

public interface IEditorFontCatalog
{
    IReadOnlyList<string> FontFamilies { get; }
}

public static class PropertyEditorTemplates
{
    public const string Number = "Number";
    public const string Text = "Text";
    public const string Multiline = "Multiline";
    public const string Toggle = "Toggle";
    public const string ComboBox = "ComboBox";
    public const string Segmented = "Segmented";
    public const string Blob = "Blob";
    public const string ColorPicker = "ColorPicker";
    public const string BrushPicker = "BrushPicker";
    public const string Components = "Components";
    public const string Font = "Font";
    public const string Options = "Options";

    internal static string? DefaultFor(Type type)
    {
        if (type.IsEnum) return ComboBox;
        if (type == typeof(bool)) return Toggle;
        if (type == typeof(string)) return Text;
        if (type == typeof(Color)) return ColorPicker;
        if (type == typeof(Brush)) return BrushPicker;
        if (type == typeof(Thickness) || type == typeof(CornerRadius) ||
            type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4)) return Components;
        return Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal ? Number : null;
    }

    internal static bool Supports(string id, Type type, bool hasOptions) => id switch
    {
        Multiline or Blob or Font => type == typeof(string),
        ComboBox or Segmented => hasOptions || type.IsEnum || type == typeof(bool),
        Options => hasOptions,
        _ => id == DefaultFor(type)
    };

    internal sealed record Registration(string Id, Type ValueType, string ResourceKey, bool IsDefault);

    /// <summary>注册当前视图中解析的 XAML DataTemplate 资源键。已有默认模板时仍可通过标识选择。</summary>
    public static IServiceCollection AddPropertyEditorTemplate<T>(this IServiceCollection services,
        string id, string resourceKey, bool useAsDefault = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceKey);
        var entries = services.Select(item => item.ImplementationInstance).OfType<Registration>().ToArray();
        if (typeof(PropertyEditorTemplates).GetFields().Any(field => Equals(field.GetRawConstantValue(), id))
            || entries.Any(item => item.Id == id))
        {
            throw new ArgumentException($"属性编辑器模板标识已注册：{id}", nameof(id));
        }

        var isDefault = useAsDefault && DefaultFor(typeof(T)) == null
            && !entries.Any(item => item.IsDefault && item.ValueType == typeof(T));
        return services.AddSingleton(new Registration(id, typeof(T), resourceKey, isDefault));
    }
}
