using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Windows.Foundation;

namespace Krono_Agent;

public sealed class GameBackdrop : Grid
{
    readonly Canvas tiles = new();
    readonly RectangleGeometry boundsClip = new();
    const int MotifCount = 11;
    Size requestedSize;
    int patternRequest;
    bool arranging, stopped;
    bool halloween;

    public void SetHalloween(bool enabled)
    {
        if (halloween == enabled) return;
        halloween = enabled;
        PaintMotifs();
    }

    static GeometryGroup HalloweenMotif(int index)
    {
        var shape = new GeometryGroup();
        void Line(params Point[] points)
        {
            for (var i = 1; i < points.Length; i++)
                shape.Children.Add(new LineGeometry { StartPoint = points[i - 1], EndPoint = points[i] });
        }
        void Oval(double x, double y, double rx, double ry) =>
            shape.Children.Add(new EllipseGeometry { Center = new Point(x, y), RadiusX = rx, RadiusY = ry });
        void Curve(Point start, params (Point Control, Point End)[] segments)
        {
            var figure = new PathFigure { StartPoint = start, IsFilled = false };
            foreach (var (control, end) in segments)
                figure.Segments.Add(new QuadraticBezierSegment { Point1 = control, Point2 = end });
            var path = new PathGeometry();
            path.Figures.Add(figure);
            shape.Children.Add(path);
        }
        switch (index % 4) {
            case 0:
                Line(new(0, 2), new(7, 5), new(10, 3), new(13, 7), new(16, 3), new(19, 5), new(26, 2), new(22, 12), new(18, 10), new(13, 15), new(8, 10), new(4, 12), new(0, 2));
                break;
            case 1:
                // Lobes and a carved face that read at the size of a background tile.
                Curve(new(13, 5), (new(3, 2), new(1.5, 11)), (new(0, 21), new(8.5, 21)),
                    (new(13, 23), new(17.5, 21)), (new(26, 21), new(24.5, 11)), (new(23, 2), new(13, 5)));
                Curve(new(12, 4.7), (new(11.5, 2), new(15, 1)));
                Line(new(6.5, 11.5), new(8.5, 9.5), new(10.5, 11.5));
                Line(new(15.5, 11.5), new(17.5, 9.5), new(19.5, 11.5));
                Curve(new(7, 15), (new(13, 21), new(19, 15)));
                break;
            case 2:
                Line(new(1, 20), new(1, 9), new(4, 3), new(9, 0), new(14, 3), new(17, 9), new(17, 20), new(13, 17), new(9, 20), new(5, 17), new(1, 20));
                Oval(6, 9, 1, 1.5); Oval(12, 9, 1, 1.5);
                break;
            default:
                // Every strand meets a spoke, keeping the silhouette open and legible.
                var corner = new Point(24, 1);
                Line(new(1, 1), corner, new(24, 23));
                Line(new(3, 11), corner, new(10, 19));
                Curve(new(15.3, 1), (new(18, 2.1), new(16, 4.8)), (new(19, 5), new(18.7, 7.8)),
                    (new(21.5, 7), new(24, 9.4)));
                Curve(new(7.4, 1), (new(11.6, 3.5), new(8.9, 8.2)), (new(12.4, 9), new(13.9, 14)),
                    (new(18.1, 13.3), new(24, 16.8)));
                break;
        }
        return shape;
    }


    static GeometryGroup StandardMotif(int index)
    {
        var drawing = new GeometryGroup();
        void Line(params Point[] points)
        {
            for (var i = 1; i < points.Length; i++)
                drawing.Children.Add(new LineGeometry { StartPoint = points[i - 1], EndPoint = points[i] });
        }
        void Ring(double x, double y, double radius) =>
            drawing.Children.Add(new EllipseGeometry { Center = new Point(x, y), RadiusX = radius, RadiusY = radius });

        switch (index) {
            case 0:
                // Snake, with a head and food pellet.
                Line(new(22,32), new(34,32), new(34,43), new(47,43));
                drawing.Children.Add(new RectangleGeometry { Rect = new Rect(46, 38, 10, 10) });
                Ring(53,41,1); Ring(62,43,2);
                break;
            case 1:
                // Tetris and Maze Chase.
                Line(new(119,16), new(127,16), new(127,24), new(135,24), new(135,32), new(111,32), new(111,24), new(119,24), new(119,16));
                Line(new(119,24), new(119,32)); Line(new(127,24), new(127,32));
                break;
            case 2:
                Point[] mouth = Enumerable.Range(0, 17).Select(i => {
                    var angle = (.2 + 1.6 * i / 16) * Math.PI;
                    return new Point(224 + 11 * Math.Cos(angle), 47 + 11 * Math.Sin(angle));
                }).ToArray();
                Line([new(224,47), ..mouth, new(224,47)]);
                Ring(241,47,1.5); Ring(247,47,1.5);
                break;
            case 3:
                // Tic-tac-toe and Pong.
                Line(new(284,12), new(284,39)); Line(new(293,12), new(293,39));
                Line(new(275,21), new(302,21)); Line(new(275,30), new(302,30));
                Line(new(277,14), new(282,19)); Line(new(282,14), new(277,19)); Ring(289,25.5,2.5);
                break;
            case 4:
                Line(new(52,98), new(52,112)); Line(new(74,98), new(74,112)); Ring(63,103,1.5);
                break;
            case 5:
                // Darts and Minesweeper.
                Ring(159,74,10); Ring(159,74,4);
                Line(new(159,74), new(172,61), new(179,60), new(178,66), new(172,61));
                break;
            case 6:
                Line(new(263,117), new(263,100), new(275,105), new(263,110)); Line(new(258,117), new(269,117));
                break;
            case 7:
                Ring(34,171,7);
                Line(new(23,171), new(27,171)); Line(new(41,171), new(45,171));
                Line(new(34,160), new(34,164)); Line(new(34,178), new(34,182));
                Line(new(26,163), new(29,166)); Line(new(39,176), new(42,179));
                break;
            case 8:
                // Solitaire, Sand Blocks and a stack in motion.
                drawing.Children.Add(new RectangleGeometry { Rect = new Rect(99,183,19,26) });
                Line(new(102,196), new(108.5,189), new(115,196), new(108.5,203), new(102,196));
                break;
            case 9:
                Line(new(189,151), new(198,151), new(198,160), new(207,160), new(207,169), new(189,169), new(189,151));
                Line(new(189,160), new(198,160), new(198,169));
                Ring(195,175,1); Ring(202,177,1); Ring(190,181,1); Ring(198,183,1);
                break;
            case 10:
                drawing.Children.Add(new RectangleGeometry { Rect = new Rect(272,181,27,5) });
                drawing.Children.Add(new RectangleGeometry { Rect = new Rect(276,176,20,5) });
                drawing.Children.Add(new RectangleGeometry { Rect = new Rect(287,166,17,5) });
                break;
        }
        return drawing;
    }


    public GameBackdrop()
    {
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Opacity = .13;
        Clip = boundsClip;
        Children.Add(tiles);
        SizeChanged += (_, e) => RequestPattern(e.NewSize);
        ActualThemeChanged += (_, _) => UpdateInk();
        Loaded += (_, _) => { UpdateInk(); RequestPattern(new Size(ActualWidth, ActualHeight)); };
    }

    void RequestPattern(Size size)
    {
        boundsClip.Rect = new Rect(0, 0, size.Width, size.Height);
        if (requestedSize.Equals(size) && tiles.Children.Count > 0) return;
        requestedSize = size;
        patternRequest++;
        if (!arranging && IsLoaded && size.Width >= 48 && size.Height >= 48) ArrangePattern();
    }

    void ArrangePattern()
    {
        if (stopped || !IsLoaded) return;
        arranging = true;
        var request = patternRequest;
        var size = requestedSize;
        var dispatcher = DispatcherQueue;
        _ = Task.Run(() => {
            var positions = FindPositions(size);
            dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
                arranging = false;
                if (stopped || !IsLoaded) return;
                if (request != patternRequest) {
                    ArrangePattern();
                    return;
                }
                while (tiles.Children.Count > positions.Count) tiles.Children.RemoveAt(tiles.Children.Count - 1);
                var ink = KronoDesign.ThemeBrush("KronoAccentForeground", ActualTheme);
                for (var index = 0; index < positions.Count; index++) {
                    var (center, motif) = positions[index];
                    if (index == tiles.Children.Count) tiles.Children.Add(new Path { StrokeThickness = 1.4, Stroke = ink });
                    var mark = (Path)tiles.Children[index];
                    PaintMark(mark, center, motif);
                }
            });
        });
    }

    internal void Stop() => stopped = true;

    static List<(Point Center, int Motif)> FindPositions(Size size)
    {
        var positions = new List<(Point Center, int Motif)>();
        if (size.Width < 48 || size.Height < 48) return positions;

        var random = new Random(741);
        var target = Math.Min(450, (int)(size.Width * size.Height / 6000));
        for (var i = 0; i < target + 2; i++) {
            var fillingGap = i >= target;
            Point center = default;
            double clearance = -1;
            for (var sample = 0; sample < (fillingGap ? 256 : 48); sample++) {
                var candidate = new Point(24 + random.NextDouble() * (size.Width - 48),
                    14 + random.NextDouble() * (size.Height - 38));
                var distance = double.PositiveInfinity;
                foreach (var mark in positions) {
                    distance = Math.Min(distance, DistanceSquared(mark.Center, candidate));
                    if (distance <= clearance) break;
                }
                if (distance <= clearance) continue;
                center = candidate;
                clearance = distance;
            }
            if (clearance < (fillingGap ? 68 * 68 : 44 * 44)) break;
            var neighbors = positions.OrderBy(mark => DistanceSquared(mark.Center, center))
                .Take(5).Select(mark => mark.Motif).ToHashSet();
            var choices = Enumerable.Range(0, MotifCount).Where(index => !neighbors.Contains(index)).ToArray();
            var motifIndex = choices[random.Next(choices.Length)];
            positions.Add((center, motifIndex));
        }
        return positions;
    }

    void PaintMotifs()
    {
        foreach (Path mark in tiles.Children)
            if (mark.Tag is ValueTuple<Point, int, bool> pattern) PaintMark(mark, pattern.Item1, pattern.Item2);
    }

    void PaintMark(Path mark, Point center, int index)
    {
        if (mark.Tag is not ValueTuple<Point, int, bool> previous || previous.Item2 != index || previous.Item3 != halloween)
            mark.Data = halloween ? HalloweenMotif(index) : StandardMotif(index);
        mark.Tag = (center, index, halloween);
        var bounds = mark.Data.Bounds;
        Canvas.SetLeft(mark, center.X - bounds.X - bounds.Width / 2);
        Canvas.SetTop(mark, center.Y - bounds.Y - bounds.Height / 2);
    }

    static double DistanceSquared(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    void UpdateInk()
    {
        var ink = KronoDesign.ThemeBrush("KronoAccentForeground", ActualTheme);
        foreach (Path mark in tiles.Children) mark.Stroke = ink;
    }
}
