using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SubtitleDisplay.Captions
{
    /// <summary>One caption line, drawn with optional YouTube-like edge effects.</summary>
    public sealed class CaptionLine : FrameworkElement
    {
        readonly string _text;
        readonly Typeface _typeface;
        readonly double _size;
        readonly Brush _fill;
        readonly EdgeStyle _edge;
        readonly Brush _edgeBrush;
        readonly FlowDirection _flow;
        readonly double _pixelsPerDip;
        FormattedText? _ft, _ftEdge;

        public CaptionLine(string text, Typeface typeface, double size, Brush fill, EdgeStyle edge, Color edgeColor, double pixelsPerDip)
        {
            _text = text;
            _typeface = typeface;
            _size = size;
            _fill = fill;
            _edge = edge;
            _edgeBrush = new SolidColorBrush(Color.FromArgb((byte)(edgeColor.A * ((SolidColorBrush)fill).Color.A / 255), edgeColor.R, edgeColor.G, edgeColor.B));
            _edgeBrush.Freeze();
            _flow = TextUtil.IsRtl(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            _pixelsPerDip = pixelsPerDip;
            SnapsToDevicePixels = true;
        }

        double EdgeSize => Math.Max(1.0, _size * 0.05);

        FormattedText Make(Brush brush) =>
            new(_text, CultureInfo.CurrentUICulture, _flow, _typeface, _size, brush, _pixelsPerDip);

        protected override Size MeasureOverride(Size availableSize)
        {
            _ft ??= Make(_fill);
            double pad = _edge == EdgeStyle.None ? 0 : EdgeSize * 2;
            return new Size(Math.Ceiling(_ft.WidthIncludingTrailingWhitespace + pad), Math.Ceiling(_ft.Height));
        }

        protected override void OnRender(DrawingContext dc)
        {
            _ft ??= Make(_fill);
            double pad = _edge == EdgeStyle.None ? 0 : EdgeSize;
            var origin = new Point(pad, 0);
            if (_flow == FlowDirection.RightToLeft) origin = new Point(pad + _ft.WidthIncludingTrailingWhitespace, 0);
            double d = EdgeSize;

            switch (_edge)
            {
                case EdgeStyle.DropShadow:
                    _ftEdge ??= Make(_edgeBrush);
                    dc.PushOpacity(0.45);
                    dc.DrawText(_ftEdge, new Point(origin.X + d * 1.6, origin.Y + d * 1.6));
                    dc.Pop();
                    dc.PushOpacity(0.8);
                    dc.DrawText(_ftEdge, new Point(origin.X + d, origin.Y + d));
                    dc.Pop();
                    break;
                case EdgeStyle.Raised:
                    _ftEdge ??= Make(_edgeBrush);
                    dc.DrawText(_ftEdge, new Point(origin.X + d * 0.7, origin.Y + d * 0.7));
                    break;
                case EdgeStyle.Depressed:
                    _ftEdge ??= Make(_edgeBrush);
                    dc.DrawText(_ftEdge, new Point(origin.X - d * 0.7, origin.Y - d * 0.7));
                    break;
                case EdgeStyle.Outline:
                    var geo = _ft.BuildGeometry(origin);
                    var pen = new Pen(_edgeBrush, d * 1.6) { LineJoin = PenLineJoin.Round };
                    pen.Freeze();
                    dc.DrawGeometry(null, pen, geo);
                    break;
            }
            dc.DrawText(_ft, origin);
        }
    }
}
