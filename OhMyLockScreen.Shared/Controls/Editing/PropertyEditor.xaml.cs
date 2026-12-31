using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Properties;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Controls.Editing;

public sealed class EditorGroup(object source, string title, string[] fields) : ObservableObject
{
    public object? Source
    {
        get;
        internal set => SetProperty(ref field, value);
    } = source;

    public string Title { get; } = title;
    public string[] Fields { get; } = fields;
    public Visibility HeaderVisibility => Title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

public sealed partial class PropertyEditor : UserControl
{
    private EditorGroup[] _groups = [];

    public PropertyEditor() => InitializeComponent();

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(object), typeof(PropertyEditor), new PropertyMetadata(null, OnChanged));

    public object? Source
    {
        get => (object?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public static readonly DependencyProperty SectionProperty = DependencyProperty.Register(
        nameof(Section), typeof(string), typeof(PropertyEditor), new PropertyMetadata(null, OnChanged));

    public string? Section
    {
        get => (string?)GetValue(SectionProperty);
        set => SetValue(SectionProperty, value);
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (PropertyEditor)sender;
        if (args.Property == SourceProperty && args.NewValue is IManagedObject next &&
            args.OldValue?.GetType() == next.GetType())
        {
            foreach (var group in editor._groups)
            {
                group.Source = next;
            }
            return;
        }

        // 旧模板可能到下一帧才卸载，先结束绑定，避免异步结果在此期间写回。
        foreach (var group in editor._groups) group.Source = null;
        editor._groups = editor.Source is IManagedObject source
            ? EditorField.Enumerate(source.GetType())
                .GroupBy(field => field.Metadata.Section ?? "")
                .Where(group => editor.Section == null || editor.Section == group.Key)
                .Select(group => new EditorGroup(source, group.Key, group.OrderBy(field => field.Metadata.Order)
                    .Select(field => field.Property.Name).ToArray()))
                .ToArray()
            : [];
        editor.Groups.ItemsSource = editor._groups;
    }
}
