using SkiaSharp;
using ZeppelinForms.Animation;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Core.Text.Syntax;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Charts;
using ZeppelinForms.Forms.Controls.Navigation;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Gles.Text;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;
using ZeppelinForms.Skia;

namespace ZeppelinForms.Benchmarks;

public static class Scenarios
{
    public static IReadOnlyList<Benchmark> All() =>
    [
        Layout(),
        LayoutCached(),
        ScrollVirtualized(),
        RenderBusinessForm(),
        RenderTextHeavy(),
        LightEffects(),
        Diagram(),
        DenseSeries(10000),
        DenseSeries(100000),
        DenseSeries(1000000),
        HeatMap(100),
        HeatMap(100, 1000),
        HeatMap(1000),
        SplitCanvas(false),
        SplitCanvas(true),
        Wireframe(false),
        Wireframe(true),
        TexturedGrid(),
        VertexMarkers(false),
        VertexMarkers(true),
        MeasureText(),
        BitmapUpdates(false),
        BitmapUpdates(true),
        ImageRetention(),
        FontFallbackRetention(),
        TextChurn(),
        LongLineCacheRetention(),
        LineCachePressure(gles: false),
        LineCachePressure(gles: true),
        LineBlobPressure(),
        AnimationFrame(),
        TypingLongDocument(),
        TypingDocument("text.line-split-50k", 50_000, 100, 5, "\n"),
        TypingDocument("text.line-split-500k", 500_000, 100, 5, "\n"),
        TypingMediumDocument(),
        TypingShortDocument(),
        TypingCodeEdit(100, highlight: true),
        TypingCodeEdit(100, highlight: false),
        TypingCodeEdit(5_000, highlight: true),
        TypingCodeEdit(5_000, highlight: false),
        TypingCodeEdit(50_000, highlight: true),
        TypingCodeEdit(50_000, highlight: false),
        TypingNestedCodeEdit(),
        ReplaceNearStartOfFoldedDocument(),
        FirstDocumentEdit(32),
        FirstDocumentEdit(2_000_000),
        FirstLocalEdits(),
        DistantDocumentEdits(),
        DistantDocumentEdits(keepFirstEdit: true),
        FirstDistantEdit(),
        RenderCodeEdit(100),
        RenderCodeEdit(50_000),
        ShiftSyntaxTokens(100),
        ShiftSyntaxTokens(50_000),
        TextEditHistoryMerge(),
        TextLineIndexScan(),
        TextLinesSplit(),
        RichTextPlainLineHeightFast(),
        RichTextPlainLineHeightRuns(),
        RenderGradients(),
        .. PagedGridBenchmarks.All(),
    ];

    /// <summary>
    /// A full layout pass without the measure cache. Measure and Arrange are public,
    /// while Form.PerformLayout is internal, so Content is called directly.
    /// </summary>
    /// <remarks>
    /// The cache is turned off explicitly: with it a repeated Measure with the same
    /// constraint is almost free, and the scenario would measure a cache hit rather
    /// than layout. The honest cost of a pass is still needed: it is exactly what
    /// the first frame pays, and any change that touches the whole tree.
    /// </remarks>
    private static Benchmark Layout() => new()
    {
        Name = "layout.business-form",
        Description = "Measure + Arrange of the whole business form tree, without the measure cache",
        Iterations = 300,
        Setup = () =>
        {
            UIElement.MeasureCacheEnabled = false;

            return Scenes.BusinessForm();
        },
        Body = state =>
        {
            var scene = (Scene)state;
            var size = new Size(scene.Width, scene.Height);

            scene.Form.Content!.Measure(size);
            scene.Form.Content!.Arrange(new Rectangle(Point.Empty, size));
        },
        Report = _ =>
        {
            UIElement.MeasureCacheEnabled = true;

            return "measure cache off for the duration of the scenario";
        },
    };

    /// <summary>
    /// The same pass, but with the measure cache — that is, a repeated layout in
    /// which nothing changed. This is exactly what happens when one property of
    /// one control changed within a frame.
    /// </summary>
    private static Benchmark LayoutCached() => new()
    {
        Name = "layout.business-form-cached",
        Description = "A repeated Measure + Arrange hitting the measure cache",
        Iterations = 300,
        Setup = () => Scenes.BusinessForm(),
        Body = state =>
        {
            var scene = (Scene)state;
            var size = new Size(scene.Width, scene.Height);

            scene.Form.Content!.Measure(size);
            scene.Form.Content!.Arrange(new Rectangle(Point.Empty, size));
        },
    };

    /// <summary>
    /// A whole scrolling frame of a virtualized list: the offset, rebuilding the
    /// visible range, layout and drawing.
    /// </summary>
    /// <remarks>
    /// Five thousand rows in the source, and the cost of a frame must not depend
    /// on their number: only what is visible changes. Scrolling goes by one row
    /// height per iteration — as when scrolling with a finger, and crossing row
    /// boundaries, which is where the panel rebuilds its containers.
    /// </remarks>
    private static Benchmark ScrollVirtualized() => new()
    {
        Name = "scroll.virtualized-list",
        Description = "A scrolling frame of a 5000-row list: range, layout, drawing",
        Iterations = 200,
        Setup = () => Scenes.VirtualizedList(),
        Body = state =>
        {
            var scene = (Scene)state;
            var list = (VirtualizingStackPanel)scene.Form.Content!;

            // one row height per frame, in a circle: otherwise the list would hit
            // the end, and from then on the scenario would measure standing still
            float next = list.ScrollY + list.ItemHeight;
            list.ScrollTo(0, next > 4000 ? 0 : next);

            scene.Form.UpdateLayout();

            SkiaRenderer.Render(scene.Form, scene.Canvas);
            scene.Canvas.Flush();
        },
    };

    /// <summary>
    /// A whole frame. Guards what phase 1 fixed: SkiaGraphics used to create
    /// a new SKPaint for every primitive and split every line into runs several
    /// times per frame. The brush pool and the parsed-line cache keep both near
    /// zero, and the report shows they still do — two brushes, a bounded number
    /// of lines.
    /// </summary>
    private static Benchmark RenderBusinessForm() => new()
    {
        Name = "render.business-form",
        Description = "SkiaRenderer.Render of the whole form into an offscreen surface",
        Iterations = 200,
        Setup = () => Scenes.BusinessForm(),
        Body = state =>
        {
            var scene = (Scene)state;
            SkiaRenderer.Render(scene.Form, scene.Canvas);
            scene.Canvas.Flush();
        },
        Report = _ =>
            $"paints {SkiaDiagnostics.PaintsCreated}, " +
            $"lines {SkiaDiagnostics.LineEntries}",
    };

    /// <summary>The same frame, but dominated by text.</summary>
    private static Benchmark RenderTextHeavy() => new()
    {
        Name = "render.text-heavy",
        Description = "A frame of 300 captions — a load on text drawing",
        Iterations = 150,
        Setup = () => Scenes.TextHeavy(),
        Body = state =>
        {
            var scene = (Scene)state;
            SkiaRenderer.Render(scene.Form, scene.Canvas);
            scene.Canvas.Flush();
        },
    };

    /// <summary>
    /// Pure text measurement, without drawing. Every call after the first hits
    /// the parsed-line cache; before it existed, MeasureText walked the runes and
    /// called ContainsGlyph for every character each time. A jump in this number
    /// means the cache stopped hitting.
    /// </summary>
    private static Benchmark MeasureText() => new()
    {
        Name = "text.measure-repeated",
        Description = "1000 repeated measurements of the same lines",
        Iterations = 100,
        Setup = () =>
        {
            Scenes.EnsureServices();

            string[] samples = new string[50];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = $"Позиция {i}: наименование товара и единица измерения";

            return new MeasureState(new SkiaTextMeasurer(), samples, Font.Default);
        },
        Body = state =>
        {
            var measure = (MeasureState)state;

            for (int repeat = 0; repeat < 20; repeat++)
                foreach (string sample in measure.Samples)
                    measure.Measurer.MeasureText(sample, measure.Font);
        },
    };

    private sealed record MeasureState(
        SkiaTextMeasurer Measurer,
        string[] Samples,
        Font Font);

    /// <summary>
    /// An image retention detector. Every iteration creates a new Image and draws
    /// it. SkiaGraphics.GetOrCreate makes a native copy of the pixels in an SKImage
    /// (FromPixelCopy) and keeps it in a ConditionalWeakTable, which must let the
    /// entry go when the Image becomes unreachable. If RetainedBytes or
    /// WorkingSetDelta grow linearly — it doesn't.
    /// </summary>
    private static Benchmark ImageRetention() => new()
    {
        Name = "memory.image-retention",
        Description = "Creating and drawing one-off 256x256 images",
        Iterations = 200,
        WarmupIterations = 10,
        Setup = () =>
        {
            Scenes.EnsureServices();

            SKSurface surface = Scenes.CreateSurface(512, 512);
            return new ImageState(surface, new SkiaGraphics(surface.Canvas));
        },
        Body = state =>
        {
            var images = (ImageState)state;

            const int side = 256;
            var image = new Image(side, side, new byte[side * side * 4]);

            images.Graphics.DrawImage(new Rectangle(0, 0, side, side), image);
            images.Surface.Canvas.Flush();
        },
        Report = _ => $"uploads {SkiaDiagnostics.ImagesUploaded}",
    };

    private static Benchmark DenseSeries(int count) => new()
    {
        Name = $"render.line.{count}",
        Description = "A densely sampled line with sharp peaks, without per-point markers",
        Iterations = 20,
        Setup = () =>
        {
            Scenes.EnsureServices();
            var series = new ChartSeries();
            series.Values.AddRange(Enumerable.Range(0, count).Select(i => i % 997 == 0 ? 2 : MathF.Sin(i * 0.002f)));
            var chart = new LineChart { Series = { series }, ShowPoints = false };
            chart.Categories.AddRange(Enumerable.Repeat("", count));
            var form = new Form { Size = new Size(640, 360), Content = chart };
            new HeadlessPlatform(registerServices: false).CreateWindow(form);
            form.UpdateLayout();
            return new Scene
            {
                Form = form, Surface = Scenes.CreateSurface(640, 360),
                Width = 640, Height = 360, ElementCount = 1,
            };
        },
        Body = state =>
        {
            var scene = (Scene)state;
            FormRenderer.Render(scene.Form, new SkiaGraphics(scene.Canvas));
            scene.Canvas.Flush();
        },
    };

    private static Benchmark HeatMap(int side, int rows = 0) => new()
    {
        Name = $"render.heatmap.{side * (rows > 0 ? rows : side)}",
        Description = "Steady-state cached heat map in a 640 by 360 plot",
        Iterations = 50,
        Setup = () =>
        {
            Scenes.EnsureServices();
            var chart = new HeatMapChart();
            var values = new float[side * (rows > 0 ? rows : side)];
            for (int i = 0; i < values.Length; i++) values[i] = (float)i / values.Length;
            chart.SetData(side, rows > 0 ? rows : side, values);
            var form = new Form { Size = new Size(640, 360), Content = chart };
            new HeadlessPlatform(registerServices: false).CreateWindow(form);
            form.UpdateLayout();
            return new Scene
            {
                Form = form, Surface = Scenes.CreateSurface(640, 360),
                Width = 640, Height = 360, ElementCount = 1,
            };
        },
        Body = state =>
        {
            var scene = (Scene)state;
            FormRenderer.Render(scene.Form, new SkiaGraphics(scene.Canvas));
            scene.Canvas.Flush();
        },
    };

    private static Benchmark Diagram() => new()
    {
        Name = "render.diagram.10k",
        Description = "Pan across a 100 by 100 grid of retained nodes with a 640 by 360 viewport",
        Iterations = 100,
        Setup = () =>
        {
            Scenes.EnsureServices();
            var board = new VectorCanvas();
            board.Nodes.AddRange(Enumerable.Range(0, 10000).Select(i =>
                new VectorNode(new Rectangle(i % 100 * 100, i / 100 * 80, 80, 60))));
            var form = new Form { Size = new Size(640, 360), Content = board };
            new HeadlessPlatform(registerServices: false).CreateWindow(form);
            form.UpdateLayout();
            return new Scene
            {
                Form = form, Surface = Scenes.CreateSurface(640, 360),
                Width = 640, Height = 360, ElementCount = 1,
            };
        },
        Body = state =>
        {
            var scene = (Scene)state;
            var board = (VectorCanvas)scene.Form.Content!;
            board.Camera = board.Camera.Pan(-10, -5);
            FormRenderer.Render(scene.Form, new SkiaGraphics(scene.Canvas));
            scene.Canvas.Flush();
        },
    };

    private static Benchmark LightEffects() => new()
    {
        Name = "render.effects.light",
        Description = "Two 150x80 comets and a content halo during a full 1280x800 repaint",
        Iterations = 50,
        Setup = () =>
        {
            Scenes.EnsureServices();
            var row = new StackPanel
            {
                Orientation = ZeppelinForms.Forms.Enums.Orientation.Horizontal,
                Spacing = 50,
                Padding = new Thickness(48),
                Children =
                {
                    new Border { Size = new Size(150, 80), Glow = new Glow(Colors.Blue, 10, 2.5f, GlowMotion.Comet) },
                    new Border { Size = new Size(150, 80), Glow = new Glow(Colors.Red, 8, 2, GlowMotion.Comet) },
                    new Border { Size = new Size(150, 80), Halo = new Halo(Colors.Blue, 14), Background = Colors.Black },
                },
            };
            var form = new Form { Size = new Size(1280, 800), Content = row };
            new HeadlessPlatform(registerServices: false).CreateWindow(form);
            form.UpdateLayout();
            return new Scene
            {
                Form = form, Surface = Scenes.CreateSurface(1280, 800),
                Width = 1280, Height = 800, ElementCount = 4,
            };
        },
        Body = state =>
        {
            var scene = (Scene)state;
            scene.Form.Clock.Advance(TimeSpan.FromMilliseconds(16));
            FormRenderer.Render(scene.Form, new SkiaGraphics(scene.Canvas));
            scene.Canvas.Flush();
        },
    };

    private static Benchmark SplitCanvas(bool clipped) => new()
    {
        Name = clipped ? "render.split-canvas.clipped" : "render.split-canvas.full",
        Description = "Two 1024-vertex views with only the second view changing",
        Iterations = 100,
        Setup = () =>
        {
            Scenes.EnsureServices();
            var points = new Point[1024];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Point(6 + i % 32 * 14, 6 + i / 32 * 14);
            var left = new DrawingCanvas();
            var right = new DrawingCanvas();
            left.Paint += (_, e) => e.Graphics.DrawPoints(points, Colors.Black, 5);
            int phase = 0;
            right.Paint += (_, e) =>
            {
                phase = (phase + 1) % 32;
                e.Graphics.Translate(phase, 0);
                e.Graphics.DrawPoints(points, Colors.Black, 5);
            };
            var split = new SplitContainer { First = left, Second = right };
            var form = new Form { Size = new Size(1024, 512), Content = split };
            new HeadlessPlatform(registerServices: false).CreateWindow(form);
            form.UpdateLayout();
            var scene = new Scene
            {
                Form = form, Surface = Scenes.CreateSurface(1024, 512),
                Width = 1024, Height = 512, ElementCount = 3,
            };
            FormRenderer.Render(form, new SkiaGraphics(scene.Canvas));
            form.TakeDirtyRegion();
            return scene;
        },
        Body = state =>
        {
            var scene = (Scene)state;
            var split = (SplitContainer)scene.Form.Content!;
            var right = (DrawingCanvas)split.Second!;
            right.RequestRedraw(right.ContentBounds);
            Rectangle? dirty = scene.Form.TakeDirtyRegion();
            FormRenderer.Render(scene.Form, new SkiaGraphics(scene.Canvas), clip: clipped ? dirty : null);
            scene.Canvas.Flush();
        },
    };

    private sealed record WireframeState(SKSurface Surface, SkiaGraphics Graphics, Point[] Points);

    private sealed record MeshState(SKSurface Surface, SkiaGraphics Graphics, Point[] Points,
        Point[] Coordinates, int[] Indices, WritableBitmap Texture);

    private static Benchmark TexturedGrid() => new()
    {
        Name = "render.textured-grid",
        Description = "Draw 4224 textured triangles with shared vertices and a partial final batch",
        Iterations = 60,
        Setup = () =>
        {
            Scenes.EnsureServices();
            SKSurface surface = Scenes.CreateSurface(528, 256);
            var texture = new WritableBitmap(2, 2);
            texture.UpdatePixels([255, 0, 0, 255, 0, 255, 0, 255,
                0, 0, 255, 255, 255, 255, 255, 255]);
            const int columns = 66, rows = 32, stride = columns + 1;
            var points = new Point[stride * (rows + 1)];
            var coordinates = new Point[points.Length];
            var indices = new int[columns * rows * 6];
            int next = 0;
            for (int i = 0; i < points.Length; i++)
            {
                int x = i % stride, y = i / stride;
                points[i] = new Point(x * 8, y * 8);
                coordinates[i] = new Point(x / (float)columns, y / (float)rows);
                if (x == columns || y == rows) continue;
                indices[next++] = i;
                indices[next++] = i + 1;
                indices[next++] = i + stride + 1;
                indices[next++] = i;
                indices[next++] = i + stride + 1;
                indices[next++] = i + stride;
            }
            return new MeshState(surface, new SkiaGraphics(surface.Canvas), points, coordinates, indices, texture);
        },
        Body = state =>
        {
            var scene = (MeshState)state;
            scene.Graphics.DrawTexturedTriangles(scene.Points, scene.Coordinates, scene.Indices, scene.Texture.Image);
            scene.Surface.Canvas.Flush();
        },
    };

    private static Benchmark Wireframe(bool batched) => new()
    {
        Name = batched ? "render.wireframe.batch" : "render.wireframe.scalar",
        Description = "Draw 4097 independent edges including one trailing segment",
        Iterations = 100,
        Setup = () =>
        {
            Scenes.EnsureServices();
            SKSurface surface = Scenes.CreateSurface(1024, 1024);
            var points = new Point[4097 * 2];
            for (int i = 0; i < points.Length / 2; i++)
            {
                int x = i % 64 * 16;
                int y = i / 64 * 15;
                points[2 * i] = new Point(x, y);
                points[2 * i + 1] = new Point(x + 12, y + 9);
            }
            return new WireframeState(surface, new SkiaGraphics(surface.Canvas), points);
        },
        Body = state =>
        {
            var scene = (WireframeState)state;
            Point[] points = scene.Points;
            if (batched)
                scene.Graphics.DrawLines(points, Colors.Black, 1);
            else
                for (int i = 0; i < points.Length; i += 2)
                    scene.Graphics.DrawLine(points[i], points[i + 1], Colors.Black, 1);
            scene.Surface.Canvas.Flush();
        },
    };

    private static Benchmark VertexMarkers(bool batched) => new()
    {
        Name = batched ? "render.markers.batch" : "render.markers.scalar",
        Description = "Draw 4097 round vertex markers on a projected grid",
        Iterations = 100,
        Setup = () =>
        {
            Scenes.EnsureServices();
            SKSurface surface = Scenes.CreateSurface(1024, 1024);
            var points = new Point[4097];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Point(4 + i % 64 * 16, 4 + i / 64 * 15);
            return new WireframeState(surface, new SkiaGraphics(surface.Canvas), points);
        },
        Body = state =>
        {
            var scene = (WireframeState)state;
            if (batched)
                scene.Graphics.DrawPoints(scene.Points, Colors.Black, 4);
            else
                foreach (Point point in scene.Points)
                    scene.Graphics.FillEllipse(new Rectangle(point.X - 2, point.Y - 2, 4, 4), Colors.Black);
            scene.Surface.Canvas.Flush();
        },
    };

    private sealed record BitmapState(SKSurface Surface, SkiaGraphics Graphics, WritableBitmap Bitmap, byte[] Data);

    private static Benchmark BitmapUpdates(bool partialUpdate) => new()
    {
        Name = partialUpdate ? "render.bitmap.patch" : "render.bitmap.full",
        Description = "Change a 64 by 64 square and draw a 1024 by 1024 image",
        Iterations = 100,
        Setup = () =>
        {
            Scenes.EnsureServices();
            SKSurface surface = Scenes.CreateSurface(1024, 1024);
            var data = new byte[partialUpdate ? 64 * 64 * 4 : 1024 * 1024 * 4];
            return new BitmapState(surface, new SkiaGraphics(surface.Canvas), new WritableBitmap(1024, 1024), data);
        },
        Body = state =>
        {
            var scene = (BitmapState)state;
            int stride = partialUpdate ? 256 : 4096;
            for (int row = 0; row < 64; row++)
                scene.Data.AsSpan(row * stride, 256).Fill((byte)(255 - scene.Data[row * stride]));
            if (partialUpdate)
                scene.Bitmap.UpdatePixels(0, 0, 64, 64, scene.Data);
            else
                scene.Bitmap.UpdatePixels(scene.Data);
            scene.Graphics.DrawImage(new Rectangle(0, 0, 1024, 1024), scene.Bitmap.Image);
            scene.Surface.Canvas.Flush();
        },
    };

    private sealed record ImageState(SKSurface Surface, SkiaGraphics Graphics);

    /// <summary>
    /// Growth of the font fallback cache. The Fallbacks key is (family, weight,
    /// style, codepoint), that is, an entry for every unique character outside the
    /// primary font. The scenario feeds the measurer rare code points and watches
    /// how much memory stays occupied after garbage collection.
    /// </summary>
    /// <remarks>
    /// Touches two caches at once: 32 new code points and one new line per
    /// iteration, so entries accumulate both in Fallbacks and in Lines. That's why
    /// both counters go into the report: their contributions can't be separated
    /// by retained memory alone.
    /// </remarks>
    private static Benchmark FontFallbackRetention() => new()
    {
        Name = "memory.font-fallback-growth",
        Description = "Measuring text with rare code points (Fallbacks growth)",
        Iterations = 100,
        WarmupIterations = 5,
        Setup = () =>
        {
            Scenes.EnsureServices();
            return new FallbackState(new SkiaTextMeasurer(), 0);
        },
        Body = state =>
        {
            var fallback = (FallbackState)state;

            // the CJK range: the characters are almost certainly absent from
            // the base Latin font and go to a fallback
            int start = 0x4E00 + fallback.Next * 32;
            fallback.Next++;

            var builder = new System.Text.StringBuilder(32);
            for (int i = 0; i < 32; i++)
                builder.Append(char.ConvertFromUtf32(start + i));

            fallback.Measurer.MeasureText(builder.ToString(), Font.Default);
        },

        // A bounded cache keeps the number of entries around the limit regardless
        // of how many characters have gone through it. A growing number is a sign
        // that the ceiling doesn't work.
        Report = _ =>
            $"fallbacks {SkiaDiagnostics.FallbackEntries}, lines {SkiaDiagnostics.LineEntries}",
    };

    /// <summary>
    /// Text and font size changing on every iteration. Checks the caches' ceilings:
    /// both the line and the font size are new each time, so without a limit Lines
    /// and Fonts would grow linearly — this is how clocks, counters and live list
    /// filtering behave.
    /// </summary>
    /// <remarks>
    /// Time is secondary here: every iteration misses both caches by construction,
    /// and what is measured is the cost of a miss, not the application's work.
    /// The subject of the measurement is the counters and retention.
    /// </remarks>
    private static Benchmark TextChurn() => new()
    {
        Name = "memory.text-churn",
        Description = "A unique line and font size on every iteration (Lines and Fonts ceilings)",
        Iterations = 600,
        WarmupIterations = 10,
        Setup = () =>
        {
            Scenes.EnsureServices();
            return new ChurnState(new SkiaTextMeasurer(), 0);
        },
        Body = state =>
        {
            var churn = (ChurnState)state;
            int n = churn.Next++;

            // the font size is fractional and new every time: Font is a record,
            // Size is part of its equality, so each value gets its own SKFont
            Font font = Font.Default.WithSize(14f + n * 0.01f);

            churn.Measurer.MeasureText($"Обновление {n}: значение счётчика", font);
        },

        Report = _ =>
            $"lines {SkiaDiagnostics.LineEntries}, " +
            $"fonts {SkiaDiagnostics.FontEntries}, " +
            $"sized {SkiaDiagnostics.SizedFontEntries}",
    };

    /// <summary>
    /// Force layout arrays for distinct LOH-sized lines and check whether
    /// the per-thread cache still retains those arrays after collection.
    /// </summary>
    private static Benchmark LongLineCacheRetention() => new()
    {
        Name = "memory.long-line-layout-retention",
        Description = "Lay out 20 distinct 50k-character lines and their per-character layout arrays",
        Iterations = 4,
        WarmupIterations = 1,
        Setup = () =>
        {
            Scenes.EnsureServices();
            return new LongLineCacheState(new SkiaTextMeasurer());
        },
        Body = state =>
        {
            var cache = (LongLineCacheState)state;
            int batch = cache.NextBatch++;

            for (int i = 0; i < 4; i++)
            {
                var builder = new System.Text.StringBuilder(50_000);
                builder.Append("batch-").Append(batch).Append("-line-").Append(i);
                builder.Append('x', 50_000 - builder.Length);
                cache.Measurer.LayOutLine(builder.ToString(), Font.Default, FlowDirection.LeftToRight);
            }
        },
        Report = _ => $"cached lines {SkiaDiagnostics.LineEntries}",
    };

    // Stay below the single-line cutoff. Four batches fill the aggregate
    // budget, the remaining batches exercise eviction across several rotations.
    private static Benchmark LineCachePressure(bool gles) => new()
    {
        Name = gles ? "memory.gles-line-cache" : "memory.skia-line-cache",
        Description = "Lay out 64 distinct 4,096-unit lines per batch, including caret coordinates",
        // GLES clears the entire dictionary on overflow. Including warm-up,
        // finish on batch 16 just before eviction, not on batch 17 just after.
        Iterations = gles ? 15 : 16,
        WarmupIterations = 1,
        Setup = () =>
        {
            Scenes.EnsureServices();
            if (gles) GlesTextMeasurer.InvalidateFonts();
            return new LongLineCacheState(gles ? new GlesTextMeasurer() : new SkiaTextMeasurer());
        },
        Body = state =>
        {
            var cache = (LongLineCacheState)state;
            int batch = cache.NextBatch++;
            for (int i = 0; i < 64; i++)
            {
                var layout = cache.Measurer.LayOutLine(PressureLine(batch, i), Font.Default, FlowDirection.LeftToRight);
                // Probe the first layout in each batch without keeping it alive.
                if (gles && i == 0) cache.Probes.Add(new WeakReference<TextLineLayout>(layout));
            }
        },
        Report = state => gles
            ? $"live batch starts {((LongLineCacheState)state).Probes.Count(probe => probe.TryGetTarget(out _))}"
            : $"cached lines {SkiaDiagnostics.LineEntries}",
    };

    // Drawing creates native blobs without requesting caret coordinates.
    // The working set includes managed memory and is not a native byte count.
    private static Benchmark LineBlobPressure() => new()
    {
        Name = "memory.skia-line-blobs",
        Description = "Draw 64 distinct 4,096-unit lines per batch without hit testing",
        Iterations = 16,
        WarmupIterations = 1,
        Setup = () =>
        {
            Scenes.EnsureServices();
            return new LongLineCacheState(new SkiaTextMeasurer());
        },
        Body = state =>
        {
            int batch = ((LongLineCacheState)state).NextBatch++;
            using SKSurface surface = Scenes.CreateSurface(512, 64);
            var graphics = new SkiaGraphics(surface.Canvas);
            for (int i = 0; i < 64; i++)
                graphics.DrawText(PressureLine(batch, i), new Point(0, 32), Colors.Black, Font.Default);
            surface.Canvas.Flush();
        },
        Report = _ => $"cached lines {SkiaDiagnostics.LineEntries}",
    };

    private static string PressureLine(int batch, int line) =>
        $"batch-{batch}-line-{line}".PadRight(4096, 'x');

    /// <summary>
    /// One frame of the frame clock with 500 animations running — a list or a grid
    /// whose rows all fade in at once. Guards 0.18.1: the frame used to copy the list
    /// of animations into a new array and look each of them up in the list before
    /// advancing it, which made a frame cost the square of their number.
    /// </summary>
    /// <remarks>The animations never end and do nothing but count: what is measured
    /// is the clock's own cost per frame, not the work of the animations.</remarks>
    private static Benchmark AnimationFrame() => new()
    {
        Name = "animation.frame-500",
        Description = "FrameClock.Advance with 500 running animations",
        Iterations = 300,
        Setup = () =>
        {
            var form = new Form();

            for (int i = 0; i < 500; i++)
                form.Clock.Add(new EndlessAnimation(form, "fade" + i));

            return form;
        },
        Body = state => ((Form)state).Clock.Advance(TimeSpan.FromMilliseconds(16)),
    };

    /// <summary>An animation that runs as long as the scenario does.</summary>
    private sealed class EndlessAnimation(Form target, string key) : IAnimation
    {
        public object Target => target;

        public string Key => key;

        public int Steps { get; private set; }

        public bool Advance(TimeSpan elapsed)
        {
            Steps++;
            return true;
        }

        public void Cancel(bool applyFinalValue) { }
    }

    /// <summary>
    /// A key typed and taken back in the middle of a 5000-line document, with the
    /// caret's line asked for after each — what a TextBox does on every keystroke.
    /// Guards 0.18.1: the caret's line used to be found by a scan of the text up to
    /// it; now it is a binary search in the line index, which a key without a line
    /// break shifts instead of making again.
    /// </summary>
    /// <remarks>Warm-up includes the first edit, which opens the gap.
    /// The measured keys should reuse that space regardless of document size.</remarks>
    private static Benchmark TypingLongDocument() =>
        TypingDocument("text.typing-long-document", 5_000, 300, 10);

    /// <summary>
    /// The same edit at ten times the document size catches accidental snapshots.
    /// </summary>
    private static Benchmark TypingMediumDocument() =>
        TypingDocument("text.typing-document-50k", 50_000, 60, 3);

    /// <summary>A small document control case: ordinary short-field typing.</summary>
    private static Benchmark TypingShortDocument() =>
        TypingDocument("text.typing-document-100", 100, 300, 10);

    // Exercise completion and key handling as well as the document subscribers.
    private sealed class TypingEditor : CodeEdit
    {
        public void DrawFrame(HeadlessGraphics graphics) => DrawContent(graphics);

        public void TypeAndErase()
        {
            OnTextInput('x');
            OnKeyDown(new KeyEventArgs(Key.Backspace));
            Document.ClearHistory();
        }
    }

    private static Benchmark TypingCodeEdit(int lines, bool highlight) => new()
    {
        Name = $"text.typing-codeedit-{lines}-{(highlight ? "syntax" : "plain")}",
        Description = $"Insert + Backspace through CodeEdit input handlers on {lines} lines, syntax highlighting {highlight}",
        Iterations = lines >= 50_000 ? 60 : 300,
        WarmupIterations = 5,
        Setup = () =>
        {
            var editor = new TypingEditor();
            if (!highlight) editor.SyntaxRules = null;
            editor.Text = string.Concat(Enumerable.Repeat("int value = 42; // an ordinary source line\n", lines));
            editor.Document.SetCaret(editor.Document.FromPosition(lines / 2, 6));
            return editor;
        },
        Body = state => ((TypingEditor)state).TypeAndErase(),
    };

    private static Benchmark FirstDocumentEdit(int length) => new()
    {
        Name = $"text.first-edit-{length}",
        Description = "Load an existing string and type the first letter in its middle",
        Iterations = length > 1000 ? 30 : 300,
        WarmupIterations = 3,
        Setup = () => new string('a', length),
        Body = state =>
        {
            var text = (string)state;
            var document = new TextDocument { Text = text };
            document.SetCaret(text.Length / 2);
            document.Insert("x");
        },
    };

    private static Benchmark FirstLocalEdits() => new()
    {
        Name = "text.first-local-edits",
        Description = "Load two million characters, type 64 letters and read the word across the edit",
        Iterations = 30,
        WarmupIterations = 3,
        Setup = () => new string('a', 2_000_000),
        Body = state =>
        {
            var document = new TextDocument { Text = (string)state };
            document.SetCaret(1_000_000);
            for (int i = 0; i < 64; i++) document.Insert("x");
            _ = document.Buffer.Slice(999_999, 66).IndexOf('x');
        },
    };

    private static Benchmark FirstDistantEdit() => new()
    {
        Name = "text.first-distant-edit",
        Description = "Keep the first insertion and make a second edit at the other end of a fresh document",
        Iterations = 30,
        WarmupIterations = 3,
        Setup = () => new string('a', 2_000_000),
        Body = state =>
        {
            var document = new TextDocument { Text = (string)state };
            document.SetCaret(1);
            document.Insert("x");
            document.SetCaret(document.Buffer.Length - 1);
            document.Insert("y");
        },
    };

    private static Benchmark DistantDocumentEdits(bool keepFirstEdit = false) => new()
    {
        Name = keepFirstEdit ? "text.distant-edits-modified" : "text.distant-edits",
        Description = keepFirstEdit
            ? "Alternate ends after keeping two distant edits"
            : "Insert and erase at each end of a two-million-character document",
        Iterations = 60,
        WarmupIterations = 5,
        Setup = () =>
        {
            var document = new TextDocument { Text = new string('a', 2_000_000) };
            if (keepFirstEdit)
            {
                document.Insert("x");
                document.SetCaret(document.Buffer.Length);
                document.Insert("b");
                document.ClearHistory();
            }
            return document;
        },
        Body = state =>
        {
            var document = (TextDocument)state;
            document.SetCaret(1);
            document.Insert("x");
            document.Backspace();
            document.SetCaret(document.Buffer.Length - 1);
            document.Insert("y");
            document.Backspace();
            document.ClearHistory();
        },
    };

    private static Benchmark ReplaceNearStartOfFoldedDocument() => new()
    {
        Name = "text.fold-replace-50k",
        Description = "Replace one character on the first line and undo with 50,000 lines of nested blocks",
        Iterations = 100,
        WarmupIterations = 5,
        Setup = () =>
        {
            var editor = new CodeEdit
            {
                SyntaxRules = null,
                Text = string.Concat(Enumerable.Repeat("class X {\nvoid M() {\nint value;\n}\n}\n", 10_000)),
            };
            editor.Document.SetCaret(6);
            editor.Document.SetCaret(7, extendSelection: true);
            return editor;
        },
        Body = state =>
        {
            var document = ((CodeEdit)state).Document;
            document.Insert("Y");
            document.Undo();
            document.ClearHistory();
        },
    };

    private static Benchmark TypingNestedCodeEdit() => new()
    {
        Name = "text.typing-codeedit-nested-50k",
        Description = "Type and erase within a class containing 10,000 five-line methods",
        Iterations = 60,
        WarmupIterations = 5,
        Setup = () =>
        {
            var editor = new TypingEditor
            {
                Text = "class Example {\n" + string.Concat(Enumerable.Repeat(
                    "void Method() {\nif (true) {\nint value = 42;\n}\n}\n", 10_000)) + "}",
            };
            editor.Document.SetCaret(editor.Document.FromPosition(25_003, 6));
            return editor;
        },
        Body = state => ((TypingEditor)state).TypeAndErase(),
    };

    private static Benchmark RenderCodeEdit(int lines) => new()
    {
        Name = $"render.codeedit-folded-{lines}",
        Description = "Draw the viewport near the end of a source file with collapsed blocks",
        Iterations = 150,
        Setup = () =>
        {
            var editor = new TypingEditor
            {
                Text = string.Concat(Enumerable.Repeat("{\nint value = 42;\n}\n", lines / 3)),
            };
            editor.Measure(new Size(400, 240));
            editor.Arrange(new Rectangle(0, 0, 400, 240));
            editor.CollapseAllFolds();
            editor.Document.SetCaret(editor.Document.Text.Length);
            return new EditorFrame(editor, new HeadlessGraphics());
        },
        Body = state =>
        {
            var frame = (EditorFrame)state;
            frame.Editor.DrawFrame(frame.Graphics);
        },
    };

    private sealed record EditorFrame(TypingEditor Editor, HeadlessGraphics Graphics);

    private static Benchmark ShiftSyntaxTokens(int lines) => new()
    {
        Name = $"text.syntax-edit-{lines}",
        Description = "Incremental highlighting for insert and erase in a token-heavy file",
        Iterations = 300,
        Setup = () =>
        {
            var document = new TextDocument
            {
                Text = string.Concat(Enumerable.Repeat("int value = 42; // comment\n", lines)),
                IsMultiline = true,
            };
            var tokenizer = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
            tokenizer.Retokenize(document.Text);
            document.EditApplied += (start, removed, inserted) =>
                tokenizer.ApplyBufferEdit(document.Buffer, start, removed, inserted);
            document.SetCaret(document.FromPosition(lines / 2, 6));
            return document;
        },
        Body = state =>
        {
            var document = (TextDocument)state;
            document.Insert("x");
            document.Backspace();
            document.ClearHistory();
        },
    };

    private static Benchmark TypingDocument(
        string name,
        int lineCount,
        int iterations,
        int warmupIterations,
        string key = "x") => new()
    {
        Name = name,
        Description = $"Insert + Backspace in the middle of a {lineCount}-line TextDocument, the caret's line after each",
        Iterations = iterations,
        WarmupIterations = warmupIterations,
        Setup = () =>
        {
            var text = new System.Text.StringBuilder();

            for (int i = 0; i < lineCount; i++)
                text.Append("Line ").Append(i).Append(": some text of an ordinary length\n");

            var document = new TextDocument { IsMultiline = true, Text = text.ToString() };
            document.SetCaret(document.FromPosition(lineCount / 2, 10));

            return document;
        },
        Body = state =>
        {
            var document = (TextDocument)state;

            document.Insert(key);
            _ = document.ToPosition(document.CaretIndex);

            document.Backspace();
            _ = document.ToPosition(document.CaretIndex);

            // the history of the scenario's own keys is not what is measured
            document.ClearHistory();
        },
    };

    /// <summary>
    /// Isolates undo-history merging from document-string edits: one 50k-character
    /// typing burst should append to the history buffer rather than repeatedly
    /// copy the already accumulated insertion.
    /// </summary>
    private static Benchmark TextEditHistoryMerge() => new()
    {
        Name = "text.undo-history-merge-50k",
        Description = "Merge 50,000 sequential typed characters into one undo operation",
        Iterations = 10,
        WarmupIterations = 2,
        Setup = () => new TextEditMergeState(),
        Body = state =>
        {
            var measure = (TextEditMergeState)state;
            var edit = new TextEdit(0, string.Empty, "x", 0, 0, 1);
            for (int i = 1; i < 50_000; i++)
            {
                var next = new TextEdit(i, string.Empty, "x", i, i, i + 1);
                edit.TryMerge(next, TimeSpan.FromDays(1));
            }
            measure.LastEdit = edit;
        },
        Report = state => $"merged characters: {((TextEditMergeState)state).LastEdit?.InsertedLength ?? 0:N0}",
    };

    /// <summary>
    /// Walk the line index without materializing the document's Lines array.
    /// This is the shape used by editor hit-testing and measure paths.
    /// </summary>
    private static Benchmark TextLineIndexScan() => new()
    {
        Name = "text.line-index-scan-50k",
        Description = "Read line count and lengths for a 50,000-line document without splitting it",
        Iterations = 100,
        WarmupIterations = 5,
        Setup = () =>
        {
            var builder = new System.Text.StringBuilder();
            for (int i = 0; i < 50_000; i++)
                builder.Append("Line ").Append(i).Append(": some text of an ordinary length\n");

            return new LineIndexState(new TextDocument { IsMultiline = true, Text = builder.ToString() });
        },
        Body = state =>
        {
            var scan = (LineIndexState)state;
            int checksum = 0;
            int count = scan.Document.LineCount;
            for (int i = 0; i < count; i++)
                checksum += scan.Document.GetLineLength(i);
            scan.Checksum = checksum;
        },
        Report = state =>
        {
            var scan = (LineIndexState)state;
            return $"lines {scan.Document.LineCount}, checksum {scan.Checksum}";
        },
    };

    /// <summary>The compatibility API still splits the entire document.</summary>
    private static Benchmark TextLinesSplit() => new()
    {
        Name = "text.lines-split-50k",
        Description = "Materialize TextDocument.Lines for a 50,000-line document (compatibility API)",
        Iterations = 20,
        WarmupIterations = 2,
        Setup = () =>
        {
            var builder = new System.Text.StringBuilder();
            for (int i = 0; i < 50_000; i++)
                builder.Append("Line ").Append(i).Append(": some text of an ordinary length\n");

            return new LineIndexState(new TextDocument { IsMultiline = true, Text = builder.ToString() });
        },
        Body = state =>
        {
            var scan = (LineIndexState)state;
            string[] lines = scan.Document.Lines;
            int checksum = 0;
            for (int i = 0; i < lines.Length; i++)
                checksum += lines[i].Length;
            scan.Checksum = checksum;
        },
        Report = state =>
        {
            var scan = (LineIndexState)state;
            return $"lines {scan.Document.LineCount}, checksum {scan.Checksum}";
        },
    };

    /// <summary>Plain rich-text line heights without building TextRuns.</summary>
    private static Benchmark RichTextPlainLineHeightFast() => new()
    {
        Name = "rich-text.measure-plain-fast-50k",
        Description = "Measure 50,000 plain rich-text line heights through the no-span fast path",
        Iterations = 20,
        WarmupIterations = 2,
        Setup = () => CreateRichTextMeasureState(50_000),
        Body = state =>
        {
            var measure = (RichTextMeasureState)state;
            float total = 0;
            int count = measure.Document.Text.LineCount;
            for (int line = 0; line < count; line++)
            {
                int start = measure.Document.Text.FromPosition(line, 0);
                int length = measure.Document.Text.GetLineLength(line);
                total += measure.Document.MeasureLineHeight(start, length, measure.Font);
            }
            measure.TotalHeight = total;
        },
        Report = state => $"height {((RichTextMeasureState)state).TotalHeight:F1}",
    };

    /// <summary>
    /// The previous plain-text path: BuildRuns allocates a List<TextRun> and a
    /// substring for each line before MeasureRuns can return its height.
    /// </summary>
    private static Benchmark RichTextPlainLineHeightRuns() => new()
    {
        Name = "rich-text.measure-plain-runs-50k",
        Description = "Measure 50,000 plain rich-text line heights through BuildRuns/MeasureRuns",
        Iterations = 5,
        WarmupIterations = 1,
        Setup = () => CreateRichTextMeasureState(50_000),
        Body = state =>
        {
            var measure = (RichTextMeasureState)state;
            float total = 0;
            int count = measure.Document.Text.LineCount;
            for (int line = 0; line < count; line++)
            {
                int start = measure.Document.Text.FromPosition(line, 0);
                int length = measure.Document.Text.GetLineLength(line);
                total += measure.Document.MeasureLine(start, length, measure.Font).Height;
            }
            measure.TotalHeight = total;
        },
        Report = state => $"height {((RichTextMeasureState)state).TotalHeight:F1}",
    };

    private static RichTextMeasureState CreateRichTextMeasureState(int lineCount)
    {
        var builder = new System.Text.StringBuilder();
        for (int i = 0; i < lineCount; i++)
            builder.Append("Line ").Append(i).Append(": some text of an ordinary length\n");

        return new RichTextMeasureState(
            new RichTextDocument { Content = builder.ToString() },
            Font.Default);
    }

    /// <summary>
    /// A frame of panels with gradient backgrounds, gradient borders and a page
    /// indicator, drawn through HeadlessGraphics: the framework's own allocations per
    /// frame, without what a backend allocates. Guards 0.18.1: each gradient used to
    /// copy its stops into a new array on every draw, and the indicator gathered the
    /// pages into a new list on every ask.
    /// </summary>
    private static Benchmark RenderGradients() => new()
    {
        Name = "render.headless-gradients",
        Description = "FormRenderer.Render of 40 gradient panels, 20 gradient borders and a page indicator into HeadlessGraphics",
        Iterations = 300,
        Setup = () =>
        {
            List<GradientStop> stops =
            [
                new(new Color(30, 90, 200), 0f),
                new(new Color(120, 40, 180), 0.5f),
                new(new Color(220, 60, 120), 1f),
            ];

            var grid = new UniformGrid { Columns = 8 };

            for (int i = 0; i < 40; i++)
                grid.Children.Add(new Panel { BackgroundGradient = stops, BackgroundGradientAngle = i * 9 });

            for (int i = 0; i < 20; i++)
                grid.Children.Add(new GradientBorder { Stops = [.. stops] });

            var pages = new PageControl();

            for (int i = 0; i < 8; i++)
                pages.Children.Add(new Page());

            grid.Children.Add(new PageIndicator { Target = pages });
            grid.Children.Add(pages);

            var form = new Form { Size = new Size(Scenes.DefaultWidth, Scenes.DefaultHeight), Content = grid };
            form.UpdateLayout();

            return new GradientState(form, new HeadlessGraphics());
        },
        Body = state =>
        {
            var gradients = (GradientState)state;
            FormRenderer.Render(gradients.Form, gradients.Graphics);
        },
    };

    private sealed record GradientState(Form Form, HeadlessGraphics Graphics);

    private sealed class LongLineCacheState(ITextMeasurer measurer)
    {
        public ITextMeasurer Measurer { get; } = measurer;
        public List<WeakReference<TextLineLayout>> Probes { get; } = [];
        public int NextBatch { get; set; }
    }

    private sealed class TextEditMergeState
    {
        public TextEdit? LastEdit { get; set; }
    }

    private sealed class RichTextMeasureState(RichTextDocument document, Font font)
    {
        public RichTextDocument Document { get; } = document;
        public Font Font { get; } = font;
        public float TotalHeight { get; set; }
    }

    private sealed class LineIndexState(TextDocument document)
    {
        public TextDocument Document { get; } = document;
        public int Checksum { get; set; }
    }

    private sealed class ChurnState(SkiaTextMeasurer measurer, int next)
    {
        public SkiaTextMeasurer Measurer { get; } = measurer;
        public int Next { get; set; } = next;
    }

    private sealed class FallbackState(SkiaTextMeasurer measurer, int next)
    {
        public SkiaTextMeasurer Measurer { get; } = measurer;
        public int Next { get; set; } = next;
    }
}