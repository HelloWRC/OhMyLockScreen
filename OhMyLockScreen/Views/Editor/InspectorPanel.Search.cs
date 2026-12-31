using CommunityToolkit.WinUI;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.ViewModels;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Views.Editor;

public sealed partial class InspectorPanel
{
    private readonly PropertySearchIndex _index = IAppHost.GetRequiredService<PropertySearchIndex>();
    private object? _searchOwner;
    private Action? _cancelPending;

    internal bool IsRevealingSearchResult => _cancelPending != null;

    private void OnSearchToggleClick(object sender, RoutedEventArgs args)
    {
        if (SearchToggle.IsChecked == true)
        {
            // 首次展开时，AutoSuggestBox 的输入框要等模板加载后才能接收焦点。
            SearchBox.ApplyTemplate();
            SearchBox.UpdateLayout();
            SearchBox.FindDescendant<TextBox>()?.Focus(FocusState.Programmatic);
        }
        else
        {
            ResetSearch(fade: true);
        }
    }

    private void ResetSearch(bool fade = false)
    {
        _cancelPending?.Invoke();
        if (fade) _host.SearchHighlight.Dismiss();
        else _host?.SearchHighlight.Clear();
        SearchBox.IsSuggestionListOpen = false;
        SearchBox.ItemsSource = null;
        SearchBox.Text = "";
        _searchOwner = null;
    }

    private void RefreshSearch()
    {
        if (_disposed) return;
        if (!ReferenceEquals(_searchOwner, ViewModel.SelectedModel))
        {
            ResetSearch();
            _searchOwner = ViewModel.SelectedModel;
        }
        else if (SearchBox.IsSuggestionListOpen)
        {
            UpdateResults();
        }
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_disposed || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput || !args.CheckCurrent()) return;
        UpdateResults();
    }

    private void UpdateResults()
    {
        try
        {
            _searchOwner = ViewModel.SelectedModel;
            var results = _searchOwner is IFeatureContainer model
                ? _search.Find(model, Sections, SearchBox.Text)
                : [];
            SearchBox.ItemsSource = results;
            SearchBox.IsSuggestionListOpen = results.Length > 0;
        }
        catch (Exception exception)
        {
            ResetSearch();
            _host.ShowError(exception);
        }
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        try
        {
            var result = args.ChosenSuggestion as InspectorSearchResult;
            if (result == null && ViewModel.SelectedModel is IFeatureContainer model)
            {
                // 回车可能早于最后一次 TextChanged，直接按提交的文本匹配，避免使用旧列表。
                result = _search.Find(model, Sections, args.QueryText).FirstOrDefault();
            }
            if (result == null || !IsCurrent(result)) return;

            _cancelPending?.Invoke();
            _host.SearchHighlight.Dismiss();
            sender.IsSuggestionListOpen = false;
            sender.ItemsSource = null;
            sender.Text = "";
            var feature = result.Feature;
            if (result.Available != null)
            {
                feature = _search.AddFeature(result.Model, result.Available);
                if (feature == null || !IsCurrent(result)) return;
            }

            var section = Sections.FirstOrDefault(item => ReferenceEquals(item.Feature, feature));
            if (section == null || result.Available == null && !ReferenceEquals(result.Settings, section.Settings)) return;
            section.IsExpanded = true;
            RevealWhenReady(section, result);
        }
        catch (Exception exception)
        {
            _host.ShowError(exception);
        }
    }

    private bool IsCurrent(InspectorSearchResult result) =>
        !_disposed && IsLoaded && Context.IsActive && ReferenceEquals(result.Model, ViewModel.SelectedModel);

    private void RevealWhenReady(InspectorSection section, InspectorSearchResult result)
    {
        var settings = section.Settings;
        var feature = section.Feature;
        var window = Window.Current.CoreWindow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var started = Environment.TickCount64;
        _cancelPending = Stop;
        window.PointerPressed += OnPressed;
        timer.Tick += OnTick;
        timer.Start();

        void OnPressed(CoreWindow sender, PointerEventArgs args) => Stop();

        void Stop()
        {
            timer.Stop();
            timer.Tick -= OnTick;
            window.PointerPressed -= OnPressed;
            _cancelPending = null;
        }

        bool IsValid() => _cancelPending == Stop && IsCurrent(result) && section.IsExpanded &&
            Sections.Contains(section) && ReferenceEquals(section.Settings, settings) && ReferenceEquals(section.Feature, feature);

        void OnTick(object? sender, object args)
        {
            if (_cancelPending != Stop) return;
            try
            {
                if (!IsValid())
                {
                    Stop();
                    return;
                }

                // 新节、嵌套的自动属性行及展开动画可能分多帧完成。仅等待布局，高亮本身没有超时。
                var elapsed = Environment.TickCount64 - started;
                if (SectionList.ContainerFromItem(section) is not FrameworkElement container ||
                    (section.Editor ?? container) is not { IsLoaded: true, ActualHeight: > 0 } editor ||
                    feature != null && IsExpanding(container))
                {
                    if (elapsed > 1000) Stop();
                    return;
                }

                var target = ResolveTarget(editor, result, settings);
                if (target == null && elapsed < 200) return;
                target ??= editor;
                var bounds = target.TransformToVisual(PropertyScroll)
                    .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
                var offset = PropertyScroll.VerticalOffset + bounds.Top -
                    Math.Max(0, (PropertyScroll.ViewportHeight - bounds.Height) / 2);
                PropertyScroll.ChangeView(null, Math.Clamp(offset, 0, PropertyScroll.ScrollableHeight), null, true);
                if (IsValid() && target.IsLoaded && target.XamlRoot == XamlRoot)
                    _host.SearchHighlight.Show(target, PropertyScroll);
                Stop();
            }
            catch (Exception exception)
            {
                Stop();
                if (IsCurrent(result)) _host.ShowError(exception);
            }
        }
    }

    private static bool IsExpanding(FrameworkElement container)
    {
        var expander = container.FindDescendant<Microsoft.UI.Xaml.Controls.Expander>();
        return expander != null && VisualTreeHelper.GetChildrenCount(expander) > 0 &&
            VisualTreeHelper.GetChild(expander, 0) is FrameworkElement root &&
            VisualStateManager.GetVisualStateGroups(root).Any(group =>
                group.Name == "ExpandStates" && group.CurrentState?.Name == "CollapseUp");
    }

    private FrameworkElement? ResolveTarget(FrameworkElement editor, InspectorSearchResult result, object? settings)
    {
        var entry = result.Entry;
        HashSet<string> visited = [];
        while (entry != null && visited.Add(entry.Key))
        {
            var key = entry.TargetKey ?? entry.Key;
            foreach (var element in editor.FindDescendants().OfType<FrameworkElement>().Prepend(editor))
            {
                if (PropertySearch.GetKey(element) != key && !(element is PropertyEditorRow row &&
                    row.PropertyName == key && ReferenceEquals(row.BoundSource, settings))) continue;
                if (IsVisibleInEditor(element, editor)) return element;
            }

            var prerequisite = _index.GetPrerequisite(entry, settings);
            entry = result.Entries.FirstOrDefault(item => item.Key == prerequisite);
        }
        return null;
    }

    private static bool IsVisibleInEditor(FrameworkElement element, FrameworkElement editor)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
            if (current == editor) return true;
        }
        return false;
    }
}
