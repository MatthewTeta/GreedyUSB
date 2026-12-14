using System.Drawing.Drawing2D;

namespace GreedyUSB.Tray;

/// <summary>Icons drawn at runtime so the project has no binary assets.</summary>
internal static class TrayIcons
{
    public static readonly Icon Idle = Create(Color.FromArgb(46, 160, 67));
    public static readonly Icon Busy = Create(Color.FromArgb(9, 105, 218), arrow: true);
    public static readonly Icon Paused = Create(Color.FromArgb(191, 135, 0), pause: true);
    public static readonly Icon Error = Create(Color.FromArgb(207, 34, 46), bang: true);
    public static readonly Icon Offline = Create(Color.Gray, cross: true);

    private static Icon Create(Color accent, bool arrow = false, bool pause = false, bool bang = false, bool cross = false)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // USB stick: metal connector + body
            using (var metal = new SolidBrush(Color.FromArgb(200, 200, 200)))
                g.FillRectangle(metal, 9, 1, 10, 8);
            using (var slot = new SolidBrush(Color.FromArgb(90, 90, 90)))
            {
                g.FillRectangle(slot, 11, 3, 2, 2);
                g.FillRectangle(slot, 15, 3, 2, 2);
            }
            using (var body = new SolidBrush(Color.FromArgb(55, 55, 60)))
            using (var path = RoundedRect(new Rectangle(6, 8, 16, 22), 4))
                g.FillPath(body, path);

            // status badge
            var badge = new Rectangle(15, 15, 16, 16);
            using (var fill = new SolidBrush(accent))
                g.FillEllipse(fill, badge);
            using var white = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using (var rim = new Pen(Color.White, 1f))
                g.DrawEllipse(rim, badge);

            if (arrow)
            {
                g.DrawLine(white, 23, 18, 23, 27);
                g.DrawLine(white, 19.5f, 23.5f, 23, 27);
                g.DrawLine(white, 26.5f, 23.5f, 23, 27);
            }
            else if (pause)
            {
                g.DrawLine(white, 20.5f, 19, 20.5f, 27);
                g.DrawLine(white, 25.5f, 19, 25.5f, 27);
            }
            else if (bang)
            {
                g.DrawLine(white, 23, 18.5f, 23, 23.5f);
                g.DrawLine(white, 23, 27, 23, 27.2f);
            }
            else if (cross)
            {
                g.DrawLine(white, 19.5f, 19.5f, 26.5f, 26.5f);
                g.DrawLine(white, 26.5f, 19.5f, 19.5f, 26.5f);
            }
            else
            {
                g.DrawLine(white, 19, 23.5f, 22, 26.5f);
                g.DrawLine(white, 22, 26.5f, 27, 20);
            }
        }
        // Handle is intentionally never destroyed: these icons live for the whole process.
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
