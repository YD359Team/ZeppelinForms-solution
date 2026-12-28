using System.Runtime.InteropServices;
using ZeppelinForms.Browser;
using ZeppelinForms.Gles;

namespace ZF_Wasm;

internal static class WebGl
{
    [DllImport("zf_webgl")]
    private static extern int zf_create();

    [DllImport("zf_webgl")]
    private static extern int zf_current();

    [DllImport("zf_webgl")]
    private static extern nint zf_proc([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    internal static BrowserPlatform CreatePlatform() =>
        zf_create() > 0
            ? BrowserPlatform.CreateWebGl(GlesGraphicsBackend.Instance, zf_proc, MakeCurrent)
            : BrowserPlatform.Create();

    private static void MakeCurrent()
    {
        if (zf_current() != 0) throw new InvalidOperationException("The WebGL2 context is unavailable.");
    }
}
