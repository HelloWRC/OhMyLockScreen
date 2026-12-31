using OhMyLockScreen.Shared.Controls.Editing;

namespace Week;

public abstract class BadgeOpacityEditorBase : PropertyEditorBase<double>;

public sealed partial class BadgeOpacityEditor : BadgeOpacityEditorBase
{
    public BadgeOpacityEditor() => InitializeComponent();
}
