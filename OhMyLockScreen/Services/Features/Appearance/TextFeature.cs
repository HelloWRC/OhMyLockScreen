using System.Reactive.Disposables;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Attributes.FeatureHost;
using OhMyLockScreen.Shared.Helpers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Services.Features.Appearance;

[FeatureInfo(Id, "文本")]
public sealed class TextFeature : FeatureBase<FrameworkElement, TextFeatureSettings>
{
    public const string Id = "omls.features.appearance.text";
    private CompositeDisposable? _bindings;

    public override void Attach(FrameworkElement target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Detach();
        Target = target;
        var bindings = _bindings = new CompositeDisposable();

        try
        {
            var text = TextStyleTargetHelper.ResolveTextElement(target);
            // UWP 只按文本元素的本地字距排版。先设置子元素、最后释放，避免继承值相同时丢失分段绑定通知。
            var targetBindings = new CompositeDisposable();
            bindings.Add(targetBindings);
            if (text != null && !ReferenceEquals(text, target)
                && TextStyleTargetHelper.GetFontProperties(text) is { } textProperties)
            {
                BindMetrics(bindings, text, textProperties);
            }

            if (TextStyleTargetHelper.GetFontProperties(target) is { } properties)
            {
                BindMetrics(targetBindings, target, properties);
                targetBindings.Add(DependencyPropertyBindingHelper.Bind(Settings, source => source.FontStyle, target, properties.Style));
            }

            var (height, strategy, alignment, decorations) = text switch
            {
                TextBlock => (TextBlock.LineHeightProperty, TextBlock.LineStackingStrategyProperty,
                    TextBlock.TextAlignmentProperty, TextBlock.TextDecorationsProperty),
                RichTextBlock => (RichTextBlock.LineHeightProperty, RichTextBlock.LineStackingStrategyProperty,
                    RichTextBlock.TextAlignmentProperty, null),
                ContentPresenter => (ContentPresenter.LineHeightProperty, ContentPresenter.LineStackingStrategyProperty,
                    null, null),
                _ => ((DependencyProperty?)null, null, null, null)
            };

            if (text != null && height != null && strategy != null)
            {
                bindings.Add(DependencyPropertyBindingHelper.Bind(Settings, source => source.LineHeight, text, height));
                bindings.Add(DependencyPropertyBindingHelper.Bind(Settings, source => source.LineHeight, text, strategy,
                    value => value == 0 ? LineStackingStrategy.MaxHeight : LineStackingStrategy.BlockLineHeight));
            }

            if (text != null && alignment != null)
            {
                bindings.Add(DependencyPropertyBindingHelper.Bind(Settings, source => source.TextAlignment, text, alignment));
            }

            if (text != null && decorations != null)
            {
                bindings.Add(DependencyPropertyBindingHelper.Bind(Settings, source => source.Decorations, text, decorations));
            }
        }
        catch
        {
            Detach();
            throw;
        }
    }

    private void BindMetrics(CompositeDisposable bindings, FrameworkElement target, TextStyleTargetHelper.FontProperties properties)
    {
        bindings.Add(DependencyPropertyBindingHelper.Bind(Settings, source => source.FontSize, target, properties.Size));
        bindings.Add(DependencyPropertyBindingHelper.Bind(Settings, source => source.CharacterSpacing, target, properties.Spacing));
    }

    public override void Detach()
    {
        _bindings?.Dispose();
        _bindings = null;
        Target = null;
    }

    protected override void OnSettingsChanged()
    {
        if (Target is { } target)
        {
            Attach(target);
        }
    }
}
