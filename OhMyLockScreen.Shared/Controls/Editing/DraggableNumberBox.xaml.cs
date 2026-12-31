using System.Globalization;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace OhMyLockScreen.Shared.Controls.Editing;

public sealed partial class DraggableNumberBox : UserControl, IPropertyEditor
{
    private Pointer? _pointer;
    private double _lastX;
    private double _dragValue;
    private double _startValue;
    private bool _dragging;
    private bool _hover;
    private bool _editing;
    private string _originalText = "";
    private CoreCursor? _previousCursor;

    public DraggableNumberBox()
    {
        InitializeComponent();
        IsEnabledChanged += (_, _) => Render();
        Render();
    }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(0d, OnChanged));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(double.NaN, OnChanged));

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(double.NaN, OnChanged));

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(1d, OnChanged));

    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    public static readonly DependencyProperty MultiplierProperty = DependencyProperty.Register(
        nameof(Multiplier), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(1d, OnChanged));

    public double Multiplier
    {
        get => (double)GetValue(MultiplierProperty);
        set => SetValue(MultiplierProperty, value);
    }

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(DraggableNumberBox), new PropertyMetadata("", OnChanged));

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    public static readonly DependencyProperty PrecisionProperty = DependencyProperty.Register(
        nameof(Precision), typeof(int), typeof(DraggableNumberBox), new PropertyMetadata(3, OnChanged));

    public int Precision
    {
        get => (int)GetValue(PrecisionProperty);
        set => SetValue(PrecisionProperty, value);
    }

    public static readonly DependencyProperty DragPrecisionProperty = DependencyProperty.Register(
        nameof(DragPrecision), typeof(int), typeof(DraggableNumberBox), new PropertyMetadata(-1));

    public int DragPrecision
    {
        get => (int)GetValue(DragPrecisionProperty);
        set => SetValue(DragPrecisionProperty, value);
    }

    public static readonly DependencyProperty SensitivityProperty = DependencyProperty.Register(
        nameof(Sensitivity), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(double.NaN, OnChanged));

    public double Sensitivity
    {
        get => (double)GetValue(SensitivityProperty);
        set => SetValue(SensitivityProperty, value);
    }

    public static readonly DependencyProperty SliderMinimumProperty = DependencyProperty.Register(
        nameof(SliderMinimum), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(double.NaN, OnChanged));

    public double SliderMinimum
    {
        get => (double)GetValue(SliderMinimumProperty);
        set => SetValue(SliderMinimumProperty, value);
    }

    public static readonly DependencyProperty SliderMaximumProperty = DependencyProperty.Register(
        nameof(SliderMaximum), typeof(double), typeof(DraggableNumberBox), new PropertyMetadata(double.NaN, OnChanged));

    public double SliderMaximum
    {
        get => (double)GetValue(SliderMaximumProperty);
        set => SetValue(SliderMaximumProperty, value);
    }

    private (double Min, double Max) SliderRange
    {
        get
        {
            var min = double.IsFinite(Minimum) ? Minimum : double.NegativeInfinity;
            var max = double.IsFinite(Maximum) ? Maximum : double.PositiveInfinity;
            var lower = double.IsFinite(SliderMinimum) ? Math.Max(min, SliderMinimum) : min;
            var upper = double.IsFinite(SliderMaximum) ? Math.Min(max, SliderMaximum) : max;
            return lower < upper ? (lower, upper) : (min, max);
        }
    }

    private int Digits => Math.Clamp(Precision, 0, 15);
    private double Factor => Multiplier > 0 && double.IsFinite(Multiplier) ? Multiplier : 1;
    private double Increment => Step > 0 && double.IsFinite(Step) ? Step : 1;
    private string FormattedValue => (Value * Factor).ToString("0." + new string('#', Digits), CultureInfo.CurrentCulture);

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((DraggableNumberBox)sender).Render();

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => Render();

    private void Render()
    {
        if (Readout == null) return;
        var value = Value;
        var finite = double.IsFinite(value);
        Display.Opacity = IsEnabled ? 1 : 0.45;
        var suffix = Unit is "" or "%" or "°" ? Unit : " " + Unit;
        Readout.Text = finite ? FormattedValue + suffix : "—";
        var (min, max) = SliderRange;
        Progress.Width = finite && double.IsFinite(max - min) && min < max
            ? DragArea.ActualWidth * Math.Clamp((value - min) / (max - min), 0, 1)
            : 0;
        Arrows.Visibility = _hover && !_dragging && IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(this, Readout.Text);
    }

    private void Apply(double displayed, double min, double max)
    {
        if (!double.IsFinite(displayed)) return;
        var value = Math.Round(displayed, Digits, MidpointRounding.AwayFromZero) / Factor;
        if (double.IsFinite(min)) value = Math.Max(min, value);
        if (double.IsFinite(max)) value = Math.Min(max, value);
        if (double.IsFinite(value)) Value = value;
    }

    private void Nudge(int direction) =>
        Apply((double.IsFinite(Value) ? Value * Factor : 0) + direction * Increment, Minimum, Maximum);
    private void OnDecrease(object sender, RoutedEventArgs args) => Nudge(-1);
    private void OnIncrease(object sender, RoutedEventArgs args) => Nudge(1);

    private void OnEntered(object sender, PointerRoutedEventArgs args)
    {
        _hover = true;
        Render();
    }

    private void OnExited(object sender, PointerRoutedEventArgs args)
    {
        _hover = false;
        Render();
    }

    private void OnPressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(DragArea);
        if (_pointer != null || !point.Properties.IsLeftButtonPressed || !DragArea.CapturePointer(args.Pointer)) return;
        _pointer = args.Pointer;
        _lastX = point.Position.X;
        _startValue = Value;
        var (min, max) = SliderRange;
        _dragValue = Math.Clamp(double.IsFinite(Value) ? Value : 0, min, max) * Factor;
        Focus(FocusState.Pointer);
        args.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_pointer?.PointerId != args.Pointer.PointerId) return;
        var x = args.GetCurrentPoint(DragArea).Position.X;
        var dx = x - _lastX;
        if (dx == 0) return;
        if (!_dragging)
        {
            if (Math.Abs(dx) < 3) return;
            _dragging = true;
            var window = Window.Current.CoreWindow;
            _previousCursor = window.PointerCursor;
            window.PointerCursor = new CoreCursor(CoreCursorType.SizeWestEast, 0);
            Render();
        }

        _lastX = x;
        _dragValue = ApplyDragDelta(_dragValue, dx, args.KeyModifiers);
        args.Handled = true;
    }

    internal double ApplyDragDelta(double displayed, double dx, VirtualKeyModifiers modifiers)
    {
        var (min, max) = SliderRange;
        var span = (max - min) * Factor;
        var sensitivity = Sensitivity > 0 && double.IsFinite(Sensitivity)
            ? Sensitivity
            : double.IsFinite(span) && DragArea.ActualWidth > 0 ? span / DragArea.ActualWidth : Increment / 4;
        var fine = modifiers.HasFlag(VirtualKeyModifiers.Shift);
        var next = Math.Clamp(displayed + dx * sensitivity * (fine ? 0.1 : 1), min * Factor, max * Factor);
        Apply(SnapDragValue(next, modifiers.HasFlag(VirtualKeyModifiers.Control)), min, max);
        // 保留步长以内的位移，避免每次指针事件取整后逐渐落后于鼠标。
        return next;
    }

    internal double SnapDragValue(double displayed, bool snapToStep)
    {
        var (min, max) = SliderRange;
        if (displayed <= min * Factor) return min * Factor;
        if (displayed >= max * Factor) return max * Factor;

        if (snapToStep)
        {
            var origin = double.IsFinite(min) ? min * Factor : 0;
            return origin + Math.Round((displayed - origin) / Increment, MidpointRounding.AwayFromZero) * Increment;
        }

        // 普通拖动按显示单位取整，小范围和小数步长仍可细调。手动输入独立使用 Precision。
        if (DragPrecision >= 0)
            return Math.Round(displayed, Math.Min(DragPrecision, Digits), MidpointRounding.AwayFromZero);

        var step = Math.Min(1, Increment);
        var span = (max - min) * Factor;
        if (span is > 0 and < 10)
            step = Math.Min(step, Math.Pow(10, Math.Ceiling(Math.Log10(span)) - 2));
        return Math.Round(displayed / step, MidpointRounding.AwayFromZero) * step;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_pointer?.PointerId != args.Pointer.PointerId) return;
        OnMoved(sender, args);
        var click = !_dragging;
        EndDrag(false);
        if (click) Edit();
        args.Handled = true;
    }

    private void OnCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (_pointer?.PointerId == args.Pointer.PointerId) EndDrag(true);
    }

    private void EndDrag(bool cancel)
    {
        var pointer = _pointer;
        if (pointer == null) return;
        _pointer = null;
        if (_dragging)
        {
            _dragging = false;
            Window.Current.CoreWindow.PointerCursor = _previousCursor;
            _previousCursor = null;
            if (cancel) Value = _startValue;
        }
        DragArea.ReleasePointerCapture(pointer);
        Render();
    }

    private void Edit()
    {
        _editing = true;
        _originalText = double.IsFinite(Value) ? FormattedValue : "";
        Input.Text = _originalText;
        AutomationProperties.SetName(Input, AutomationProperties.GetName(this));
        Input.Visibility = Visibility.Visible;
        Display.Visibility = Visibility.Collapsed;
        Input.Focus(FocusState.Programmatic);
        Input.SelectAll();
    }

    private void FinishEdit(bool commit)
    {
        if (!_editing) return;
        _editing = false;
        if (commit && Input.Text != _originalText)
        {
            var culture = CultureInfo.CurrentCulture;
            var separator = culture.NumberFormat.NumberDecimalSeparator;
            var text = Input.Text.Replace("。", separator).Replace("．", separator);
            if (double.TryParse(text, NumberStyles.Float, culture, out var value))
                Apply(value, Minimum, Maximum);
        }
        Display.Visibility = Visibility.Visible;
        Input.Visibility = Visibility.Collapsed;
        _hover = false;
        Render();
    }

    private void OnInputLostFocus(object sender, RoutedEventArgs args) => FinishEdit(true);

    private void OnNumberKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && (_editing || _pointer != null))
        {
            EndDrag(true);
            FinishEdit(false);
            Focus(FocusState.Programmatic);
        }
        else if (args.Key == VirtualKey.Enter && _editing)
        {
            FinishEdit(true);
            Focus(FocusState.Programmatic);
        }
        else if (!_editing && args.Key is VirtualKey.Enter or VirtualKey.Space or VirtualKey.F2) Edit();
        else if (!_editing && args.Key is VirtualKey.Up or VirtualKey.Down) Nudge(args.Key == VirtualKey.Up ? 1 : -1);
        else return;
        args.Handled = true;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded) return;
        EndDrag(true);
        FinishEdit(false);
    }

    void IPropertyEditor.OnPropertyChanging(PropertyEditorContext oldContext)
    {
        // 换绑时放弃尚未提交的输入，不把旧拖动的起点写入新模型。
        EndDrag(false);
        FinishEdit(false);
        _hover = false;
    }

    void IPropertyEditor.OnPropertyChanged(PropertyEditorContext newContext) => Render();
}
