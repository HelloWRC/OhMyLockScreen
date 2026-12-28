namespace Windows.UI.Xaml.Media.Media3D;

public abstract class Transform3D : DependencyObject;

public sealed class CompositeTransform3D : Transform3D
{
    public static readonly DependencyProperty CenterXProperty = DependencyProperty.Register(
        nameof(CenterX), typeof(double), typeof(CompositeTransform3D), new PropertyMetadata(0d));

    public double CenterX
    {
        get => (double)GetValue(CenterXProperty)!;
        set => SetValue(CenterXProperty, value);
    }

    public static readonly DependencyProperty CenterYProperty = DependencyProperty.Register(
        nameof(CenterY), typeof(double), typeof(CompositeTransform3D), new PropertyMetadata(0d));

    public double CenterY
    {
        get => (double)GetValue(CenterYProperty)!;
        set => SetValue(CenterYProperty, value);
    }

    public static readonly DependencyProperty CenterZProperty = DependencyProperty.Register(
        nameof(CenterZ), typeof(double), typeof(CompositeTransform3D), new PropertyMetadata(0d));

    public double CenterZ
    {
        get => (double)GetValue(CenterZProperty)!;
        set => SetValue(CenterZProperty, value);
    }

    public double RotationX { get; set; }
    public double RotationY { get; set; }
    public double RotationZ { get; set; }
    public double ScaleX { get; set; } = 1;
    public double ScaleY { get; set; } = 1;
    public double ScaleZ { get; set; } = 1;
    public double TranslateX { get; set; }
    public double TranslateY { get; set; }
    public double TranslateZ { get; set; }
}

public sealed class PerspectiveTransform3D : Transform3D
{
    public static readonly DependencyProperty DepthProperty = DependencyProperty.Register(
        nameof(Depth), typeof(double), typeof(PerspectiveTransform3D), new PropertyMetadata(1000d));

    public double Depth => (double)GetValue(DepthProperty)!;

    public static readonly DependencyProperty OffsetXProperty = DependencyProperty.Register(
        nameof(OffsetX), typeof(double), typeof(PerspectiveTransform3D), new PropertyMetadata(0d));

    public double OffsetX => (double)GetValue(OffsetXProperty)!;

    public static readonly DependencyProperty OffsetYProperty = DependencyProperty.Register(
        nameof(OffsetY), typeof(double), typeof(PerspectiveTransform3D), new PropertyMetadata(0d));

    public double OffsetY => (double)GetValue(OffsetYProperty)!;
}
