using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CutMaker.Core;

namespace CutMaker.App;

internal sealed record LiveLayer(ImageSource Image, double Opacity, bool BlackFade);

/// <summary>Draws the composited timeline frame directly; layers are listed bottom to top.</summary>
internal sealed class LiveFrameView : FrameworkElement
{
    private static readonly Typeface SubtitleFace = new(new FontFamily("Microsoft JhengHei, Microsoft YaHei, MingLiU, Segoe UI"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush OutlineBrush = Freeze(new SolidColorBrush(Color.FromArgb(217, 0, 0, 0)));
    private IReadOnlyList<LiveLayer> _layers = [];
    private IReadOnlyList<SubtitleCue> _subtitles = [];
    private double _aspect = 16.0 / 9;

    internal IReadOnlyList<LiveLayer> Layers => _layers;
    internal IReadOnlyList<SubtitleCue> Subtitles => _subtitles;

    internal void SetFrame(double aspect, IReadOnlyList<LiveLayer> layers, IReadOnlyList<SubtitleCue>? subtitles = null)
    {
        _aspect = double.IsFinite(aspect) && aspect > 0 ? aspect : 16.0 / 9;
        _layers = layers;
        _subtitles = subtitles ?? [];
        InvalidateVisual();
    }

    private static Brush Freeze(Brush brush) { brush.Freeze(); return brush; }

    /// <summary>Mirrors the export drawtext layout: centered lines, outline, size and margin relative to frame height.</summary>
    private void DrawSubtitle(DrawingContext context, Rect canvas, SubtitleCue cue)
    {
        var size = Math.Max(4, canvas.Height * cue.Size);
        var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = new FormattedText(cue.Text.Replace("\r\n", "\n"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, SubtitleFace, size, Brushes.White, dip)
        { LineHeight = size * 1.45 };
        var width = Math.Max(1, text.WidthIncludingTrailingWhitespace);
        text.MaxTextWidth = width + 1;
        text.TextAlignment = TextAlignment.Center;
        var margin = canvas.Height * .06;
        var y = cue.Position switch
        {
            SubtitlePosition.Top => canvas.Top + margin,
            SubtitlePosition.Middle => canvas.Top + (canvas.Height - text.Height) / 2,
            _ => canvas.Bottom - margin - text.Height
        };
        var geometry = text.BuildGeometry(new Point(canvas.Left + (canvas.Width - width) / 2, y));
        context.DrawGeometry(null, new Pen(OutlineBrush, Math.Max(1, size / 14) * 2) { LineJoin = PenLineJoin.Round }, geometry);
        context.DrawGeometry(Brushes.White, null, geometry);
    }

    protected override void OnRender(DrawingContext context)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        var width = Math.Min(ActualWidth, ActualHeight * _aspect);
        var height = width / _aspect;
        var canvas = new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
        context.DrawRectangle(Brushes.Black, null, canvas);
        context.PushClip(new RectangleGeometry(canvas));
        foreach (var layer in _layers)
        {
            var source = layer.Image;
            var scale = Math.Min(canvas.Width / Math.Max(1, source.Width), canvas.Height / Math.Max(1, source.Height));
            var picture = new Rect(canvas.X + (canvas.Width - source.Width * scale) / 2, canvas.Y + (canvas.Height - source.Height * scale) / 2,
                source.Width * scale, source.Height * scale);
            var opacity = Math.Clamp(layer.Opacity, 0, 1);
            // The renderer pads each layer to the full canvas: its bars cover lower layers too.
            if (!layer.BlackFade) context.PushOpacity(opacity);
            if (picture.Left > canvas.Left + .01)
            {
                context.DrawRectangle(Brushes.Black, null, new Rect(canvas.Left, canvas.Top, picture.Left - canvas.Left, canvas.Height));
                context.DrawRectangle(Brushes.Black, null, new Rect(picture.Right, canvas.Top, canvas.Right - picture.Right, canvas.Height));
            }
            if (picture.Top > canvas.Top + .01)
            {
                context.DrawRectangle(Brushes.Black, null, new Rect(canvas.Left, canvas.Top, canvas.Width, picture.Top - canvas.Top));
                context.DrawRectangle(Brushes.Black, null, new Rect(canvas.Left, picture.Bottom, canvas.Width, canvas.Bottom - picture.Bottom));
            }
            context.DrawImage(source, picture);
            if (!layer.BlackFade) context.Pop();
            else if (opacity < 1)
            {
                context.PushOpacity(1 - opacity);
                context.DrawRectangle(Brushes.Black, null, picture);
                context.Pop();
            }
        }
        foreach (var cue in _subtitles) DrawSubtitle(context, canvas, cue);
        context.Pop();
    }
}
