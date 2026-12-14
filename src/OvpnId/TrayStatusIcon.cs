using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace OvpnId;

internal static class TrayStatusIcon
{
    private static WindowIcon? _idle;
    private static WindowIcon? _busy;
    private static WindowIcon? _connected;
    private static WindowIcon? _error;

    public static WindowIcon For(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Connected => _connected ??= Draw(Color.Parse("#16A34A"), Glyph.Check),
        ConnectionStatus.Error => _error ??= Draw(Color.Parse("#DC2626"), Glyph.Bang),
        ConnectionStatus.Disconnected => _idle ??= Draw(Color.Parse("#6B7280"), Glyph.Minus),
        _ => _busy ??= Draw(Color.Parse("#D97706"), Glyph.Dot),
    };

    private enum Glyph
    {
        Minus,
        Dot,
        Check,
        Bang,
    }

    private static WindowIcon Draw(Color color, Glyph glyph)
    {
        const int size = 48;
        const double unit = size / 32.0;
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            var pen = new Pen(Brushes.White, 2.5 * unit);
            static Point At(double x, double y) => new(x * unit, y * unit);
            context.DrawEllipse(new SolidColorBrush(color), null, At(16, 16), 14 * unit, 14 * unit);
            switch (glyph)
            {
                case Glyph.Minus:
                    context.DrawLine(pen, At(9, 16), At(23, 16));
                    break;
                case Glyph.Dot:
                    context.DrawEllipse(Brushes.White, null, At(16, 16), 4 * unit, 4 * unit);
                    break;
                case Glyph.Check:
                    context.DrawLine(pen, At(9, 17), At(14, 22));
                    context.DrawLine(pen, At(14, 22), At(23, 11));
                    break;
                case Glyph.Bang:
                    context.DrawLine(pen, At(16, 8), At(16, 18));
                    context.DrawEllipse(Brushes.White, null, At(16, 23), 1.6 * unit, 1.6 * unit);
                    break;
            }
        }

        return new WindowIcon(bitmap);
    }
}
