using System.Runtime.InteropServices;
using ZeppelinForms.Core;

namespace ZeppelinForms.Gles;

/// <summary>
/// The OpenGL ES 3.0 functions the renderer calls, loaded by name through the platform's
/// loader — eglGetProcAddress, wglGetProcAddress, the browser's WebGL2 glue.
/// </summary>
/// <remarks>
/// <para>
/// One table per context: a function's address may differ between contexts on WGL, and
/// every window has a context of its own. The calls go straight through unmanaged function
/// pointers, no delegates and no marshalling: a frame makes thousands of them.
/// </para>
/// <para>
/// Only what OpenGL ES 3.0 and desktop OpenGL 3.3 core have in common is used, so one
/// renderer serves EGL, ANGLE, WebGL2 and WGL alike; the shaders differ in their
/// <c>#version</c> line only.
/// </para>
/// </remarks>
internal sealed unsafe class Gl
{
    #region Constants

    public const uint GL_NO_ERROR = 0;
    public const uint GL_VENDOR = 0x1F00;
    public const uint GL_RENDERER = 0x1F01;
    public const uint GL_VERSION = 0x1F02;

    public const uint GL_DEPTH_BUFFER_BIT = 0x0100;
    public const uint GL_STENCIL_BUFFER_BIT = 0x0400;
    public const uint GL_COLOR_BUFFER_BIT = 0x4000;

    public const uint GL_TRIANGLES = 0x0004;
    public const uint GL_TRIANGLE_STRIP = 0x0005;

    public const uint GL_ZERO = 0;
    public const uint GL_ONE = 1;
    public const uint GL_ONE_MINUS_SRC_ALPHA = 0x0303;
    public const uint GL_ONE_MINUS_SRC_COLOR = 0x0301;

    public const uint GL_BLEND = 0x0BE2;
    public const uint GL_CULL_FACE = 0x0B44;
    public const uint GL_DEPTH_TEST = 0x0B71;
    public const uint GL_STENCIL_TEST = 0x0B90;
    public const uint GL_SCISSOR_TEST = 0x0C11;
    public const uint GL_DITHER = 0x0BD0;

    public const uint GL_NEVER = 0x0200;
    public const uint GL_EQUAL = 0x0202;
    public const uint GL_ALWAYS = 0x0207;
    public const uint GL_KEEP = 0x1E00;
    public const uint GL_INCR = 0x1E02;

    public const uint GL_UNPACK_ALIGNMENT = 0x0CF5;
    public const uint GL_PIXEL_PACK_BUFFER = 0x88EB;
    public const uint GL_PACK_ROW_LENGTH = 0x0D02;
    public const uint GL_PACK_SKIP_ROWS = 0x0D03;
    public const uint GL_PACK_SKIP_PIXELS = 0x0D04;
    public const uint GL_PACK_ALIGNMENT = 0x0D05;
    public const uint GL_UNPACK_ROW_LENGTH = 0x0CF2;
    public const uint GL_MAX_TEXTURE_SIZE = 0x0D33;

    public const uint GL_UNSIGNED_BYTE = 0x1401;
    public const uint GL_UNSIGNED_SHORT = 0x1403;
    public const uint GL_UNSIGNED_INT = 0x1405;
    public const uint GL_FLOAT = 0x1406;

    public const uint GL_RED = 0x1903;
    public const uint GL_RGBA = 0x1908;
    public const uint GL_R8 = 0x8229;
    public const uint GL_RGBA8 = 0x8058;
    public const uint GL_DEPTH24_STENCIL8 = 0x88F0;

    public const uint GL_TEXTURE_2D = 0x0DE1;
    public const uint GL_TEXTURE0 = 0x84C0;
    public const uint GL_TEXTURE_MAG_FILTER = 0x2800;
    public const uint GL_TEXTURE_MIN_FILTER = 0x2801;
    public const uint GL_TEXTURE_WRAP_S = 0x2802;
    public const uint GL_TEXTURE_WRAP_T = 0x2803;
    public const int GL_NEAREST = 0x2600;
    public const int GL_LINEAR = 0x2601;
    public const int GL_LINEAR_MIPMAP_LINEAR = 0x2703;
    public const int GL_REPEAT = 0x2901;
    public const int GL_CLAMP_TO_EDGE = 0x812F;

    public const uint GL_ARRAY_BUFFER = 0x8892;
    public const uint GL_ELEMENT_ARRAY_BUFFER = 0x8893;
    public const uint GL_STREAM_DRAW = 0x88E0;

    public const uint GL_FRAGMENT_SHADER = 0x8B30;
    public const uint GL_VERTEX_SHADER = 0x8B31;
    public const uint GL_COMPILE_STATUS = 0x8B81;
    public const uint GL_LINK_STATUS = 0x8B82;
    public const uint GL_INFO_LOG_LENGTH = 0x8B84;

    public const uint GL_FRAMEBUFFER = 0x8D40;
    public const uint GL_READ_FRAMEBUFFER = 0x8CA8;
    public const uint GL_DRAW_FRAMEBUFFER = 0x8CA9;
    public const uint GL_RENDERBUFFER = 0x8D41;
    public const uint GL_COLOR_ATTACHMENT0 = 0x8CE0;
    public const uint GL_DEPTH_STENCIL_ATTACHMENT = 0x821A;
    public const uint GL_FRAMEBUFFER_COMPLETE = 0x8CD5;
    public const uint GL_FRAMEBUFFER_BINDING = 0x8CA6;

    #endregion

#if BROWSER
    // The WASM interpreter needs a statically generated interop signature for
    // each GL call. Emscripten links these symbols into the application.
    public Gl(Func<string, nint> getProcAddress) { }

    [DllImport("zf_webgl")]
    private static extern byte* glGetString(uint a0);
    public byte* GetString(uint a0) => glGetString(a0);

    [DllImport("zf_webgl")]
    private static extern void glGetIntegerv(uint a0, int* a1);
    public void GetIntegerv(uint a0, int* a1) => glGetIntegerv(a0, a1);

    [DllImport("zf_webgl")]
    private static extern uint glGetError();
    public uint GetError() => glGetError();

    [DllImport("zf_webgl")]
    private static extern void glFlush();
    public void Flush() => glFlush();

    [DllImport("zf_webgl")]
    private static extern void glViewport(int a0, int a1, int a2, int a3);
    public void Viewport(int a0, int a1, int a2, int a3) => glViewport(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glScissor(int a0, int a1, int a2, int a3);
    public void Scissor(int a0, int a1, int a2, int a3) => glScissor(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glEnable(uint a0);
    public void Enable(uint a0) => glEnable(a0);

    [DllImport("zf_webgl")]
    private static extern void glDisable(uint a0);
    public void Disable(uint a0) => glDisable(a0);

    [DllImport("zf_webgl")]
    private static extern void glBlendFunc(uint a0, uint a1);
    public void BlendFunc(uint a0, uint a1) => glBlendFunc(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glClearColor(float a0, float a1, float a2, float a3);
    public void ClearColor(float a0, float a1, float a2, float a3) => glClearColor(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glClearStencil(int a0);
    public void ClearStencil(int a0) => glClearStencil(a0);

    [DllImport("zf_webgl")]
    private static extern void glClear(uint a0);
    public void Clear(uint a0) => glClear(a0);

    [DllImport("zf_webgl")]
    private static extern void glColorMask(byte a0, byte a1, byte a2, byte a3);
    public void ColorMask(byte a0, byte a1, byte a2, byte a3) => glColorMask(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glStencilFunc(uint a0, int a1, uint a2);
    public void StencilFunc(uint a0, int a1, uint a2) => glStencilFunc(a0, a1, a2);

    [DllImport("zf_webgl")]
    private static extern void glStencilOp(uint a0, uint a1, uint a2);
    public void StencilOp(uint a0, uint a1, uint a2) => glStencilOp(a0, a1, a2);

    [DllImport("zf_webgl")]
    private static extern void glStencilMask(uint a0);
    public void StencilMask(uint a0) => glStencilMask(a0);

    [DllImport("zf_webgl")]
    private static extern uint glCreateShader(uint a0);
    public uint CreateShader(uint a0) => glCreateShader(a0);

    [DllImport("zf_webgl")]
    private static extern void glShaderSource(uint a0, int a1, byte** a2, int* a3);
    public void ShaderSource(uint a0, int a1, byte** a2, int* a3) => glShaderSource(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glCompileShader(uint a0);
    public void CompileShader(uint a0) => glCompileShader(a0);

    [DllImport("zf_webgl")]
    private static extern void glGetShaderiv(uint a0, uint a1, int* a2);
    public void GetShaderiv(uint a0, uint a1, int* a2) => glGetShaderiv(a0, a1, a2);

    [DllImport("zf_webgl")]
    private static extern void glGetShaderInfoLog(uint a0, int a1, int* a2, byte* a3);
    public void GetShaderInfoLog(uint a0, int a1, int* a2, byte* a3) => glGetShaderInfoLog(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glDeleteShader(uint a0);
    public void DeleteShader(uint a0) => glDeleteShader(a0);

    [DllImport("zf_webgl")]
    private static extern uint glCreateProgram();
    public uint CreateProgram() => glCreateProgram();

    [DllImport("zf_webgl")]
    private static extern void glAttachShader(uint a0, uint a1);
    public void AttachShader(uint a0, uint a1) => glAttachShader(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glLinkProgram(uint a0);
    public void LinkProgram(uint a0) => glLinkProgram(a0);

    [DllImport("zf_webgl")]
    private static extern void glGetProgramiv(uint a0, uint a1, int* a2);
    public void GetProgramiv(uint a0, uint a1, int* a2) => glGetProgramiv(a0, a1, a2);

    [DllImport("zf_webgl")]
    private static extern void glGetProgramInfoLog(uint a0, int a1, int* a2, byte* a3);
    public void GetProgramInfoLog(uint a0, int a1, int* a2, byte* a3) => glGetProgramInfoLog(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glUseProgram(uint a0);
    public void UseProgram(uint a0) => glUseProgram(a0);

    [DllImport("zf_webgl")]
    private static extern void glDeleteProgram(uint a0);
    public void DeleteProgram(uint a0) => glDeleteProgram(a0);

    [DllImport("zf_webgl")]
    private static extern int glGetUniformLocation(uint a0, byte* a1);
    public int GetUniformLocation(uint a0, byte* a1) => glGetUniformLocation(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glUniform1i(int a0, int a1);
    public void Uniform1i(int a0, int a1) => glUniform1i(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glUniform1f(int a0, float a1);
    public void Uniform1f(int a0, float a1) => glUniform1f(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glUniform4f(int a0, float a1, float a2, float a3, float a4);
    public void Uniform4f(int a0, float a1, float a2, float a3, float a4) => glUniform4f(a0, a1, a2, a3, a4);

    [DllImport("zf_webgl")]
    private static extern void glUniform2f(int a0, float a1, float a2);
    public void Uniform2f(int a0, float a1, float a2) => glUniform2f(a0, a1, a2);

    [DllImport("zf_webgl")]
    private static extern void glGenVertexArrays(int a0, uint* a1);
    public void GenVertexArrays(int a0, uint* a1) => glGenVertexArrays(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glBindVertexArray(uint a0);
    public void BindVertexArray(uint a0) => glBindVertexArray(a0);

    [DllImport("zf_webgl")]
    private static extern void glDeleteVertexArrays(int a0, uint* a1);
    public void DeleteVertexArrays(int a0, uint* a1) => glDeleteVertexArrays(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glGenBuffers(int a0, uint* a1);
    public void GenBuffers(int a0, uint* a1) => glGenBuffers(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glBindBuffer(uint a0, uint a1);
    public void BindBuffer(uint a0, uint a1) => glBindBuffer(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glBufferData(uint a0, nint a1, void* a2, uint a3);
    public void BufferData(uint a0, nint a1, void* a2, uint a3) => glBufferData(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glDeleteBuffers(int a0, uint* a1);
    public void DeleteBuffers(int a0, uint* a1) => glDeleteBuffers(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glEnableVertexAttribArray(uint a0);
    public void EnableVertexAttribArray(uint a0) => glEnableVertexAttribArray(a0);

    [DllImport("zf_webgl")]
    private static extern void glVertexAttribPointer(uint a0, int a1, uint a2, byte a3, int a4, nint a5);
    public void VertexAttribPointer(uint a0, int a1, uint a2, byte a3, int a4, nint a5) => glVertexAttribPointer(a0, a1, a2, a3, a4, a5);

    [DllImport("zf_webgl")]
    private static extern void glDrawElements(uint a0, int a1, uint a2, nint a3);
    public void DrawElements(uint a0, int a1, uint a2, nint a3) => glDrawElements(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glDrawArrays(uint a0, int a1, int a2);
    public void DrawArrays(uint a0, int a1, int a2) => glDrawArrays(a0, a1, a2);

    [DllImport("zf_webgl")]
    private static extern void glGenTextures(int a0, uint* a1);
    public void GenTextures(int a0, uint* a1) => glGenTextures(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glBindTexture(uint a0, uint a1);
    public void BindTexture(uint a0, uint a1) => glBindTexture(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glActiveTexture(uint a0);
    public void ActiveTexture(uint a0) => glActiveTexture(a0);

    [DllImport("zf_webgl")]
    private static extern void glTexImage2D(uint a0, int a1, int a2, int a3, int a4, int a5, uint a6, uint a7, void* a8);
    public void TexImage2D(uint a0, int a1, int a2, int a3, int a4, int a5, uint a6, uint a7, void* a8) => glTexImage2D(a0, a1, a2, a3, a4, a5, a6, a7, a8);

    [DllImport("zf_webgl")]
    private static extern void glTexSubImage2D(uint a0, int a1, int a2, int a3, int a4, int a5, uint a6, uint a7, void* a8);
    public void TexSubImage2D(uint a0, int a1, int a2, int a3, int a4, int a5, uint a6, uint a7, void* a8) => glTexSubImage2D(a0, a1, a2, a3, a4, a5, a6, a7, a8);

    [DllImport("zf_webgl")]
    private static extern void glTexParameteri(uint a0, uint a1, int a2);
    public void TexParameteri(uint a0, uint a1, int a2) => glTexParameteri(a0, a1, a2);

    [DllImport("zf_webgl")]
    private static extern void glDeleteTextures(int a0, uint* a1);
    public void DeleteTextures(int a0, uint* a1) => glDeleteTextures(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glPixelStorei(uint a0, int a1);
    public void PixelStorei(uint a0, int a1) => glPixelStorei(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glGenerateMipmap(uint a0);
    public void GenerateMipmap(uint a0) => glGenerateMipmap(a0);

    [DllImport("zf_webgl")]
    private static extern void glReadPixels(int a0, int a1, int a2, int a3, uint a4, uint a5, void* a6);
    public void ReadPixels(int a0, int a1, int a2, int a3, uint a4, uint a5, void* a6) => glReadPixels(a0, a1, a2, a3, a4, a5, a6);

    [DllImport("zf_webgl")]
    private static extern void glGenFramebuffers(int a0, uint* a1);
    public void GenFramebuffers(int a0, uint* a1) => glGenFramebuffers(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glBindFramebuffer(uint a0, uint a1);
    public void BindFramebuffer(uint a0, uint a1) => glBindFramebuffer(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glFramebufferTexture2D(uint a0, uint a1, uint a2, uint a3, int a4);
    public void FramebufferTexture2D(uint a0, uint a1, uint a2, uint a3, int a4) => glFramebufferTexture2D(a0, a1, a2, a3, a4);

    [DllImport("zf_webgl")]
    private static extern uint glCheckFramebufferStatus(uint a0);
    public uint CheckFramebufferStatus(uint a0) => glCheckFramebufferStatus(a0);

    [DllImport("zf_webgl")]
    private static extern void glDeleteFramebuffers(int a0, uint* a1);
    public void DeleteFramebuffers(int a0, uint* a1) => glDeleteFramebuffers(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glGenRenderbuffers(int a0, uint* a1);
    public void GenRenderbuffers(int a0, uint* a1) => glGenRenderbuffers(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glBindRenderbuffer(uint a0, uint a1);
    public void BindRenderbuffer(uint a0, uint a1) => glBindRenderbuffer(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glRenderbufferStorage(uint a0, uint a1, int a2, int a3);
    public void RenderbufferStorage(uint a0, uint a1, int a2, int a3) => glRenderbufferStorage(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glFramebufferRenderbuffer(uint a0, uint a1, uint a2, uint a3);
    public void FramebufferRenderbuffer(uint a0, uint a1, uint a2, uint a3) => glFramebufferRenderbuffer(a0, a1, a2, a3);

    [DllImport("zf_webgl")]
    private static extern void glDeleteRenderbuffers(int a0, uint* a1);
    public void DeleteRenderbuffers(int a0, uint* a1) => glDeleteRenderbuffers(a0, a1);

    [DllImport("zf_webgl")]
    private static extern void glBlitFramebuffer(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7, uint a8, int a9);
    public void BlitFramebuffer(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7, uint a8, int a9) => glBlitFramebuffer(a0, a1, a2, a3, a4, a5, a6, a7, a8, a9);
#else
    #region Functions

    public readonly delegate* unmanaged<uint, byte*> GetString;
    public readonly delegate* unmanaged<uint, int*, void> GetIntegerv;
    public readonly delegate* unmanaged<uint> GetError;
    public readonly delegate* unmanaged<void> Flush;

    public readonly delegate* unmanaged<int, int, int, int, void> Viewport;
    public readonly delegate* unmanaged<int, int, int, int, void> Scissor;
    public readonly delegate* unmanaged<uint, void> Enable;
    public readonly delegate* unmanaged<uint, void> Disable;
    public readonly delegate* unmanaged<uint, uint, void> BlendFunc;
    public readonly delegate* unmanaged<float, float, float, float, void> ClearColor;
    public readonly delegate* unmanaged<int, void> ClearStencil;
    public readonly delegate* unmanaged<uint, void> Clear;
    public readonly delegate* unmanaged<byte, byte, byte, byte, void> ColorMask;
    public readonly delegate* unmanaged<uint, int, uint, void> StencilFunc;
    public readonly delegate* unmanaged<uint, uint, uint, void> StencilOp;
    public readonly delegate* unmanaged<uint, void> StencilMask;

    public readonly delegate* unmanaged<uint, uint> CreateShader;
    public readonly delegate* unmanaged<uint, int, byte**, int*, void> ShaderSource;
    public readonly delegate* unmanaged<uint, void> CompileShader;
    public readonly delegate* unmanaged<uint, uint, int*, void> GetShaderiv;
    public readonly delegate* unmanaged<uint, int, int*, byte*, void> GetShaderInfoLog;
    public readonly delegate* unmanaged<uint, void> DeleteShader;
    public readonly delegate* unmanaged<uint> CreateProgram;
    public readonly delegate* unmanaged<uint, uint, void> AttachShader;
    public readonly delegate* unmanaged<uint, void> LinkProgram;
    public readonly delegate* unmanaged<uint, uint, int*, void> GetProgramiv;
    public readonly delegate* unmanaged<uint, int, int*, byte*, void> GetProgramInfoLog;
    public readonly delegate* unmanaged<uint, void> UseProgram;
    public readonly delegate* unmanaged<uint, void> DeleteProgram;
    public readonly delegate* unmanaged<uint, byte*, int> GetUniformLocation;
    public readonly delegate* unmanaged<int, int, void> Uniform1i;
    public readonly delegate* unmanaged<int, float, void> Uniform1f;
    public readonly delegate* unmanaged<int, float, float, float, float, void> Uniform4f;
    public readonly delegate* unmanaged<int, float, float, void> Uniform2f;

    public readonly delegate* unmanaged<int, uint*, void> GenVertexArrays;
    public readonly delegate* unmanaged<uint, void> BindVertexArray;
    public readonly delegate* unmanaged<int, uint*, void> DeleteVertexArrays;
    public readonly delegate* unmanaged<int, uint*, void> GenBuffers;
    public readonly delegate* unmanaged<uint, uint, void> BindBuffer;
    public readonly delegate* unmanaged<uint, nint, void*, uint, void> BufferData;
    public readonly delegate* unmanaged<int, uint*, void> DeleteBuffers;
    public readonly delegate* unmanaged<uint, void> EnableVertexAttribArray;
    public readonly delegate* unmanaged<uint, int, uint, byte, int, nint, void> VertexAttribPointer;
    public readonly delegate* unmanaged<uint, int, uint, nint, void> DrawElements;
    public readonly delegate* unmanaged<uint, int, int, void> DrawArrays;

    public readonly delegate* unmanaged<int, uint*, void> GenTextures;
    public readonly delegate* unmanaged<uint, uint, void> BindTexture;
    public readonly delegate* unmanaged<uint, void> ActiveTexture;
    public readonly delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> TexImage2D;
    public readonly delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> TexSubImage2D;
    public readonly delegate* unmanaged<uint, uint, int, void> TexParameteri;
    public readonly delegate* unmanaged<int, uint*, void> DeleteTextures;
    public readonly delegate* unmanaged<uint, int, void> PixelStorei;
    public readonly delegate* unmanaged<uint, void> GenerateMipmap;
    public readonly delegate* unmanaged<int, int, int, int, uint, uint, void*, void> ReadPixels;

    public readonly delegate* unmanaged<int, uint*, void> GenFramebuffers;
    public readonly delegate* unmanaged<uint, uint, void> BindFramebuffer;
    public readonly delegate* unmanaged<uint, uint, uint, uint, int, void> FramebufferTexture2D;
    public readonly delegate* unmanaged<uint, uint> CheckFramebufferStatus;
    public readonly delegate* unmanaged<int, uint*, void> DeleteFramebuffers;
    public readonly delegate* unmanaged<int, uint*, void> GenRenderbuffers;
    public readonly delegate* unmanaged<uint, uint, void> BindRenderbuffer;
    public readonly delegate* unmanaged<uint, uint, int, int, void> RenderbufferStorage;
    public readonly delegate* unmanaged<uint, uint, uint, uint, void> FramebufferRenderbuffer;
    public readonly delegate* unmanaged<int, uint*, void> DeleteRenderbuffers;
    public readonly delegate* unmanaged<int, int, int, int, int, int, int, int, uint, int, void> BlitFramebuffer;

    #endregion

    public Gl(Func<string, nint> getProcAddress)
    {
        ArgumentNullException.ThrowIfNull(getProcAddress);

        nint Need(string name)
        {
            nint address = getProcAddress(name);

            return address != 0
                ? address
                : throw new ZfPlatformException($"The GL context has no {name}: the GLES backend needs OpenGL ES 3.0.");
        }

        GetString = (delegate* unmanaged<uint, byte*>)Need("glGetString");
        GetIntegerv = (delegate* unmanaged<uint, int*, void>)Need("glGetIntegerv");
        GetError = (delegate* unmanaged<uint>)Need("glGetError");
        Flush = (delegate* unmanaged<void>)Need("glFlush");

        Viewport = (delegate* unmanaged<int, int, int, int, void>)Need("glViewport");
        Scissor = (delegate* unmanaged<int, int, int, int, void>)Need("glScissor");
        Enable = (delegate* unmanaged<uint, void>)Need("glEnable");
        Disable = (delegate* unmanaged<uint, void>)Need("glDisable");
        BlendFunc = (delegate* unmanaged<uint, uint, void>)Need("glBlendFunc");
        ClearColor = (delegate* unmanaged<float, float, float, float, void>)Need("glClearColor");
        ClearStencil = (delegate* unmanaged<int, void>)Need("glClearStencil");
        Clear = (delegate* unmanaged<uint, void>)Need("glClear");
        ColorMask = (delegate* unmanaged<byte, byte, byte, byte, void>)Need("glColorMask");
        StencilFunc = (delegate* unmanaged<uint, int, uint, void>)Need("glStencilFunc");
        StencilOp = (delegate* unmanaged<uint, uint, uint, void>)Need("glStencilOp");
        StencilMask = (delegate* unmanaged<uint, void>)Need("glStencilMask");

        CreateShader = (delegate* unmanaged<uint, uint>)Need("glCreateShader");
        ShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)Need("glShaderSource");
        CompileShader = (delegate* unmanaged<uint, void>)Need("glCompileShader");
        GetShaderiv = (delegate* unmanaged<uint, uint, int*, void>)Need("glGetShaderiv");
        GetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Need("glGetShaderInfoLog");
        DeleteShader = (delegate* unmanaged<uint, void>)Need("glDeleteShader");
        CreateProgram = (delegate* unmanaged<uint>)Need("glCreateProgram");
        AttachShader = (delegate* unmanaged<uint, uint, void>)Need("glAttachShader");
        LinkProgram = (delegate* unmanaged<uint, void>)Need("glLinkProgram");
        GetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)Need("glGetProgramiv");
        GetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Need("glGetProgramInfoLog");
        UseProgram = (delegate* unmanaged<uint, void>)Need("glUseProgram");
        DeleteProgram = (delegate* unmanaged<uint, void>)Need("glDeleteProgram");
        GetUniformLocation = (delegate* unmanaged<uint, byte*, int>)Need("glGetUniformLocation");
        Uniform1i = (delegate* unmanaged<int, int, void>)Need("glUniform1i");
        Uniform1f = (delegate* unmanaged<int, float, void>)Need("glUniform1f");
        Uniform4f = (delegate* unmanaged<int, float, float, float, float, void>)Need("glUniform4f");
        Uniform2f = (delegate* unmanaged<int, float, float, void>)Need("glUniform2f");
        DrawArrays = (delegate* unmanaged<uint, int, int, void>)Need("glDrawArrays");
        BlitFramebuffer = (delegate* unmanaged<int, int, int, int, int, int, int, int, uint, int, void>)Need("glBlitFramebuffer");

        GenVertexArrays = (delegate* unmanaged<int, uint*, void>)Need("glGenVertexArrays");
        BindVertexArray = (delegate* unmanaged<uint, void>)Need("glBindVertexArray");
        DeleteVertexArrays = (delegate* unmanaged<int, uint*, void>)Need("glDeleteVertexArrays");
        GenBuffers = (delegate* unmanaged<int, uint*, void>)Need("glGenBuffers");
        BindBuffer = (delegate* unmanaged<uint, uint, void>)Need("glBindBuffer");
        BufferData = (delegate* unmanaged<uint, nint, void*, uint, void>)Need("glBufferData");
        DeleteBuffers = (delegate* unmanaged<int, uint*, void>)Need("glDeleteBuffers");
        EnableVertexAttribArray = (delegate* unmanaged<uint, void>)Need("glEnableVertexAttribArray");
        VertexAttribPointer = (delegate* unmanaged<uint, int, uint, byte, int, nint, void>)Need("glVertexAttribPointer");
        DrawElements = (delegate* unmanaged<uint, int, uint, nint, void>)Need("glDrawElements");

        GenTextures = (delegate* unmanaged<int, uint*, void>)Need("glGenTextures");
        BindTexture = (delegate* unmanaged<uint, uint, void>)Need("glBindTexture");
        ActiveTexture = (delegate* unmanaged<uint, void>)Need("glActiveTexture");
        TexImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)Need("glTexImage2D");
        TexSubImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)Need("glTexSubImage2D");
        TexParameteri = (delegate* unmanaged<uint, uint, int, void>)Need("glTexParameteri");
        DeleteTextures = (delegate* unmanaged<int, uint*, void>)Need("glDeleteTextures");
        PixelStorei = (delegate* unmanaged<uint, int, void>)Need("glPixelStorei");
        GenerateMipmap = (delegate* unmanaged<uint, void>)Need("glGenerateMipmap");
        ReadPixels = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)Need("glReadPixels");

        GenFramebuffers = (delegate* unmanaged<int, uint*, void>)Need("glGenFramebuffers");
        BindFramebuffer = (delegate* unmanaged<uint, uint, void>)Need("glBindFramebuffer");
        FramebufferTexture2D = (delegate* unmanaged<uint, uint, uint, uint, int, void>)Need("glFramebufferTexture2D");
        CheckFramebufferStatus = (delegate* unmanaged<uint, uint>)Need("glCheckFramebufferStatus");
        DeleteFramebuffers = (delegate* unmanaged<int, uint*, void>)Need("glDeleteFramebuffers");
        GenRenderbuffers = (delegate* unmanaged<int, uint*, void>)Need("glGenRenderbuffers");
        BindRenderbuffer = (delegate* unmanaged<uint, uint, void>)Need("glBindRenderbuffer");
        RenderbufferStorage = (delegate* unmanaged<uint, uint, int, int, void>)Need("glRenderbufferStorage");
        FramebufferRenderbuffer = (delegate* unmanaged<uint, uint, uint, uint, void>)Need("glFramebufferRenderbuffer");
        DeleteRenderbuffers = (delegate* unmanaged<int, uint*, void>)Need("glDeleteRenderbuffers");
    }

#endif

    /// <summary>A string of the context, "" where it has none.</summary>
    public string String(uint name) => Marshal.PtrToStringUTF8((nint)GetString(name)) ?? string.Empty;

    public int Integer(uint name)
    {
        int value = 0;
        GetIntegerv(name, &value);
        return value;
    }

    public uint GenTexture()
    {
        uint id = 0;
        GenTextures(1, &id);
        return id;
    }

    public void DeleteTexture(uint id)
    {
        if (id != 0) DeleteTextures(1, &id);
    }

    public uint GenFramebuffer()
    {
        uint id = 0;
        GenFramebuffers(1, &id);
        return id;
    }

    public void DeleteFramebuffer(uint id)
    {
        if (id != 0) DeleteFramebuffers(1, &id);
    }

    public uint GenRenderbuffer()
    {
        uint id = 0;
        GenRenderbuffers(1, &id);
        return id;
    }

    public void DeleteRenderbuffer(uint id)
    {
        if (id != 0) DeleteRenderbuffers(1, &id);
    }

    public int UniformLocation(uint program, string name)
    {
        byte[] bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0");

        fixed (byte* p = bytes)
            return GetUniformLocation(program, p);
    }
}