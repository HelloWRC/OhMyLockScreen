using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Controls.Editing;

public sealed class PropertySection : ContentControl
{
    private readonly HashSet<PropertyEditorRow> _rows = [];

    public PropertySection()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        IsTabStop = false;
        SizeChanged += (_, _) => Align();
    }

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(object), typeof(PropertySection), new PropertyMetadata(null, OnChanged));

    public object? Source
    {
        get => (object?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        foreach (var row in ((PropertySection)sender)._rows.ToArray())
        {
            row.Refresh();
        }
    }

    internal void Attach(PropertyEditorRow row) => _rows.Add(row);

    internal void Detach(PropertyEditorRow row)
    {
        _rows.Remove(row);
        Align();
    }

    internal void Align()
    {
        if (ActualWidth <= 0) return;
        var max = _rows.Where(row => row.Visibility == Visibility.Visible)
            .Select(row => row.LabelWidth).DefaultIfEmpty().Max();
        var width = Math.Min(max, Math.Floor(ActualWidth * 0.42));
        foreach (var row in _rows)
        {
            row.SetLabelWidth(width);
        }
    }
}
