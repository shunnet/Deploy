using System.Windows.Media;

namespace Snet.Deploy;

/// <summary>资源曲线绘图层，随可用尺寸绘制固定线宽的百分比图。</summary>
public sealed class MetricChart : FrameworkElement
{
    /// <summary>每次采样替换冻结点集，尺寸变化时复用原数据。</summary>
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points),
        typeof(PointCollection), typeof(MetricChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>横坐标为时间比例，纵坐标为使用率。缺测用非数字标记。</summary>
    public PointCollection? Points
    {
        get => (PointCollection?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    /// <summary>由当前主题及指标类型指定的曲线画刷。</summary>
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke),
        typeof(Brush), typeof(MetricChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>趋势线、填充和最新采样点的颜色。</summary>
    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>不连接缺失的采样段，单个有效样本只绘制圆点。</summary>
    /// <param name="drawingContext">WPF 提供的绘图上下文。</param>
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (Points is not { Count: > 0 } points || Stroke is not { } brush || ActualWidth <= 8 || ActualHeight <= 8)
            return;
        double width = ActualWidth - 8, height = ActualHeight - 8;
        var gridPen = new Pen((Brush)FindResource("TextFillColorSecondaryBrush"), 1);
        drawingContext.PushOpacity(.16);
        for (int row = 0; row <= 4; row++)
        {
            double y = 4 + row * height / 4;
            drawingContext.DrawLine(gridPen, new Point(4, y), new Point(width + 4, y));
        }
        drawingContext.Pop();

        var linePen = new Pen(brush, 2) { LineJoin = PenLineJoin.Round };
        Point Project(Point point) => new(4 + point.X * width, 4 + (1 - Math.Clamp(point.Y, 0, 100) / 100) * height);
        for (int i = 0; i < points.Count;)
        {
            if (!double.IsFinite(points[i].Y))
            {
                i++;
                continue;
            }
            var start = Project(points[i++]);
            var end = start;
            var shape = new StreamGeometry();
            using (var context = shape.Open())
            {
                context.BeginFigure(start, true, false);
                while (i < points.Count && double.IsFinite(points[i].Y))
                {
                    end = Project(points[i++]);
                    context.LineTo(end, true, false);
                }
                context.LineTo(new Point(end.X, height + 4), false, false);
                context.LineTo(new Point(start.X, height + 4), false, false);
            }
            shape.Freeze();
            drawingContext.PushOpacity(.12);
            drawingContext.DrawGeometry(brush, null, shape);
            drawingContext.Pop();
            drawingContext.DrawGeometry(null, linePen, shape);
            if (end == start || i == points.Count)
                drawingContext.DrawEllipse(brush, null, end, 3.5, 3.5);
        }
    }
}
