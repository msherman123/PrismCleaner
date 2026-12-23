using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PrismCleaner.Core;

namespace PrismCleaner.App;

public sealed record Tile(string Label, long Bytes, Color Color, Action? Open);

/// <summary>Draws one folder as blocks sized by how much space they use. The list below it shows the same things for keyboard use.</summary>
public sealed class TreemapView : FrameworkElement
{
    public static readonly DependencyProperty TilesProperty = DependencyProperty.Register(nameof(Tiles), typeof(IReadOnlyList<Tile>), typeof(TreemapView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<Tile>? Tiles { get => (IReadOnlyList<Tile>?)GetValue(TilesProperty); set => SetValue(TilesProperty, value); }
    readonly List<(Rect Area, Tile Tile)> _placed = [];
    Tile? _over;

    protected override void OnRender(DrawingContext d)
    {
        _placed.Clear();
        d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(50, 0, 0, 0)), null, new Rect(RenderSize), 8, 8);
        if (Tiles is not { Count: > 0 } || ActualWidth < 10) return;
        Place(Tiles.Where(t => t.Bytes > 0).OrderByDescending(t => t.Bytes).ToList(), new Rect(3, 3, ActualWidth - 6, ActualHeight - 6));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; var face = new Typeface("Segoe UI");
        foreach (var (r, t) in _placed)
        {
            var box = new Rect(r.X + 1.5, r.Y + 1.5, Math.Max(0, r.Width - 3), Math.Max(0, r.Height - 3));
            d.DrawRoundedRectangle(new SolidColorBrush(t.Color), t == _over ? new Pen(Brushes.White, 2) : null, box, 5, 5);
            if (box.Width < 60 || box.Height < 40) continue;
            FormattedText Text(string s, double size, FontWeight w) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(face.FontFamily, FontStyles.Normal, w, FontStretches.Normal), size, Brushes.Black, dpi) { MaxTextWidth = box.Width - 14, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            d.DrawText(Text(t.Label, 13, FontWeights.SemiBold), new Point(box.X + 7, box.Y + 5)); d.DrawText(Text(Sizes.Format(t.Bytes), 12, FontWeights.Normal), new Point(box.X + 7, box.Y + 22));
        }
    }

    // Squarified layout: fill the shorter side row by row, keeping blocks close to square
    void Place(List<Tile> tiles, Rect area)
    {
        double total = tiles.Sum(t => (double)t.Bytes), scale = area.Width * area.Height / total; var i = 0;
        while (i < tiles.Count && area.Width > 1 && area.Height > 1)
        {
            var side = Math.Min(area.Width, area.Height); var row = new List<Tile>(); double sum = 0, worst = double.MaxValue;
            while (i < tiles.Count)
            {
                var s = tiles[i].Bytes * scale; var next = sum + s; double big = Math.Max(row.Count > 0 ? row[0].Bytes * scale : 0, s), ratio = Math.Max(side * side * big / (next * next), next * next / (side * side * s));
                if (row.Count > 0 && ratio > worst) break;
                row.Add(tiles[i++]); sum = next; worst = ratio;
            }
            var thick = sum / side; double at = 0;
            foreach (var t in row)
            {
                var len = t.Bytes * scale / thick;
                _placed.Add((area.Width >= area.Height ? new Rect(area.X, area.Y + at, thick, len) : new Rect(area.X + at, area.Y, len, thick), t)); at += len;
            }
            area = area.Width >= area.Height ? new Rect(area.X + thick, area.Y, Math.Max(0, area.Width - thick), area.Height) : new Rect(area.X, area.Y + thick, area.Width, Math.Max(0, area.Height - thick));
        }
    }

    Tile? At(Point p) => _placed.FirstOrDefault(x => x.Area.Contains(p)).Tile;
    protected override void OnMouseMove(MouseEventArgs e) { var t = At(e.GetPosition(this)); if (t == _over) return; _over = t; ToolTip = t is null ? null : $"{t.Label}, {Sizes.Format(t.Bytes)}"; Cursor = t?.Open is null ? Cursors.Arrow : Cursors.Hand; InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { _over = null; InvalidateVisual(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => At(e.GetPosition(this))?.Open?.Invoke();
}
