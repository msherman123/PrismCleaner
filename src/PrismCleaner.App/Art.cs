using System.Windows;
using System.Windows.Media;

namespace PrismCleaner.App;

/// <summary>The section icons from the approved design, drawn as vectors so they stay sharp at any size.</summary>
public static class Art
{
    static readonly Dictionary<string, ImageSource> Cache = [];
    static readonly Brush Shine = Frozen(new LinearGradientBrush(Color.FromArgb(90, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90));
    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    static Brush B(string c) => Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)));

    public static ImageSource Get(string key)
    {
        if (Cache.TryGetValue(key, out var done)) return done;
        var g = new DrawingGroup();
        using (var d = g.Open())
        {
            d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 120, 120));
            void Shape(string p, string f) { var geo = Geometry.Parse(p); d.DrawGeometry(B(f), null, geo); d.DrawGeometry(Shine, null, geo); }
            void Dot(double x, double y, double r, string f) { d.DrawEllipse(B(f), null, new(x, y), r, r); d.DrawEllipse(Shine, null, new(x, y), r, r); }
            void Box(double x, double y, double w, double h, string f, double r = 8) { d.DrawRoundedRectangle(B(f), null, new(x, y, w, h), r, r); d.DrawRoundedRectangle(Shine, null, new(x, y, w, h), r, r); }
            void Line(string p, double w = 6, string c = "#fff") => d.DrawGeometry(null, new Pen(B(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, Geometry.Parse(p));
            switch (key)
            {
                case "smart": Dot(60, 60, 48, "#e0559f"); Dot(60, 60, 33, "#7a3fd0"); Dot(60, 60, 17, "#ffb86b"); Line("M60 60L94 26"); break;
                case "cleanup": Shape("M26 40H94L86 106Q85 112 79 112H41Q35 112 34 106Z", "#43c078"); Box(20, 26, 80, 14, "#8fe3a4", 7); Box(46, 14, 28, 12, "#43c078", 5); Line("M48 56L51 96M60 56V96M72 56L69 96", 5); break;
                case "apps": Box(14, 14, 42, 42, "#4aa3ee", 11); Box(64, 14, 42, 42, "#7fd0ff", 11); Box(14, 64, 42, 42, "#7fd0ff", 11); Box(64, 64, 42, 42, "#ffb86b", 11); break;
                case "files": Shape("M12 30Q12 22 20 22H46L56 34H100Q108 34 108 42V96Q108 104 100 104H20Q12 104 12 96Z", "#1fa39a"); Box(12, 46, 96, 58, "#6fe0cf"); Line("M34 66H86M34 82H66", 6, "#0c5a62"); break;
                case "map": Box(12, 12, 56, 96, "#c26be0"); Box(74, 12, 34, 44, "#ffb86b"); Box(74, 62, 34, 46, "#7fd0ff"); break;
                case "protect": Shape("M60 10L102 26V58Q100 92 60 112Q20 92 18 58V26Z", "#8f78f0"); Line("M42 60L56 74L80 46", 9); break;
                case "perf": Dot(60, 64, 48, "#ef8b2c"); Dot(60, 64, 34, "#8a3a08"); Line("M60 64L82 42", 7); Dot(60, 64, 7, "#ffd98a"); Line("M34 72A28 28 0 0 1 42 44", 5, "#ffd98a"); break;
                case "history": Dot(60, 60, 46, "#8d9abd"); Line("M60 34V60L78 72", 7); break;
                default: Line("M20 34H100M20 60H100M20 86H100", 7); Dot(42, 34, 11, "#8d9abd"); Dot(78, 60, 11, "#8d9abd"); Dot(50, 86, 11, "#8d9abd"); break;
            }
        }
        return Cache[key] = Frozen(new DrawingImage(Frozen(g)));
    }
}
