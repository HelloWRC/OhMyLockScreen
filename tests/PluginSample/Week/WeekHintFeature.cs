using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Attributes.FeatureHost;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Week;

[FeatureInfo("dev.example.week.hint", "悬停显示本周周数")]
public sealed class WeekHintFeature : FeatureBase<ComponentPresenter>
{
    private ComponentPresenter? _presenter;
    private string? _hint;

    public override void Attach(ComponentPresenter target)
    {
        Detach();
        if (target.ReadLocalValue(ToolTipService.ToolTipProperty) == DependencyProperty.UnsetValue)
        {
            _presenter = target;
            _hint = IAppHost.GetRequiredService<WeekFormatter>().Current;
            ToolTipService.SetToolTip(target, _hint);
        }
    }

    public override void Detach()
    {
        if (_presenter != null && Equals(ToolTipService.GetToolTip(_presenter), _hint))
        {
            _presenter.ClearValue(ToolTipService.ToolTipProperty);
        }
        _presenter = null;
        _hint = null;
    }
}
