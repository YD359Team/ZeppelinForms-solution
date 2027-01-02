using SkiaSharp;
using Xunit;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Headless;
using ZeppelinForms.Skia;

namespace ZeppelinForms.UnitTests;

public class GraphicsBatchTests
{
    private sealed class Recorder : HeadlessGraphics
    {
        public List<Point> Edges { get; } = [];
        public override void DrawLines(ReadOnlySpan<Point> points, Color color, float width)
        {
            foreach (Point point in points) Edges.Add(point);
        }

        public List<Point[]> Faces { get; } = [];
        public List<Rectangle> Markers { get; } = [];
        public List<Rectangle> Boxes { get; } = [];

        public override void FillPolygon(ReadOnlySpan<Point> points, Color color) => Faces.Add(points.ToArray());
        public override void FillEllipse(Rectangle rect, Color color) => Markers.Add(rect);
        public override void FillRectangle(Rectangle rect, Color color) => Boxes.Add(rect);
    }

    [Fact]
    public void ShortFacesValidateBeforePaintingAndAcceptTheLargestVertex()
    {
        using var bitmap = new SKBitmap(16, 16);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        var g = new SkiaGraphics(canvas);
        var texture = new WritableBitmap(1, 1);
        texture.UpdatePixels([255, 0, 0, 255]);
        var points = new Point[65536];
        points[1] = new(16, 0);
        points[65535] = new(0, 16);
        Point[] uv = new Point[points.Length];
        uv[1] = new(1, 0);
        uv[65535] = new(0, 1);
        Assert.Throws<ArgumentException>("indices", () =>
            g.DrawTexturedTriangles16(points, uv, [0, 1, 65535, 0], texture.Image));
        Assert.Throws<ArgumentException>("indices", () =>
            g.DrawTexturedTriangles16(points.AsSpan(0, 3), uv.AsSpan(0, 3), [0, 1, 2, 0, 1, 3], texture.Image));
        Assert.Equal(SKColors.White, bitmap.GetPixel(2, 2));
        g.DrawTexturedTriangles16(points, uv, [0, 1, 65535], texture.Image);
        canvas.Flush();
        Assert.Equal(SKColors.Red, bitmap.GetPixel(2, 2));
    }

    [Fact]
    public void TexturedTrianglesValidateEveryFaceBeforePaintingAndKeepTheLastChunk()
    {
        using var bitmap = new SKBitmap(16, 16);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        var g = new SkiaGraphics(canvas);
        var texture = new WritableBitmap(1, 1);
        texture.UpdatePixels([255, 0, 0, 255]);
        Point[] v = [new(0, 0), new(16, 0), new(0, 16)];
        Point[] uv = [new(0, 0), new(1, 0), new(0, 1)];
        Assert.Throws<ArgumentException>("textureCoordinates", () =>
            g.DrawTexturedTriangles(v, [], [0, 1, 2], texture.Image));
        Assert.Throws<ArgumentException>("indices", () =>
            g.DrawTexturedTriangles(v, uv, [0, 1, 2, 0, 1, 3], texture.Image));
        Assert.Equal(SKColors.White, bitmap.GetPixel(2, 2));

        int[] faces = new int[12288 + 3];
        faces[^2] = 1;
        faces[^1] = 2;
        g.DrawTexturedTriangles(v, uv, faces, texture.Image);
        canvas.Flush();
        Assert.Equal(SKColors.Red, bitmap.GetPixel(2, 2));
        Assert.Equal(SKColors.White, bitmap.GetPixel(14, 14));
    }

    [Fact]
    public void WireframesValidateTheLastFaceBeforeSubmittingAnyEdges()
    {
        var g = new Recorder();
        Point[] v = [new(0, 0), new(10, 0), new(0, 10)];
        ushort[] faces = new ushort[65 * 3];
        for (int i = 0; i < faces.Length; i++) faces[i] = (ushort)(i % 3);
        faces[^1] = 3;
        Assert.Throws<ArgumentException>("indices", () => g.DrawWireframe(v, faces, Colors.Black, 1));
        Assert.Throws<ArgumentException>("indices", () => g.DrawWireframe(v, [0, 1], Colors.Black, 1));
        g.DrawWireframe(v, [], Colors.Black, 1);
        Assert.Empty(g.Edges);
        faces[^1] = 2;
        g.DrawWireframe(v, faces, Colors.Black, 1);
        Point[] expected = [v[0], v[1], v[1], v[2], v[2], v[0]];
        Assert.Equal(Enumerable.Repeat(expected, 65).SelectMany(face => face), g.Edges);
    }

    [Fact]
    public void InvalidFacesDoNotLeaveAPartialDrawing()
    {
        var g = new Recorder();
        Point[] vertices = [new(0, 0), new(10, 0), new(0, 10)];
        foreach (int[] invalid in new int[][] { [0, 1, 2, 0], [0, 1, 2, 1, 2, -1], [0, 1, 2, 0, 1, 3] })
            Assert.Throws<ArgumentException>("indices", () => g.FillTriangles(vertices, invalid, Colors.Black));
        Assert.Empty(g.Faces);
    }

    [Fact]
    public void TheFallbackPreservesIndexOrderAndCentersMarkers()
    {
        var g = new Recorder();
        Point[] v = [new(0, 0), new(8, 0), new(8, 8), new(0, 8)];
        g.FillTriangles([], [], Colors.Black);
        g.FillTriangles(v, [0, 2, 1, 0, 3, 2], Colors.Black);
        Assert.Collection(g.Faces,
            face => Assert.Equal(new[] { v[0], v[2], v[1] }, face),
            face => Assert.Equal(new[] { v[0], v[3], v[2] }, face));

        g.DrawPoints(v, Colors.Black, 0);
        g.DrawPoints([v[2]], Colors.Black, 6);
        Assert.Equal(new Rectangle(5, 5, 6, 6), Assert.Single(g.Markers));
        Rectangle[] boxes = [new(1, 2, 3, 4), new(2, 3, 4, 5)];
        g.FillRectangles(boxes, Colors.Black);
        Assert.Equal(boxes, g.Boxes);
    }

    [Theory]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(161)]
    [InlineData(257)]
    public void SkiaRendersBothABlockAndItsLastMarkerWithoutConnectingThem(int count)
    {
        using var bitmap = new SKBitmap(count * 6 + 6, 20);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        var g = new SkiaGraphics(canvas);
        Point[] vertices = new Point[count];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = new Point(3 + 6 * i, 4);
        g.DrawPoints(vertices, Colors.Black, 4);
        g.FillRectangles([new(1, 10, 5, 5), new(10, 10, 5, 5)], Colors.Black);
        canvas.Flush();
        for (int i = 0; i < vertices.Length; i++)
        {
            Assert.Equal(SKColors.Black, bitmap.GetPixel(3 + 6 * i, 4));
            Assert.Equal(SKColors.White, bitmap.GetPixel(6 + 6 * i, 4));
        }
        Assert.Equal(SKColors.Black, bitmap.GetPixel(3, 12));
        Assert.Equal(SKColors.White, bitmap.GetPixel(8, 12));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(12, 12));
    }
}
