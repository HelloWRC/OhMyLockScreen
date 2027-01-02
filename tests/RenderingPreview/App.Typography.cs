using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace RenderingPreview;

public sealed partial class App
{
    private static async Task VerifyCharacterSpacingAsync()
    {
        var window = Window.Current;
        var previous = window.Content;
        var root = LoadTemplate<Grid>("Presenters");
        var presenter = root.Children.OfType<ComponentPresenter>().Single();
        presenter.HorizontalAlignment = HorizontalAlignment.Left;
        var style = new TextFeatureSettings { FontSize = 36, CharacterSpacing = 125 };
        var feature = new FeatureInfo { Id = TextFeature.Id, Settings = style };
        var clock = new ClockComponentSettings { ShowSeconds = true, FlashSeparator = false };
        presenter.Settings = new ComponentSettings
        {
            Id = ClockComponent.Id,
            Settings = clock,
            Features = [feature]
        };

        try
        {
            window.Content = root;
            await WaitUntilAsync(() => presenter.Content is ClockComponent && presenter.ActualWidth > 0, "Clock measured");
            var content = (ClockComponent)presenter.Content;
            var hours = (TextBlock)content.TextElement;
            var minutes = (TextBlock)content.FindName("MinutesContent");
            var separator = (TextBlock)content.FindName("MinuteSeparator");
            var initial = hours.ActualWidth;
            style.CharacterSpacing = 0;
            await WaitUntilAsync(() => hours.ActualWidth < initial - 1, "Initial clock spacing changes glyph layout");
            var normal = content.ActualWidth;
            style.CharacterSpacing = 250;
            await WaitUntilAsync(() => content.ActualWidth > normal + 45, "Spacing expands digits and separators");
            style.FontSize = 20;
            await WaitUntilAsync(() => separator.Margin.Left == 5 && separator.Margin.Right == 5,
                "Separator spacing follows the effective font size");
            clock.ShowHours = false;
            feature.IsEnabled = false;
            await WaitUntilAsync(() => minutes.CharacterSpacing == 0, "Removing the text feature restores spacing");
            feature.IsEnabled = true;
            await WaitUntilAsync(() => minutes.CharacterSpacing == 250, "Reattaching with hidden hours restores spacing");

            style.FontSize = 36;
            style.CharacterSpacing = 0;
            presenter.Settings = new ComponentSettings
            {
                Id = TextComponent.Id,
                Settings = new TextComponentSettings { Text = "ABCDE" },
                Features = [feature]
            };
            await WaitUntilAsync(() => presenter.Content is TextComponent { TextElement.ActualWidth: > 0 }, "Text measured");
            var text = ((TextComponent)presenter.Content).TextElement;
            var width = text.ActualWidth;
            style.CharacterSpacing = -40;
            await WaitUntilAsync(() => text.ActualWidth < width - 2, "Negative spacing narrows a text component");

            var countdown = new CountdownComponentSettings { EventName = "ABCDE", CustomizeEventNameText = false };
            style.CharacterSpacing = 250;
            presenter.Settings = new ComponentSettings
            {
                Id = CountdownComponent.Id,
                Settings = countdown,
                Features = [feature]
            };
            await WaitUntilAsync(() => presenter.Content is CountdownComponent, "Countdown loaded");
            var label = (TextBlock)((CountdownComponent)presenter.Content).FindName("EventText");
            await WaitUntilAsync(() => label.ActualWidth > width + 20, "Countdown uses the same glyph spacing");
            countdown.CustomizeEventNameText = true;
            Require(label.CharacterSpacing == 0, "Independent countdown style resets spacing");
            countdown.CustomizeEventNameText = false;
            Require(label.CharacterSpacing == 250, "Countdown restores inherited style");
            Log("Clock segments, text and countdown follow character spacing");
        }
        finally
        {
            window.Content = previous;
        }
    }
}
