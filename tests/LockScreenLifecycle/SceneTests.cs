using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using FluentIcons.Common;
using OhMyLockScreen;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models.UI;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views;
using OhMyLockScreen.Views.Editor;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

internal static class SceneTests
{
    internal static void RunListMotion(Action<string, Action> run) =>
        run("Scene list motion defines Fluent timing/easing curves, caps stagger delays, and orders entering batches", () =>
        {
            Check(SceneListMotion.EntranceOffsetY == 40f, "Entrance vertical offset did not match.");
            Check(SceneListMotion.EntranceTranslationDuration == TimeSpan.FromMilliseconds(333),
                "Entrance translation duration did not match ControlSlowAnimationDuration.");
            Check(SceneListMotion.EntranceOpacityDuration == TimeSpan.FromMilliseconds(167),
                "Entrance opacity duration did not match ControlFastAnimationDuration.");
            Check(SceneListMotion.EntranceControlPoint1 == new System.Numerics.Vector2(0.0f, 0.0f)
                && SceneListMotion.EntranceControlPoint2 == new System.Numerics.Vector2(0.0f, 1.0f),
                "Entrance easing curve did not match Fluent decelerate cubic-bezier(0, 0, 0, 1).");
            Check(SceneListMotion.OffsetTransitionDuration == TimeSpan.FromMilliseconds(333),
                "Offset transition duration did not match.");
            Check(SceneListMotion.OffsetControlPoint1 == new System.Numerics.Vector2(0.55f, 0.55f)
                && SceneListMotion.OffsetControlPoint2 == new System.Numerics.Vector2(0.0f, 1.0f),
                "Offset easing curve did not match Fluent point-to-point cubic-bezier(0.55, 0.55, 0, 1).");
            Check(SceneListMotion.OffsetArmRenderTicks == 2,
                "Offset arm render tick delay did not match.");

            Check(SceneListMotion.GetEntranceDelay(-5) == TimeSpan.Zero,
                "Negative batch rank did not clamp to zero delay.");
            for (var rank = 0; rank <= 8; rank++)
            {
                Check(SceneListMotion.GetEntranceDelay(rank) == TimeSpan.FromMilliseconds(rank * 33),
                    $"Batch rank {rank} did not step by 33ms.");
            }

            Check(SceneListMotion.GetEntranceDelay(9) == TimeSpan.FromMilliseconds(264)
                && SceneListMotion.GetEntranceDelay(100) == TimeSpan.FromMilliseconds(264),
                "Stagger delay did not cap at rank 8 (264ms).");

            var candidates = new (string Name, int Index)[]
            {
                ("fifth", 5),
                ("unrealized-a", -1),
                ("first", 1),
                ("zero", 0),
                ("unrealized-b", -3),
                ("third", 3)
            };
            var ordered = SceneListMotion.OrderEntranceBatch(candidates, item => item.Index);
            Check(ordered.Select(item => item.Name).SequenceEqual(["zero", "first", "third", "fifth"]),
                "OrderEntranceBatch failed to filter negative indices or preserve ascending order.");
        });

    internal static void RunPreviewCardMotion(Action<string, Action> run) =>
        run("Scene preview card motion defines hover curves, spring lift offsets, and metadata visibility flags", () =>
        {
            Check(ScenePreviewCardMotion.HoverEnterDuration == TimeSpan.FromMilliseconds(333)
                && ScenePreviewCardMotion.HoverEnterControlPoint1 == new System.Numerics.Vector2(0.0f, 0.0f)
                && ScenePreviewCardMotion.HoverEnterControlPoint2 == new System.Numerics.Vector2(0.0f, 1.0f),
                "Hover enter duration or cubic-bezier curve did not match Figma spec.");
            Check(ScenePreviewCardMotion.HoverLeaveDuration == TimeSpan.FromMilliseconds(167)
                && ScenePreviewCardMotion.HoverLeaveControlPoint1 == new System.Numerics.Vector2(1.0f, 0.0f)
                && ScenePreviewCardMotion.HoverLeaveControlPoint2 == new System.Numerics.Vector2(1.0f, 1.0f),
                "Hover leave duration or cubic-bezier curve did not match Figma spec.");
            Check(ScenePreviewCardMotion.HoverLiftOffsetY == -2.0f
                && ScenePreviewCardMotion.PressedLiftOffsetY == -0.75f
                && ScenePreviewCardMotion.RestLiftOffsetY == 0.0f
                && ScenePreviewCardMotion.LiftSpringDampingRatio == 0.65f
                && ScenePreviewCardMotion.LiftSpringPeriod == TimeSpan.FromMilliseconds(50),
                "Spring lift parameters did not match.");
            Check(ScenePreviewCardMotion.GetRestMaskOffsetY(200.0f) == 146.0f
                && ScenePreviewCardMotion.HoverMaskOffsetY == -54.0f
                && ScenePreviewCardMotion.GetRestHeaderOffsetY(200.0f) == 172.0f
                && ScenePreviewCardMotion.HoverHeaderOffsetY == 0.0f,
                "Mask or header rest/hover Y offsets did not match 356x200 card geometry.");
            Check(ScenePreviewCardMotion.GetRestMaskOffsetY(180f) == 126f
                && ScenePreviewCardMotion.GetRestHeaderOffsetY(180f) == 152f,
                "Wallpaper preview cards must keep the same mask height and bottom title inset at 180x180.");

            Check(ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: false, isPressed: false, animationsEnabled: true) == 0.0f
                && ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: true, isPressed: false, animationsEnabled: true) == -2.0f
                && ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: true, isPressed: true, animationsEnabled: true) == -0.75f
                && ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: false, isPressed: true, animationsEnabled: true) == 0.0f
                && ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: true, isPressed: false, animationsEnabled: false) == 0.0f
                && ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: true, isPressed: true, animationsEnabled: false) == 0.0f
                && ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: false, isPressed: false, animationsEnabled: false) == 0.0f
                && ScenePreviewCardMotion.GetTargetLiftOffsetY(isExpanded: false, isPressed: true, animationsEnabled: false) == 0.0f,
                "GetTargetLiftOffsetY returned unexpected vertical offset for interaction state.");

            var card = new SceneCardItem(Guid.NewGuid());
            var changed = new List<string>();
            card.PropertyChanged += (_, args) =>
            {
                if (!string.IsNullOrEmpty(args.PropertyName))
                {
                    changed.Add(args.PropertyName);
                }
            };

            Check(!card.HasAuthor && !card.HasLicense && !card.HasMetadata,
                "Empty SceneCardItem unexpectedly reported metadata.");

            card.Author = "   ";
            Check(!card.HasAuthor && !card.HasMetadata,
                "Whitespace-only Author should not enable HasAuthor or HasMetadata.");

            changed.Clear();
            card.Author = "HelloWRC";
            Check(card.HasAuthor && !card.HasLicense && card.HasMetadata
                && changed.Contains(nameof(SceneCardItem.HasAuthor))
                && changed.Contains(nameof(SceneCardItem.HasMetadata)),
                "Setting Author did not update HasAuthor/HasMetadata or raise PropertyChanged.");

            changed.Clear();
            card.License = "GPL-3.0";
            Check(card.HasAuthor && card.HasLicense && card.HasMetadata
                && changed.Contains(nameof(SceneCardItem.HasLicense))
                && changed.Contains(nameof(SceneCardItem.HasMetadata)),
                "Setting License did not update HasLicense/HasMetadata or raise PropertyChanged.");

            card.Author = "";
            Check(!card.HasAuthor && card.HasLicense && card.HasMetadata,
                "Clearing Author while License remains set should keep HasMetadata true.");

            card.License = "";
            Check(!card.HasAuthor && !card.HasLicense && !card.HasMetadata,
                "Clearing both Author and License should reset HasMetadata to false.");
        });

    internal static void RunPreviewCardInteraction(Action<string, Action> run) =>
        run("Scene preview card interaction state handles touch tap-to-expand, second tap activation, mouse handoff, and lifecycle resets", () =>
        {
            var state = new ScenePreviewCardInteractionState();

            // 未展开时触摸 Enter/Press/Release/Exit 不展开、不触发视觉变更。
            Check(!state.OnPointerEntered(isTouch: true) && !state.IsExpanded && !state.IsTouchExpanded,
                "Touch PointerEntered on rest card should not expand.");
            Check(!state.OnPointerPressed(isInsideActionButton: false) && !state.IsExpanded,
                "Pressing unexpanded card should not report visual transition.");
            Check(!state.OnPointerReleasedOrCanceled() && !state.IsExpanded,
                "Releasing unexpanded card should not report visual transition.");
            Check(!state.OnPointerExited(isTouch: true) && !state.IsExpanded,
                "Touch PointerExited on rest card should not report visual transition.");

            // 首次触摸点击返回 ExpandedByTouch 且保持 IsTouchExpanded，随后触摸 Exit 仍保持展开。
            Check(state.OnTapped(isTouch: true, isInsideActionButton: false) == ScenePreviewCardTapOutcome.ExpandedByTouch,
                "First touch tap on rest card should expand instead of activating.");
            Check(state.IsExpanded && state.IsTouchExpanded && !state.IsPressed,
                "First touch tap should set IsTouchExpanded=true and clear IsPressed.");
            Check(!state.OnPointerExited(isTouch: true) && state.IsExpanded && state.IsTouchExpanded,
                "Touch PointerExited after touch expansion should keep card expanded.");

            // 触摸展开态下的按下/松开触发视觉按压反馈，点击操作按钮返回 None，再次触摸点击正文返回 Activate。
            Check(state.OnPointerPressed(isInsideActionButton: false) && state.IsPressed && state.IsExpanded,
                "Pressing touch-expanded card body should trigger visual press transition.");
            Check(!state.OnPointerPressed(isInsideActionButton: true),
                "Pressing inside action button should not change card press visual.");
            Check(state.OnPointerReleasedOrCanceled() && !state.IsPressed && state.IsExpanded,
                "Releasing touch-expanded card should rebound while staying expanded.");
            Check(state.OnTapped(isTouch: true, isInsideActionButton: true) == ScenePreviewCardTapOutcome.None,
                "Tapping inside action button should return None.");
            Check(state.OnTapped(isTouch: true, isInsideActionButton: false) == ScenePreviewCardTapOutcome.Activate
                && state.IsExpanded && state.IsTouchExpanded,
                "Second touch tap on expanded card body should activate while keeping expansion state.");

            // 鼠标进入已触摸展开的卡片无缝接管，鼠标移出后收起。
            Check(!state.OnPointerEntered(isTouch: false)
                && state.IsPointerOver && !state.IsTouchExpanded && state.IsExpanded,
                "Mouse entering a touch-expanded card should hand off without visual transition.");
            Check(!state.OnPointerExited(isTouch: true) && state.IsPointerOver && state.IsExpanded,
                "Touch PointerExited during mouse hover should not clear IsPointerOver.");
            Check(state.OnPointerExited(isTouch: false) && !state.IsExpanded && !state.IsPointerOver,
                "Mouse PointerExited after handoff should collapse card cleanly.");

            // 鼠标点击在未展开和已展开状态下均直接返回 Activate。
            Check(state.OnTapped(isTouch: false, isInsideActionButton: false) == ScenePreviewCardTapOutcome.Activate
                && !state.IsExpanded,
                "Mouse tap on rest card should activate directly without setting touch expansion.");
            Check(state.OnPointerEntered(isTouch: false) && state.IsPointerOver,
                "Mouse PointerEntered on rest card should expand.");
            Check(state.OnTapped(isTouch: false, isInsideActionButton: false) == ScenePreviewCardTapOutcome.Activate,
                "Mouse tap on hovered card should activate directly.");
            Check(state.OnPointerExited(isTouch: false) && !state.IsExpanded,
                "Mouse PointerExited should collapse hovered card.");

            // CollapseTouchExpansion 边界与 Flyout/ItemChanged/Reset 行为。
            Check(!state.CollapseTouchExpansion(),
                "CollapseTouchExpansion when not touch-expanded should return false.");
            Check(state.OnTapped(isTouch: true, isInsideActionButton: false) == ScenePreviewCardTapOutcome.ExpandedByTouch,
                "Touch tap should re-expand card.");
            Check(state.OnPointerPressed(isInsideActionButton: false) && state.IsPressed,
                "Pressing touch-expanded card should set IsPressed.");
            Check(state.CollapseTouchExpansion() && !state.IsExpanded && !state.IsTouchExpanded && !state.IsPressed,
                "CollapseTouchExpansion should clear IsTouchExpanded and IsPressed when not hovered.");

            Check(state.OnTapped(isTouch: true, isInsideActionButton: false) == ScenePreviewCardTapOutcome.ExpandedByTouch,
                "Touch tap should expand card before opening flyout.");
            Check(!state.OnFlyoutOpening() && state.IsFlyoutOpen && state.IsExpanded,
                "Opening flyout on touch-expanded card keeps expanded state without visual jump.");
            Check(state.OnFlyoutClosed() && !state.IsFlyoutOpen && !state.IsTouchExpanded && !state.IsExpanded,
                "Closing flyout should clear both IsFlyoutOpen and IsTouchExpanded.");

            Check(state.OnTapped(isTouch: true, isInsideActionButton: false) == ScenePreviewCardTapOutcome.ExpandedByTouch,
                "Touch tap should expand card before item swap.");
            state.OnItemChanged();
            Check(!state.IsTouchExpanded && !state.IsPressed && !state.IsExpanded,
                "OnItemChanged should clear touch expansion and pressed state.");

            Check(state.OnPointerEntered(isTouch: false) && state.IsPointerOver,
                "Mouse hover before item swap should remain over slot.");
            state.OnItemChanged();
            Check(state.IsPointerOver && !state.IsTouchExpanded && state.IsExpanded,
                "OnItemChanged should preserve IsPointerOver when mouse remains over the card slot.");

            state.Reset();
            Check(!state.IsPointerOver && !state.IsTouchExpanded && !state.IsPressed && !state.IsFlyoutOpen && !state.IsExpanded,
                "Reset should clear all interaction flags.");
        });

    internal static async Task RunManagementAsync(Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("Desktop windows keep a scene in use until the last viewer releases it", () =>
        {
            using var fixture = new Fixture();
            var scenes = fixture.Service;
            var id = scenes.Create("桌面预览").SceneId;
            using (var first = SceneUsage.Acquire(scenes.ScenesPath, id))
            {
                using (var second = SceneUsage.Acquire(scenes.ScenesPath, id))
                {
                    Throws<InvalidOperationException>(() => scenes.Delete(id));
                    scenes.Delete(scenes.Create("另一场景").SceneId);
                }
                Throws<InvalidOperationException>(() => scenes.Delete(id));
                Check(scenes.Load(id).SceneId == id, "A rejected deletion must not remove any assets.");
            }
            using (SceneUsage.Acquire(scenes.ScenesPath, id, deleting: true))
                Throws<IOException>(() => SceneUsage.Acquire(scenes.ScenesPath, id));
            scenes.Delete(id);
            return Task.CompletedTask;
        });

        await RunExistingManagementAsync(runAsync);
    }

    private static Task RunExistingManagementAsync(Func<string, Func<Task>, Task> runAsync) =>
        runAsync("Scene management keeps editing and activation independent, filters metadata, and protects the active scene", async () =>
        {
            var packageFolder = Windows.ApplicationModel.Package.Current.InstalledLocation;
            var previousPackagePath = packageFolder.Path;
            packageFolder.Path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "Package");
            try
            {
                var assets = Directory.CreateDirectory(Path.Combine(packageFolder.Path, "Assets"));
                File.WriteAllText(Path.Combine(assets.FullName, "DefaultScene.json"), "{}");
                using var fixture = new Fixture();
                using var editor = fixture.Editor();
                var manager = fixture.Manager();
                manager.RefreshScenes();
                Check(manager.SceneCountText == "1 个场景", "Initial scene count text did not match.");

                var activeId = fixture.Service.ActiveSceneId;
                var created = manager.CreateScene("新场景");
                Check(manager.SceneCountText == "2 个场景", "Scene count text did not update after creating a scene.");
                editor.Open(created.SceneId);
                var row = manager.FilteredScenes.Single(item => item.Id == created.SceneId);
                var activeRow = manager.FilteredScenes.Single(item => item.Id == activeId);
                Check(activeRow.IsActive && !activeRow.CanDelete && !activeRow.CanSetActive
                    && !row.IsActive && row.CanDelete && row.CanSetActive,
                    "Scene manager cards did not reflect initial active and deletable states.");

                editor.Open(activeId);
                var editing = editor.Scene;
                manager.SetActive(created.SceneId);
                Check(ReferenceEquals(editor.Scene, editing) && row.IsActive && !row.CanDelete && !activeRow.IsActive,
                    "Setting the active scene changed the editing scene or failed to update existing cards.");

                var active = fixture.Service.Load(created.SceneId);
                active.Description = "极简时钟主题";
                active.Author = "Alice";
                active.License = "CC BY 4.0";
                using var stream = new MemoryStream("scene management test"u8.ToArray());
                var blobId = await fixture.Blobs.ImportAsync(active.SceneId, stream);
                active.Background.BlobId = blobId;
                active.PreviewImageBlobId = blobId;
                fixture.Service.QueueSave(active);
                fixture.Service.FlushPending();
                manager.RenameScene(created.SceneId, "已重命名");
                Check(ReferenceEquals(editor.Scene, editing)
                    && ReferenceEquals(manager.FilteredScenes.Single(item => item.IsActive), row)
                    && row.Name == "已重命名" && row.Description == "极简时钟主题"
                    && row.Author == "Alice" && row.License == "CC BY 4.0"
                    && row.PreviewImageUri != null && row.HasPreviewImage
                    && !row.CanDelete,
                    "Activation or rename replaced the editor, lost card identity, or failed to sync metadata.");
                Throws<InvalidOperationException>(() => manager.DeleteScene(active.SceneId));
                Check(Directory.Exists(fixture.Service.GetSceneDirectory(active.SceneId)), "A rejected delete removed the active scene folder.");

                manager.FilterText = "alice";
                Check(manager.FilteredScenes.Count == 1 && ReferenceEquals(manager.FilteredScenes[0], row) && !manager.IsEmpty
                    && manager.SceneCountText == "1 / 2 个场景",
                    "Filtering by author did not match the expected card.");
                manager.FilterText = "cc by";
                Check(manager.FilteredScenes.Count == 1 && ReferenceEquals(manager.FilteredScenes[0], row)
                    && manager.SceneCountText == "1 / 2 个场景",
                    "Filtering by license did not match the expected card.");
                manager.FilterText = "不存在的关键字";
                Check(manager.FilteredScenes.Count == 0 && manager.IsEmpty
                    && manager.SceneCountText == "0 / 2 个场景",
                    "An unmatched filter did not empty FilteredScenes.");
                manager.FilterText = "";
                Check(!manager.IsEmpty && manager.FilteredScenes.Count == 2
                    && manager.SceneCountText == "2 个场景",
                    "Clearing the filter did not restore all scene cards.");

                var copy = manager.DuplicateScene(active.SceneId);
                Check(manager.SceneCountText == "3 个场景", "Scene count text did not update after duplicating a scene.");
                editor.Open(copy.SceneId);
                var sourceBlob = Path.Combine(fixture.Service.GetSceneDirectory(active.SceneId), "Blobs", blobId[..2], blobId);
                var copiedBlob = Path.Combine(fixture.Service.GetSceneDirectory(copy.SceneId), "Blobs", blobId[..2], blobId);
                Check(editor.Scene?.SceneId == copy.SceneId && fixture.Service.ActiveSceneId == active.SceneId
                    && copy.Background.BlobId == blobId && copy.Description == active.Description
                    && copy.Author == active.Author && copy.License == active.License
                    && copy.PreviewImageBlobId == blobId
                    && File.ReadAllBytes(copiedBlob).SequenceEqual(File.ReadAllBytes(sourceBlob)),
                    "Copying failed to open an independent scene with its own metadata and blob or changed the active scene.");
                File.WriteAllText(copiedBlob, "changed copy");
                Check(File.ReadAllText(sourceBlob) == "scene management test", "The copy shared its blob with the source.");

                manager.DeleteScene(copy.SceneId);
                Check(manager.FilteredScenes.All(item => item.Id != copy.SceneId) && manager.FilteredScenes.Count == 2
                    && manager.SceneCountText == "2 个场景",
                    "Deleting the copied scene did not remove its card.");

                fixture.Service.Reload();
                manager.RefreshScenes();
                Check(ReferenceEquals(manager.FilteredScenes.Single(item => item.IsActive), row) && row.Author == "Alice",
                    "Reloading lost saved metadata or replaced the existing card.");
            }
            finally
            {
                packageFolder.Path = previousPackagePath;
            }
        })
        .ContinueWith(async previous =>
        {
            await previous;
            await runAsync("Switching scenes only updates the active cards in a large filtered list", async () =>
            {
                using var fixture = new Fixture();
                var scenes = fixture.Service;
                for (var index = 0; index < 64; index++)
                {
                    scenes.Create($"切换测试 {index:D2}");
                }

                var manager = fixture.Manager();
                manager.RefreshScenes();
                var original = manager.FilteredScenes.Single(card => card.IsActive);
                manager.FilterText = "切换测试";
                var cards = manager.FilteredScenes.ToArray();
                var collectionChanges = 0;
                manager.FilteredScenes.CollectionChanged += (_, _) => collectionChanges++;
                SceneChangedEventArgs? change = null;
                scenes.ActiveSceneChanged += (_, args) => change = args;

                // 已发布的预览应由单卡刷新显示，切换场景不应重新读取其他卡片。
                var pending = scenes.GetPendingPreviews().Single(request => request.SceneId == cards[1].Id);
                Check(await scenes.PublishPreviewAsync(pending, [1, 2], default), "Failed to stage a preview.");
                manager.SetActive(cards[^1].Id);
                Check(change is { IsActivationOnly: true } && !original.IsActive && cards[^1].IsActive,
                    "Activation did not signal a selection-only change or missed the filtered-out selection.");
                Check(!cards[1].HasPreviewImage, "Activation refreshed an unrelated preview.");
                manager.SetActive(cards[0].Id);
                manager.SetActive(cards[0].Id);
                Check(collectionChanges == 0 && manager.FilteredScenes.SequenceEqual(cards)
                    && manager.FilteredScenes.Single(card => card.IsActive) == cards[0],
                    "Repeated activation changed the filtered list or left the wrong card active.");
                manager.RefreshPreview(cards[1].Id);
                Check(cards[1].HasPreviewImage, "The pending preview could not be refreshed independently.");

                scenes.SetActive(original.Id);
                manager.RefreshActiveScene();
                Check(original.IsActive && cards.All(card => !card.IsActive) && collectionChanges == 0,
                    "External activation changed the filtered list or missed the hidden active card.");
                scenes.Reload();
                Check(change is { IsActivationOnly: false }, "Reload must still request a full list refresh.");
            });

            await runAsync("Scene metadata persists to metadata.json, silently migrates legacy scenes, and manager refreshes asynchronously with skeleton states", async () =>
            {
                using var fixture = new Fixture();
                var created = fixture.Service.Create("新建元数据场景");
                var createdDir = fixture.Service.GetSceneDirectory(created.SceneId);
                var createdMetadataPath = Path.Combine(createdDir, SceneService.MetadataFileName);
                Check(File.Exists(createdMetadataPath), "Creating a scene did not write metadata.json.");

                // Legacy scene directory with only scene.json (no metadata.json)
                var legacy = DefaultSceneFactory.Create("旧版场景");
                legacy.Description = "来自旧版本";
                legacy.Author = "LegacyAuthor";
                legacy.License = "MIT";
                var legacyDir = Path.Combine(fixture.Service.ScenesPath, legacy.SceneId.ToString("N"));
                Directory.CreateDirectory(legacyDir);
                ConfigureFileHelper.SaveConfig(Path.Combine(legacyDir, "scene.json"), legacy, true);
                var legacyMetadataPath = Path.Combine(legacyDir, SceneService.MetadataFileName);
                Check(!File.Exists(legacyMetadataPath), "Legacy test setup unexpectedly had metadata.json.");

                // Corrupt scene directory
                var corruptDir = Path.Combine(fixture.Service.ScenesPath, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(corruptDir);
                File.WriteAllText(Path.Combine(corruptDir, "scene.json"), "{bad json");

                fixture.Service.Reload();
                var manager = fixture.Manager();

                var observedEnumerating = false;
                var observedCardLoading = false;
                manager.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(SceneManagerViewModel.IsEnumerating) && manager.IsEnumerating)
                    {
                        observedEnumerating = true;
                        Check(!manager.IsEmpty, "IsEmpty should remain false while enumerating.");
                    }
                };
                manager.FilteredScenes.CollectionChanged += (_, _) =>
                {
                    if (manager.FilteredScenes.Any(card => card.IsLoading))
                    {
                        observedCardLoading = true;
                    }
                };

                var uiThreadId = Environment.CurrentManagedThreadId;
                var dispatchedFromBackground = 0;
                await manager.RefreshScenesAsync(
                    dispatchToUi: action =>
                    {
                        if (Environment.CurrentManagedThreadId != uiThreadId)
                        {
                            Interlocked.Increment(ref dispatchedFromBackground);
                        }

                        action();
                        return Task.CompletedTask;
                    },
                    showEnumerationSkeleton: true);

                Check(dispatchedFromBackground > 0, "RefreshScenesAsync did not execute enumeration/loading off the calling thread.");
                Check(observedEnumerating, "Manager did not enter IsEnumerating skeleton state.");
                Check(observedCardLoading, "Manager did not expose per-card IsLoading skeleton state.");
                Check(!manager.IsEnumerating && manager.FilteredScenes.All(card => !card.IsLoading && card.IsLoaded && card.CanInteract),
                    "Cards did not finish transitioning out of loading state.");
                Check(File.Exists(legacyMetadataPath), "Legacy scene was not silently migrated to metadata.json.");
                var legacyCard = manager.FilteredScenes.Single(card => card.Id == legacy.SceneId);
                Check(legacyCard.Name == "旧版场景" && legacyCard.Description == "来自旧版本"
                    && legacyCard.Author == "LegacyAuthor" && legacyCard.License == "MIT",
                    "Migrated legacy scene card metadata did not match.");
                Check(fixture.Service.LoadErrors.Count == 1, "Corrupt scene folder was not reported in LoadErrors.");

                // Subsequent edit & unchanged save should not falsely schedule preview capture
                var loadedLegacy = fixture.Service.Load(legacy.SceneId);
                fixture.Service.QueueSave(loadedLegacy);
                fixture.Service.FlushPending();
                Check(!fixture.Service.GetPendingPreviews().Any(item => item.SceneId == legacy.SceneId),
                    "Unchanged save after async metadata load falsely scheduled a preview capture.");
            });
        }).Unwrap();

    internal static void RunBackgroundParallax(Action<string, Action> run) =>
        run("Background parallax defaults to 100 percent and saves independently for each scene", () =>
        {
            using var legacy = new MemoryStream("{\"Background\":{\"EnableSound\":true}}"u8.ToArray());
            Check(ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(legacy).Background.ParallaxStrength == 100,
                "A legacy scene did not get default parallax strength.");

            var scenes = new[] { new SceneSettings(), new SceneSettings() };
            foreach (var scene in scenes)
            {
                var directory = Directory.CreateDirectory(Path.Combine(ApplicationData.Current.LocalFolder.Path, "Scenes", scene.SceneId.ToString("N")));
                ConfigureFileHelper.SaveConfig(Path.Combine(directory.FullName, "scene.json"), scene);
            }

            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            var activeId = fixture.Service.ActiveSceneId;
            var editedId = scenes.Single(scene => scene.SceneId != activeId).SceneId;
            editor.Open(editedId);
            var background = editor.Scene!.Background;
            Check(background.ParallaxStrength == 100, "A new scene did not get default parallax strength.");

            foreach (var strength in new[] { 0.0, 200.0 })
            {
                background.ParallaxStrength = strength;
                fixture.Service.FlushPending();
                var path = Path.Combine(fixture.Service.GetSceneDirectory(editedId), "scene.json");
                Check(ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(path).Background.ParallaxStrength == strength,
                    $"The scene editor did not persist {strength}% parallax strength.");
            }

            Check(fixture.Service.Load(activeId).Background.ParallaxStrength == 100,
                "Editing parallax affected another scene.");
        });

    internal static async Task RunAsync(Action<string, Action> run, Func<string, Func<Task>, Task> runAsync)
    {
        run("Scene nodes enumerate direct children in order and preserve their identities after saving", () =>
        {
            using var legacy = new MemoryStream("""{"Layers":[{"Children":[{},{}]}]}"""u8.ToArray());
            var scene = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(legacy);
            INode root = scene;
            var layer = scene.Layers.Single();
            var container = layer.Children[0];
            var sibling = layer.Children[1];
            var leaf = new ComponentSettings();
            container.Settings = new ContainerComponentSettings { Children = [leaf] };

            Check(root.NodeId == scene.SceneId && root.EnumerateChildren().SequenceEqual([layer])
                && ((INode)layer).EnumerateChildren().SequenceEqual([container, sibling])
                && ((INode)container).EnumerateChildren().SequenceEqual([leaf])
                && !((INode)leaf).EnumerateChildren().Any(), "Node traversal did not match the scene hierarchy.");

            Check(root.EnumerateDescendants().SequenceEqual([layer, container, leaf, sibling])
                && !leaf.EnumerateDescendants().Any(), "Descendants did not follow depth-first tree order.");
            Check(ReferenceEquals(root.FindNodeById(root.NodeId), root)
                && ReferenceEquals(root.FindNodeById(leaf.NodeId), leaf)
                && ReferenceEquals(root.FindNodeById(sibling.NodeId), sibling)
                && container.FindNodeById(sibling.NodeId) is null, "Node lookup did not respect the subtree.");

            Guid[] ids = [root.NodeId, layer.NodeId, container.NodeId, sibling.NodeId, leaf.NodeId];
            Check(!ids.Contains(Guid.Empty) && ids.Distinct().Count() == ids.Length, "Missing or duplicate node IDs.");
            INode restored = ConfigureFileHelper.CopyObject(scene);
            var restoredLayer = restored.EnumerateChildren().Single();
            var children = restoredLayer.EnumerateChildren().ToArray();
            Check(ids.SequenceEqual([restored.NodeId, restoredLayer.NodeId, children[0].NodeId,
                children[1].NodeId, children[0].EnumerateChildren().Single().NodeId]), "Node IDs changed on reload.");
        });
        RunBackgroundParallax(run);
        RunCanvasViewport(run);
        await runAsync("Independent scenes receive fresh IDs throughout the tree while snapshots retain them", async () =>
        {
            using var fixture = new Fixture();
            var source = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var sourceIds = GetIds(source).ToArray();
            var usedIds = sourceIds.ToHashSet();

            var layer = source.Layers[0];
            layer.SetTemporaryValue(LayerSettings.SpacingProperty, 64d);
            layer.BaseValues.Spacing = 12;
            fixture.Service.QueueSave(source);

            var fromTemplate = fixture.Service.Create("从模板新建");
            var duplicate = fixture.Service.Duplicate(source.SceneId);
            using var package = new MemoryStream();
            await fixture.Service.ExportAsync(source.SceneId, package);
            package.Position = 0;
            var imported = await fixture.Service.ImportAsync(package);

            Check(layer.Spacing == 64 && duplicate.Layers[0] is { Spacing: 12, HasTemporaryValues: false }
                && imported.Layers[0] is { Spacing: 12, HasTemporaryValues: false },
                "A duplicate or exported package retained the temporary layer spacing.");

            foreach (var copy in new[] { fromTemplate, duplicate, imported })
            {
                var ids = GetIds(copy).ToArray();
                Check(ids.Length == sourceIds.Length && ids.All(id => id != Guid.Empty && usedIds.Add(id)),
                    "An independent scene lost nodes or reused an existing node ID.");
                Check(GetIds(fixture.Service.Load(copy.SceneId)).SequenceEqual(ids),
                    "Reloading a copy did not preserve its assigned IDs.");
            }

            Check(GetIds(fixture.Service.Load(source.SceneId)).SequenceEqual(sourceIds)
                && GetIds(ConfigureFileHelper.CopyObject(source)).SequenceEqual(sourceIds),
                "Copying changed the source or its snapshot IDs.");

            static IEnumerable<Guid> GetIds(INode node) =>
                node.EnumerateDescendants().Select(child => child.NodeId).Prepend(node.NodeId);
        });
        run("New scenes created from template strip template metadata while the initial default scene retains it", () =>
        {
            var packageFolder = Windows.ApplicationModel.Package.Current.InstalledLocation;
            var previousPackagePath = packageFolder.Path;
            packageFolder.Path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "TemplateMetadataPackage");
            try
            {
                var assets = Directory.CreateDirectory(Path.Combine(packageFolder.Path, "Assets"));
                File.WriteAllText(Path.Combine(assets.FullName, "DefaultScene.json"), """
                    {
                      "Name": "默认",
                      "Description": "一切的开始。",
                      "Author": "HelloWRC",
                      "License": "CC0 1.0",
                      "PreviewImageBlobId": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                      "Layers": [
                        {
                          "Name": "Content",
                          "Children": []
                        }
                      ]
                    }
                    """);

                using var fixture = new Fixture();
                var defaultScene = fixture.Service.Load(fixture.Service.ActiveSceneId);
                Check(defaultScene.Name == "默认"
                    && defaultScene.Description == "一切的开始。"
                    && defaultScene.Author == "HelloWRC"
                    && defaultScene.License == "CC0 1.0"
                    && defaultScene.Layers.Count == 1
                    && defaultScene.Layers[0].Name == "Content",
                    "Initial default scene did not preserve template metadata and content.");

                var created = fixture.Service.Create("新建场景");
                var createdInfo = fixture.Service.GetScenes().Single(item => item.Id == created.SceneId);
                var reloaded = fixture.Service.Load(created.SceneId);
                Check(created.Name == "新建场景"
                    && created.Description.Length == 0
                    && created.Author.Length == 0
                    && created.License.Length == 0
                    && created.PreviewImageBlobId is null
                    && created.Layers.Count == 1
                    && created.Layers[0].Name == "Content",
                    "New scene created from template unexpectedly retained template metadata or lost template content.");
                Check(createdInfo.Description.Length == 0
                    && createdInfo.Author.Length == 0
                    && createdInfo.License.Length == 0
                    && createdInfo.PreviewImageBlobId is null
                    && reloaded.Description.Length == 0
                    && reloaded.Author.Length == 0
                    && reloaded.License.Length == 0
                    && reloaded.PreviewImageBlobId is null,
                    "Persisted metadata for a new scene created from template was not cleared.");
            }
            finally
            {
                packageFolder.Path = previousPackagePath;
            }
        });
        await runAsync("Dropped images retain pixel dimensions, persistent brushes and their original parent", async () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var parent = editor.Roots[0].Children[0].Children[0].Model;
            var original = Path.Combine(ApplicationData.Current.LocalFolder.Path, "original.PNG");
            File.WriteAllBytes(original, [1, 2, 3]);
            var sceneId = editor.Scene!.SceneId;
            var blobs = new SceneBlobStorageService(fixture.Service);
            string blobId;
            using (var stream = File.OpenRead(original))
            {
                blobId = await blobs.ImportAsync(sceneId, stream);
            }
            File.Delete(original);
            var first = editor.AddImageComponent("First", blobId, 1920, 1080, parent, 0);
            SceneLayoutEditing.ApplyDropPosition(first!, new Canvas(), new Point(123.6, 45.2));
            var second = editor.AddImageComponent("Second", blobId, 640, 480, parent, 1)!;
            SceneLayoutEditing.ApplyDropPosition(second, new Canvas(), new Point(123.6, 45.2));
            Check(first is { Settings: ContainerComponentSettings { Children.Count: 0 } },
                "The image did not create an empty layout container.");
            var children = ((ContainerComponentSettings)((ComponentSettings)parent).Settings!).Children;
            Check(ReferenceEquals(children[0], first) && ReferenceEquals(children[1], second)
                && ReferenceEquals(editor.SelectedModel, second), "Images were reordered, nested or not selected.");
            var layout = first!.Features.Single(feature => feature.Settings is LayoutFeatureSettings).GetSettings<LayoutFeatureSettings>();
            Check(layout is { Width: 1920, Height: 1080, IsAutoWidth: false, IsAutoHeight: false,
                HorizontalAlignment: HorizontalAlignment.Left, VerticalAlignment: VerticalAlignment.Top }
                && layout.Margin == new Thickness(124, 45, 0, 0)
                && SceneLayoutEditing.GetLayout(second, create: false)!.Margin == layout.Margin,
                "Image dimensions or alignment did not preserve the original pixel size.");
            var brush = (ImageBrush)first.Features.Single(feature => feature.Settings is BackgroundFeatureSettings)
                .GetSettings<BackgroundFeatureSettings>().Background!;
            var blobPath = Path.Combine(fixture.Service.GetSceneDirectory(sceneId), "Blobs", blobId[..2], blobId);
            Check(brush.Stretch == Windows.UI.Xaml.Media.Stretch.Uniform && brush.ImageSource == null
                && SceneImageBrush.GetBlobId(brush) == blobId
                && File.ReadAllBytes(blobPath).SequenceEqual(new byte[] { 1, 2, 3 }),
                "The brush was cropped or still depended on the original file.");
            fixture.Service.FlushPending();
            var restored = (ContainerComponentSettings)fixture.Service.Load(editor.Scene!.SceneId).Layers[0].Children[0].Settings!;
            var restoredImage = restored.Children[0];
            Check(restoredImage.Name == "First"
                && restoredImage.Features.Single(feature => feature.Settings is LayoutFeatureSettings).GetSettings<LayoutFeatureSettings>().Width == 1920
                && SceneLayoutEditing.GetLayout(restoredImage, create: false)!.Margin == layout.Margin
                && SceneImageBrush.GetBlobId((ImageBrush)restoredImage.Features.Single(feature => feature.Settings is BackgroundFeatureSettings)
                    .GetSettings<BackgroundFeatureSettings>().Background!) == blobId,
                "Image layout or persistent brush was lost after reloading the scene.");
        });
        run("Removed image targets reject insertion and empty scenes create a layer only on insertion", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var scene = editor.Scene!;
            var parent = scene.Layers[0];
            scene.Layers.Remove(parent);
            var blobId = new string('a', 64);
            Check(editor.AddImageComponent("Removed", blobId, 10, 20, parent, 0) == null, "A stale parent accepted an image.");
            var image = editor.AddImageComponent("Image", blobId, 10, 20, scene, 0);
            Check(scene.Layers.Count == 1 && ReferenceEquals(scene.Layers[0].Children.Single(), image),
                "An empty scene did not receive an image layer.");
            editor.Open(scene.SceneId);
            Check(editor.AddImageComponent("Stale scene", blobId, 10, 20, scene, 0) == null,
                "An image was inserted into a superseded scene instance.");
        });
        run("Free-layout drops replace alignment and margins without changing size or automatic switches", () =>
        {
            foreach (Panel panel in new Panel[] { new Grid(), new Canvas() })
            {
                var component = new ComponentSettings();
                var layout = SceneLayoutEditing.GetLayout(component, create: true)!;
                layout.Width = 123.45;
                layout.Height = 67.89;
                layout.IsAutoWidth = false;
                layout.IsAutoHeight = true;
                layout.IsAutoAlignment = false;
                layout.HorizontalAlignment = HorizontalAlignment.Stretch;
                layout.VerticalAlignment = VerticalAlignment.Bottom;
                layout.Margin = new Thickness(4, 5, 6, 7);

                SceneLayoutEditing.ApplyDropPosition(component, panel, new Point(234.5, -12.5));

                Check(layout.Margin == new Thickness(235, -13, 0, 0)
                    && layout.HorizontalAlignment == HorizontalAlignment.Left && layout.VerticalAlignment == VerticalAlignment.Top,
                    "The drop retained old margins, clamped its position or failed to align its top-left corner.");
                Check(layout is { Width: 123.45, Height: 67.89, IsAutoWidth: false, IsAutoHeight: true, IsAutoAlignment: false }
                    && component.Features.Count == 1 && ReferenceEquals(layout, SceneLayoutEditing.GetLayout(component, create: false)),
                    "A drop replaced existing settings or changed size and automatic switches.");
            }

            var withoutLayout = new ComponentSettings();
            Check(SceneLayoutEditing.GetLayout(withoutLayout, create: false) == null && withoutLayout.Features.Count == 0,
                "Reading a missing layout created a feature.");
            SceneLayoutEditing.ApplyDropPosition(withoutLayout, new Canvas(), new Point(-0.1, 8.6));
            var created = SceneLayoutEditing.GetLayout(withoutLayout, create: false)!;
            Check(created.Margin == new Thickness(0, 9, 0, 0)
                && BitConverter.DoubleToInt64Bits(created.Margin.Left) == 0
                && created.IsAutoWidth && created.IsAutoHeight && created.IsAutoAlignment,
                "A drop without a layout failed to create positioning settings with automatic sizing.");
        });
        run("Measured Grid drops use movement alignment and convert margins without resizing", () =>
        {
            var panel = new Grid { ActualWidth = 1000, ActualHeight = 800 };
            var component = new ComponentSettings();
            var layout = SceneLayoutEditing.GetLayout(component, create: true)!;
            layout.Width = 123.45;
            layout.Height = 67.89;
            layout.IsAutoWidth = true;
            layout.IsAutoHeight = false;
            (Point Point, HorizontalAlignment Horizontal, VerticalAlignment Vertical, Thickness Margin)[] cases =
            [
                (new Point(24, 32), HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(24, 32, 0, 0)),
                (new Point(400, 340), HorizontalAlignment.Center, VerticalAlignment.Center, new Thickness()),
                (new Point(760, 660), HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, 40, 20))
            ];
            foreach (var test in cases)
            {
                SceneLayoutEditing.ApplyDropPosition(component, panel, test.Point);
                SceneLayoutEditing.AlignDropPosition(component, panel, new Rect(test.Point.X, test.Point.Y, 200, 120));
                Check(layout.HorizontalAlignment == test.Horizontal && layout.VerticalAlignment == test.Vertical
                    && layout.Margin == test.Margin, "Drop alignment or converted margins differ from movement alignment.");
                Check(layout is { Width: 123.45, Height: 67.89, IsAutoWidth: true, IsAutoHeight: false, IsAutoAlignment: true },
                    "Drop alignment changed stored dimensions or automatic switches.");
            }

            layout.IsAutoAlignment = false;
            SceneLayoutEditing.ApplyDropPosition(component, panel, new Point(760, 660));
            SceneLayoutEditing.AlignDropPosition(component, panel, new Rect(760, 660, 200, 120));
            Check(layout.HorizontalAlignment == HorizontalAlignment.Left && layout.VerticalAlignment == VerticalAlignment.Top
                && layout.Margin == new Thickness(760, 660, 0, 0), "Drop alignment ignored the automatic alignment switch.");
            layout.IsAutoAlignment = true;
            SceneLayoutEditing.AlignDropPosition(component, new Canvas(), new Rect(760, 660, 200, 120));
            Check(layout.Margin == new Thickness(760, 660, 0, 0) && layout.HorizontalAlignment == HorizontalAlignment.Left,
                "Canvas acquired Grid alignment behavior.");
        });
        run("Dropped images save converted right and bottom margins with original dimensions", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var parent = editor.Scene!.Layers[0];
            var panel = new Grid { ActualWidth = 1000, ActualHeight = 800 };
            var image = editor.AddImageComponent("Positioned", new string('a', 64),
                200, 120, parent, 0)!;
            SceneLayoutEditing.ApplyDropPosition(image, panel, new Point(760, 660));
            SceneLayoutEditing.AlignDropPosition(image, panel, new Rect(760, 660, 200, 120));
            fixture.Service.FlushPending();
            var restored = fixture.Service.Load(editor.Scene.SceneId).Layers[0].Children[0];
            var layout = SceneLayoutEditing.GetLayout(restored, create: false)!;
            Check(layout is { Width: 200, Height: 120, IsAutoWidth: false, IsAutoHeight: false,
                HorizontalAlignment: HorizontalAlignment.Right, VerticalAlignment: VerticalAlignment.Bottom }
                && layout.Margin == new Thickness(0, 0, 40, 20),
                "An inserted image lost its dimensions or converted margins after saving.");
        });
        run("Grid drops preserve cells and spans while using the cell origin and spacing", () =>
        {
            var panel = new Grid { ActualWidth = 700, ActualHeight = 500, ColumnSpacing = 12, RowSpacing = 8 };
            panel.ColumnDefinitions.AddRange([
                new ColumnDefinition { ActualWidth = 100 },
                new ColumnDefinition { ActualWidth = 200 },
                new ColumnDefinition { ActualWidth = 376 }
            ]);
            panel.RowDefinitions.AddRange([
                new RowDefinition { ActualHeight = 60 },
                new RowDefinition { ActualHeight = 180 },
                new RowDefinition { ActualHeight = 244 }
            ]);
            var grid = new GridLayoutFeatureSettings { Row = 1, Column = 1, RowSpan = 2, ColumnSpan = 2 };
            var component = new ComponentSettings
            {
                Features = [new FeatureInfo { Id = "omls.features.layout.grid", Settings = grid }]
            };
            var area = SceneLayoutEditing.GetLayoutArea(panel, grid.Row, grid.Column, grid.RowSpan, grid.ColumnSpan);
            Check(area == new Rect(112, 68, 588, 432), "The grid cell area ignored definitions, spans or spacing.");
            SceneLayoutEditing.ApplyDropPosition(component, panel, new Point(150.6, 30.4));
            Check(SceneLayoutEditing.GetLayout(component, create: false)!.Margin == new Thickness(39, -38, 0, 0)
                && grid is { Row: 1, Column: 1, RowSpan: 2, ColumnSpan: 2 } && component.Features.Count == 2,
                "The grid drop used panel coordinates as cell margins or changed the assigned cells.");
            SceneLayoutEditing.ApplyDropPosition(component, panel, new Point(650, 440));
            SceneLayoutEditing.AlignDropPosition(component, panel, new Rect(650, 440, 40, 30));
            var aligned = SceneLayoutEditing.GetLayout(component, create: false)!;
            Check(aligned.HorizontalAlignment == HorizontalAlignment.Right && aligned.VerticalAlignment == VerticalAlignment.Bottom
                && aligned.Margin == new Thickness(0, 0, 10, 30)
                && grid is { Row: 1, Column: 1, RowSpan: 2, ColumnSpan: 2 },
                "Grid drop alignment ignored the cell extent or rewrote its row and column span.");
            Check(SceneLayoutEditing.GetLayoutArea(panel, 99, 99, 99, 99) == new Rect(324, 256, 376, 244)
                && SceneLayoutEditing.GetLayoutArea(new Grid { ActualWidth = 700, ActualHeight = 500 }, 99, 99, 2, 2)
                    == new Rect(0, 0, 700, 500), "Grid area fallback no longer matches native default and clamped cells.");
        });
        run("Flow-layout drops leave positioning features untouched", () =>
        {
            foreach (Panel panel in new Panel[] { new StackPanel(), new CommunityToolkit.WinUI.Controls.WrapPanel() })
            {
                var component = new ComponentSettings();
                SceneLayoutEditing.ApplyDropPosition(component, panel, new Point(300, 200));
                Check(component.Features.Count == 0, "A flow-layout drop added a positioning feature.");
                var layout = SceneLayoutEditing.GetLayout(component, create: true)!;
                layout.HorizontalAlignment = HorizontalAlignment.Right;
                layout.VerticalAlignment = VerticalAlignment.Bottom;
                layout.Margin = new Thickness(1, 2, 3, 4);
                SceneLayoutEditing.ApplyDropPosition(component, panel, new Point(400, 250));
                Check(layout.Margin == new Thickness(1, 2, 3, 4)
                    && layout.HorizontalAlignment == HorizontalAlignment.Right && layout.VerticalAlignment == VerticalAlignment.Bottom,
                    "A flow-layout drop overwrote positioning settings.");
            }
        });
        run("Tree-to-canvas placement updates unchanged insertion slots and survives reparenting and reload", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var component = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, layer, 0)!;
            var item = editor.FindItem(component)!;
            editor.Select(layer.Model);
            Check(!editor.MoveItem(item, layer, 0), "An unchanged insertion slot unexpectedly reordered the tree.");
            SceneLayoutEditing.ApplyDropPosition(component, new Grid(), new Point(75.6, 39.4));
            Check(SceneLayoutEditing.GetLayout(component, create: false)!.Margin == new Thickness(76, 39, 0, 0)
                && ReferenceEquals(editor.SelectedModel, layer.Model), "Placement relied on selection or ignored the unchanged insertion slot.");
            editor.AddLayer();
            var target = editor.SelectedItem!;
            Check(editor.MoveItem(item, target, 0), "A valid cross-parent drop was rejected.");
            SceneLayoutEditing.ApplyDropPosition(component, new Canvas(), new Point(101.2, 202.8));
            Check(ReferenceEquals(editor.FindItem(component)!.Parent, target), "Placement changed the target parent.");
            fixture.Service.FlushPending();
            var restored = fixture.Service.Load(editor.Scene!.SceneId).Layers[1].Children.Single();
            Check(SceneLayoutEditing.GetLayout(restored, create: false)!.Margin == new Thickness(101, 203, 0, 0),
                "Reparented drop coordinates were not saved and restored.");
        });
        run("Editor additions preserve declared defaults and use centered layout only as a fallback", () =>
        {
            using var fixture = new Fixture(services =>
            {
                OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions
                    .AddComponent<ComponentDefaultFeaturesTests.DefaultFeaturesComponent>(services);
                OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions
                    .AddComponent<ComponentDefaultFeaturesTests.AppearanceDefaultsComponent>(services);
            });
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            editor.Select(layer.Model);
            editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!);
            var text = (ComponentSettings)editor.SelectedModel!;
            var centered = text.Features.Single(feature => feature.Settings is LayoutFeatureSettings).GetSettings<LayoutFeatureSettings>();
            Check(centered.HorizontalAlignment == HorizontalAlignment.Center
                && centered.VerticalAlignment == VerticalAlignment.Center,
                "An existing component lost the editor's centered layout.");

            var info = fixture.Registry.Find(ComponentDefaultFeaturesTests.DefaultFeaturesComponent.Id)!;
            editor.Select(layer.Model);
            editor.AddComponent(info);
            var clicked = (ComponentSettings)editor.SelectedModel!;
            var nested = editor.AddComponent(info, group, 0)!;
            foreach (var added in new[] { clicked, nested })
            {
                Check(added.Features.Select(feature => feature.Id).SequenceEqual(
                    ["omls.features.appearance.border", "omls.features.layout.layout"]),
                    "An editor addition lost declared order or duplicated the layout.");
                var layout = added.Features[1].GetSettings<LayoutFeatureSettings>();
                Check(layout.HorizontalAlignment == HorizontalAlignment.Right
                    && layout.VerticalAlignment == VerticalAlignment.Bottom
                    && layout.Margin == new Thickness(1, 2, 3, 4),
                    "The editor replaced a component's declared layout values.");
            }

            var appearance = editor.AddComponent(
                fixture.Registry.Find(ComponentDefaultFeaturesTests.AppearanceDefaultsComponent.Id)!, layer, 0)!;
            Check(appearance.Features.Select(feature => feature.Id).SequenceEqual(
                ["omls.features.appearance.foreground", "omls.features.layout.layout"])
                && appearance.Features[1].GetSettings<LayoutFeatureSettings>() is
                { HorizontalAlignment: HorizontalAlignment.Center, VerticalAlignment: VerticalAlignment.Center },
                "The editor lost appearance defaults or failed to supply the centered layout.");
        });
        run("Failed default feature creation does not insert a partial component or change selection", () =>
        {
            using var fixture = new Fixture(services =>
                OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions
                    .AddComponent<ComponentDefaultFeaturesTests.FailingDefaultsComponent>(services));
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            editor.Select(layer.Model);
            var children = editor.Scene!.Layers[0].Children.ToArray();
            var structures = 0;
            editor.StructureChanged += (_, _) => structures++;
            Throws<InvalidOperationException>(() => editor.AddComponent(
                fixture.Registry.Find(ComponentDefaultFeaturesTests.FailingDefaultsComponent.Id)!));
            Check(editor.Scene.Layers[0].Children.SequenceEqual(children)
                && ReferenceEquals(editor.SelectedItem, layer) && structures == 0,
                "A provider failure inserted a partial component or changed the editor state.");
        });
        run("Edited and removed default features persist without being restored by reload or multiple views", () =>
        {
            using var fixture = new Fixture(services =>
                OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions
                    .AddComponent<ComponentDefaultFeaturesTests.DefaultFeaturesComponent>(services));
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var info = fixture.Registry.Find(ComponentDefaultFeaturesTests.DefaultFeaturesComponent.Id)!;
            var added = editor.AddComponent(info, layer, 0)!;
            added.Features[0].GetSettings<BorderFeatureSettings>().BorderThickness = new Thickness(7);
            added.Features.RemoveAt(1);
            fixture.Service.FlushPending();
            var sceneId = editor.Scene!.SceneId;
            editor.Open(sceneId);
            var restored = editor.Scene!.Layers[0].Children[0];
            Check(restored.Features.Count == 1
                && restored.Features[0].GetSettings<BorderFeatureSettings>().BorderThickness == new Thickness(7),
                "Reload lost edited defaults or restored a removed layout.");

            var services = new ServiceCollection();
            services.AddTransient<ComponentDefaultFeaturesTests.DefaultFeaturesComponent>();
            using var provider = services.BuildServiceProvider();
            var factory = new ComponentsService(fixture.Registry, provider, NullLogger<ComponentsService>.Instance);
            var providersCreated = ComponentDefaultFeaturesTests.DefaultFeaturesProvider.Created;
            var first = factory.CreateComponent(restored)!;
            var second = factory.CreateComponent(restored)!;
            Check(!ReferenceEquals(first, second)
                && ComponentDefaultFeaturesTests.DefaultFeaturesProvider.Created == providersCreated
                && restored.Features.Count == 1
                && restored.Features[0].GetSettings<BorderFeatureSettings>().BorderThickness == new Thickness(7),
                "Creating multiple component views regenerated defaults or changed saved features.");

            restored.Features.Clear();
            fixture.Service.FlushPending();
            var empty = fixture.Service.Load(sceneId).Layers[0].Children[0];
            _ = factory.CreateComponent(empty);
            Check(empty.Features.Count == 0
                && ComponentDefaultFeaturesTests.DefaultFeaturesProvider.Created == providersCreated,
                "An intentionally empty feature list was repopulated.");
        });
        run("New scenes use independent directories and default to the system background without video resources", () =>
        {
            using var fixture = new Fixture();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var directory = fixture.Service.GetSceneDirectory(scene.SceneId);
            Check(File.Exists(Path.Combine(directory, "scene.json")), "Missing scene.json in the scene folder.");
            Check(scene.Background.Mode == BackgroundMode.None && scene.Background.BlobId == null && !Directory.Exists(Path.Combine(directory, "Blobs")), "The default scene configured or copied a video background.");
            var another = fixture.Service.Create("新的系统背景场景");
            Check(another.Background.Mode == BackgroundMode.None && another.Background.BlobId == null, "Creating a scene selected a default video.");
            Check(Directory.GetFiles(fixture.Service.ScenesPath, "*.json").Length == 0, "Scene configs escaped their individual folders.");
            Check(fixture.Settings.Settings.LastEditedSceneId == scene.SceneId, "The initial edited scene was not persisted.");
        });
        run("Nested components, features, layout margins and background settings round-trip", () =>
        {
            using var fixture = new Fixture();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var layout = scene.Layers[0].Children[0].Features[0].GetSettings<LayoutFeatureSettings>();
            layout.Margin = new Thickness(11, 22, 33, 44);
            layout.IsAutoWidth = false;
            layout.Width = 250;
            var clock = ((ContainerComponentSettings)scene.Layers[0].Children[0].Settings!).Children[0].GetSettings<ClockComponentSettings>();
            clock.ShowSeconds = true;
            clock.UseCustomTimeZone = true;
            clock.TimeZoneId = "Tokyo Standard Time";
            var date = ((ContainerComponentSettings)scene.Layers[0].Children[0].Settings!).Children[1].GetSettings<DateComponentSettings>();
            date.Format = "yyyy/MM/dd ddd";
            date.UseCustomTimeZone = true;
            date.TimeZoneId = "America/New_York";
            scene.Background.EnableSound = true;
            fixture.Service.QueueSave(scene);
            fixture.Service.FlushPending();
            var loaded = fixture.Service.Load(scene.SceneId);
            var restoredLayout = loaded.Layers[0].Children[0].Features[0].GetSettings<LayoutFeatureSettings>();
            Check(restoredLayout.Margin == layout.Margin && restoredLayout.Width == 250 && !restoredLayout.IsAutoWidth, "Layout changed after reload.");
            var restoredClock = ((ContainerComponentSettings)loaded.Layers[0].Children[0].Settings!).Children[0].GetSettings<ClockComponentSettings>();
            var restoredDate = ((ContainerComponentSettings)loaded.Layers[0].Children[0].Settings!).Children[1];
            var restoredDateSettings = restoredDate.GetSettings<DateComponentSettings>();
            Check(restoredClock.ShowSeconds && restoredClock.UseCustomTimeZone && restoredClock.TimeZoneId == "Tokyo Standard Time" &&
                loaded.Background.EnableSound && restoredDate.Id == DateComponent.Id &&
                restoredDateSettings.Format == "yyyy/MM/dd ddd" &&
                restoredDateSettings.UseCustomTimeZone && restoredDateSettings.TimeZoneId == "America/New_York",
                "Nested component/background settings were lost.");
            Check(File.ReadAllText(Path.Combine(fixture.Service.GetSceneDirectory(scene.SceneId), "scene.json")).Contains('\n'), "Scene JSON is not formatted.");
        });
        run("Background feature brush replacements and null automatically persist through the editor", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var scene = editor.Scene!;
            var background = new BackgroundFeatureSettings();
            scene.Features.Add(new FeatureInfo { Id = "omls.features.appearance.background", Settings = background });
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.2, 0.3),
                EndPoint = new Windows.Foundation.Point(0.8, 0.9),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 12, 34, 56), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 65, 43, 21), Offset = 1 }
                }
            };
            background.Background = gradient;
            fixture.Service.FlushPending();
            var restored = fixture.Service.Load(scene.SceneId).Features.Single().GetSettings<BackgroundFeatureSettings>();
            Check(restored.Background is LinearGradientBrush loaded && loaded.StartPoint == gradient.StartPoint
                && loaded.EndPoint == gradient.EndPoint && loaded.GradientStops.Count == 2
                && loaded.GradientStops[1].Color == gradient.GradientStops[1].Color,
                "Automatic saving lost the background feature or gradient values.");
            background.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(128, 23, 45, 67));
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(scene.SceneId).Features.Single().GetSettings<BackgroundFeatureSettings>().Background
                is SolidColorBrush { Color.A: 128, Color.R: 23 }, "Replacing a gradient did not persist the solid brush.");
            background.Background = null;
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(scene.SceneId).Features.Single().GetSettings<BackgroundFeatureSettings>().Background == null,
                "Clearing a background did not persist null.");
        });
        run("Border feature geometry and brush replacements automatically persist through the editor", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var scene = editor.Scene!;
            var component = scene.Layers[0].Children[0];
            var border = new BorderFeatureSettings();
            component.Features.Add(new FeatureInfo { Id = "omls.features.appearance.border", Settings = border });
            using var values = new BorderSettingsViewModel(border);
            values.Attach();
            border.BorderThickness = new Thickness(1.25, 2.5, 3.75, 4);
            border.CornerRadius = new CornerRadius(5.25, 6.5, 7.75, 8);
            border.Padding = new Thickness(9.25, 10.5, 11.75, 12);
            values.RadiusBottomLeft = 13.5;
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.2, 0.3),
                EndPoint = new Windows.Foundation.Point(0.8, 0.9),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 12, 34, 56), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 65, 43, 21), Offset = 1 }
                }
            };
            border.BorderBrush = gradient;
            fixture.Service.FlushPending();
            BorderFeatureSettings Reload() => fixture.Service.Load(scene.SceneId).Layers[0].Children[0].Features
                .Single(feature => feature.Id == "omls.features.appearance.border").GetSettings<BorderFeatureSettings>();
            var restored = Reload();
            Check(restored.BorderThickness == border.BorderThickness && restored.CornerRadius == new CornerRadius(5.25, 6.5, 7.75, 13.5)
                && restored.Padding == border.Padding, "Automatic saving lost asymmetric border geometry or an individual corner edit.");
            Check(restored.BorderBrush is LinearGradientBrush loaded && loaded.StartPoint == gradient.StartPoint
                && loaded.EndPoint == gradient.EndPoint && loaded.GradientStops.Count == 2
                && loaded.GradientStops[1].Color == gradient.GradientStops[1].Color,
                "Automatic saving lost the border gradient.");
            border.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(128, 23, 45, 67));
            fixture.Service.FlushPending();
            Check(Reload().BorderBrush is SolidColorBrush { Color.A: 128, Color.R: 23 },
                "Replacing the border gradient did not persist the solid brush.");
            border.BorderBrush = null;
            fixture.Service.FlushPending();
            Check(Reload().BorderBrush == null, "Clearing the border brush did not persist null.");
        });
        run("Theme feature changes persist through the scene editor", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var scene = editor.Scene!;
            var settings = new ThemeFeatureSettings();
            scene.Features.Add(new FeatureInfo { Id = "omls.features.appearance.theme", Settings = settings });
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light, ElementTheme.Default })
            {
                settings.RequestedTheme = theme;
                fixture.Service.FlushPending();
                var saved = fixture.Service.Load(scene.SceneId).Features.Single();
                Check(saved.Id == "omls.features.appearance.theme" && saved.GetSettings<ThemeFeatureSettings>().RequestedTheme == theme,
                    $"The editor did not persist the requested {theme} theme.");
            }
        });
        run("Foreground feature brush replacements and null automatically persist through the editor", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var scene = editor.Scene!;
            var foreground = new ForegroundFeatureSettings();
            scene.Features.Add(new FeatureInfo { Id = "omls.features.appearance.foreground", Settings = foreground });
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.2, 0.3),
                EndPoint = new Windows.Foundation.Point(0.8, 0.9),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 12, 34, 56), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 65, 43, 21), Offset = 1 }
                }
            };
            foreground.Foreground = gradient;
            fixture.Service.FlushPending();
            var restored = fixture.Service.Load(scene.SceneId).Features.Single().GetSettings<ForegroundFeatureSettings>();
            Check(restored.Foreground is LinearGradientBrush loaded && loaded.StartPoint == gradient.StartPoint
                && loaded.EndPoint == gradient.EndPoint && loaded.GradientStops.Count == 2
                && loaded.GradientStops[1].Color == gradient.GradientStops[1].Color,
                "Automatic saving lost the foreground feature or gradient values.");
            foreground.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(128, 23, 45, 67));
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(scene.SceneId).Features.Single().GetSettings<ForegroundFeatureSettings>().Foreground
                is SolidColorBrush { Color.A: 128, Color.R: 23 }, "Replacing a foreground gradient did not persist the solid brush.");
            foreground.Foreground = null;
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(scene.SceneId).Features.Single().GetSettings<ForegroundFeatureSettings>().Foreground == null,
                "Clearing a foreground did not persist null.");
        });
        run("Reload discovers scene folders and skips corrupt folders without overwriting them", () =>
        {
            using var fixture = new Fixture();
            var imported = DefaultSceneFactory.Create("新加入的场景");
            var folder = Path.Combine(fixture.Service.ScenesPath, imported.SceneId.ToString("N"));
            Directory.CreateDirectory(folder);
            ConfigureFileHelper.SaveConfig(Path.Combine(folder, "scene.json"), imported, true);
            var invalid = Path.Combine(fixture.Service.ScenesPath, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(invalid);
            File.WriteAllText(Path.Combine(invalid, "scene.json"), "bad json");
            fixture.Service.Reload();
            Check(fixture.Service.GetScenes().Any(scene => scene.Id == imported.SceneId) && fixture.Service.LoadErrors.Count == 1, "Reload did not discover new scene folders or report the corrupt one.");
            Check(File.ReadAllText(Path.Combine(invalid, "scene.json")) == "bad json", "Reload overwrote a corrupt scene.");
        });
        run("SceneService lazily loads the scene list only when scene info is requested", () =>
        {
            var root = Path.Combine(ApplicationData.Current.LocalFolder.Path, "LazySceneList");
            Directory.CreateDirectory(root);
            var active = DefaultSceneFactory.Create("活跃场景");
            var inactive = DefaultSceneFactory.Create("非活跃场景");
            var activeDir = Path.Combine(root, "Scenes", active.SceneId.ToString("N"));
            var inactiveDir = Path.Combine(root, "Scenes", inactive.SceneId.ToString("N"));
            var corruptDir = Path.Combine(root, "Scenes", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(activeDir);
            Directory.CreateDirectory(inactiveDir);
            Directory.CreateDirectory(corruptDir);

            var activePath = Path.Combine(activeDir, "scene.json");
            var inactivePath = Path.Combine(inactiveDir, "scene.json");
            ConfigureFileHelper.SaveConfig(activePath, active, true);
            ConfigureFileHelper.SaveConfig(inactivePath, inactive, true);
            File.WriteAllText(Path.Combine(corruptDir, "scene.json"), "bad json");

            var blobBytes = "active-scene-blob"u8.ToArray();
            var blobId = Convert.ToHexStringLower(SHA256.HashData(blobBytes));
            var blobPath = Path.Combine(activeDir, "Blobs", blobId[..2], blobId);
            Directory.CreateDirectory(Path.GetDirectoryName(blobPath)!);
            File.WriteAllBytes(blobPath, blobBytes);

            var settingsPath = Path.Combine(root, "Settings.json");
            ConfigureFileHelper.SaveConfig(settingsPath, new OhMyLockScreen.Models.Settings
            {
                ActiveSceneId = active.SceneId,
                LastEditedSceneId = active.SceneId
            });

            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, settingsPath);
            settings.LoadSettingsAsync().GetAwaiter().GetResult();
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, root);
            var blobs = new SceneBlobStorageService(scenes);

            using (var exclusiveLock = new FileStream(inactivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                scenes.Initialize();
                scenes.Reload();
                Check(scenes.ActiveSceneId == active.SceneId, "Lazy initialization changed the configured active scene.");
                Check(scenes.Load(scenes.ActiveSceneId).Name == "活跃场景", "Lazy SceneService failed to load the active scene.");
                Check(Directory.Exists(scenes.GetSceneDirectory(active.SceneId)) && blobs.GetBlobUri(active.SceneId, blobId) != null,
                    "Lazy SceneService failed to resolve the active scene directory or blob.");
                Check(!File.Exists(inactivePath + ".bak"), "Lazy SceneService read an inactive scene during lock-screen operations.");
            }

            var list = scenes.GetScenes();
            Check(list.Count == 2 && list.Any(item => item.Id == active.SceneId) && list.Any(item => item.Id == inactive.SceneId),
                "GetScenes did not lazily load all valid scenes.");
            Check(File.Exists(inactivePath + ".bak"), "GetScenes did not read the inactive scene from disk.");
            Check(scenes.LoadErrors.Count == 1, "Lazy scene list scan did not report the corrupt scene folder.");
        });
        run("SceneService preserves pre-scan writes on lazy list load and falls back when active scene file is missing", () =>
        {
            var root = Path.Combine(ApplicationData.Current.LocalFolder.Path, "LazySceneWrites");
            Directory.CreateDirectory(root);
            var active = DefaultSceneFactory.Create("初始活跃场景");
            var existing = DefaultSceneFactory.Create("磁盘已有场景");
            var activeDir = Path.Combine(root, "Scenes", active.SceneId.ToString("N"));
            var existingDir = Path.Combine(root, "Scenes", existing.SceneId.ToString("N"));
            Directory.CreateDirectory(activeDir);
            Directory.CreateDirectory(existingDir);

            var existingPath = Path.Combine(existingDir, "scene.json");
            ConfigureFileHelper.SaveConfig(Path.Combine(activeDir, "scene.json"), active, true);
            ConfigureFileHelper.SaveConfig(existingPath, existing, true);

            var settingsPath = Path.Combine(root, "Settings.json");
            ConfigureFileHelper.SaveConfig(settingsPath, new OhMyLockScreen.Models.Settings
            {
                ActiveSceneId = active.SceneId,
                LastEditedSceneId = active.SceneId
            });

            using (var settings = new SettingsService(NullLogger<SettingsService>.Instance, settingsPath))
            {
                settings.LoadSettingsAsync().GetAwaiter().GetResult();
                using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, root);
                scenes.Initialize();
                Check(!File.Exists(existingPath + ".bak"), "Initialize eagerly scanned another scene.");

                var created = scenes.Create("懒加载前新建");
                Check(!File.Exists(existingPath + ".bak"), "Create eagerly scanned unrelated scenes.");

                var loadedActive = scenes.Load(active.SceneId);
                loadedActive.Name = "未落盘新标题";
                scenes.QueueSave(loadedActive);

                var all = scenes.GetScenes();
                Check(all.Count == 3
                    && all.Single(item => item.Id == active.SceneId).Name == "未落盘新标题"
                    && all.Any(item => item.Id == created.SceneId)
                    && all.Any(item => item.Id == existing.SceneId),
                    "Lazy GetScenes lost pending edits, newly created scenes, or existing disk scenes.");
                scenes.FlushPending();
            }

            ConfigureFileHelper.SaveConfig(settingsPath, new OhMyLockScreen.Models.Settings
            {
                ActiveSceneId = Guid.NewGuid(),
                LastEditedSceneId = Guid.NewGuid()
            });
            using (var missingSettings = new SettingsService(NullLogger<SettingsService>.Instance, settingsPath))
            {
                missingSettings.LoadSettingsAsync().GetAwaiter().GetResult();
                using var scenes = new SceneService(missingSettings, NullLogger<SceneService>.Instance, root);
                scenes.Initialize();
                Check(scenes.ActiveSceneId != Guid.Empty && scenes.Load(scenes.ActiveSceneId).SceneId == scenes.ActiveSceneId,
                    "SceneService failed to fall back to an existing valid scene when the configured active scene file was missing.");
            }
        });
        run("Editing and switching scenes preserve the separately selected lock screen scene", () =>
        {
            using var fixture = new Fixture();
            var active = fixture.Service.ActiveSceneId;
            var other = fixture.Service.Create("另一个场景");
            using var editor = fixture.Editor();
            editor.Open(other.SceneId);
            editor.Scene!.Name = "已重命名";
            fixture.Service.FlushPending();
            Check(fixture.Service.ActiveSceneId == active && fixture.Settings.Settings.LastEditedSceneId == other.SceneId, "Editing changed the active lock screen scene.");
            fixture.Service.SetActive(other.SceneId);
            Check(fixture.Settings.Settings.ActiveSceneId == other.SceneId && fixture.Service.Load(other.SceneId).Name == "已重命名", "Explicit activation did not persist the selection.");
        });
        await runAsync("Duplicating a scene copies blobs and retains independent references", async () =>
        {
            using var fixture = new Fixture();
            var original = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var blobs = new SceneBlobStorageService(fixture.Service);
            using var stream = new MemoryStream("example video"u8.ToArray());
            var blobId = await blobs.ImportAsync(original.SceneId, stream);
            original.Background.Mode = BackgroundMode.Video;
            original.Background.BlobId = blobId;
            original.Name = "原始场景";
            fixture.Service.QueueSave(original);
            var clone = fixture.Service.Duplicate(original.SceneId);
            var originalPath = Path.Combine(fixture.Service.GetSceneDirectory(original.SceneId), "Blobs", blobId[..2], blobId);
            var clonePath = Path.Combine(fixture.Service.GetSceneDirectory(clone.SceneId), "Blobs", blobId[..2], blobId);
            Check(clone.SceneId != original.SceneId && clone.Name == "原始场景 副本" && clone.Background.BlobId == blobId
                && File.ReadAllBytes(clonePath).SequenceEqual(File.ReadAllBytes(originalPath)), "Copy did not use the latest model and copy resources.");
            File.WriteAllText(clonePath, "changed clone resource");
            Check(File.ReadAllText(originalPath) == "example video", "Copies share a resource file.");
            fixture.Service.SetActive(clone.SceneId);
            fixture.Service.Delete(original.SceneId);
            Check(File.Exists(clonePath) && fixture.Service.ActiveSceneId == clone.SceneId, "Deleting the source damaged the copy.");
            Throws<InvalidOperationException>(() => fixture.Service.Delete(clone.SceneId));
        });
        run("The settings graph follows nested collections and detaches replaced and removed models", () =>
        {
            var root = DefaultSceneFactory.Create("测试");
            var notifications = 0;
            using var graph = new ObservableSettingsGraph(root, (_, _, _) => notifications++);
            var container = root.Layers[0].Children[0].GetSettings<ContainerComponentSettings>();
            var oldClock = container.Children[0].GetSettings<ClockComponentSettings>();
            oldClock.FlashSeparator = true;
            Check(notifications == 1, "Deep model edits were not observed once.");
            var replacement = new ClockComponentSettings();
            container.Children[0].Settings = replacement;
            var previous = notifications;
            oldClock.FlashSeparator = false;
            Check(notifications == previous, "Replaced settings remained subscribed.");
            replacement.FlashSeparator = true;
            Check(notifications == previous + 1, "Replacement settings were not subscribed.");
            var removed = container.Children[0];
            container.Children.Remove(removed);
            previous = notifications;
            replacement.ShowSeconds = true;
            Check(notifications == previous, "Removed child settings remained subscribed.");
            graph.Dispose();
            root.Name = "after disposal";
            Check(notifications == previous, "Disposed settings graph still observes edits.");
        });
        run("Feature mutations preserve scene tree nodes expansion and the selected component", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var group = layer.Children[0];
            var clock = group.Children[0];
            group.IsExpanded = false;
            editor.Select(clock.Model);
            var treeChanges = 0;
            var selections = 0;
            var structures = 0;
            var inspectorChanges = 0;
            editor.Roots.CollectionChanged += (_, _) => treeChanges++;
            root.Children.CollectionChanged += (_, _) => treeChanges++;
            layer.Children.CollectionChanged += (_, _) => treeChanges++;
            group.Children.CollectionChanged += (_, _) => treeChanges++;
            editor.SelectionChanged += (_, _) => selections++;
            editor.StructureChanged += (_, _) => structures++;
            editor.InspectorChanged += (_, _) => inspectorChanges++;
            var component = (ComponentSettings)clock.Model;
            var feature = new OhMyLockScreen.Shared.Models.FeatureHost.FeatureInfo
            {
                Id = "omls.features.layout.grid",
                Settings = new GridLayoutFeatureSettings()
            };
            component.Features.Add(feature);
            feature.GetSettings<GridLayoutFeatureSettings>().Row = 2;
            feature.Settings = new GridLayoutFeatureSettings
            {
                Row = 3
            };
            feature.Id = "unknown.feature";
            component.Features.Remove(feature);
            Check(treeChanges == 0 && structures == 0 && selections == 0 && inspectorChanges == 4, "Feature changes rebuilt the tree or refreshed the inspector for a scalar value change.");
            Check(ReferenceEquals(editor.Roots[0], root) && ReferenceEquals(root.Children[0], layer) && ReferenceEquals(layer.Children[0], group) && ReferenceEquals(group.Children[0], clock) && ReferenceEquals(editor.SelectedItem, clock) && !group.IsExpanded, "Feature changes replaced nodes, lost selection or reset expansion state.");
        });
        run("Resuming a cached editor restores scene observation without replacing its state", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            editor.ActiveTab = SceneEditorTab.Components;
            var scene = editor.Scene!;
            var group = editor.Roots[0].Children[0].Children[0];
            var clock = group.Children[0];
            group.IsExpanded = false;
            editor.Select(clock.Model);

            editor.Dispose();
            editor.ResumeSceneObservation();
            Check(ReferenceEquals(editor.Scene, scene) && ReferenceEquals(editor.SelectedItem, clock)
                && !group.IsExpanded && editor.ActiveTab == SceneEditorTab.Components,
                "Resuming replaced the scene, selection, expansion state, or active tab.");

            scene.Name = "返回后编辑";
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(scene.SceneId).Name == scene.Name, "Resuming did not reconnect autosave.");
        });
        run("Hierarchy updates only reconcile the affected branch and retain existing node identities", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var group = layer.Children[0];
            var rootChanges = 0;
            var resets = 0;
            editor.Roots.CollectionChanged += (_, _) => rootChanges++;
            layer.Children.CollectionChanged += (_, args) =>
            {
                if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                {
                    resets++;
                }
            };
            editor.Select(layer.Model);
            editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!);
            var added = editor.SelectedItem!;
            editor.MoveSelection(-1);
            Check(ReferenceEquals(layer.Children[0], added) && ReferenceEquals(editor.SelectedItem, added), "Reordering replaced the selected node.");
            editor.DeleteSelection();
            Check(rootChanges == 0 && resets == 0 && ReferenceEquals(editor.Roots[0], root) && ReferenceEquals(root.Children[0], layer) && ReferenceEquals(layer.Children[0], group) && ReferenceEquals(editor.SelectedItem, layer), "A local hierarchy change rebuilt unrelated branches.");
        });
        run("Tree reordering keeps add/remove-only native nodes synchronized through subsequent deletions", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            var added = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, layer, 1)!;
            var nativeNodes = layer.Children.ToList();
            layer.Children.CollectionChanged += (_, args) =>
            {
                // WinUI 2 TreeView handles Add/Remove/Replace/Reset, but ignores Move.
                if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
                {
                    nativeNodes.RemoveAt(args.OldStartingIndex);
                }
                else if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                {
                    nativeNodes.Insert(args.NewStartingIndex, (SceneTreeItem)args.NewItems![0]!);
                }
            };

            editor.MoveSelection(-1);
            Check(nativeNodes.SequenceEqual(layer.Children), "Native nodes retained their old order after moving up.");
            editor.MoveSelection(1);
            Check(nativeNodes.SequenceEqual(layer.Children), "Native nodes retained their old order after moving down.");
            editor.DeleteSelection();
            Check(nativeNodes.SequenceEqual(layer.Children) && nativeNodes.Count == 1
                && ReferenceEquals(nativeNodes[0], group) && editor.FindItem(added) == null
                && ReferenceEquals(editor.SelectedItem, group), "Deleting after reordering removed the wrong native node.");
            editor.DeleteSelection();
            Check(nativeNodes.Count == 0 && editor.FindItem(group.Model) == null
                && ReferenceEquals(editor.SelectedItem, layer), "Deleting the remaining container left stale native descendants.");
        });
        run("Tree rows follow editor selection across reordering, deletion and rebuilding", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var group = editor.Roots[0].Children[0].Children[0];
            var selected = group.Children[1];
            var other = group.Children[0];
            void CheckSelection(SceneTreeItem expected)
            {
                Check(ReferenceEquals(editor.SelectedItem, expected)
                    && editor.GetAllItems().Where(item => item.IsSelected).SequenceEqual([expected]),
                    "The highlighted row does not match the inspector selection.");
            }

            CheckSelection(editor.Roots[0]);
            editor.Select(other.Model);
            CheckSelection(other);
            editor.Select(selected.Model);
            CheckSelection(selected);
            group.Children.CollectionChanged += (_, args) =>
            {
                if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove
                    && args.OldItems!.Contains(selected))
                {
                    editor.Select(other.Model);
                }
            };

            editor.MoveSelection(-1);
            CheckSelection(selected);
            editor.DeleteSelection();
            CheckSelection(group);
            Check(!selected.IsSelected && group.Children.Count == 1 && ReferenceEquals(group.Children[0], other)
                && editor.FindItem(selected.Model) == null,
                "Deletion used the transient selection or left the deleted component in the tree.");
            editor.RebuildTree();
            CheckSelection(editor.FindItem(group.Model)!);
            Check(!group.IsSelected, "Rebuilding left the old row highlighted.");
        });
        run("Tree keyboard reordering commits models, preserves focus and saves the displayed order", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var page = new SceneTreePanel();
            page.LoadTree(editor);
            var group = editor.Roots[0].Children[0].Children[0];
            var item = group.Children[1];
            var children = ((ContainerComponentSettings)((ComponentSettings)group.Model).Settings!).Children;
            editor.Select(group.Model);
            Check(page.PressTreeKey(item, Windows.System.VirtualKey.Up)
                && ReferenceEquals(group.Children[0], item) && ReferenceEquals(children[0], item.Model)
                && ReferenceEquals(editor.SelectedItem, item)
                && ((Windows.UI.Xaml.Controls.Control)page.SceneTree.ContainerFromItem(item)).HasKeyboardFocus,
                "Keyboard reordering bypassed the model, used selection instead of focus or lost keyboard focus.");
            Check(page.PressTreeKey(item, Windows.System.VirtualKey.Down)
                && ReferenceEquals(group.Children[1], item) && ReferenceEquals(children[1], item.Model),
                "The down shortcut did not commit the displayed order.");
            Check(page.PressTreeKey(item, Windows.System.VirtualKey.Left)
                && ReferenceEquals(group.Children[0], item), "The left shortcut did not move up.");
            Check(page.PressTreeKey(item, Windows.System.VirtualKey.Right)
                && ReferenceEquals(group.Children[1], item), "The right shortcut did not move down.");
            Check(page.PressTreeKey(item, Windows.System.VirtualKey.Down)
                && ReferenceEquals(group.Children[1], item), "A boundary shortcut reached native reordering.");
            Check(!page.PressTreeKey(item, Windows.System.VirtualKey.Up, alt: false)
                && !page.PressTreeKey(item, Windows.System.VirtualKey.Up, shift: false)
                && !page.PressTreeKey(item, Windows.System.VirtualKey.Up, control: true)
                && ReferenceEquals(group.Children[1], item), "Ordinary navigation was intercepted as reordering.");
            page.PressTreeKey(item, Windows.System.VirtualKey.Up);
            fixture.Service.FlushPending();
            var saved = fixture.Service.Load(editor.Scene!.SceneId).Layers[0].Children[0].GetSettings<ContainerComponentSettings>();
            Check(saved.Children[0].Id == ((ComponentSettings)item.Model).Id, "Keyboard order was not saved.");
            editor.DeleteSelection();
            Check(editor.FindItem(item.Model) == null && group.Children.Count == 1 && children.Count == 1,
                "Deletion after keyboard reordering left a stale node or removed the wrong model.");
        });
        run("Delayed tree actions reject superseded scenes", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var page = new SceneTreePanel();
            page.LoadTree(editor);
            var calls = 0;
            page.QueueTreeAction(() => calls++);
            editor.Open(fixture.Service.ActiveSceneId);
            Window.Current.CoreWindow.Dispatcher.Drain();
            Check(calls == 0, "An action crossed a scene reload.");
            page.QueueTreeAction(() => calls++);
            Window.Current.CoreWindow.Dispatcher.Drain();
            Check(calls == 1, "A valid deferred tree action was discarded.");
        });
        run("Removed tree targets and sources are rejected before any component leaves its scene", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var source = layer.Children[0];
            var targetModel = editor.AddComponent(fixture.Registry.Find(ContainerComponent.Id)!, layer, 1)!;
            var target = editor.SelectedItem!;
            var page = new SceneTreePanel();
            page.LoadTree(editor);
            var moveAccepted = true;
            ComponentSettings? added = targetModel;
            page.QueueTreeAction(() =>
            {
                moveAccepted = editor.MoveItem(source, target, 0);
                added = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, target, 0);
            });
            editor.DeleteSelection();
            editor.Select(source.Model);
            Window.Current.CoreWindow.Dispatcher.Drain();
            Check(!moveAccepted && added == null
                && ReferenceEquals(editor.FindItem(source.Model), source)
                && targetModel.GetSettings<ContainerComponentSettings>().Children.Count == 0
                && ReferenceEquals(editor.SelectedItem, source), "A removed destination accepted or swallowed a component.");
            var child = source.Children[0];
            editor.DeleteSelection();
            Check(!editor.MoveItem(child, layer, 0) && layer.Children.Count == 0,
                "A child of a removed source container was resurrected.");
            editor.Select(layer.Model);
            editor.DeleteSelection();
            Check(editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, layer, 0) == null,
                "A removed layer accepted a component.");
            editor.Open(fixture.Service.ActiveSceneId);
            Check(!editor.MoveItem(source, editor.Roots[0], 0)
                && editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, target, 0) == null,
                "Models from a previous scene instance were accepted.");
        });
        run("Tree editing validates the model hierarchy while native drag nodes and rebuilt wrappers change", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            var source = group.Children[0];
            editor.AddLayer();
            var target = editor.SelectedItem!;
            // Native drag moves the UI nodes before DragItemsCompleted commits the models.
            group.Children.Remove(source);
            target.Children.Add(source);
            Check(editor.MoveItem(source, target, 0), "Optimistically moved native nodes invalidated a live model move.");
            editor.RebuildTree();
            Check(ReferenceEquals(editor.FindItem(source.Model)!.Parent!.Model, target.Model),
                "Rebuilding did not reflect the committed parent.");
            Check(editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, layer, 0) != null,
                "A rebuilt wrapper invalidated a still-live parent model.");
            var current = editor.FindItem(source.Model)!;
            var oldParent = current.Parent!;
            editor.Open(fixture.Service.ActiveSceneId);
            Check(!editor.MoveItem(current, editor.Roots[0].Children[0], 0)
                && editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, oldParent, 0) == null
                && editor.FindItem(current.Model) == null,
                "A live source or parent from the previous scene instance was accepted after reloading.");
        });
        run("Cross-parent moves preserve mixed subtree expansion and descendant selection through rebuilds", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            var nestedModel = editor.AddComponent(fixture.Registry.Find(ContainerComponent.Id)!, group, 2)!;
            var nested = editor.FindItem(nestedModel)!;
            var child = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, nested, 0)!;
            group.IsExpanded = false;
            group.Children[0].IsExpanded = false;
            group.Children[1].IsExpanded = true;
            nested.IsExpanded = false;
            editor.AddLayer();
            var target = editor.SelectedItem!;
            var states = editor.GetAllItems().ToDictionary(item => item.Model, item => item.IsExpanded, ReferenceEqualityComparer.Instance);
            editor.Select(child);
            Check(editor.MoveItem(group, target, 0) && ReferenceEquals(editor.SelectedModel, child),
                "Moving a subtree lost the selected descendant.");
            foreach (var state in states)
            {
                Check(editor.FindItem(state.Key)!.IsExpanded == state.Value, "Moving reset a subtree expansion state.");
            }

            editor.RebuildTree();
            Check(ReferenceEquals(editor.SelectedModel, child), "Rebuilding lost the moved descendant selection.");
            foreach (var state in states)
            {
                Check(editor.FindItem(state.Key)!.IsExpanded == state.Value, "Rebuilding lost a preserved expansion state.");
            }
        });
        run("Tree dragging reorders in place and moves components across layers without replacing their settings", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var group = layer.Children[0];
            var clock = group.Children[0];
            editor.Select(clock.Model);
            Check(editor.MoveItem(clock, group, 1), "Same-parent dragging did not reorder the component.");
            Check(ReferenceEquals(group.Children[1], clock) && ReferenceEquals(editor.SelectedItem, clock)
                && ReferenceEquals(editor.FindItem(clock.Model), clock), "Same-parent dragging replaced the tree node or lost selection.");
            Check(editor.MoveItem(clock, group, 0) && ReferenceEquals(editor.FindItem(clock.Model), clock),
                "A second same-parent drag replaced the node or rejected the move.");

            var component = (ComponentSettings)clock.Model;
            var settings = component.Settings;
            editor.AddLayer();
            var targetLayer = editor.SelectedItem!;
            editor.Select(component);
            Check(editor.MoveItem(clock, targetLayer, 0), "Cross-layer dragging did not move the component.");
            var moved = editor.FindItem(component);
            Check(ReferenceEquals(targetLayer.Children[0].Model, component)
                && ReferenceEquals(moved, editor.SelectedItem)
                && ReferenceEquals(component.Settings, settings), "Cross-layer dragging replaced the component, its settings or selection.");
            editor.Select(targetLayer.Model);
            Check(editor.MoveItem(targetLayer, root, 0)
                && ReferenceEquals(editor.Scene!.Layers[0], targetLayer.Model)
                && ReferenceEquals(root.Children[0], targetLayer), "Dragging a layer did not reorder it within the scene.");

            fixture.Service.FlushPending();
            var saved = fixture.Service.Load(editor.Scene!.SceneId);
            Check(saved.Layers[0].Children[0].Id == component.Id, "The moved component was not persisted in its new layer.");
        });
        run("Tree container edges reorder siblings while the center accepts children", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            var component = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, layer, layer.Children.Count)!;
            var source = editor.FindItem(component)!;
            var page = new SceneTreePanel();
            page.LoadTree(editor);

            var before = page.ResolveTreeDrop(source, group, 0.1);
            Check(before is { } first && ReferenceEquals(first.Parent, layer) && first.Index == 0,
                "The top edge of a container was resolved as a child drop.");
            var inside = page.ResolveTreeDrop(source, group, 0.5);
            Check(inside is { } middle && ReferenceEquals(middle.Parent, group) && middle.Index == group.Children.Count,
                "The middle of a container did not accept a child drop.");

            Check(editor.MoveItem(source, before!.Value.Parent, before.Value.Index), "The sibling drop was rejected.");
            source = editor.FindItem(component)!;
            var after = page.ResolveTreeDrop(source, group, 0.9);
            Check(after is { } last && ReferenceEquals(last.Parent, layer) && last.Index == 1,
                "The bottom edge of a container was resolved as a child drop or used the wrong adjusted index.");
            var child = group.Children[0];
            var outOfContainer = page.ResolveTreeDrop(child, group, 0.1);
            Check(outOfContainer is { } outside && ReferenceEquals(outside.Parent, layer) && outside.Index == 1,
                "Dropping a child above its container did not move it to the container's sibling level.");
            Check(page.ResolveTreeDrop(source, group, 0.1) == null,
                "An unchanged sibling insertion slot unexpectedly became a child drop.");
        });
        run("Tree leaf halves reorder siblings and preserve container foreground", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            var groupModel = (ComponentSettings)group.Model;
            var children = ((IComponentContainerSettings)groupModel.Settings!).Children;
            var source = group.Children[0];
            var leaf = group.Children[1];
            var foregroundColor = Windows.UI.Color.FromArgb(255, 20, 40, 60);
            var foreground = new SolidColorBrush(foregroundColor);
            groupModel.Features.Add(new FeatureInfo
            {
                Id = "omls.features.appearance.foreground",
                Settings = new ForegroundFeatureSettings { Foreground = foreground }
            });
            var page = new SceneTreePanel();
            page.LoadTree(editor);

            Check(page.ResolveTreeDrop(source, leaf, 0.4) == null, "The leaf's upper half changed an unchanged sibling slot.");
            Check(page.ResolveTreeDrop(group, leaf, 0.1) == null, "A container could be moved into its own subtree.");

            var after = page.ResolveTreeDrop(source, leaf, 0.6);
            Check(after is { } destination && ReferenceEquals(destination.Parent, group)
                && editor.MoveItem(source, destination.Parent, destination.Index),
                "The leaf's lower half did not move its sibling.");
            Check(ReferenceEquals(children[1], source.Model) && ReferenceEquals(group.Children[1], source),
                "The drop did not update both the model and the tree.");
            Check(ReferenceEquals(groupModel.Features.Last().GetSettings<ForegroundFeatureSettings>().Foreground, foreground),
                "The reorder replaced the container's foreground brush.");
            Check(page.ResolveTreeDrop(source, leaf, 0.4) is { } before && ReferenceEquals(before.Parent, group)
                && before.Index == 0, "The leaf's upper half did not resolve to a sibling slot.");

            fixture.Service.FlushPending();
            var saved = fixture.Service.Load(editor.Scene!.SceneId).Layers[0].Children[0];
            var savedChildren = ((IComponentContainerSettings)saved.Settings!).Children;
            Check(savedChildren[1].Id == ((ComponentSettings)source.Model).Id
                && saved.Features.Last().GetSettings<ForegroundFeatureSettings>().Foreground is SolidColorBrush brush
                && brush.Color == foregroundColor,
                "The saved scene lost the sibling order or the foreground brush.");
        });
        run("Moving into and within a container keeps the component under that container", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            editor.AddLayer();
            var sourceLayer = editor.SelectedItem!;
            var component = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, sourceLayer, 0)!;
            var item = editor.FindItem(component)!;

            Check(editor.MoveItem(item, group, group.Children.Count), "Dragging into a container was rejected.");
            var moved = editor.FindItem(component)!;
            Check(ReferenceEquals(moved.Parent, group) && ReferenceEquals(group.Children[^1].Model, component), "Dragging into a container did not attach the component to it.");

            Check(editor.MoveItem(moved, group, 0), "Reordering inside a container was rejected.");
            var reordered = editor.FindItem(component)!;
            Check(ReferenceEquals(reordered.Parent, group) && ReferenceEquals(group.Children[0].Model, component), "Reordering inside a container moved the component out.");
        });
        run("Hierarchy editing rejects scene roots, cycles and incompatible parents", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var group = layer.Children[0];
            var child = group.Children[0];
            editor.AddLayer();
            var secondLayer = editor.SelectedItem!;

            Check(!editor.MoveItem(root, secondLayer, 0), "The scene root was movable.");
            Check(!editor.MoveItem(secondLayer, group, 0), "A layer was accepted by a component container.");
            Check(!editor.MoveItem(child, root, 0), "A component was accepted directly by the scene.");
            Check(!editor.MoveItem(group, child, 0), "A container was allowed to become its descendant's child.");
            Check(ReferenceEquals(editor.Roots[0], root) && ReferenceEquals(root.Children[0], layer) && ReferenceEquals(group.Children[0], child), "Rejected moves changed the hierarchy.");
        });
        run("Canvas drag scope follows the moving component and falls back to the selected layer", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var firstLayer = root.Children[0];
            var nested = firstLayer.Children[0].Children[0];
            editor.AddLayer();
            var secondLayer = editor.SelectedItem!;
            var secondComponent = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, secondLayer, 0)!;

            Check(ReferenceEquals(editor.GetCanvasLayer(nested.Model), firstLayer), "Canvas scope did not follow the moving nested component.");
            Check(ReferenceEquals(editor.GetCanvasLayer(secondComponent), secondLayer), "Canvas scope did not follow the moving component's layer.");
            Check(ReferenceEquals(editor.GetCanvasLayer(new object()), secondLayer), "Canvas scope did not fall back to the selected layer.");
            Check(SceneEditorViewModel.IsInCanvasLayer(nested, firstLayer) && !SceneEditorViewModel.IsInCanvasLayer(nested, secondLayer), "Canvas scope included a component from another layer.");
            editor.Select(root.Model);
            Check(ReferenceEquals(editor.GetCanvasLayer(null), firstLayer), "Canvas scope did not fall back to the first layer for a scene selection.");
        });
        run("Deleting selects the previous sibling and falls back to the parent for the first item", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var group = editor.Roots[0].Children[0].Children[0];
            var first = group.Children[0];
            var second = group.Children[1];

            editor.Select(second.Model);
            editor.DeleteSelection();
            Check(ReferenceEquals(editor.SelectedItem, first) && group.Children.Count == 1, "Deleting did not select the previous sibling.");

            editor.Select(group.Children[0].Model);
            editor.DeleteSelection();
            Check(ReferenceEquals(editor.SelectedItem, group) && group.Children.Count == 0, "Deleting the first sibling did not fall back to its parent.");
        });
        run("Explicit component insertion uses the requested index and deletion protects the scene root", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var added = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, layer, 0);
            Check(added != null && ReferenceEquals(layer.Children[0].Model, added) && ReferenceEquals(editor.SelectedModel, added), "Dragging a library item did not insert at the requested index.");
            var group = layer.Children[1];
            var nested = editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, group, 0);
            Check(nested != null && ReferenceEquals(group.Children[0].Model, nested), "A library item could not be inserted into a component container.");
            Check(editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!, root, 0) == null, "A component was added directly to the scene.");
            editor.Select(root.Model);
            editor.DeleteSelection();
            Check(ReferenceEquals(editor.Roots[0], root) && editor.Scene!.Layers.Count == 1, "Deleting the scene root changed the scene.");
        });
        run("Drag axis and insertion helpers cover ordered, two-dimensional and empty targets", () =>
        {
            Check(SceneLayoutEditing.ReordersChildrenOnCanvasDrop(new StackPanel())
                && SceneLayoutEditing.ReordersChildrenOnCanvasDrop(new CommunityToolkit.WinUI.Controls.WrapPanel())
                && !SceneLayoutEditing.ReordersChildrenOnCanvasDrop(new Canvas())
                && !SceneLayoutEditing.ReordersChildrenOnCanvasDrop(new Grid()),
                "Canvas drop ordering did not distinguish flow layouts from z-ordered layouts.");

            var horizontal = SceneLayoutEditing.ConstrainToDominantAxis(10, 10, 30, 16);
            var vertical = SceneLayoutEditing.ConstrainToDominantAxis(10, 10, 14, 40);
            Check(horizontal == (30, 10) && vertical == (10, 40), "Shift did not lock movement to its dominant axis.");

            (double X, double Y, double Width, double Height)[] bounds =
            [
                (0, 0, 20, 20),
                (20, 0, 20, 20),
                (40, 0, 20, 20)
            ];
            Check(SceneLayoutEditing.GetInsertionIndex(bounds, 5, 10, true) == 0, "The first ordered slot was incorrect.");
            Check(SceneLayoutEditing.GetInsertionIndex(bounds, 31, 10, true) == 2, "A middle ordered slot was incorrect.");
            Check(SceneLayoutEditing.GetInsertionIndex(bounds, 70, 10, true) == 3, "The trailing ordered slot was incorrect.");
            Check(SceneLayoutEditing.GetInsertionIndex(bounds, 19, 10, null) == 1, "Two-dimensional insertion ignored the nearest item's leading edge.");
            Check(SceneLayoutEditing.GetInsertionIndex(bounds, 31, 10, null) == 2, "Two-dimensional insertion ignored the nearest item's trailing edge.");
            Check(SceneLayoutEditing.GetInsertionIndex([], 10, 10, null) == 0, "An empty target did not append at index zero.");
        });
        run("Wrapping insertion distinguishes rows and columns while preserving the flow direction", () =>
        {
            (double X, double Y, double Width, double Height)[] bounds =
            [
                (0, 0, 40, 30),
                (50, 0, 60, 30),
                (0, 40, 40, 30),
                (50, 40, 60, 30)
            ];
            foreach (var horizontal in new[] { true, false })
            {
                var orientedBounds = horizontal
                    ? bounds
                    : bounds.Select(bound => (bound.Y, bound.X, bound.Height, bound.Width)).ToArray();
                int Insert(double x, double y) => SceneLayoutEditing.GetInsertionIndex(
                    orientedBounds, horizontal ? x : y, horizontal ? y : x,
                    horizontal, wrap: true);

                Check(Insert(10, 15) == 0 && Insert(10, 55) == 2,
                    "Wrapping insertion ignored the row or column under the pointer.");
                Check(Insert(100, 15) == 2 && Insert(100, 55) == 4,
                    "Wrapping insertion could not append to the selected row or column.");
                Check(Insert(18, 68) == 2 && Insert(22, 42) == 3,
                    "Wrapping insertion used the cross-axis offset to choose an item's leading or trailing edge.");
                Check(Insert(45, 55) == 3, "Insertion in a gap between wrapped items chose another line.");
            }

            Check(SceneLayoutEditing.GetInsertionIndex([], 10, 10, true, wrap: true) == 0,
                "An empty wrapping target did not insert at zero.");
        });
        run("Selection changes expose the current model and invalidate the previous selection bounds", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            editor.ActiveTab = SceneEditorTab.Components;
            var layer = editor.Roots[0].Children[0];
            var group = layer.Children[0];
            editor.Select(layer.Model);
            editor.SelectionGeometry = new SceneSelectionGeometry(0, 0, 1200, 800);
            editor.HasSelectionBounds = true;
            object expected = group.Model;
            var notifications = 0;
            editor.SelectionChanged += (_, _) =>
            {
                Check(ReferenceEquals(editor.SelectedModel, expected) && !editor.HasSelectionBounds && !editor.ShowSelection, "Selection observers saw the previous object or its full-scene bounds.");
                notifications++;
            };
            editor.Select(group.Model);
            expected = group.Children[0].Model;
            editor.Select(expected);
            Check(notifications == 2 && editor.SelectedModel is ComponentSettings { Settings: ClockComponentSettings }, "Consecutive selections did not reach the current component.");
        });
        run("Nested selections expose their component depth for same-level canvas selection", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var group = layer.Children[0];
            var child = group.Children[0];

            editor.Select(child.Model);
            Check(editor.PreferredNestedComponentDepth == 3, "A nested component did not expose its tree depth.");
            editor.AddComponent(fixture.Registry.Find(ContainerComponent.Id)!, group, 0);
            Check(editor.PreferredNestedComponentDepth == 3, "A nested container did not expose its tree depth.");
            editor.Select(group.Model);
            Check(editor.PreferredNestedComponentDepth == null, "An outermost container was treated as a nested component.");
            editor.Select(layer.Model);
            Check(editor.PreferredNestedComponentDepth == null, "A layer was treated as a nested component.");
        });
        run("Tab switches and selection refreshes never create default components or write the scene", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var group = layer.Children[0];
            var originalChildren = group.Children.Select(child => child.Model).ToArray();
            var info = fixture.Registry.Find(TextComponent.Id)!;
            for (var index = 0; index < 30; index++)
            {
                editor.ActiveTab = (SceneEditorTab)(index % 3);
                editor.Select(layer.Model);
                editor.Select(group.Model);
                editor.Select(group.Children[0].Model);
                Check(editor.AddComponentCommand.CanExecute(info) == editor.ShowComponents, "The component add action was enabled on a different tab.");
            }

            Check(editor.Scene!.Layers.Count == 1 && layer.Children.Count == 1 && group.Children.Select(child => child.Model).SequenceEqual(originalChildren) && !fixture.Service.HasPendingChanges(editor.Scene.SceneId), "Navigation or selection changed scene content.");
            editor.ActiveTab = SceneEditorTab.Components;
            editor.Select(layer.Model);
            editor.AddComponentCommand.Execute(info);
            Check(layer.Children.Count == 2 && layer.Children[1].Model is ComponentSettings { Id: TextComponent.Id }, "An explicit add action did not add exactly one component.");
        });
        run("XAML margin editing preserves the other sides and releases obsolete settings subscriptions", () =>
        {
            var model = new LayoutFeatureSettings
            {
                Margin = new Thickness(1, 2, 3, 4)
            };
            using var margins = new LayoutMarginsViewModel(model);
            margins.Attach();
            margins.Left = 12;
            Check(model.Margin == new Thickness(12, 2, 3, 4), "Editing one margin overwrote other sides.");
            var notifications = 0;
            margins.PropertyChanged += (_, _) => notifications++;
            model.Margin = new Thickness(5, 6, 7, 8);
            Check(margins.Left == 5 && margins.Bottom == 8 && notifications == 4, "Canvas changes did not update the declaratively bound margin fields.");
            margins.Dispose();
            model.Margin = default;
            Check(notifications == 4, "An unloaded property editor retained its previous model subscription.");
        });
        run("Layout panel exposes only the options supported by the selected layout kind", () =>
        {
            var model = new LayerSettings
            {
                Kind = LayoutKind.Canvas
            };
            using var panel = new LayoutPanelSettingsViewModel
            {
                Model = model
            };
            panel.Attach();
            Check(!panel.ShowOrientation && !panel.ShowSpacing && !panel.ShowGridDefinitions, "Canvas exposed unsupported layout options.");
            model.Kind = LayoutKind.StackPanel;
            Check(panel.ShowOrientation && panel.ShowSpacing && !panel.ShowGridDefinitions, "Stack layout exposed grid options or hid supported options.");
            panel.Orientation = Orientation.Horizontal;
            panel.Spacing = 18;
            Check(model.Orientation == Orientation.Horizontal && model.Spacing == 18, "Layout options were not written to the rendered settings model.");
            panel.KindIndex = (int)LayoutKind.WrapPanel;
            panel.OrientationIndex = (int)Orientation.Vertical;
            panel.Spacing = double.NaN;
            Check(model.Kind == LayoutKind.WrapPanel && model.Orientation == Orientation.Vertical && model.Spacing == 18,
                "Layout selectors did not validate or write their values.");
            model.Kind = LayoutKind.WrapPanel;
            Check(panel.ShowOrientation && panel.ShowSpacing && !panel.ShowGridDefinitions, "Wrap layout exposed grid options or hid supported options.");
            var notifications = 0;
            panel.PropertyChanged += (_, _) => notifications++;
            model.Kind = LayoutKind.Grid;
            Check(!panel.ShowOrientation && panel.ShowSpacing && panel.ShowGridDefinitions, "Grid layout exposed orientation or hid grid options.");
            Check(notifications == 5, "A layout-kind change did not refresh the selected value and every option visibility.");
            panel.Kind = LayoutKind.Canvas;
            Check(model.Kind == LayoutKind.Canvas, "Changing the layout selector did not update the rendered settings model.");
            var notificationsBeforeDispose = notifications;
            panel.Dispose();
            model.Kind = LayoutKind.StackPanel;
            Check(notifications == notificationsBeforeDispose, "An unloaded layout panel retained its model subscription.");
        });
        run("The editor auto-saves edits and initializes component settings without creating UI controls", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            editor.AddLayer();
            editor.AddComponent(fixture.Registry.Find(TextComponent.Id)!);
            var text = (ComponentSettings)editor.SelectedModel!;
            text.GetSettings<TextComponentSettings>().Text = "实时文本";
            var layout = editor.GetLayout(create: true)!;
            SceneLayoutEditing.ApplyBounds(layout, 75.2, 40.4, 200, 120, 1000, 800, resize: false);
            layout.Height = 120;
            layout.IsAutoHeight = false;
            fixture.Service.FlushPending();
            var loaded = fixture.Service.Load(editor.Scene!.SceneId);
            Check(loaded.Layers[1].Children[0].GetSettings<TextComponentSettings>().Text == "实时文本", "Text editing was not saved.");
            Check(loaded.Layers[1].Children[0].Features.Single(feature => feature.Settings is LayoutFeatureSettings)
                .GetSettings<LayoutFeatureSettings>().Margin == new Thickness(75, 40, 0, 0), "Canvas editing was not saved.");
            editor.DeleteSelection();
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(editor.Scene.SceneId).Layers[1].Children.Count == 0, "Deleting a component was not saved.");
        });
        await runAsync("Compact scene IDs load consistently from settings, metadata and the scene body", async () =>
        {
            using var fixture = new Fixture();
            var id = fixture.Service.ActiveSceneId;
            var directory = fixture.Service.GetSceneDirectory(id);
            var settingsPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");
            File.WriteAllText(settingsPath, $$"""
                {
                    "ActiveSceneId":"{{id:N}}",
                    "LastEditedSceneId":"{{id:N}}",
                    "MonitorSceneBindings":[{"SceneId":"{{id:N}}"},{"SceneId":null}],
                    "EnableSentryTelemetry":false
                }
                """);
            File.WriteAllText(Path.Combine(directory, "scene.json"), $$"""{"SceneId":"{{id:N}}","Name":"Body"}""");
            File.WriteAllText(Path.Combine(directory, "metadata.json"), $$"""{"SceneId":"{{id:N}}","Name":"Card"}""");
            fixture.Service.Reload();
            var settings = fixture.Settings.Settings;
            Check(settings.ActiveSceneId == id && settings.LastEditedSceneId == id && !settings.EnableSentryTelemetry
                && settings.MonitorSceneBindings is [{ SceneId: var bound }, { SceneId: null }] && bound == id,
                "A compact ID reset the other settings or lost monitor bindings.");
            Check((await fixture.Service.LoadSceneInfoAsync(id))?.Name == "Card"
                && fixture.Service.Load(id) is { Name: "Card", SceneId: var loaded } && loaded == id,
                "The manager and presenter did not agree on a compact ID.");
            fixture.Settings.SaveSettings();
            Check(File.ReadAllText(settingsPath).Contains(id.ToString("D")), "Saved IDs are no longer canonical.");
            using var invalid = new MemoryStream("""{"SceneId":"not-a-guid"}"""u8.ToArray());
            Throws<System.Text.Json.JsonException>(() => ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(invalid));
        });
        run("An unreadable primary lock scene shows a temporary clock and recovers on reload", () =>
        {
            using var fixture = new Fixture();
            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddSingleton<ISceneService>(fixture.Service);
                services.AddSingleton(fixture.Settings);
                services.AddSingleton(fixture.Registry);
            }).Build();
            var id = fixture.Service.ActiveSceneId;
            var path = Path.Combine(fixture.Service.GetSceneDirectory(id), "scene.json");
            var original = File.ReadAllBytes(path);
            File.WriteAllText(path, "broken primary");
            File.WriteAllText(path + ".bak", "broken backup");

            var page = new MainPage();
            page.Load();
            Window.Current.Dispatcher.Drain();
            var fallback = page.RootScenePresenter.Scene;
            Check(fallback != null && fallback.SceneId != id
                && fallback.Layers.SelectMany(layer => layer.Children).Single().Id == ClockComponent.Id,
                "The primary lock view remained empty or exposed unrelated components.");
            Check(fixture.Service.ActiveSceneId == id && File.ReadAllText(path) == "broken primary"
                && File.ReadAllText(path + ".bak") == "broken backup" && fixture.Service.GetScenes().Count == 1,
                "The temporary clock replaced the selected scene or its original files.");

            File.WriteAllBytes(path, original);
            page.RefreshActiveScene();
            Window.Current.Dispatcher.Drain();
            var recovered = page.RootScenePresenter.Scene;
            Check(recovered?.SceneId == id, "A repaired scene did not replace the temporary clock.");
            File.WriteAllText(path, "broken again");
            File.WriteAllText(path + ".bak", "broken backup");
            page.RefreshActiveScene();
            Window.Current.Dispatcher.Drain();
            Check(ReferenceEquals(recovered, page.RootScenePresenter.Scene),
                "A failed refresh discarded a previously loaded good scene.");
            page.Unload();
        });
        run("A busy settings file cannot be overwritten by startup defaults or a stale reload", () =>
        {
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");
            File.WriteAllText(path, """{"EnableSentryTelemetry":false,"IsOobeCompleted":true}""");
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, path);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                settings.ReloadSettings();
            }

            settings.Settings.LastEditedSceneId = Guid.NewGuid();
            Throws<IOException>(() => settings.SaveSettings("suspension"));
            settings.ReloadSettings();
            Check(!settings.Settings.EnableSentryTelemetry && settings.Settings.IsOobeCompleted,
                "Defaults replaced a valid file after the read lock was released.");

            var previous = settings.Settings;
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                settings.ReloadSettings();
            }
            Check(ReferenceEquals(settings.Settings, previous), "A transient read failure discarded the live settings.");
            settings.ReloadSettings();
            settings.Settings.CompatibilityUnlockMode = true;
            Check(ConfigureFileHelper.LoadConfigUnWrapped<OhMyLockScreen.Models.Settings>(path).CompatibilityUnlockMode,
                "A successful reload did not resume automatic saving.");
        });
        run("An unavailable backup destination does not reset valid settings or hide an intact scene", () =>
        {
            using var fixture = new Fixture();
            var id = fixture.Service.ActiveSceneId;
            var directory = fixture.Service.GetSceneDirectory(id);
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");
            fixture.Settings.Settings.EnableSentryTelemetry = false;
            var settingsBytes = File.ReadAllBytes(path);
            Directory.CreateDirectory(path + ".bak");
            Directory.CreateDirectory(Path.Combine(directory, "scene.json.bak"));
            fixture.Service.Reload();
            Check(fixture.Service.ActiveSceneId == id && !fixture.Settings.Settings.EnableSentryTelemetry
                && File.ReadAllBytes(path).SequenceEqual(settingsBytes), "A backup failure reset the main settings.");
            Check(fixture.Service.Load(id).SceneId == id, "An unavailable backup hid a valid scene.");
        });
        run("Corrupt scene configs recover from backups and retain unrecoverable original bytes", () =>
        {
            using var fixture = new Fixture();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var path = Path.Combine(fixture.Service.GetSceneDirectory(scene.SceneId), "scene.json");
            Check(File.Exists(path + ".bak"), "Loading did not create the standard config backup.");
            File.WriteAllText(path, "broken");
            Check(fixture.Service.Load(scene.SceneId).SceneId == scene.SceneId, "Valid backup was not recovered.");
            File.WriteAllText(path, "broken primary");
            File.WriteAllText(path + ".bak", "broken backup");
            Throws<System.Text.Json.JsonException>(() => fixture.Service.Load(scene.SceneId));
            Check(File.ReadAllText(path) == "broken primary", "Corrupt input was silently overwritten.");
        });
        await runAsync("An incomplete scene tree cannot replace a usable backup or be installed from a package", async () =>
        {
            using var fixture = new Fixture();
            var id = fixture.Service.ActiveSceneId;
            var path = Path.Combine(fixture.Service.GetSceneDirectory(id), "scene.json");
            var original = File.ReadAllBytes(path);
            File.WriteAllBytes(path + ".bak", original);
            string[] invalid =
            [
                """{"Background":null}""",
                """{"Layers":null}""",
                """{"Layers":[null]}""",
                """{"Layers":[{"Children":[null]}]}""",
                """{"Layers":[{"Features":[null]}]}""",
                """{"Features":[{"Id":null}]}""",
                """{"Layers":[{"Children":[{"Id":null}]}]}""",
                """{"Layers":[{"Columns":[null]}]}""",
                """{"Layers":[{"Children":[{"Settings":{"$type":"omls.container","Children":null}}]}]}"""
            ];
            foreach (var field in invalid)
            {
                var root = System.Text.Json.Nodes.JsonNode.Parse(field)!.AsObject();
                root["SceneId"] = id;
                var json = root.ToJsonString();
                File.WriteAllText(path, json);
                var loaded = fixture.Service.Load(id);
                Check(loaded.Background != null && loaded.Layers is { Count: > 0 }
                    && File.ReadAllBytes(path + ".bak").SequenceEqual(original) && File.ReadAllBytes(path).SequenceEqual(original),
                    $"Invalid data overwrote the backup instead of restoring the scene: {field}");
                using var package = new MemoryStream();
                using (var zip = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteZipEntry(zip, "scene.json", System.Text.Encoding.UTF8.GetBytes(json));
                }
                package.Position = 0;
                await ThrowsAsync<InvalidDataException>(() => fixture.Service.ImportAsync(package));
            }
            Check(fixture.Service.GetScenes().Count == 1, "An invalid import created a scene.");
        });

        run("A different scene ID never poisons a matching backup or restores an unrelated scene", () =>
        {
            using var fixture = new Fixture();
            var id = fixture.Service.ActiveSceneId;
            var path = Path.Combine(fixture.Service.GetSceneDirectory(id), "scene.json");
            var original = File.ReadAllBytes(path);
            var other = DefaultSceneFactory.Create("Other");
            ConfigureFileHelper.SaveConfig(path, other);
            File.WriteAllBytes(path + ".bak", original);

            Check(fixture.Service.Load(id).SceneId == id && File.ReadAllBytes(path).SequenceEqual(original)
                && File.ReadAllBytes(path + ".bak").SequenceEqual(original), "The matching scene was lost.");

            File.WriteAllText(path, "invalid");
            ConfigureFileHelper.SaveConfig(path + ".bak", other);
            Throws<InvalidDataException>(() => fixture.Service.Load(id));
            Check(File.ReadAllText(path) == "invalid", "A different scene was copied over the primary file.");
        });
        await runAsync("Reading card metadata never restores a scene before validating its contents", async () =>
        {
            using var fixture = new Fixture();
            var id = fixture.Service.ActiveSceneId;
            var directory = fixture.Service.GetSceneDirectory(id);
            var path = Path.Combine(directory, "scene.json");
            var metadata = Path.Combine(directory, "metadata.json");
            File.Delete(metadata);
            File.WriteAllText(path, "unreadable");
            File.WriteAllText(path + ".bak", $$"""{"SceneId":"{{id}}","Name":"Card","Layers":false}""");
            fixture.Service.Reload();

            var info = await fixture.Service.LoadSceneInfoAsync(id);
            Check(info?.Name == "Card" && File.ReadAllText(path) == "unreadable" && !File.Exists(metadata),
                "A partial card read committed an unvalidated backup.");
            Throws<System.Text.Json.JsonException>(() => fixture.Service.Load(id));
            Check(File.ReadAllText(path) == "unreadable", "An invalid backup replaced the scene.");
        });
        run("Saving a scene can replace files still open by a desktop preview", () =>
        {
            using var fixture = new Fixture();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var directory = fixture.Service.GetSceneDirectory(scene.SceneId);
            var name = scene.Name;
            using var snapshot = File.Open(Path.Combine(directory, "scene.json"),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var metadata = File.Open(Path.Combine(directory, "metadata.json"),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

            scene.Name = "Updated";
            fixture.Service.QueueSave(scene);
            fixture.Service.FlushPending();
            Check(fixture.Service.GetSaveError(scene.SceneId) == null && !fixture.Service.HasPendingChanges(scene.SceneId),
                "A read-only desktop viewer blocked scene persistence.");
            Check(ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(snapshot).Name == name
                && ConfigureFileHelper.LoadConfigUnWrapped<SceneMetadata>(metadata).Name == name
                && fixture.Service.Load(scene.SceneId).Name == scene.Name,
                "The desktop preview should retain its original snapshot while new readers see the saved scene.");
        });
        run("Scene save failures preserve pending data and recover on a later flush", () =>
        {
            using var fixture = new Fixture();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var temporary = Path.Combine(fixture.Service.GetSceneDirectory(scene.SceneId), "scene.json.tmp");
            Directory.CreateDirectory(temporary);
            var failures = 0;
            fixture.Service.SaveFailed += (_, _) => failures++;
            scene.Name = "恢复后的场景";
            fixture.Service.QueueSave(scene);
            fixture.Service.FlushPending();
            Check(failures == 1 && fixture.Service.Load(scene.SceneId).Name == scene.Name &&
                fixture.Service.GetSaveError(scene.SceneId) != null,
                "Save failure discarded pending edits or did not retain its error.");
            Directory.Delete(temporary);
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(scene.SceneId).Name == "恢复后的场景" &&
                fixture.Service.GetSaveError(scene.SceneId) == null,
                "Pending edits did not recover or retained an obsolete error.");
        });
        run("Scene snapshot replacement retries transient UnauthorizedAccessException and IOException before succeeding", () =>
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            var root = ApplicationData.Current.LocalFolder.Path;
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(root, "Settings.json"));
            settings.LoadSettingsAsync().GetAwaiter().GetResult();

            var replaceAttempts = 0;
            var failRemaining = 0;
            List<TimeSpan> recordedDelays = [];
            TimeSpan[] retryDelays = [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(50)];
            using var service = new SceneService(
                settings,
                NullLogger<SceneService>.Instance,
                root,
                replaceFile: (source, destination) =>
                {
                    if (failRemaining > 0)
                    {
                        replaceAttempts++;
                        failRemaining--;
                        throw failRemaining == 0
                            ? new IOException("Transient sharing violation.")
                            : new UnauthorizedAccessException("Transient access denied.");
                    }

                    replaceAttempts++;
                    File.Move(source, destination, overwrite: true);
                },
                retryDelay: recordedDelays.Add,
                retryDelays: retryDelays);
            service.Initialize();

            var scene = service.Load(service.ActiveSceneId);
            replaceAttempts = 0;
            recordedDelays.Clear();
            failRemaining = 3;

            var savedCount = 0;
            var failedCount = 0;
            service.SceneSaved += (_, _) => savedCount++;
            service.SaveFailed += (_, _) => failedCount++;

            scene.Name = "重试后保存成功的场景";
            service.QueueSave(scene);
            service.FlushPending();

            var scenePath = Path.Combine(service.GetSceneDirectory(scene.SceneId), "scene.json");
            Check(replaceAttempts == 4
                && recordedDelays.SequenceEqual(retryDelays)
                && savedCount == 1
                && failedCount == 0
                && !service.HasPendingChanges(scene.SceneId)
                && service.GetSaveError(scene.SceneId) == null
                && !File.Exists(scenePath + ".tmp")
                && ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(scenePath).Name == "重试后保存成功的场景",
                "Transient file-lock retries did not succeed cleanly or left unexpected pending/temp state.");
        });
        run("Persistent snapshot replacement failure preserves pending edits, keeps original error when temp cleanup throws, and recovers on later flush", () =>
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            var root = ApplicationData.Current.LocalFolder.Path;
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(root, "Settings.json"));
            settings.LoadSettingsAsync().GetAwaiter().GetResult();

            var shouldFailReplace = false;
            var replaceAttempts = 0;
            var deleteAttempts = 0;
            List<TimeSpan> recordedDelays = [];
            TimeSpan[] retryDelays = [TimeSpan.FromMilliseconds(15), TimeSpan.FromMilliseconds(30)];
            var originalError = new UnauthorizedAccessException("Persistent access denied on target scene.json.");

            using var service = new SceneService(
                settings,
                NullLogger<SceneService>.Instance,
                root,
                replaceFile: (source, destination) =>
                {
                    replaceAttempts++;
                    if (shouldFailReplace)
                    {
                        throw originalError;
                    }

                    File.Move(source, destination, overwrite: true);
                },
                deleteTemporaryFile: _ =>
                {
                    deleteAttempts++;
                    throw new IOException("Temporary file cleanup also failed.");
                },
                retryDelay: recordedDelays.Add,
                retryDelays: retryDelays);
            service.Initialize();

            var scene = service.Load(service.ActiveSceneId);
            replaceAttempts = 0;
            deleteAttempts = 0;
            recordedDelays.Clear();
            shouldFailReplace = true;

            Exception? reportedError = null;
            var savedCount = 0;
            var failedCount = 0;
            service.SceneSaved += (_, _) => savedCount++;
            service.SaveFailed += (_, args) =>
            {
                failedCount++;
                reportedError = args.Error;
            };

            scene.Name = "持续占用后恢复的场景";
            service.QueueSave(scene);
            service.FlushPending();

            Check(replaceAttempts == 3
                && recordedDelays.SequenceEqual(retryDelays)
                && deleteAttempts == 1
                && savedCount == 0
                && failedCount == 1
                && ReferenceEquals(reportedError, originalError)
                && ReferenceEquals(service.GetSaveError(scene.SceneId), originalError)
                && service.HasPendingChanges(scene.SceneId)
                && service.Load(scene.SceneId).Name == "持续占用后恢复的场景",
                "Persistent replacement failure did not preserve pending edits or allowed temp cleanup failure to mask the original error.");

            shouldFailReplace = false;
            service.FlushPending();

            var scenePath = Path.Combine(service.GetSceneDirectory(scene.SceneId), "scene.json");
            Check(savedCount == 1
                && failedCount == 1
                && !service.HasPendingChanges(scene.SceneId)
                && service.GetSaveError(scene.SceneId) == null
                && ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(scenePath).Name == "持续占用后恢复的场景",
                "Scene service did not recover pending edits on subsequent flush after lock cleared.");
        });
        run("Reopening a scene retains its pending and failed save status until a successful flush", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            var sceneId = fixture.Service.ActiveSceneId;
            var other = fixture.Service.Create("另一个场景");
            var temporary = Path.Combine(fixture.Service.GetSceneDirectory(sceneId), "scene.json.tmp");
            Directory.CreateDirectory(temporary);

            editor.Open(sceneId);
            editor.Scene!.Name = "尚未写入的修改";
            editor.Open(other.SceneId);
            editor.Open(sceneId);
            Check(editor.SaveStatus == "正在保存…" && editor.Scene!.Name == "尚未写入的修改",
                "Reopening a queued scene incorrectly reported a successful save.");

            fixture.Service.FlushPending();
            editor.Open(other.SceneId);
            editor.Open(sceneId);
            Check(editor.SaveStatus == "保存失败" && editor.Scene!.Name == "尚未写入的修改",
                "Reopening a failed scene hid its unsaved status or discarded its edits.");

            Directory.Delete(temporary);
            fixture.Service.FlushPending();
            editor.RefreshSaveStatus();
            Check(editor.SaveStatus == "已保存" && !fixture.Service.HasPendingChanges(sceneId),
                "A successful retry did not clear the failed save status.");
            editor.Open(sceneId);
            Check(editor.SaveStatus == "已保存" && editor.Scene!.Name == "尚未写入的修改",
                "The recovered scene did not retain the saved edits after reopening.");
        });
        run("Grid movement selects the nearest edge or center alignment and rounds persisted geometry", () =>
        {
            var model = new LayoutFeatureSettings
            {
                Width = 80.25,
                Height = 30.75,
                IsAutoWidth = false,
                IsAutoHeight = false
            };
            SceneLayoutEditing.ApplyBounds(model, 12.6, 20.2, 80.25, 30.75, 500, 300, resize: false);
            Check(model.HorizontalAlignment == HorizontalAlignment.Left && model.VerticalAlignment == VerticalAlignment.Top && model.Margin == new Thickness(13, 20, 0, 0) && model.Width == 80 && model.Height == 31, "Left/top movement did not use rounded native layout values.");
            SceneLayoutEditing.ApplyBounds(model, 210, 134.5, 80, 31, 500, 300, resize: false);
            Check(model.HorizontalAlignment == HorizontalAlignment.Center && model.VerticalAlignment == VerticalAlignment.Center && model.Margin == new Thickness(0, 0, 0, 0), "Movement through the layout center did not select center alignment.");
            SceneLayoutEditing.ApplyBounds(model, 400.4, 250.1, 80, 31, 500, 300, resize: false);
            Check(model.HorizontalAlignment == HorizontalAlignment.Right && model.VerticalAlignment == VerticalAlignment.Bottom && model.Margin == new Thickness(0, 0, 20, 19), "Right/bottom movement did not snap to the nearest edges.");
            var fixedAlignment = new LayoutFeatureSettings
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsAutoAlignment = false
            };
            SceneLayoutEditing.ApplyBounds(fixedAlignment, 180, 20, 80, 31, 500, 300, resize: false, autoAlignment: false);
            Check(fixedAlignment.HorizontalAlignment == HorizontalAlignment.Center && fixedAlignment.VerticalAlignment == VerticalAlignment.Bottom && fixedAlignment.Margin == new Thickness(0, 0, 60, 249), "Disabling automatic alignment did not preserve the selected alignment and position.");
            var original = new TranslateTransform();
            var target = new Control
            {
                RenderTransform = original
            };
            using var feature = new OhMyLockScreen.Services.Features.Layout.LayoutFeature();
            feature.SetSettings(model);
            feature.Attach(target);
            Check(target.Margin == model.Margin && ReferenceEquals(target.RenderTransform, original), "Movement introduced a render transform instead of native margins.");
            Check(BitConverter.DoubleToInt64Bits(SceneLayoutEditing.Round(-0.1)) == 0, "Rounding retained negative zero.");
        });
        run("Tree icons use semantic FluentIcon sources", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var root = editor.Roots[0];
            var layer = root.Children[0];
            var container = layer.Children[0];
            var clock = container.Children[0];
            var date = container.Children[1];
            Check(root.IconSource is FluentIcons.Uwp.FluentIconSource { Icon: Icon.Image, IconSize: IconSize.Resizable, FontSize: 16 } && layer.IconSource is FluentIcons.Uwp.FluentIconSource { Icon: Icon.Layer, IconSize: IconSize.Resizable, FontSize: 16 }, "Scene/layer icons did not use semantic FluentIcon sources.");
            Check(container.IconSource is FluentIcons.Uwp.FluentIconSource { Icon: FluentIcons.Common.Icon.Group } && clock.IconSource is FluentIcons.Uwp.FluentIconSource { Icon: FluentIcons.Common.Icon.Clock } && date.IconSource is FluentIcons.Uwp.FluentIconSource { Icon: FluentIcons.Common.Icon.Calendar }, "Component icons were encoded as unrelated glyphs.");
            Check(clock.Title == "[时钟]" && date.Title == "[日期]", "Independent clock and date components did not retain their titles.");
        });
        run("Stack dragging only changes order and preserves component layout values", () =>
        {
            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var container = editor.Scene!.Layers[0].Children[0].GetSettings<ContainerComponentSettings>();
            var component = container.Children[0];
            var layout = component.Features.Single(feature => feature.Settings is LayoutFeatureSettings).GetSettings<LayoutFeatureSettings>();
            layout.Margin = new Thickness(1.2, 3.4, 5.6, 7.8);
            layout.Width = 90.4;
            var before = ConfigureFileHelper.CopyObject(component);
            editor.Select(component);
            editor.MoveSelectionTo(1);
            Check(ReferenceEquals(container.Children[1], component)
                && layout.Margin == before.Features.Single(feature => feature.Settings is LayoutFeatureSettings).GetSettings<LayoutFeatureSettings>().Margin
                && layout.Width == 90.4, "Stack movement modified geometry rather than only the sibling order.");
        });
        run("Resizing writes integer sizes and keeps grid cell-relative margins", () =>
        {
            var model = new LayoutFeatureSettings();
            SceneLayoutEditing.ApplyBounds(model, 241.3, 101.7, 121.4, 88.6, 400, 240, resize: true);
            Check(model.Width == 121 && model.Height == 89 && !model.IsAutoWidth && !model.IsAutoHeight, "Resizing did not produce explicit integer sizes.");
            Check(model.Margin == new Thickness(0, 0, 37, 50), "Grid cell margins included the cell origin.");
        });
        run("Component settings controls are independent and edit the renderer's existing settings model", () =>
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IComponentsService, ComponentsService>();
            OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions.AddComponent<TextComponent, OhMyLockScreen.Controls.Components.GeneratedComponentSettingsControl>(services);
            using var provider = services.BuildServiceProvider();
            var factory = provider.GetRequiredService<IComponentsService>();
            var component = new ComponentSettings
            {
                Id = TextComponent.Id
            };
            var first = (OhMyLockScreen.Controls.Components.GeneratedComponentSettingsControl)factory.CreateSettingsControl(component)!;
            var second = (OhMyLockScreen.Controls.Components.GeneratedComponentSettingsControl)factory.CreateSettingsControl(component)!;
            Check(!ReferenceEquals(first, second) && ReferenceEquals(first.DataContext, component.Settings) && ReferenceEquals(first.DataContext, second.DataContext), "Settings controls forked the editable model or were shared across views.");
            var edited = (OhMyLockScreen.Models.Scene.TextComponentSettings)first.DataContext;
            edited.BaseValues.Text = "共享模型，独立控件";
            Check(((TextComponent)factory.CreateComponent(component)!).Settings.Text == edited.BaseValues.Text, "The renderer did not receive the edited settings instance.");
        });
        run("FeatureInfo.IsEnabled defaults to true, updates InspectorSection and ViewModel state, and protects disabled layout helpers", () =>
        {
            const string legacyJson = """
                {
                  "Name": "Legacy",
                  "Features": [
                    { "Id": "omls.features.appearance.background" }
                  ]
                }
                """;
            using var legacyStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(legacyJson));
            var legacyScene = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(legacyStream);
            Check(legacyScene.Features.Count == 1 && legacyScene.Features[0].IsEnabled,
                "Legacy scene JSON without IsEnabled did not default to true.");

            var component = new ComponentSettings { Id = TextComponent.Id };
            var disabledLayout = new FeatureInfo
            {
                Id = "omls.features.layout.layout",
                IsEnabled = false,
                Settings = new LayoutFeatureSettings
                {
                    Width = 320,
                    Height = 140,
                    Margin = new Thickness(12, 34, 56, 78)
                }
            };
            var disabledGrid = new FeatureInfo
            {
                Id = "omls.features.layout.grid",
                IsEnabled = false,
                Settings = new GridLayoutFeatureSettings { Row = 1, Column = 1 }
            };
            component.Features.Add(disabledLayout);
            component.Features.Add(disabledGrid);

            Check(!SceneLayoutEditing.CanEditLayout(component), "CanEditLayout reported true when layout feature was disabled.");
            Check(SceneLayoutEditing.GetLayout(component, create: false) == null
                && SceneLayoutEditing.GetLayout(component, create: true) == null
                && component.Features.Count == 2,
                "GetLayout duplicated or returned a disabled layout feature.");

            var gridPanel = new Grid { ActualWidth = 400, ActualHeight = 400 };
            gridPanel.RowDefinitions.Add(new RowDefinition { ActualHeight = 200 });
            gridPanel.RowDefinitions.Add(new RowDefinition { ActualHeight = 200 });
            gridPanel.ColumnDefinitions.Add(new ColumnDefinition { ActualWidth = 200 });
            gridPanel.ColumnDefinitions.Add(new ColumnDefinition { ActualWidth = 200 });
            SceneLayoutEditing.ApplyDropPosition(component, gridPanel, new Point(25, 35));
            var savedLayout = disabledLayout.GetSettings<LayoutFeatureSettings>();
            Check(savedLayout.Margin == new Thickness(12, 34, 56, 78) && savedLayout.Width == 320,
                "ApplyDropPosition mutated a disabled layout feature.");

            disabledLayout.IsEnabled = true;
            Check(SceneLayoutEditing.CanEditLayout(component)
                && ReferenceEquals(SceneLayoutEditing.GetLayout(component, create: false), savedLayout),
                "Re-enabling layout feature did not restore layout editing.");
            SceneLayoutEditing.ApplyDropPosition(component, gridPanel, new Point(25, 35));
            Check(savedLayout.Margin == new Thickness(25, 35, 0, 0),
                "ApplyDropPosition did not ignore disabled grid layout feature (expected row 0, col 0 origin).");

            using var plainSection = new InspectorSection("文本", null, component, component.Settings);
            Check(plainSection.IsExpanded && !plainSection.CanRemove && plainSection.IsFeatureEnabled && plainSection.EditorOpacity == 1.0,
                "Non-feature InspectorSection did not default to enabled and full opacity.");
            using var layoutSection = new InspectorSection("布局", null, component, disabledLayout.Settings, component, disabledLayout);
            Check(layoutSection.IsExpanded, "The re-enabled layout section should start expanded.");
            using var gridSection = new InspectorSection("网格布局", null, component, disabledGrid.Settings, component, disabledGrid);
            Check(!gridSection.IsExpanded && gridSection.EditorOpacity == 0.5
                && gridSection.HeaderDecorations == Windows.UI.Text.TextDecorations.Strikethrough,
                "An initially disabled grid feature should be collapsed with a muted, struck-through title.");

            var toggleFeature = new FeatureInfo
            {
                Id = "omls.features.appearance.shadow",
                Settings = new ShadowFeatureSettings()
            };
            using var featureSection = new InspectorSection("阴影", null, component, toggleFeature.Settings, component, toggleFeature);
            var changedProps = new List<string>();
            featureSection.PropertyChanged += (_, args) =>
            {
                if (!string.IsNullOrEmpty(args.PropertyName))
                {
                    changedProps.Add(args.PropertyName);
                }
            };
            Check(featureSection.CanRemove && featureSection.IsFeatureEnabled && featureSection.EditorOpacity == 1.0
                && featureSection.ToggleEnabledIcon == Icon.Eye && featureSection.ToggleEnabledToolTip == "禁用特性",
                "Enabled feature section did not report expected initial UI state.");

            Check(featureSection.IsExpanded && featureSection.HeaderDecorations == Windows.UI.Text.TextDecorations.None,
                "Enabled features should start expanded without strikethrough.");
            featureSection.IsExpanded = false;
            Check(!featureSection.IsExpanded && toggleFeature.IsEnabled
                && changedProps.Contains(nameof(InspectorSection.IsExpanded)),
                "Manual collapse changed the enabled state.");
            featureSection.IsExpanded = true;
            changedProps.Clear();
            featureSection.ToggleEnabledCommand.Execute(null);
            Check(!featureSection.IsExpanded && !toggleFeature.IsEnabled && !featureSection.IsFeatureEnabled && featureSection.EditorOpacity == 0.5
                && featureSection.HeaderDecorations == Windows.UI.Text.TextDecorations.Strikethrough
                && featureSection.ToggleEnabledIcon == Icon.EyeOff && featureSection.ToggleEnabledToolTip == "启用特性"
                && changedProps.Contains(nameof(InspectorSection.IsExpanded))
                && changedProps.Contains(nameof(InspectorSection.HeaderDecorations))
                && changedProps.Contains(nameof(InspectorSection.IsFeatureEnabled))
                && changedProps.Contains(nameof(InspectorSection.EditorOpacity))
                && changedProps.Contains(nameof(InspectorSection.ToggleEnabledIcon))
                && changedProps.Contains(nameof(InspectorSection.ToggleEnabledToolTip)),
                "Toggling InspectorSection off did not update feature state, opacity, icon, tooltip, or notifications.");

            featureSection.IsExpanded = true;
            Check(featureSection.IsExpanded && !toggleFeature.IsEnabled
                && featureSection.HeaderDecorations == Windows.UI.Text.TextDecorations.Strikethrough,
                "Manually inspecting a disabled feature should not re-enable it.");
            featureSection.IsExpanded = false;
            changedProps.Clear();
            toggleFeature.IsEnabled = true;
            Check(featureSection.IsExpanded && featureSection.IsFeatureEnabled && featureSection.EditorOpacity == 1.0
                && featureSection.HeaderDecorations == Windows.UI.Text.TextDecorations.None
                && featureSection.ToggleEnabledIcon == Icon.Eye && featureSection.ToggleEnabledToolTip == "禁用特性"
                && changedProps.Contains(nameof(InspectorSection.IsExpanded))
                && changedProps.Contains(nameof(InspectorSection.HeaderDecorations)),
                "External IsEnabled update did not refresh InspectorSection.");

            featureSection.Dispose();
            featureSection.Dispose();
            changedProps.Clear();
            toggleFeature.IsEnabled = false;
            Check(changedProps.Count == 0, "Disposed InspectorSection retained FeatureInfo subscription.");

            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var targetComponent = editor.Scene!.Layers[0].Children[0];
            var targetLayout = targetComponent.Features.First(feature => feature.Id == "omls.features.layout.layout");
            editor.Select(targetComponent);
            Check(editor.CanResizeSelection, "Selected component with enabled layout should be resizable.");
            var inspectorEvents = 0;
            editor.InspectorChanged += (_, _) => inspectorEvents++;
            targetLayout.IsEnabled = false;
            Check(inspectorEvents == 1 && fixture.Service.HasPendingChanges(editor.Scene.SceneId),
                "Toggling FeatureInfo.IsEnabled did not notify inspector or queue save.");
            editor.Select(editor.Roots[0].Model);
            editor.Select(targetComponent);
            Check(!editor.CanResizeSelection, "Selected component with disabled layout should not allow canvas resizing.");
            fixture.Service.FlushPending();
            var reloaded = fixture.Service.Load(editor.Scene.SceneId);
            Check(!reloaded.Layers[0].Children[0].Features.First(feature => feature.Id == "omls.features.layout.layout").IsEnabled,
                "Persisted scene did not keep disabled IsEnabled state.");
        });
        await runAsync("Manual launches after OOBE open the manager; hosted launches and lock activations open the lock view", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            var app = new App();
            var view = new InfrastructureTests.ViewContext();
            var window = view.Window;
            LockScreenHosting.IsHosted = () => false;
            view.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
            var initialize = (Lazy<Task>)typeof(App).GetField("_initializeHost", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(app)!;
            var startupDeadline = DateTime.UtcNow.AddSeconds(5);
            while (!initialize.Value.IsCompleted)
            {
                Check(DateTime.UtcNow < startupDeadline, "Production media startup did not finish.");
                view.Drain();
                await Task.Delay(5);
            }
            await initialize.Value;
            view.Drain();
            Window.Current = window;
            Check(window.Content is WindowToastHost { Frame.Content: SceneManagerPage }, "Manual launch did not open the scene manager.");
            var toastHost = (WindowToastHost)window.Content!;
            var notification = new ToastMessage("正在编辑");
            toastHost.Show(notification);
            var host = IAppHost.Host;
            app.Launch(new LaunchActivatedEventArgs());
            Check(ReferenceEquals(host, IAppHost.Host), "Repeated manual activation replaced the app host.");
            Check(ReferenceEquals(toastHost, window.Content) && toastHost.Toasts.Messages.Count == 1, "Repeated activation replaced the window toast host.");
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent));
            Check(Window.Current.Content is WindowToastHost { Frame.Content: MainPage }, "Lock activation did not open the lock view.");
            Check(ReferenceEquals(toastHost, window.Content) && !notification.IsOpen && toastHost.Toasts.Messages.Count == 0, "Lock activation retained an editor toast or replaced its host.");
            app.Launch(new LaunchActivatedEventArgs());
            Check(Window.Current.Content is WindowToastHost { Frame.Content: SceneManagerPage }, "Manual reactivation retained stale lock activation state.");
            LockScreenHosting.IsHosted = () => true;
            app.Launch(new LaunchActivatedEventArgs());
            Check(Window.Current.Content is WindowToastHost { Frame.Content: MainPage }, "Hosted launch was mistaken for a manual launch.");
            var page = (MainPage)((WindowToastHost)window.Content!).Frame.Content!;
            page.Load();
            var scenes = IAppHost.GetRequiredService<ISceneService>();
            var firstId = scenes.ActiveSceneId;
            Check(page.RootScenePresenter.Scene?.SceneId == firstId, "The lock view did not load the active scene.");
            var other = scenes.Create("另一个锁屏场景");
            scenes.SetActive(other.SceneId);
            window.CoreWindow.Dispatcher.Drain();
            Check(page.RootScenePresenter.Scene?.SceneId == other.SceneId, "The lock view did not refresh after an active-scene change.");

            var external = DefaultSceneFactory.Create("外部进程创建的场景");
            var externalDirectory = Path.Combine(scenes.ScenesPath, external.SceneId.ToString("N"));
            Directory.CreateDirectory(externalDirectory);
            ConfigureFileHelper.SaveConfig(Path.Combine(externalDirectory, "scene.json"), external);
            ConfigureFileHelper.SaveConfig(Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json"), new OhMyLockScreen.Models.Settings
            {
                ActiveSceneId = external.SceneId,
                LastEditedSceneId = firstId
            });
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent));
            Check(scenes.ActiveSceneId == external.SceneId && page.RootScenePresenter.Scene?.SceneId == external.SceneId, "The lock view ignored an active scene written by another app process.");

            page.Unload();
            scenes.SetActive(firstId);
            window.CoreWindow.Dispatcher.Drain();
            Check(page.RootScenePresenter.Scene?.SceneId == external.SceneId, "Unloaded lock view retained scene subscriptions.");
        });
        await runAsync("Automatic save persists edits without an explicit save command", async () =>
        {
            using var fixture = new Fixture();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Service.SceneSaved += (_, args) =>
            {
                if (args.SceneId == scene.SceneId)
                {
                    completion.TrySetResult();
                }
            };
            scene.Name = "自动保存";
            fixture.Service.QueueSave(scene);
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(File.ReadAllText(Path.Combine(fixture.Service.GetSceneDirectory(scene.SceneId), "scene.json")).Contains("自动保存") || fixture.Service.Load(scene.SceneId).Name == "自动保存", "Automatic save never reached disk.");
        });
        await runAsync("Repeated equal snapshots cannot postpone a pending write or leave phantom saves", async () =>
        {
            using var fixture = new Fixture();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Service.SceneSaved += (_, args) =>
            {
                if (args.SceneId == scene.SceneId)
                {
                    saved.TrySetResult();
                }
            };
            scene.Name = "连续通知";
            fixture.Service.QueueSave(scene);
            using var cancellation = new CancellationTokenSource();
            var repeated = Task.Run(async () =>
            {
                while (!cancellation.IsCancellationRequested)
                {
                    fixture.Service.QueueSave(scene);
                    await Task.Delay(20);
                }
            });
            try
            {
                await saved.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally
            {
                cancellation.Cancel();
                await repeated;
            }

            fixture.Service.QueueSave(scene);
            Check(!fixture.Service.HasPendingChanges(scene.SceneId), "An unchanged saved snapshot created another pending write.");
        });

        await runAsync("Local previews follow successful edits, survive reloads and never enter exported packages", async () =>
        {
            using var fixture = new Fixture();
            var scenes = fixture.Service;
            var manager = fixture.Manager();
            var scene = manager.CreateScene("本地预览");
            var id = scene.SceneId;
            SceneService.PreviewRequest Pending() => scenes.GetPendingPreviews().Single(item => item.SceneId == id);
            var request = Pending();
            var json = Path.Combine(scenes.GetSceneDirectory(id), "scene.json");
            var before = File.ReadAllText(json);
            var saves = 0;
            scenes.SceneSaved += (_, _) => saves++;
            Check(await scenes.PublishPreviewAsync(request, [1, 2], default), "The initial screenshot was rejected.");
            manager.RefreshPreview(id);
            var card = manager.FilteredScenes.Single(item => item.Id == id);
            var original = card.PreviewImageUri;
            Check(original != null && card.PreviewImageBlobId == null && File.ReadAllText(json) == before && saves == 0,
                "Publishing a local preview changed the scene or raised a recursive save.");
            scenes.Reload();
            manager.RefreshScenes();
            using var editor = fixture.Editor();
            editor.Open(id);
            Check(editor.HasPreviewImage && !editor.HasCustomPreviewImage && editor.PreviewImageUri == original,
                "The editor failed to recover the same automatic preview as the manager.");
            scenes.QueueSave(editor.Scene!);
            scenes.FlushPending();
            Check(!scenes.GetPendingPreviews().Any(item => item.SceneId == id), "An unchanged scene triggered a capture.");

            using var package = new MemoryStream();
            await scenes.ExportAsync(id, package);
            package.Position = 0;
            using (var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true))
            {
                var entryNames = archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
                Check(entryNames.SetEquals(["scene.json", SceneService.MetadataFileName]),
                    "A local preview leaked into the exported package or metadata.json was missing.");
            }

            package.Position = 0;
            var imported = await manager.ImportSceneAsync(package);
            var copy = manager.DuplicateScene(id);
            foreach (var created in new[] { imported, copy })
            {
                Check(scenes.GetPendingPreviews().Any(item => item.SceneId == created.SceneId)
                    && scenes.GetAutoPreviewUri(created.SceneId) == null, "Import or duplication reused a local preview.");
            }

            manager.RenameScene(id, "修改一");
            var superseded = Pending();
            manager.RenameScene(id, "修改二");
            Check(!await scenes.PublishPreviewAsync(superseded, [3], default), "A superseded capture overwrote a newer edit.");
            scenes.Reload();
            manager.RefreshScenes();
            var current = Pending();
            Check(scenes.GetAutoPreviewUri(id) == original && current != superseded, "A pending refresh did not survive reload.");
            var cache = Path.Combine(ApplicationData.Current.LocalFolder.Path, "ScenePreviews");
            var target = Path.Combine(cache, $"{id:N}.{current.Revision:N}.png");
            Directory.CreateDirectory(target);
            try
            {
                await scenes.PublishPreviewAsync(current, [4], default);
                throw new InvalidOperationException("A blocked preview destination was accepted.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Check(Pending() == current && scenes.GetAutoPreviewUri(id) == original, "Failed capture lost its retry or last image.");
            }
            Directory.Delete(target);
            Check(await scenes.PublishPreviewAsync(current, [5], default)
                && scenes.GetAutoPreviewUri(id) != original && Directory.GetFiles(cache, $"{id:N}.*").Length == 1,
                "A retry did not replace the old image and retire its marker.");
            manager.RenameScene(id, "删除前");
            var deleted = Pending();
            manager.DeleteScene(id);
            Check(!await scenes.PublishPreviewAsync(deleted, [6], default) && !Directory.EnumerateFiles(cache, $"{id:N}.*").Any(),
                "Deleting a scene left a cached preview or allowed a late write.");
        });

        await runAsync("Custom previews take precedence until explicitly cleared and legacy scenes are not backfilled", async () =>
        {
            using var fixture = new Fixture();
            var scenes = fixture.Service;
            var scene = scenes.Create("自定义预览");
            var id = scene.SceneId;
            var pending = scenes.GetPendingPreviews().Single(item => item.SceneId == id);
            using var editor = fixture.Editor();
            editor.Open(id);
            var custom = await fixture.Blobs.ImportAsync(id, new MemoryStream([1, 2, 3]));
            editor.Scene!.PreviewImageBlobId = custom;
            Check(!await scenes.PublishPreviewAsync(pending, [4], default), "An in-flight capture overwrote an unsaved custom choice.");
            scenes.FlushPending();
            editor.Scene.Description = "保留手动图";
            scenes.FlushPending();
            Check(editor.HasCustomPreviewImage && editor.PreviewImageUri == fixture.Blobs.GetBlobUri(id, custom)
                && !scenes.GetPendingPreviews().Any(item => item.SceneId == id), "Custom preview was not protected.");
            var copy = scenes.Duplicate(id);
            Check(!scenes.GetPendingPreviews().Any(item => item.SceneId == copy.SceneId), "A custom preview copy was scheduled.");
            editor.Scene.PreviewImageBlobId = null;
            scenes.FlushPending();
            Check(!editor.HasCustomPreviewImage && scenes.GetPendingPreviews().Any(item => item.SceneId == id),
                "Clearing a custom preview failed to restore automatic capture.");

            var legacy = scenes.Create("升级前的场景");
            File.Delete(Path.Combine(ApplicationData.Current.LocalFolder.Path, "ScenePreviews", $"{legacy.SceneId:N}.pending"));
            scenes.Reload();
            _ = scenes.GetScenes();
            Check(!scenes.GetPendingPreviews().Any(item => item.SceneId == legacy.SceneId),
                "Listing old scenes scheduled an unsolicited backfill.");
        });

        await runAsync("Scene metadata persists across saves, reloads, duplicates, and rejects blank editor names", async () =>
        {
            using var legacy = new MemoryStream("{}"u8.ToArray());
            var legacyScene = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(legacy);
            Check(legacyScene.Description == ""
                && legacyScene.Author == ""
                && legacyScene.License == ""
                && legacyScene.PreviewImageBlobId == null,
                "Legacy scene JSON did not initialize empty metadata defaults.");

            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            var target = fixture.Service.Create("元数据场景");
            editor.Open(target.SceneId);
            Check(editor.MetadataName == "元数据场景" && !editor.HasMetadataNameError && !editor.HasPreviewImage,
                "Editor did not initialize metadata properties on Open.");

            editor.MetadataName = "   ";
            Check(editor.HasMetadataNameError && editor.Scene!.Name == "元数据场景",
                "Blank MetadataName overwrote the scene name or failed to set an error.");
            editor.CommitMetadataName();
            Check(!editor.HasMetadataNameError && editor.MetadataName == "元数据场景",
                "CommitMetadataName did not restore the previous valid scene name.");

            editor.MetadataName = "  新标题  ";
            editor.CommitMetadataName();
            var opened = editor.Scene!;
            Check(editor.MetadataName == "新标题" && opened.Name == "新标题" && !editor.HasMetadataNameError,
                "CommitMetadataName did not trim and apply the updated scene name.");

            using var previewStream = new MemoryStream("fake-png-preview"u8.ToArray());
            var previewBlobId = await fixture.Blobs.ImportAsync(target.SceneId, previewStream);
            opened.Description = "包含作者与许可信息的场景";
            opened.Author = "OhMyLockScreen";
            opened.License = "CC BY 4.0";
            opened.PreviewImageBlobId = previewBlobId;
            editor.RefreshPreviewImageUri();
            Check(editor.HasPreviewImage && editor.PreviewImageUri != null,
                "RefreshPreviewImageUri did not expose the preview URI.");

            fixture.Service.FlushPending();
            var info = fixture.Service.GetScenes().Single(item => item.Id == target.SceneId);
            Check(info.Name == "新标题"
                && info.Description == "包含作者与许可信息的场景"
                && info.Author == "OhMyLockScreen"
                && info.License == "CC BY 4.0"
                && info.PreviewImageBlobId == previewBlobId,
                "SceneInfo did not expose persisted metadata.");

            fixture.Service.Reload();
            var reloaded = fixture.Service.Load(target.SceneId);
            Check(reloaded.Name == "新标题"
                && reloaded.Description == "包含作者与许可信息的场景"
                && reloaded.Author == "OhMyLockScreen"
                && reloaded.License == "CC BY 4.0"
                && reloaded.PreviewImageBlobId == previewBlobId,
                "Reloading lost scene metadata.");
        });

        await runAsync("Missing plugin settings, nested nodes and assets survive editing, backup, duplication and export", async () =>
        {
            using var fixture = new Fixture();
            var original = fixture.Service.Create("保留插件配置");
            using var image = new MemoryStream("plugin-image"u8.ToArray());
            var blob = await fixture.Blobs.ImportAsync(original.SceneId, image);
            var path = Path.Combine(fixture.Service.GetSceneDirectory(original.SceneId), "scene.json");
            File.Copy(path, path + ".bak", true);
            var childId = Guid.NewGuid();
            var json = $$$"""
                {
                  "Id": "example.box",
                  "Settings": {
                    "$type": "example.box.settings",
                    "Blob": "{{{blob}}}",
                    "Children": [
                      { "NodeId": "{{{childId}}}", "Id": "builtin.child" }
                    ]
                  },
                  "Features": [
                    { "Id": "example.fx", "Settings": { "$type": "example.fx.settings", "Factor": 7 } }
                  ]
                }
                """;
            using var data = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            original.Layers[0].Children.Add(ConfigureFileHelper.LoadConfigUnWrapped<ComponentSettings>(data));
            ConfigureFileHelper.SaveConfig(path, original);
            fixture.Service.Reload();
            var scene = fixture.Service.Load(original.SceneId);
            var missing = scene.Layers[0].Children.Last();
            Check(missing.HasMissingSettings && missing.Features.Single().HasMissingSettings
                && missing.EnumerateChildren().Single().NodeId == childId, "Missing settings triggered backup recovery");
            scene.Layers[0].Name = "仍可编辑";
            fixture.Service.QueueSave(scene);
            fixture.Service.FlushPending();
            using var archive = new MemoryStream();
            await fixture.Service.ExportAsync(scene.SceneId, archive);
            archive.Position = 0;
            var imported = await fixture.Service.ImportAsync(archive);
            foreach (var copy in new[] { imported, fixture.Service.Duplicate(scene.SceneId) })
            {
                var node = copy.Layers[0].Children.Last();
                var saved = File.ReadAllText(Path.Combine(fixture.Service.GetSceneDirectory(copy.SceneId), "scene.json"));
                Check(copy.Layers[0].Name == "仍可编辑" && node.HasMissingSettings &&
                    node.EnumerateChildren().Single().NodeId != childId && saved.Contains("example.fx.settings") &&
                    saved.Contains(blob) && File.Exists(fixture.Blobs.GetBlobFilePath(copy.SceneId, blob)),
                    "A missing plugin lost its nested nodes, custom settings or asset");
            }
        });

        await runAsync("Countdown image accents resolve in independently copied and imported scenes", async () =>
        {
            using var fixture = new Fixture();
            var source = fixture.Service.Create("倒计时");
            using var image = new MemoryStream("countdown-image"u8.ToArray());
            var blob = await fixture.Blobs.ImportAsync(source.SceneId, image);
            var brush = new ImageBrush();
            SceneImageBrush.SetBlobId(brush, blob);
            source.Layers[0].Children.Add(new ComponentSettings
            {
                Id = CountdownComponent.Id,
                Settings = new CountdownComponentSettings { AccentBrush = brush, EmphasizeEventName = true }
            });
            fixture.Service.QueueSave(source);
            fixture.Service.FlushPending();
            using var package = new MemoryStream();
            await fixture.Service.ExportAsync(source.SceneId, package);
            package.Position = 0;
            var imported = await fixture.Service.ImportAsync(package);
            foreach (var copy in new[] { imported, fixture.Service.Duplicate(source.SceneId) })
            {
                var settings = copy.Layers[0].Children.Last().GetSettings<CountdownComponentSettings>();
                Check(settings.EmphasizeEventName && settings.AccentBrush is ImageBrush accent
                    && SceneImageBrush.GetBlobId(accent) == blob
                    && File.Exists(fixture.Blobs.GetBlobFilePath(copy.SceneId, blob)),
                    "The countdown lost its image or scene-local blob after copy/import.");
            }
        });

        await runAsync(".omls export packs all blobs verbatim and import validates integrity into a new scene", async () =>
        {
            using var fixture = new Fixture();
            var source = fixture.Service.Create("打包场景");
            var usedBytes = "referenced-preview-image"u8.ToArray();
            var unreferencedBytes = new byte[8192];
            var usedBlob = await fixture.Blobs.ImportAsync(source.SceneId, new MemoryStream(usedBytes));
            var unreferencedBlob = await fixture.Blobs.ImportAsync(source.SceneId, new MemoryStream(unreferencedBytes));

            source.Description = "完整导出测试";
            source.Author = "Tester";
            source.License = "MIT";
            source.PreviewImageBlobId = usedBlob;
            source.Background.PlayOnce = true;
            fixture.Service.QueueSave(source);
            fixture.Service.FlushPending();

            var sourceDir = fixture.Service.GetSceneDirectory(source.SceneId);
            File.WriteAllText(Path.Combine(sourceDir, "scene.json.bak"), "stale backup");
            File.WriteAllText(Path.Combine(sourceDir, "scene.json.tmp"), "stale temp");
            Directory.CreateDirectory(Path.Combine(sourceDir, "Blobs", "00"));
            File.WriteAllText(Path.Combine(sourceDir, "Blobs", "00", $"{SceneBlobStorageService.TemporaryFilePrefix}leftover"), "temp");

            using var exportedStream = new MemoryStream();
            await fixture.Service.ExportAsync(source.SceneId, exportedStream);

            exportedStream.Position = 0;
            using (var zip = new ZipArchive(exportedStream, ZipArchiveMode.Read, leaveOpen: true))
            {
                var names = zip.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var usedPath = $"Blobs/{usedBlob[..2]}/{usedBlob}";
                var unreferencedPath = $"Blobs/{unreferencedBlob[..2]}/{unreferencedBlob}";
                Check(names.Contains("scene.json")
                    && names.Contains(usedPath)
                    && names.Contains(unreferencedPath),
                    "Exported .omls archive dropped scene.json or blobs instead of exporting all blobs verbatim.");
                var compressedBlob = zip.GetEntry(unreferencedPath)!;
                using var reader = new StreamReader(zip.GetEntry("scene.json")!.Open());
                var json = reader.ReadToEnd();
                Check(!json.Contains("VideoIdlePauseMode") && !json.Contains("VideoIdleTimeoutMinutes"),
                    "Global idle settings leaked into a scene package.");
                Check(compressedBlob.CompressedLength < compressedBlob.Length,
                    "Export stored a compressible blob without reducing its size.");
                Check(!names.Contains("scene.json.bak")
                    && !names.Contains("scene.json.tmp")
                    && names.All(name => !Path.GetFileName(name).StartsWith(SceneBlobStorageService.TemporaryFilePrefix, StringComparison.Ordinal)),
                    "Exported .omls archive leaked transient or backup files.");
            }

            exportedStream.Position = 0;
            using var nonSeekable = new NonSeekableReadStream(exportedStream);
            var imported = await fixture.Service.ImportAsync(nonSeekable);
            Check(!fixture.Service.GetPendingPreviews().Any(item => item.SceneId == imported.SceneId),
                "Import scheduled a capture over a packaged custom preview.");
            Check(imported.SceneId != source.SceneId
                && imported.Name == source.Name
                && imported.Description == source.Description
                && imported.Author == source.Author
                && imported.License == source.License
                && imported.Background.PlayOnce
                && imported.PreviewImageBlobId == usedBlob,
                "Imported scene lost metadata or reused the source SceneId.");

            var importedDir = fixture.Service.GetSceneDirectory(imported.SceneId);
            Check(File.ReadAllBytes(Path.Combine(importedDir, "Blobs", usedBlob[..2], usedBlob)).SequenceEqual(usedBytes)
                && File.ReadAllBytes(Path.Combine(importedDir, "Blobs", unreferencedBlob[..2], unreferencedBlob)).SequenceEqual(unreferencedBytes),
                "Imported scene did not restore all blobs verbatim.");
            Check(Directory.Exists(sourceDir) && fixture.Service.Load(source.SceneId).Name == source.Name,
                "Importing altered or replaced the original scene.");
            Check(!Directory.EnumerateFileSystemEntries(fixture.Service.ScenesPath)
                .Any(path => Path.GetFileName(path).StartsWith(".scene-import-", StringComparison.Ordinal)
                    || Path.GetFileName(path).StartsWith(".omls-stream-", StringComparison.Ordinal)),
                "Package import left temporary staging directories or buffered files on disk.");

            // Reject invalid / malicious / corrupted .omls archives without leaving temp folders.
            await ThrowsAsync<InvalidDataException>(() => ImportArchiveBytesAsync(fixture.Service, zip =>
            {
                WriteZipEntry(zip, "scene.json", "{\"Name\":\"Bad\"}"u8.ToArray());
                WriteZipEntry(zip, "../evil.txt", "escape"u8.ToArray());
            }));
            await ThrowsAsync<InvalidDataException>(() => ImportArchiveBytesAsync(fixture.Service, zip =>
            {
                WriteZipEntry(zip, "Blobs/aa/" + new string('a', 64), "no scene"u8.ToArray());
            }));
            await ThrowsAsync<InvalidDataException>(() => ImportArchiveBytesAsync(fixture.Service, zip =>
            {
                WriteZipEntry(zip, "scene.json", "[]"u8.ToArray());
            }));
            await ThrowsAsync<InvalidDataException>(() => ImportArchiveBytesAsync(fixture.Service, zip =>
            {
                WriteZipEntry(zip, "scene.json", "{\"Name\":\"BadBlobPath\"}"u8.ToArray());
                WriteZipEntry(zip, "Blobs/zz/not-a-hash", "bad"u8.ToArray());
            }));
            await ThrowsAsync<InvalidDataException>(() => ImportArchiveBytesAsync(fixture.Service, zip =>
            {
                var content = "expected content"u8.ToArray();
                var hash = Convert.ToHexStringLower(SHA256.HashData(content));
                WriteZipEntry(zip, "scene.json", "{\"Name\":\"Tampered\"}"u8.ToArray());
                WriteZipEntry(zip, $"Blobs/{hash[..2]}/{hash}", "tampered content"u8.ToArray());
            }));
            Check(!Directory.EnumerateDirectories(fixture.Service.ScenesPath, ".scene-import-*").Any(),
                "Failed package imports leaked temporary staging directories.");

            var staleStage = Path.Combine(fixture.Service.ScenesPath, ".scene-import-orphaned");
            Directory.CreateDirectory(staleStage);
            File.WriteAllText(Path.Combine(staleStage, "scene.json"), "{invalid");
            fixture.Service.Reload();
            Check(fixture.Service.LoadErrors.Count == 0,
                "SceneService reported errors for a leftover .scene-import-* staging directory.");
        });

        await runAsync(".omls import deserializes and serializes brushes on the caller synchronization context for async streams", async () =>
        {
            using var uiContext = new SingleThreadSynchronizationContext();
            await uiContext.RunAsync(async () =>
            {
                Brush.RequiredThreadId = uiContext.ManagedThreadId;
                try
                {
                    await ThrowsAsync<InvalidOperationException>(() => Task.Run(() => _ = new SolidColorBrush()));

                    using var fixture = new Fixture();
                    var source = fixture.Service.Create("跨线程画刷导入");
                    var blobBytes = "ui-thread-brush-blob"u8.ToArray();
                    var blobId = await fixture.Blobs.ImportAsync(source.SceneId, new MemoryStream(blobBytes));

                    var imageBrush = new ImageBrush
                    {
                        Stretch = Windows.UI.Xaml.Media.Stretch.UniformToFill,
                        Transform = new MatrixTransform { Matrix = new Matrix(1, 0, 0, 1, 12, 24) }
                    };
                    SceneImageBrush.SetBlobId(imageBrush, blobId);
                    var acrylicColor = Windows.UI.Color.FromArgb(255, 18, 52, 86);
                    var borderColor = Windows.UI.Color.FromArgb(255, 220, 230, 240);

                    source.Features.Add(new FeatureInfo
                    {
                        Id = "omls.features.appearance.background",
                        Settings = new BackgroundFeatureSettings { Background = imageBrush }
                    });
                    source.Features.Add(new FeatureInfo
                    {
                        Id = "omls.features.appearance.foreground",
                        Settings = new ForegroundFeatureSettings
                        {
                            Foreground = new AcrylicBrush
                            {
                                TintColor = acrylicColor,
                                TintOpacity = 0.75
                            }
                        }
                    });
                    source.Features.Add(new FeatureInfo
                    {
                        Id = "omls.features.appearance.border",
                        Settings = new BorderFeatureSettings
                        {
                            BorderBrush = new SolidColorBrush(borderColor)
                        }
                    });

                    fixture.Service.QueueSave(source);
                    fixture.Service.FlushPending();

                    using var exported = new MemoryStream();
                    await fixture.Service.ExportAsync(source.SceneId, exported);

                    foreach (var canSeek in new[] { true, false })
                    {
                        exported.Position = 0;
                        using var asyncStream = new AsyncYieldingReadStream(exported, canSeek);
                        var imported = await fixture.Service.ImportAsync(asyncStream);
                        Check(imported.SceneId != source.SceneId && imported.Name == source.Name,
                            "Async UI-thread import did not allocate a new SceneId or preserve metadata.");

                        var restoredBg = imported.Features.Single(feature => feature.Id == "omls.features.appearance.background")
                            .GetSettings<BackgroundFeatureSettings>().Background;
                        var restoredFg = imported.Features.Single(feature => feature.Id == "omls.features.appearance.foreground")
                            .GetSettings<ForegroundFeatureSettings>().Foreground;
                        var restoredBorder = imported.Features.Single(feature => feature.Id == "omls.features.appearance.border")
                            .GetSettings<BorderFeatureSettings>().BorderBrush;
                        Check(restoredBg is ImageBrush restoredImage
                            && SceneImageBrush.GetBlobId(restoredImage) == blobId
                            && restoredImage.Stretch == Windows.UI.Xaml.Media.Stretch.UniformToFill
                            && restoredFg is AcrylicBrush restoredAcrylic && restoredAcrylic.TintColor == acrylicColor
                            && restoredBorder is SolidColorBrush restoredSolid && restoredSolid.Color == borderColor,
                            "Async UI-thread import lost XAML brush data.");

                        var importedBlobPath = Path.Combine(fixture.Service.GetSceneDirectory(imported.SceneId), "Blobs", blobId[..2], blobId);
                        Check(File.Exists(importedBlobPath) && File.ReadAllBytes(importedBlobPath).SequenceEqual(blobBytes),
                            "Async UI-thread import did not restore scene blobs.");
                    }

                    Check(!Directory.EnumerateFileSystemEntries(fixture.Service.ScenesPath)
                        .Any(path => Path.GetFileName(path).StartsWith(".scene-import-", StringComparison.Ordinal)
                            || Path.GetFileName(path).StartsWith(".omls-stream-", StringComparison.Ordinal)),
                        "Async UI-thread import left temporary files on disk.");
                }
                finally
                {
                    Brush.RequiredThreadId = null;
                }
            });
        });

        await runAsync("ScenePackageImport filters .omls files, safely peeks metadata, and formats confirmation prompts", async () =>
        {
            var items = new IStorageItem[]
            {
                new StorageFile { Path = @"C:\Temp\alpha.omls" },
                new StorageFile { Path = @"C:\Temp\BETA.OMLS" },
                new StorageFile { Path = @"C:\Temp\cover.png" },
                new StorageFile { Path = @"C:\Temp\archive.zip" },
                new StorageFolder { Path = @"C:\Temp\folder.omls" }
            };

            var (supported, unsupported) = ScenePackageImport.PartitionItems(
                items,
                static item => item is StorageFile,
                static item => item.Name);
            Check(supported.Select(item => item.Name).SequenceEqual(["alpha.omls", "BETA.OMLS"]),
                "PartitionItems did not preserve .omls files case-insensitively.");
            Check(unsupported.SequenceEqual(["cover.png", "archive.zip", "folder.omls"]),
                "PartitionItems did not reject non-.omls files and folders.");

            using var fixture = new Fixture();
            var scene = fixture.Service.Create("极光锁屏");
            scene.Description = "包含天气与媒体卡片";
            scene.Author = "Alice";
            fixture.Service.QueueSave(scene);
            fixture.Service.FlushPending();

            using var packageStream = new MemoryStream();
            await fixture.Service.ExportAsync(scene.SceneId, packageStream);

            packageStream.Position = 0;
            var metadata = await ScenePackageImport.TryReadMetadataAsync(packageStream);
            Check(metadata == new ScenePackageMetadata("极光锁屏", "包含天气与媒体卡片", "Alice"),
                "TryReadMetadataAsync did not extract scene Name, Description, and Author.");

            packageStream.Position = 0;
            using (var nonSeekable = new NonSeekableReadStream(packageStream))
            {
                Check(await ScenePackageImport.TryReadMetadataAsync(nonSeekable) is null,
                    "TryReadMetadataAsync did not return null for a non-seekable stream.");
            }

            using (var corrupt = new MemoryStream("not-a-zip"u8.ToArray()))
            {
                Check(await ScenePackageImport.TryReadMetadataAsync(corrupt) is null,
                    "TryReadMetadataAsync did not return null for a corrupted ZIP.");
            }

            Check(await PeekZipBytesAsync(zip => WriteZipEntry(zip, "Blobs/aa/" + new string('a', 64), "x"u8.ToArray())) is null,
                "TryReadMetadataAsync did not return null when scene.json is missing.");
            Check(await PeekZipBytesAsync(zip =>
            {
                WriteZipEntry(zip, "scene.json", "{\"Name\":\"Evil\"}"u8.ToArray());
                WriteZipEntry(zip, "../evil.txt", "escape"u8.ToArray());
            }) is null, "TryReadMetadataAsync did not reject path traversal entries.");
            Check(await PeekZipBytesAsync(zip => WriteZipEntry(zip, "scene.json", "{bad json"u8.ToArray())) is null,
                "TryReadMetadataAsync did not return null for invalid scene.json.");
            Check(await PeekZipBytesAsync(zip =>
            {
                var huge = new byte[(16 * 1024 * 1024) + 128];
                Array.Fill(huge, (byte)' ');
                WriteZipEntry(zip, "scene.json", huge);
            }) is null, "TryReadMetadataAsync did not reject oversized scene.json.");

            Check(!Directory.EnumerateFileSystemEntries(fixture.Service.ScenesPath)
                .Any(path => Path.GetFileName(path).StartsWith(".scene-import-", StringComparison.Ordinal)
                    || Path.GetFileName(path).StartsWith(".omls-stream-", StringComparison.Ordinal)),
                "TryReadMetadataAsync left temporary files on disk.");

            var singleWithMeta = ScenePackageImport.FormatConfirmationPrompt(
                [new ScenePackageImportCandidate<string>("a", "alpha.omls", metadata)]);
            Check(singleWithMeta.Message == "确定要导入场景“极光锁屏”吗？"
                && singleWithMeta.Detail.Contains("文件：alpha.omls", StringComparison.Ordinal)
                && singleWithMeta.Detail.Contains("作者：Alice", StringComparison.Ordinal)
                && singleWithMeta.Detail.Contains("包含天气与媒体卡片", StringComparison.Ordinal),
                "Single-candidate confirmation prompt omitted metadata details.");

            var singleFallback = ScenePackageImport.FormatConfirmationPrompt(
                [new ScenePackageImportCandidate<string>("b", "broken.omls", null)]);
            Check(singleFallback.Message == "确定要导入场景文件“broken.omls”吗？"
                && singleFallback.Detail == string.Empty,
                "Fallback confirmation prompt did not format filename-only text.");

            var sixCandidates = Enumerable.Range(1, 6)
                .Select(index => new ScenePackageImportCandidate<int>(
                    index,
                    $"scene-{index}.omls",
                    index == 1 ? new ScenePackageMetadata("首个场景", "", "") : null))
                .ToArray();
            var multiFive = ScenePackageImport.FormatConfirmationPrompt(sixCandidates.Take(5).ToArray());
            Check(multiFive.Message == "确定要导入这 5 个场景包吗？"
                && multiFive.Detail.Contains("• 首个场景（scene-1.omls）", StringComparison.Ordinal)
                && multiFive.Detail.Contains("• scene-5.omls", StringComparison.Ordinal)
                && !multiFive.Detail.Contains("其余", StringComparison.Ordinal),
                "Five-candidate confirmation prompt did not format all items.");

            var multiSix = ScenePackageImport.FormatConfirmationPrompt(sixCandidates);
            Check(multiSix.Message == "确定要导入这 6 个场景包吗？"
                && multiSix.Detail.Contains("• 首个场景（scene-1.omls）", StringComparison.Ordinal)
                && !multiSix.Detail.Contains("scene-6.omls", StringComparison.Ordinal)
                && multiSix.Detail.Contains("…以及其余 1 个文件", StringComparison.Ordinal),
                "Six-candidate confirmation prompt did not truncate beyond five entries.");

            static async Task<ScenePackageMetadata?> PeekZipBytesAsync(Action<ZipArchive> build)
            {
                using var stream = new MemoryStream();
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    build(zip);
                }

                stream.Position = 0;
                return await ScenePackageImport.TryReadMetadataAsync(stream);
            }
        });

        await runAsync("ScenePackageImportQueue preserves FIFO order per window, notifies listeners, and clears cleanly", () =>
        {
            var queue = new ScenePackageImportQueue();
            var window1 = new Window();
            var window2 = new Window();
            var notified = new List<Window>();
            queue.PendingChanged += (_, window) => notified.Add(window);

            var f1 = new StorageFile { Path = @"C:\Scenes\1.omls" };
            var f2 = new StorageFile { Path = @"C:\Scenes\2.omls" };
            var f3 = new StorageFile { Path = @"C:\Scenes\3.omls" };

            queue.Enqueue(window1, []);
            Check(!queue.HasPending(window1) && notified.Count == 0, "Empty batch modified queue state.");

            queue.Enqueue(window1, [f1]);
            queue.Enqueue(window2, [f3]);
            queue.Enqueue(window1, [f2]);
            Check(notified.Count == 3 && ReferenceEquals(notified[0], window1) && ReferenceEquals(notified[1], window2) && ReferenceEquals(notified[2], window1),
                "Queue notifications did not identify each target window.");
            Check(queue.HasPending(window1) && queue.HasPending(window2), "Queue did not report pending batches per window.");

            Check(queue.TryDequeue(window1, out var w1b1) && w1b1.SequenceEqual([f1]), "First dequeue for window1 failed.");
            Check(queue.TryDequeue(window1, out var w1b2) && w1b2.SequenceEqual([f2]), "Second dequeue for window1 broke FIFO order.");
            Check(!queue.HasPending(window1) && queue.HasPending(window2), "Dequeuing window1 affected window2.");

            queue.Clear(window2);
            Check(!queue.HasPending(window2) && !queue.TryDequeue(window2, out _), "Clear did not empty window2 queue.");
            return Task.CompletedTask;
        });

        await runAsync("Disabled features and their settings round-trip through save, duplicate, and .omls export/import", async () =>
        {
            using var fixture = new Fixture();
            var source = fixture.Service.Create("禁用特性测试");
            var layer = source.Layers[0];
            var component = new ComponentSettings
            {
                Id = TextComponent.Id,
                Name = "测试文本"
            };
            component.Features.Add(new FeatureInfo
            {
                Id = "omls.features.appearance.shadow",
                IsEnabled = false,
                Settings = new ShadowFeatureSettings
                {
                    BlurRadius = 24,
                    Opacity = 0.65,
                    OffsetX = 4,
                    OffsetY = 8
                }
            });
            layer.Children.Add(component);
            fixture.Service.QueueSave(source);
            fixture.Service.FlushPending();

            var loaded = fixture.Service.Load(source.SceneId);
            var loadedFeature = loaded.Layers[0].Children.Single(item => item.Name == "测试文本").Features.Single(feature => feature.Id == "omls.features.appearance.shadow");
            Check(!loadedFeature.IsEnabled
                && loadedFeature.GetSettings<ShadowFeatureSettings>() is { BlurRadius: 24, Opacity: 0.65, OffsetX: 4, OffsetY: 8 },
                "Disabled feature state or settings did not survive save/load.");

            var duplicated = fixture.Service.Duplicate(source.SceneId);
            var duplicatedFeature = duplicated.Layers[0].Children.Single(item => item.Name == "测试文本").Features.Single(feature => feature.Id == "omls.features.appearance.shadow");
            Check(!duplicatedFeature.IsEnabled
                && duplicatedFeature.GetSettings<ShadowFeatureSettings>() is { BlurRadius: 24, Opacity: 0.65 },
                "Disabled feature state or settings did not survive Duplicate.");

            using var archiveStream = new MemoryStream();
            await fixture.Service.ExportAsync(source.SceneId, archiveStream);
            archiveStream.Position = 0;
            var imported = await fixture.Service.ImportAsync(archiveStream);
            var importedFeature = imported.Layers[0].Children.Single(item => item.Name == "测试文本").Features.Single(feature => feature.Id == "omls.features.appearance.shadow");
            Check(!importedFeature.IsEnabled
                && importedFeature.GetSettings<ShadowFeatureSettings>() is { BlurRadius: 24, Opacity: 0.65, OffsetX: 4, OffsetY: 8 },
                "Disabled feature state or settings did not survive .omls export/import.");
        });

        await runAsync("Tree lock and visibility states default safely, persist through save/duplicate/import, propagate to descendants, and control Figma button slots", async () =>
        {
            using var legacyLayerStream = new MemoryStream("""{"Name":"旧图层","Children":[{"Id":"omls.components.text","Name":"旧文本"}]}"""u8.ToArray());
            var legacyLayer = ConfigureFileHelper.LoadConfigUnWrapped<LayerSettings>(legacyLayerStream);
            Check(legacyLayer is { IsVisible: true, IsLocked: false }
                && legacyLayer.Children.Single() is { IsVisible: true, IsLocked: false },
                "Legacy scene JSON did not default to visible and unlocked.");

            using var fixture = new Fixture();
            using var editor = fixture.Editor();
            var scene = fixture.Service.Create("锁定与显隐测试");
            var firstLayer = scene.Layers[0];
            var secondLayer = new LayerSettings { Name = "第二图层" };
            var textChild = new ComponentSettings { Id = TextComponent.Id, Name = "嵌套文本" };
            var container = new ComponentSettings
            {
                Id = ContainerComponent.Id,
                Name = "容器",
                Settings = new ContainerComponentSettings
                {
                    Children = [textChild]
                }
            };
            firstLayer.Children.Add(container);
            scene.Layers.Add(secondLayer);
            fixture.Service.QueueSave(scene);
            fixture.Service.FlushPending();

            editor.Open(scene.SceneId);
            var rootNode = editor.Roots[0];
            var firstLayerNode = rootNode.Children[0];
            var secondLayerNode = rootNode.Children.Last();
            firstLayer = (LayerSettings)firstLayerNode.Model;
            var containerNode = firstLayerNode.Children.Single(item => item.Title == "容器");
            container = (ComponentSettings)containerNode.Model;
            var textNode = containerNode.Children.Single(item => item.Title == "嵌套文本");
            textChild = (ComponentSettings)textNode.Model;

            Check(!rootNode.CanToggleState && !rootNode.ShowActionButtons,
                "Scene root exposed lock/visibility toggles initially.");
            rootNode.IsPointerOver = true;
            Check(!rootNode.ShowActionButtons && !rootNode.ShowLockButton && !rootNode.IsVisibilityButtonInteractive,
                "Hovering scene root exposed lock/visibility toggles.");
            rootNode.IsPointerOver = false;

            // 1) Default non-hovered state collapses right-side buttons.
            Check(containerNode is
            {
                CanToggleState: true,
                IsLocked: false,
                IsVisible: true,
                IsHidden: false,
                ShowActionButtons: false,
                ShowLockButton: false,
                IsVisibilityButtonInteractive: false,
                VisibilityButtonOpacity: 0.0,
                ContentOpacity: 1.0,
                LockIcon: Icon.LockOpen,
                VisibilityIcon: Icon.Eye,
                LockToolTip: "锁定",
                VisibilityToolTip: "隐藏"
            }, "Default tree node button state did not match Figma collapsed state.");

            // 2) Hovering reveals both lock and visibility buttons.
            containerNode.IsPointerOver = true;
            Check(containerNode is
            {
                ShowActionButtons: true,
                ShowLockButton: true,
                IsVisibilityButtonInteractive: true,
                VisibilityButtonOpacity: 1.0
            }, "Hovering tree node did not show both action buttons.");
            containerNode.IsPointerOver = false;

            var nodeStateEvents = 0;
            editor.NodeStateChanged += (_, _) => nodeStateEvents++;

            // 3) Locked-only + not hovered: lock button shows while visibility slot stays reserved (Opacity=0, non-hit-testable).
            containerNode.IsLocked = true;
            Check(nodeStateEvents == 1
                && containerNode is
                {
                    IsLocked: true,
                    IsEffectivelyLocked: true,
                    ShowActionButtons: true,
                    ShowLockButton: true,
                    IsVisibilityButtonInteractive: false,
                    VisibilityButtonOpacity: 0.0,
                    LockIcon: Icon.LockClosed,
                    LockToolTip: "解锁"
                }
                && textNode is
                {
                    IsLocked: false,
                    IsEffectivelyLocked: true
                }
                && !editor.CanSelectOnCanvas(container)
                && !editor.CanSelectOnCanvas(textChild),
                "Locking container did not update button slots, descendant lock state, or canvas selectability.");

            editor.Select(textChild);
            Check(!editor.CanResizeSelection, "Locked descendant remained resizable.");
            containerNode.IsLocked = false;
            Check(editor.CanResizeSelection && editor.CanSelectOnCanvas(textChild),
                "Unlocking container did not restore descendant editability.");

            // 4) Hidden-only + not hovered: lock slot collapses so eye-off stays pinned to the right edge.
            firstLayerNode.IsHidden = true;
            Check(firstLayerNode is
            {
                IsVisible: false,
                IsHidden: true,
                IsEffectivelyHidden: true,
                IsEffectivelyVisible: false,
                ContentOpacity: 0.45,
                ShowActionButtons: true,
                ShowLockButton: false,
                IsVisibilityButtonInteractive: true,
                VisibilityButtonOpacity: 1.0,
                VisibilityIcon: Icon.EyeOff,
                VisibilityToolTip: "显示"
            }
            && containerNode is
            {
                IsVisible: true,
                IsHidden: false,
                IsEffectivelyHidden: true,
                IsEffectivelyVisible: false,
                ContentOpacity: 0.45
            }
            && textNode is
            {
                IsVisible: true,
                IsEffectivelyHidden: true,
                ContentOpacity: 0.45
            }
            && !editor.CanSelectOnCanvas(firstLayer)
            && !editor.CanSelectOnCanvas(container)
            && !editor.CanSelectOnCanvas(textChild),
                "Hiding layer did not collapse lock slot, preserve child IsVisible, or dim/block descendants.");

            // GetCanvasLayer skips locked/hidden first layer when root is selected.
            editor.Select(rootNode.Model);
            Check(ReferenceEquals(editor.GetCanvasLayer(null), secondLayerNode),
                "GetCanvasLayer did not skip hidden first layer.");
            firstLayerNode.IsHidden = false;
            firstLayerNode.IsLocked = true;
            Check(ReferenceEquals(editor.GetCanvasLayer(null), secondLayerNode),
                "GetCanvasLayer did not skip locked first layer.");

            // Persistence across save/load, duplicate, and .omls export/import.
            containerNode.IsHidden = true;
            fixture.Service.FlushPending();
            var reloaded = fixture.Service.Load(scene.SceneId);
            Check(reloaded.Layers[0] is { IsLocked: true, IsVisible: true }
                && reloaded.Layers[0].Children.Single(c => c.Name == "容器") is { IsLocked: false, IsVisible: false }
                && reloaded.Layers[0].Children.Single(c => c.Name == "容器").GetSettings<ContainerComponentSettings>().Children[0] is { IsLocked: false, IsVisible: true },
                "Layer/component lock and visibility states did not persist across save and load.");

            var duplicated = fixture.Service.Duplicate(scene.SceneId);
            Check(duplicated.Layers[0] is { IsLocked: true, IsVisible: true }
                && duplicated.Layers[0].Children.Single(c => c.Name == "容器") is { IsVisible: false },
                "Lock/visibility states did not survive Duplicate.");

            using var archiveStream = new MemoryStream();
            await fixture.Service.ExportAsync(scene.SceneId, archiveStream);
            archiveStream.Position = 0;
            var imported = await fixture.Service.ImportAsync(archiveStream);
            Check(imported.Layers[0] is { IsLocked: true, IsVisible: true }
                && imported.Layers[0].Children.Single(c => c.Name == "容器") is { IsVisible: false },
                "Lock/visibility states did not survive .omls export/import.");
        });
    }

    private static Task<SceneSettings> ImportArchiveBytesAsync(ISceneService service, Action<ZipArchive> build)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            build(zip);
        }

        stream.Position = 0;
        return service.ImportAsync(stream);
    }

    private static void WriteZipEntry(ZipArchive archive, string name, byte[] data)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static async Task ThrowsAsync<T>(Func<Task> action)
        where T : Exception
    {
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }

        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private sealed class NonSeekableReadStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class AsyncYieldingReadStream(Stream inner, bool canSeek) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => canSeek;
        public override bool CanWrite => false;
        public override long Length => canSeek ? inner.Length : throw new NotSupportedException();
        public override long Position
        {
            get => canSeek ? inner.Position : throw new NotSupportedException();
            set => inner.Position = canSeek ? value : throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.Run(() => inner.Read(buffer, offset, count), cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(Task.Run(() => inner.Read(buffer.Span), cancellationToken));

        public override long Seek(long offset, SeekOrigin origin) => canSeek ? inner.Seek(offset, origin) : throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SingleThreadSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        internal SingleThreadSynchronizationContext()
        {
            _thread = new Thread(Pump)
            {
                IsBackground = true,
                Name = "TestUiThread"
            };
            _thread.Start();
        }

        internal int ManagedThreadId => _thread.ManagedThreadId;

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add((d, state));
            }
            catch (InvalidOperationException)
            {
            }
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
            {
                d(state);
                return;
            }

            using var completed = new ManualResetEventSlim();
            Exception? error = null;
            Post(_ =>
            {
                try
                {
                    d(state);
                }
                catch (Exception exception)
                {
                    error = exception;
                }
                finally
                {
                    completed.Set();
                }
            }, null);
            completed.Wait();
            if (error != null)
            {
                ExceptionDispatchInfo.Capture(error).Throw();
            }
        }

        internal Task RunAsync(Func<Task> action)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    await action();
                    tcs.TrySetResult();
                }
                catch (Exception exception)
                {
                    tcs.TrySetException(exception);
                }
            }, null);
            return tcs.Task;
        }

        private void Pump()
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            if (Environment.CurrentManagedThreadId != _thread.ManagedThreadId)
            {
                _thread.Join();
            }

            _queue.Dispose();
        }
    }

    internal sealed class Fixture : IDisposable
    {
        internal SettingsService Settings
        {
            get;
        }
        internal SceneService Service
        {
            get;
        }
        internal SceneBlobStorageService Blobs
        {
            get;
        }
        internal ComponentRegistryService Registry
        {
            get;
        }

        private readonly ServiceProvider _provider;
        internal IServiceProvider Services => _provider;
        internal Fixture(Action<IServiceCollection>? configureServices = null)
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            var path = ApplicationData.Current.LocalFolder.Path;
            Settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(path, "Settings.json"));
            Settings.LoadSettingsAsync().GetAwaiter().GetResult();
            Service = new SceneService(Settings, NullLogger<SceneService>.Instance, path);
            Service.Initialize();
            Blobs = new SceneBlobStorageService(Service);
            var services = new ServiceCollection();
            OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions.AddComponent<TextComponent>(services);
            OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions.AddComponent<ClockComponent>(services);
            OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions.AddComponent<DateComponent>(services);
            OhMyLockScreen.Shared.Extensions.Scene.ComponentRegistryExtensions.AddComponent<ContainerComponent>(services);
            configureServices?.Invoke(services);
            _provider = services.BuildServiceProvider();
            Registry = _provider.GetRequiredService<ComponentRegistryService>();
        }

        internal SceneEditorViewModel Editor(IPrimaryDisplayService? primaryDisplay = null) =>
            new(Service, Blobs, Settings, Registry, primaryDisplay);
        internal SceneManagerViewModel Manager() => new(Service, Blobs);
        public void Dispose()
        {
            Service.Dispose();
            Settings.Dispose();
            _provider.Dispose();
        }
    }

    private sealed class FakePrimaryDisplayService(int width, int height) : IPrimaryDisplayService
    {
        public int Width { get; set; } = width;
        public int Height { get; set; } = height;

        public (int Width, int Height) GetPrimaryLogicalResolution() => (Width, Height);
    }

    private static void RunCanvasViewport(Action<string, Action> run)
    {
        run("Editor canvas resolution presets, aspect ratio labels, and persisted selection survive reload and invalid fallbacks", () =>
        {
            Check(EditorCanvasViewport.ResolutionPresets.Count == 19,
                $"Expected 19 resolution presets matching Figma, got {EditorCanvasViewport.ResolutionPresets.Count}.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(2560, 1440) == "屏幕大小 (2560×1440 16:9)",
                "2560x1440 screen label did not match Figma format.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(1366, 768) == "屏幕大小 (1366×768 16:9)",
                "1366x768 screen label did not recognize 16:9.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(1707, 960) == "屏幕大小 (1707×960 16:9)",
                "1707x960 (2560x1440 at 150% DPI) did not recognize 16:9.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(2560, 1080) == "屏幕大小 (2560×1080 21:9)",
                "2560x1080 did not recognize 21:9.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(3440, 1440) == "屏幕大小 (3440×1440 21:9)",
                "3440x1440 did not recognize 21:9.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(5120, 1440) == "屏幕大小 (5120×1440 32:9)",
                "5120x1440 did not recognize 32:9.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(1080, 1920) == "屏幕大小 (1080×1920 9:16)",
                "1080x1920 did not recognize portrait 9:16.");
            Check(EditorCanvasViewport.FormatScreenResolutionLabel(1000, 777) == "屏幕大小 (1000×777)",
                "Non-standard ratio should omit overly large reduced fraction.");

            Check(EditorCanvasViewport.ParseResolutionSetting(null) == (EditorCanvasResolutionMode.Screen, null)
                && EditorCanvasViewport.ParseResolutionSetting("fit") == (EditorCanvasResolutionMode.Fit, null)
                && EditorCanvasViewport.ParseResolutionSetting("unknown-9999x1") == (EditorCanvasResolutionMode.Screen, null),
                "Resolution setting parser failed fallback or fit checks.");

            var parsedPreset = EditorCanvasViewport.ParseResolutionSetting("3840×2160");
            Check(parsedPreset.Mode == EditorCanvasResolutionMode.Preset
                && parsedPreset.Preset is { Width: 3840, Height: 2160, AspectLabel: "16:9" },
                "Resolution parser did not accept normalized preset id.");

            using var fixture = new Fixture();
            var fakeDisplay = new FakePrimaryDisplayService(2560, 1440);
            using (var editor = fixture.Editor(fakeDisplay))
            {
                Check(editor.ResolutionMode == EditorCanvasResolutionMode.Screen
                    && editor.LogicalCanvasSize == new Size(2560, 1440)
                    && editor.ResolutionButtonLabel == "屏幕大小 (2560×1440 16:9)"
                    && editor.IsAutoZoom,
                    "Editor did not default to primary logical screen resolution and auto zoom.");

                editor.SelectResolutionPresetById("1920x1080");
                Check(editor.ResolutionMode == EditorCanvasResolutionMode.Preset
                    && editor.LogicalCanvasSize == new Size(1920, 1080)
                    && fixture.Settings.Settings.EditorCanvasResolution == "1920x1080",
                    "Selecting resolution preset did not update ViewModel or Settings.");

                editor.SelectFitResolution();
                Check(editor.IsFitResolution
                    && editor.LogicalCanvasSize == null
                    && fixture.Settings.Settings.EditorCanvasResolution == "fit",
                    "Selecting Fit resolution did not update ViewModel or Settings.");
            }

            fixture.Settings.ReloadSettings();
            using (var reopened = fixture.Editor(fakeDisplay))
            {
                Check(reopened.ResolutionMode == EditorCanvasResolutionMode.Fit && reopened.IsFitResolution,
                    "Fit resolution choice was not persisted across Settings reload.");

                reopened.SelectResolutionPresetById("3440x1440");
            }

            fixture.Settings.ReloadSettings();
            using (var reopenedPreset = fixture.Editor(fakeDisplay))
            {
                Check(reopenedPreset.ResolutionMode == EditorCanvasResolutionMode.Preset
                    && reopenedPreset.SelectedResolutionPreset?.Id == "3440x1440"
                    && reopenedPreset.LogicalCanvasSize == new Size(3440, 1440),
                    "Preset resolution choice was not persisted across Settings reload.");

                reopenedPreset.SelectScreenResolution();
                fakeDisplay.Width = 1920;
                fakeDisplay.Height = 1200;
                reopenedPreset.RefreshPrimaryScreenSize();
                Check(reopenedPreset.LogicalCanvasSize == new Size(1920, 1200)
                    && reopenedPreset.ScreenResolutionOptionLabel == "屏幕大小 (1920×1200 16:10)",
                    "Refreshing primary screen size did not update Screen resolution label or size.");
            }
        });

        run("Auto zoom respects 24px padding, 100% max cap, 10% floor, and anchor zoom preserves pointer pixel without drift", () =>
        {
            var autoLargeViewport = EditorCanvasViewport.ComputeAutoZoom(new Size(3000, 2000), new Size(1920, 1080));
            Check(autoLargeViewport == 1.0,
                $"Auto zoom exceeded 100% cap: {autoLargeViewport}.");

            var autoFit = EditorCanvasViewport.ComputeAutoZoom(new Size(1248, 948), new Size(2560, 1440));
            // Available width = 1248 - 48 = 1200; 1200 / 2560 = 0.46875.
            Check(Math.Abs(autoFit - 0.46875) < 1e-9,
                $"Auto zoom with 24px padding expected 0.46875, got {autoFit}.");

            var autoFloor = EditorCanvasViewport.ComputeAutoZoom(new Size(200, 100), new Size(5120, 1440));
            Check(autoFloor == EditorCanvasViewport.MinZoom,
                $"Auto zoom did not clamp to 10% floor: {autoFloor}.");

            var viewport = new Size(1200, 800);
            var canvas = new Size(1920, 1080);
            var z0 = 0.5;
            var pan0 = new Point(40, -30);
            var anchor = new Point(820, 260);
            var (_, _, stageBefore) = EditorCanvasViewport.ComputeStageTransform(viewport, canvas, z0, pan0);
            var localX = (anchor.X - stageBefore.X) / z0;
            var localY = (anchor.Y - stageBefore.Y) / z0;

            var (z1, pan1) = EditorCanvasViewport.ZoomAroundPoint(z0, 2.0, pan0, anchor, viewport, canvas);
            var (_, _, stageAfter) = EditorCanvasViewport.ComputeStageTransform(viewport, canvas, z1, pan1);
            var mappedAnchorX = stageAfter.X + localX * z1;
            var mappedAnchorY = stageAfter.Y + localY * z1;
            Check(Math.Abs(mappedAnchorX - anchor.X) < 1e-6 && Math.Abs(mappedAnchorY - anchor.Y) < 1e-6,
                $"Anchor pixel drifted during zoom: ({mappedAnchorX}, {mappedAnchorY}) vs ({anchor.X}, {anchor.Y}).");

            var (clampedMaxZoom, clampedMaxPan) = EditorCanvasViewport.ZoomAroundPoint(5.0, 6.5, pan1, anchor, viewport, canvas);
            Check(clampedMaxZoom == EditorCanvasViewport.MaxZoom && clampedMaxPan == pan1,
                "Zooming past 500% boundary introduced pan drift.");

            var (clampedMinZoom, clampedMinPan) = EditorCanvasViewport.ZoomAroundPoint(0.1, 0.05, new Point(10, 5), anchor, viewport, canvas);
            Check(clampedMinZoom == EditorCanvasViewport.MinZoom && clampedMinPan == new Point(10, 5),
                "Zooming below 10% boundary introduced pan drift.");

            var farPan = EditorCanvasViewport.ClampPan(new Point(99999, -99999), viewport, canvas, 1.0);
            var (_, _, clampedRect) = EditorCanvasViewport.ComputeStageTransform(viewport, canvas, 1.0, farPan);
            Check(clampedRect.X <= viewport.Width - EditorCanvasViewport.MinVisibleCanvasPx + 1e-6
                && clampedRect.Y + clampedRect.Height >= EditorCanvasViewport.MinVisibleCanvasPx - 1e-6,
                "ClampPan allowed canvas to be dragged out of visible bounds.");

            Check(EditorCanvasViewport.StepZoomIn(0.49) == 0.50
                && EditorCanvasViewport.StepZoomIn(0.50) == 0.75
                && EditorCanvasViewport.StepZoomIn(5.00) == 5.00
                && EditorCanvasViewport.StepZoomOut(0.51) == 0.50
                && EditorCanvasViewport.StepZoomOut(0.50) == 0.25
                && EditorCanvasViewport.StepZoomOut(0.10) == 0.10,
                "Zoom step navigation did not match Figma preset stops.");
        });

        run("SceneEditorViewModel gates canvas resolution and zoom by tab and fit mode, and resets zoom on scene open", () =>
        {
            using var fixture = new Fixture();
            var secondScene = fixture.Service.Create("第二场景");
            var fakeDisplay = new FakePrimaryDisplayService(2560, 1440);
            using var editor = fixture.Editor(fakeDisplay);
            editor.Open(fixture.Service.ActiveSceneId);
            editor.SetViewportSize(new Size(1248, 948));

            // Home tab: toolbar and fixed canvas are hidden/inactive.
            Check(editor.ActiveTab == SceneEditorTab.Home
                && !editor.ShowCanvasToolbarControls
                && !editor.IsFixedCanvasActive
                && !editor.CanAdjustZoom,
                "Home tab unexpectedly enabled canvas toolbar or zoom.");

            editor.ZoomIn();
            editor.PanBy(100, 50);
            Check(editor.IsAutoZoom && editor.PanOffset == default,
                "Zoom/pan operated while not on Components tab.");

            // Components tab: toolbar & fixed canvas active, auto zoom computes with 24px padding.
            editor.ActiveTab = SceneEditorTab.Components;
            Check(editor.ShowCanvasToolbarControls
                && editor.IsFixedCanvasActive
                && editor.CanAdjustZoom
                && editor.IsAutoZoom
                && Math.Abs(editor.EffectiveZoom - 0.46875) < 1e-9
                && editor.ZoomButtonLabel == "47%",
                "Components tab did not activate fixed canvas or compute auto zoom.");

            editor.SelectZoomPreset(2.0);
            editor.PanBy(80, -40);
            Check(!editor.IsAutoZoom
                && editor.EffectiveZoom == 2.0
                && editor.ZoomButtonLabel == "200%"
                && editor.PanOffset == new Point(80, -40),
                "Manual zoom or pan did not update ViewModel.");

            // Switch to Background tab and back to Components: preserves fixed canvas state when returning.
            editor.ActiveTab = SceneEditorTab.Background;
            Check(!editor.ShowCanvasToolbarControls && !editor.IsFixedCanvasActive && !editor.CanAdjustZoom,
                "Background tab did not disable fixed canvas or hide toolbar.");

            editor.ActiveTab = SceneEditorTab.Components;
            Check(editor.IsFixedCanvasActive && editor.EffectiveZoom == 2.0 && editor.PanOffset == new Point(80, -40),
                "Returning to Components tab did not restore manual zoom and pan.");

            editor.ResetZoom();
            Check(editor.IsAutoZoom && editor.PanOffset == default && Math.Abs(editor.EffectiveZoom - 0.46875) < 1e-9,
                "ResetZoom did not restore auto zoom and centered pan.");

            // Fit mode disables zoom and pan.
            editor.SelectFitResolution();
            Check(editor.IsFitResolution && !editor.IsFixedCanvasActive && !editor.CanAdjustZoom && editor.EffectiveZoom == 1.0,
                "Fit resolution did not disable zoom and pan.");
            editor.SelectZoomPreset(2.5);
            editor.PanBy(50, 50);
            Check(editor.EffectiveZoom == 1.0 && editor.PanOffset == default,
                "Fit resolution accepted zoom or pan commands.");

            // Opening another scene resets zoom/pan to Auto while preserving remembered resolution.
            editor.SelectResolutionPresetById("1920x1080");
            editor.SelectZoomPreset(3.0);
            editor.PanBy(30, 20);
            editor.Open(secondScene.SceneId);
            Check(editor.ResolutionMode == EditorCanvasResolutionMode.Preset
                && editor.SelectedResolutionPreset?.Id == "1920x1080"
                && editor.IsAutoZoom
                && editor.PanOffset == default,
                "Opening another scene did not reset zoom/pan or lost remembered resolution.");

            // Viewport transition curve, interpolation, anchor invariance, interruptible retargeting, and Animate signals.
            Check(EditorCanvasViewportTransition.DurationMilliseconds == 167.0
                && EditorCanvasViewportTransition.EvaluateDecelerateEase(0) == 0
                && EditorCanvasViewportTransition.EvaluateDecelerateEase(-0.1) == 0
                && EditorCanvasViewportTransition.EvaluateDecelerateEase(1) == 1
                && EditorCanvasViewportTransition.EvaluateDecelerateEase(1.2) == 1
                && Math.Abs(EditorCanvasViewportTransition.EvaluateDecelerateEase(0.125) - 0.5) < 1e-12
                && EditorCanvasViewportTransition.EvaluateDecelerateEase(0.5) > 0.85,
                "EditorCanvasViewportTransition curve did not match cubic-bezier(0, 0, 0, 1) over 167 ms.");

            var transition = new EditorCanvasViewportTransition();
            transition.SnapTo(1.0, new Point(10, 20));
            transition.AnimateTo(1.0, new Point(110, -80));
            Check(transition.IsAnimating && transition.CurrentPan == new Point(10, 20),
                "Pan transition did not initialize from start offset.");
            Check(transition.Advance(50)
                && transition.IsAnimating
                && transition.CurrentZoom == 1.0
                && transition.CurrentPan.X > 10 && transition.CurrentPan.X < 110
                && transition.CurrentPan.Y < 20 && transition.CurrentPan.Y > -80,
                "Pan transition did not interpolate smoothly at mid-flight.");
            Check(!transition.Advance(117)
                && !transition.IsAnimating
                && transition.CurrentPan == new Point(110, -80),
                "Pan transition did not snap to exact target at 167 ms.");

            var stageViewport = new Size(1248, 948);
            var stageLogical = new Size(1920, 1080);
            var stageAnchor = new Point(420, 310);
            const double startZoom = 0.5;
            var startPan = new Point(12, -18);
            var (tx0, ty0, _) = EditorCanvasViewport.ComputeStageTransform(stageViewport, stageLogical, startZoom, startPan);
            var canvasAnchorX = (stageAnchor.X - tx0) / startZoom;
            var canvasAnchorY = (stageAnchor.Y - ty0) / startZoom;

            void CheckAnchorStationary(string stepLabel)
            {
                var (tx, ty, _) = EditorCanvasViewport.ComputeStageTransform(
                    stageViewport,
                    stageLogical,
                    transition.CurrentZoom,
                    transition.CurrentPan);
                var mappedX = tx + (canvasAnchorX * transition.CurrentZoom);
                var mappedY = ty + (canvasAnchorY * transition.CurrentZoom);
                Check(Math.Abs(mappedX - stageAnchor.X) < 1e-9 && Math.Abs(mappedY - stageAnchor.Y) < 1e-9,
                    $"Anchor drifted during {stepLabel}: ({mappedX}, {mappedY}) != ({stageAnchor.X}, {stageAnchor.Y}).");
            }

            var (zoomTarget1, panTarget1) = EditorCanvasViewport.ZoomAroundPoint(
                startZoom,
                1.25,
                startPan,
                stageAnchor,
                stageViewport,
                stageLogical);
            transition.SnapTo(startZoom, startPan);
            transition.AnimateTo(zoomTarget1, panTarget1);
            Check(transition.Advance(20) && transition.IsAnimating, "Zoom transition did not remain active at 20 ms.");
            CheckAnchorStationary("zoom frame 20 ms");
            Check(transition.Advance(40) && transition.IsAnimating, "Zoom transition did not remain active at 60 ms.");
            CheckAnchorStationary("zoom frame 60 ms");

            // Retarget mid-flight around the same anchor; remaining frames must keep the anchor stationary.
            var (zoomTarget2, panTarget2) = EditorCanvasViewport.ZoomAroundPoint(
                zoomTarget1,
                2.5,
                panTarget1,
                stageAnchor,
                stageViewport,
                stageLogical);
            transition.AnimateTo(zoomTarget2, panTarget2);
            Check(transition.IsAnimating, "Retargeted zoom transition did not stay active.");
            Check(transition.Advance(30) && transition.IsAnimating, "Retargeted zoom did not remain active at 30 ms.");
            CheckAnchorStationary("retargeted frame 30 ms");
            Check(transition.Advance(50) && transition.IsAnimating, "Retargeted zoom did not remain active at 80 ms.");
            CheckAnchorStationary("retargeted frame 80 ms");
            Check(!transition.Advance(90)
                && !transition.IsAnimating
                && Math.Abs(transition.CurrentZoom - zoomTarget2) < 1e-9
                && Math.Abs(transition.CurrentPan.X - panTarget2.X) < 1e-9
                && Math.Abs(transition.CurrentPan.Y - panTarget2.Y) < 1e-9,
                "Retargeted zoom transition did not complete at exact second target.");
            CheckAnchorStationary("retargeted completion");

            transition.AnimateTo(1.5, new Point(0, 0));
            transition.SnapTo(1.5, new Point(0, 0));
            Check(!transition.IsAnimating && transition.CurrentZoom == 1.5 && transition.CurrentPan == default,
                "SnapTo did not cancel active viewport transition.");

            var animateSignals = new List<bool>();
            editor.CanvasViewportChanged += (_, args) => animateSignals.Add(args.Animate);
            editor.ActiveTab = SceneEditorTab.Components;
            editor.PanBy(40, 20, animate: true);
            editor.PanBy(-10, -5);
            editor.ZoomAtPoint(1.5, new Point(400, 300), animate: true);
            editor.ZoomIn(animate: true);
            editor.ZoomOut(animate: true);
            editor.SelectZoomPreset(2.0, animate: true);
            editor.ResetZoom(animate: true);
            editor.SetViewportSize(new Size(1100, 800));
            editor.SelectResolutionPresetById("2560x1440");
            Check(animateSignals.SequenceEqual([true, false, true, true, true, true, true, false, false]),
                $"CanvasViewportChanged Animate sequence mismatch: [{string.Join(", ", animateSignals)}]");
        });
    }
}
