using System.Runtime.InteropServices;
using ZeppelinForms.Core;
using ZeppelinForms.Drawing;

namespace ZeppelinForms.Browser;

/// <summary>
/// The unmanaged raster surface keeps the previous frame. For a clipped repaint
/// the browser receives a packed tile or a contiguous band in one call.
/// </summary>
internal sealed class BrowserSurface(IGraphicsBackend graphics, Func<int, int, GlTarget>? target) : IDisposable
{
    public bool UsesWebGl => target is not null;
    private Action? _makeCurrent;
    public void LoseContext() => Release();

    private nint _pixels;
    private byte[]? _tile;
    private IRenderSurface? _surface;

    private int _width;
    private int _height;

    /// <summary>The size is physical: canvas.width, not the CSS width.</summary>
    public void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        if (width == _width && height == _height && _surface is not null) return;

        if (target is not null)
        {
            GlTarget gl = target(width, height);
            _makeCurrent = gl.MakeCurrent;
            _makeCurrent?.Invoke();
            if (_surface is IGlSurface existing)
                existing.Resize(width, height);
            else
                _surface = graphics.CreateGlSurface(gl)
                    ?? throw new ZfPlatformException("This graphics backend cannot render into WebGL2.");
            _width = width;
            _height = height;
            return;
        }

        Release();

        _width = width;
        _height = height;

        int stride = checked(width * 4);
        _pixels = Marshal.AllocHGlobal(checked(stride * height));

        try
        {
            // Rgba8888, not Bgra: ImageData in a browser stores bytes in RGBA order.
            // Premul equals Unpremul for an opaque frame, while an Unpremul raster
            // surface is not supported by Skia everywhere
            _surface = graphics.CreatePixelSurface(
                new PixelBuffer(_pixels, width, height, stride, PixelFormat.Rgba8888))
                ?? throw new ZfPlatformException(
                    $"The {graphics.Name} backend draws on the GPU only, and needs BrowserPlatform.CreateWebGl.");
        }
        catch
        {
            Release();
            throw;
        }
    }

    public Graphics? BeginFrame()
    {
        if (_surface is null) return null;
        _makeCurrent?.Invoke();
        return _surface.BeginFrame();
    }

    public unsafe void EndFrame(PixelRegion? region)
    {
        if (_surface is null) return;

        _surface.EndFrame();
        if (UsesWebGl || _pixels == 0) return;

        int stride = checked(_width * 4);
        var pixels = new Span<byte>((void*)_pixels, checked(stride * _height));
        if (region is not { } dirty)
        {
            Interop.Present(pixels, _width, _height);
            return;
        }

        if (dirty.ShouldPack(stride))
        {
            _tile ??= new byte[PixelRegion.MaxTileBytes];
            Interop.PresentTile(dirty.Pack(pixels, stride, _tile), dirty.X, dirty.Y, dirty.Width, dirty.Height);
        }
        else
        {
            Interop.PresentBand(dirty.Rows(pixels, stride), dirty.X, dirty.Y, dirty.Width, dirty.Height);
        }
    }

    private void Release()
    {
        _surface?.Dispose();
        _surface = null;

        if (_pixels != 0)
        {
            Marshal.FreeHGlobal(_pixels);
            _pixels = 0;
        }

        _width = 0;
        _height = 0;
    }

    public void Dispose()
    {
        _tile = null;
        Release();
    }
}