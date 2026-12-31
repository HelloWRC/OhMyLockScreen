using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;

namespace ComponentBackgroundPreview;

public sealed partial class LifecycleSettings : ManagedObject
{
    [ManagedProperty(DefaultValue = "")]
    [EditorProperty("备注", Template = "preview.lifecycle")]
    public partial string Note { get; set; }

    [ManagedProperty]
    public partial double Size { get; set; }

    [ManagedProperty]
    public partial Windows.UI.Color Color { get; set; }
}

public sealed class LifecycleTextEditor : PropertyEditorBase<string>
{
    public List<string> Events { get; } = [];

    protected override void OnPropertyChanged(PropertyEditorContext context)
    {
        Events.Add("bind:" + Value);
        context.CancellationToken.Register(() => Events.Add("cancel"));
    }

    protected override void OnPropertyChanging(PropertyEditorContext context)
    {
        Events.Add("unbind:" + Value);
    }
}

public sealed class LifecycleProbe : UserControl, IPropertyEditor
{
    public PropertyEditorContext? Current { get; private set; }
    public int Changes { get; private set; }

    public void OnPropertyChanging(PropertyEditorContext oldContext)
    {
        Current = null;
        Changes++;
    }

    public void OnPropertyChanged(PropertyEditorContext newContext) => Current = newContext;
}

public sealed partial class App
{
    private async Task VerifyEditorLifecycleAsync(ContentControl host)
    {
        var root = (StackPanel)((DataTemplate)Resources["LifecyclePreview"]).LoadContent();
        var automatic = (PropertyEditor)root.FindName("Automatic");
        var manual = (PropertyEditorRow)root.FindName("Manual");
        var direct = (LifecycleProbe)manual.Editor!;
        var suffix = (LifecycleProbe)manual.Suffix!;
        var first = new LifecycleSettings { Note = "A", Size = 12 };
        var second = new LifecycleSettings { Note = "B", Size = 36 };
        automatic.Source = manual.Source = first;
        host.Content = root;
        await Task.Delay(200);
        var typed = Descendants(automatic).OfType<LifecycleTextEditor>().Single();
        var initial = typed.Context ?? throw new InvalidOperationException("Template did not receive its initial context.");
        Check(ReferenceEquals(initial.Source, first) && initial.Property == LifecycleSettings.NoteProperty &&
            ReferenceEquals(direct.Current?.Source, first) && ReferenceEquals(suffix.Current?.Source, first),
            "Template, explicit editor and suffix receive their first context");
        var initialValue = initial.Value;
        first.SetTemporaryValue(LifecycleSettings.NoteProperty, "temporary");
        var updates = 0;
        typed.PropertyChanged += (_, e) => updates += e.PropertyName == nameof(typed.Value) ? 1 : 0;
        first.BaseValues.Note = "A1";
        Check(typed.Value == "A1" && typed.Events.Count == 1 && updates == 1, "Base changes update without rebinding");
        var button = Descendants(automatic).OfType<Button>().Single(item => item.Flyout != null);
        var popup = (Flyout)button.Flyout;
        var closed = false;
        popup.Closed += (_, _) => closed = true;
        popup.ShowAt(button);
        await Task.Delay(250);
        automatic.Source = manual.Source = second;
        await Task.Delay(200);
        Check(closed, "The color flyout closes on rebinding");
        Check(typed.Events.SequenceEqual(["bind:A", "unbind:A1", "cancel", "bind:B"]) &&
            ReferenceEquals(initialValue, typed.Context?.Value) && ReferenceEquals(direct.Current?.Source, second)
            && direct.Changes == 1 && suffix.Changes == 1, "Old callback precedes cancellation and new callback on reused editors");
        var writes = updates;
        first.BaseValues.Note = "old";
        Check(typed.Value == "B" && updates == writes && !initial.TrySetValue("stale"), "Late work and previous notifications are ignored");
        typed.Value = "updated";
        Check(second.Note == "updated" && first.BaseValues.Note == "old", "Typed setter writes only to the new source");
        automatic.Source = first;
        Check(!initial.TrySetValue("stale") && typed.Value == "old" && typed.Context!.TrySetValue("base") &&
            first.Note == "temporary" && first.BaseValues.Note == "base", "A to B to A retains overrides and invalidates the original context");

        var removed = direct.Current!;
        manual.Editor = null;
        Check(removed.CancellationToken.IsCancellationRequested && direct.Current == null && suffix.Current != null,
            "Replacing the explicit editor detaches its prior binding");
        var last = typed.Context!;
        host.Content = null;
        await Task.Delay(100);
        Check(last.CancellationToken.IsCancellationRequested && typed.Context == null && suffix.Current == null,
            "Unloading ends editor lifetimes");
        host.Content = root;
        await Task.Delay(120);
        Check(ReferenceEquals(typed, Descendants(automatic).OfType<LifecycleTextEditor>().Single()) &&
            typed.Context != null && !typed.Context.CancellationToken.IsCancellationRequested,
            "Reloading attaches a fresh lifetime to the same control");
        var current = typed.Context!;
        automatic.Source = null;
        Check(current.CancellationToken.IsCancellationRequested && typed.Context == null, "Clearing the source releases all editors");

        await VerifyPickerRebindingAsync(host);
    }

    private sealed class PreviewImport : ISceneBlobStorageService
    {
        public int Count { get; private set; }
        public Uri? GetBlobUri(Guid sceneId, string? blobId) => null;
        public Task<string> ImportAsync(Guid sceneId, Stream source, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.FromResult("new-image");
        }
    }

    private async Task VerifyPickerRebindingAsync(ContentControl host)
    {
        var storage = new PreviewImport();
        var generated = (GeneratedFeatureSettingsControl)((DataTemplate)Resources["GeneratedBlobFixture"]).LoadContent();
        var first = new PreviewFileSettings { Image = "same" };
        var second = new PreviewFileSettings { Image = "same" };
        generated.BlobUriConverter = new SceneBlobUriConverter(storage, Guid.NewGuid());
        generated.DataContext = first;
        host.Content = generated;
        await Task.Delay(150);
        var picker = FindDropVisual<BlobPicker>(generated)!;
        var button = FindDropVisual<Button>(picker)!;
        var browse = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        var file = await StorageFile.GetFileFromApplicationUriAsync(
            new Uri("ms-appx:///OhMyLockScreen.Shared/Assets/Media/PreviewCover.png"));
        var pending = new TaskCompletionSource<StorageFile?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.SelectFileAsync = () =>
        {
            started.TrySetResult();
            return pending.Task;
        };
        browse.Invoke();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        generated.DataContext = second;
        await Task.Delay(80);
        Check(ReferenceEquals(FindDropVisual<BlobPicker>(generated), picker) && button.IsEnabled &&
            picker.FileTypes.SequenceEqual([".png"]), "Shared file picker is immediately available on the new source");
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.SelectFileAsync = () => Task.FromResult<StorageFile?>(file);
        picker.BlobPicked += (_, _) => complete.TrySetResult();
        browse.Invoke();
        pending.SetResult(file);
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Check(storage.Count == 1 && first.Image == "same" && second.Image == "new-image",
            "A pending file selection cannot write back after switching between identical blob IDs");
    }
}
