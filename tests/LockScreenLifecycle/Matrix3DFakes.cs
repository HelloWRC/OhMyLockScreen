namespace Windows.UI.Xaml.Media.Media3D;

public readonly record struct Matrix3D(
    double M11, double M12, double M13, double M14,
    double M21, double M22, double M23, double M24,
    double M31, double M32, double M33, double M34,
    double OffsetX, double OffsetY, double OffsetZ, double M44);
