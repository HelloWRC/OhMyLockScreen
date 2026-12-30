using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Registry;
using OhMyLockScreen.ViewModels;

namespace OhMyLockScreen.Services.Editor;

internal sealed class EditorPanelSession : ObservableObject, IEditorContext, IDisposable, IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;
    private readonly EditorPanelRegistry _registry;
    private readonly Dictionary<string, EditorPanelPageBase> _pages = new(StringComparer.Ordinal);
    private SceneEditorViewModel? _editor;
    private bool _observing;

    public EditorPanelSession(IServiceProvider services, SceneEditorViewModel editor)
    {
        Scene = editor.Scene ?? throw new InvalidOperationException("请先打开要编辑的场景。");
        _editor = editor;
        _registry = services.GetRequiredService<EditorPanelRegistry>();
        _scope = services.CreateAsyncScope();
        Resume();
    }

    public SceneSettings Scene { get; }
    public INode? SelectedNode { get; private set; }
    public bool IsActive => _observing && ReferenceEquals(_editor?.Scene, Scene);

    public EditorPanelPageBase? TryGet(string id) => _registry.Find(id) == null ? null : _pages.GetValueOrDefault(id);

    public EditorPanelPageBase GetOrCreate(string id)
    {
        ObjectDisposedException.ThrowIf(_editor == null, this);
        var registration = _registry.Find(id) ?? throw new KeyNotFoundException($"找不到编辑器面板 {id}。");
        if (_pages.TryGetValue(id, out var page))
        {
            return page;
        }

        page = (EditorPanelPageBase)_scope.ServiceProvider.GetRequiredService(registration.PageType);
        page.Context = this;
        _pages.Add(id, page);
        return page;
    }

    public void Pause()
    {
        if (_editor != null) StopObserving(_editor);
    }

    private void StopObserving(SceneEditorViewModel editor)
    {
        if (!_observing) return;

        _observing = false;
        editor.SelectionChanged -= OnSelectionChanged;
        OnPropertyChanged(nameof(IsActive));
    }

    public void Resume()
    {
        if (_observing || _editor == null || !ReferenceEquals(_editor.Scene, Scene)) return;

        _observing = true;
        _editor.SelectionChanged += OnSelectionChanged;
        OnSelectionChanged(_editor, EventArgs.Empty);
        OnPropertyChanged(nameof(IsActive));
    }

    private void OnSelectionChanged(object? sender, EventArgs args)
    {
        if (!IsActive || _editor == null) return;

        var selected = _editor.SelectedModel as INode;
        if (ReferenceEquals(SelectedNode, selected)) return;
        SelectedNode = selected;
        OnPropertyChanged(nameof(SelectedNode));
    }

    public bool Select(INode node)
    {
        if (!IsActive || _editor == null) return false;
        _editor.Select(node);
        return ReferenceEquals(_editor.SelectedModel, node);
    }

    public bool Move(INode node, INode parent, int index) =>
        IsActive && _editor != null
        && _editor.FindItem(node) is { } source
        && _editor.FindItem(parent) is { } destination
        && _editor.MoveItem(source, destination, index);

    public void AddLayer()
    {
        if (IsActive) _editor?.AddLayer();
    }

    public void DeleteSelection()
    {
        if (IsActive) _editor?.DeleteSelection();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (_editor is not { } editor) return;

        // 在通知面板和等待插件清理前使旧上下文失效，防止重入或回写下一场景。
        _editor = null;
        _pages.Clear();
        try
        {
            StopObserving(editor);
        }
        finally
        {
            await _scope.DisposeAsync().ConfigureAwait(false);
        }
    }
}
