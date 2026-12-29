using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using TreeViewItem = Microsoft.UI.Xaml.Controls.TreeViewItem;

namespace OhMyLockScreen.Controls.Editor;

// WinUI 2 can crash while clearing SelectedNodes. Use the template's selection
// states without setting either TreeView.SelectedItem or TreeViewItem.IsSelected.
public sealed class SceneTreeSelection : VisualStateManager
{
    public static readonly DependencyProperty IsHighlightedProperty = DependencyProperty.RegisterAttached(
        "IsHighlighted", typeof(bool), typeof(SceneTreeSelection),
        new PropertyMetadata(false, OnIsHighlightedChanged));

    public static bool GetIsHighlighted(DependencyObject target) => (bool)target.GetValue(IsHighlightedProperty);

    public static void SetIsHighlighted(DependencyObject target, bool value) => target.SetValue(IsHighlightedProperty, value);

    private static void OnIsHighlightedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var row = (TreeViewItem)sender;
        if ((bool)args.NewValue)
        {
            row.Loaded += OnLoaded;
        }
        else
        {
            row.Loaded -= OnLoaded;
        }

        UpdateHighlight(row);
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => UpdateHighlight((TreeViewItem)sender);

    private static void UpdateHighlight(TreeViewItem row)
    {
        if (VisualTreeHelper.GetChildrenCount(row) == 0
            || VisualTreeHelper.GetChild(row, 0) is not FrameworkElement root)
        {
            return;
        }

        var group = GetVisualStateGroups(root).FirstOrDefault(group => group.Name == "CommonStates");
        if (group == null)
        {
            return;
        }

        SetCustomVisualStateManager(root, GetIsHighlighted(row) ? new SceneTreeSelection() : null);
        var state = group.CurrentState?.Name switch
        {
            "PointerOverSelected" => "PointerOver",
            "PressedSelected" => "Pressed",
            "SelectedDisabled" => "Disabled",
            "Selected" or null => "Normal",
            var name => name
        };
        GoToState(row, state, false);
    }

    protected override bool GoToStateCore(Control control, FrameworkElement templateRoot, string stateName,
        VisualStateGroup group, VisualState state, bool useTransitions)
    {
        var selected = stateName switch
        {
            "Normal" => "Selected",
            "PointerOver" => "PointerOverSelected",
            "Pressed" => "PressedSelected",
            "Disabled" => "SelectedDisabled",
            _ => null
        };
        if (selected != null && group?.States.FirstOrDefault(candidate => candidate.Name == selected) is { } target)
        {
            return base.GoToStateCore(control, templateRoot, selected, group, target, useTransitions);
        }

        return base.GoToStateCore(control, templateRoot, stateName, group, state, useTransitions);
    }
}
