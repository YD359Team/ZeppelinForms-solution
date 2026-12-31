using System.Numerics;
using SkiaSharp;
using Xunit;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Headless;
using ZeppelinForms.Skia;

namespace ZeppelinForms.UnitTests;

public class MatrixScopeTests
{
    private sealed class Recorder : HeadlessGraphics
    {
        private readonly Stack<Matrix3x2> _stack = new();
        public Matrix3x2 Current { get; private set; } = Matrix3x2.Identity;
        public int Depth => _stack.Count;
        public bool Fail { get; set; }
        public override void Save() => _stack.Push(Current);
        public override void Restore() => Current = _stack.Pop();
        public override void Translate(float dx, float dy) => Current = Matrix3x2.CreateTranslation(dx, dy) * Current;
        public override void Rotate(float degrees) => Current = Matrix3x2.CreateRotation(degrees * MathF.PI / 180) * Current;
        public override void Scale(float sx, float sy)
        {
            if (Fail) throw new InvalidOperationException();
            Current = Matrix3x2.CreateScale(sx, sy) * Current;
        }
        public override void Skew(float sx, float sy) => Current = new Matrix3x2(1, sy, sx, 1, 0, 0) * Current;
    }

    [Fact]
    public void FittingAndZoomingPreserveTheWorldPointUnderThePointer()
    {
        var view = new Rectangle(10, 20, 200, 100);
        var camera = Camera2D.Fit(new Rectangle(-25, 0, 50, 50), view);
        Assert.Equal(2f, camera.Zoom);
        Assert.Equal(new Point(110, 70), camera.ToScreen(new Point(0, 25), view));
        Point cursor = new(90, 92);
        Point world = camera.ToWorld(cursor, view);
        camera = camera.ZoomAt(cursor, 8, view);
        Assert.Equal(cursor, camera.ToScreen(world, view));
        Assert.Equal(world, camera.ToWorld(cursor, view));
        camera = camera.Pan(12, -8);
        Assert.Equal(new Point(102, 84), camera.ToScreen(world, view));
        Assert.Equal(new Point(110, 70), default(Camera2D).ToScreen(default, view));
    }

    [Fact]
    public void InvalidCamerasAndClipsLeaveTheDrawingStackAlone()
    {
        var g = new Recorder();
        Assert.Throws<ArgumentOutOfRangeException>("zoom", () => new Camera2D(default, 0));
        Assert.Throws<ArgumentOutOfRangeException>("center", () => new Camera2D(new Point(float.NaN, 0), 1));
        Assert.Throws<ArgumentOutOfRangeException>("viewport", () => { using var scope = g.PushViewport(default, default); });
        Assert.Equal(0, g.Depth);
        g.Fail = true;
        Assert.Throws<InvalidOperationException>(() =>
        {
            using var scope = g.PushViewport(new Rectangle(0, 0, 40, 40), new Camera2D(default, 2));
        });
        Assert.Equal(0, g.Depth);
        Assert.Equal(Matrix3x2.Identity, g.Current);
    }

    [Fact]
    public void AdjacentViewportsRestoreTheParentClipAndTransform()
    {
        using var target = new SKBitmap(64, 32);
        using var canvas = new SKCanvas(target);
        var g = new SkiaGraphics(canvas);
        canvas.Clear(SKColors.White);
        using (g.PushTransform(Matrix3x2.CreateTranslation(2, 0)))
        {
            using (g.PushViewport(new Rectangle(4, 4, 16, 16), new Camera2D(new Point(5, 5), 2)))
                g.FillRectangle(new Rectangle(5, 5, 40, 40), Colors.Black);
            using (g.PushViewport(new Rectangle(30, 4, 16, 16), default))
                g.FillRectangle(new Rectangle(0, 0, 2, 2), Colors.Black);
        }
        canvas.Flush();
        Assert.Equal(SKColors.Black, target.GetPixel(14, 12));
        Assert.Equal(SKColors.White, target.GetPixel(22, 12));
        Assert.Equal(SKColors.White, target.GetPixel(14, 20));
        Assert.Equal(SKColors.Black, target.GetPixel(40, 12));
    }

    [Fact]
    public void FallbackMatchesNumericsWithReflectionsShearsAndCollapsedAxes()
    {
        var g = new Recorder();
        Matrix3x2[] cases =
        [
            new(-3, 4, 2, 1, 7, 9), new(1, 2, 4, 6, 8, 0),
            new(0, 0, 3, 1, 5, 6), new(1, 2, 2, 4, 7, 8),
            new(0, 0, 0, 0, 1, 2), Matrix3x2.Identity
        ];
        foreach (Matrix3x2 matrix in cases)
        {
            using (g.PushTransform(matrix))
            {
                foreach (Vector2 v in new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY })
                    Assert.InRange(Vector2.Distance(Vector2.Transform(v, matrix), Vector2.Transform(v, g.Current)), 0f, 0.0001f);
            }
            Assert.Equal(Matrix3x2.Identity, g.Current);
        }
    }

    [Fact]
    public void AFailedTransformDoesNotLeakTheSavedState()
    {
        var g = new Recorder { Fail = true };
        Assert.Throws<InvalidOperationException>(() => { using var scope = g.PushTransform(Matrix3x2.CreateTranslation(3, 5)); });
        Assert.Throws<ArgumentException>("matrix", () => { using var scope = g.PushTransform(Matrix3x2.CreateScale(float.NaN)); });
        Assert.Equal(Matrix3x2.Identity, g.Current);
        Assert.Equal(0, g.Depth);
    }

    [Fact]
    public void NestedSkiaTransformsRestoreTheParentAndThenTheOriginalCanvas()
    {
        using var target = new SKBitmap(32, 32);
        using var canvas = new SKCanvas(target);
        var g = new SkiaGraphics(canvas);
        canvas.Clear(SKColors.White);
        var box = new Rectangle(0, 0, 2, 2);
        using (g.PushTransform(Matrix3x2.CreateScale(2)))
        {
            using (g.PushTransform(Matrix3x2.CreateTranslation(5, 3)))
                g.FillRectangle(box, Colors.Black);
            g.FillRectangle(box, Colors.Black);
        }
        g.FillRectangle(new Rectangle(20, 20, 2, 2), Colors.Black);
        canvas.Flush();
        Assert.Equal(SKColors.Black, target.GetPixel(11, 7));
        Assert.Equal(SKColors.White, target.GetPixel(6, 4));
        Assert.Equal(SKColors.Black, target.GetPixel(3, 3));
        Assert.Equal(SKColors.Black, target.GetPixel(21, 21));
    }
}
