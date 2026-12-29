#include <emscripten.h>
#include <emscripten/html5.h>
#include <GLES3/gl3.h>
#include <string.h>

extern "C" {
static EMSCRIPTEN_WEBGL_CONTEXT_HANDLE context;

int zf_create(void) {
    if (!EM_ASM_INT({ return new URLSearchParams(location.search).has("webgl2") ? 1 : 0; }))
        return 0;
    EmscriptenWebGLContextAttributes attrs;
    emscripten_webgl_init_context_attributes(&attrs);
    attrs.majorVersion = 2;
    attrs.minorVersion = 0;
    attrs.stencil = 1;
    attrs.alpha = 0;
    attrs.antialias = 0;
    context = emscripten_webgl_create_context("#zf-canvas", &attrs);
    return context;
}

int zf_current(void) {
    return emscripten_webgl_make_context_current(context);
}

// Static references keep just the entry points used by the GLES renderer.
void *zf_proc(const char *name) {
#define ENTRY(fn) if (strcmp(name, #fn) == 0) return (void *)&fn
    ENTRY(glGetString);
    ENTRY(glGetIntegerv);
    ENTRY(glGetError);
    ENTRY(glFlush);
    ENTRY(glViewport);
    ENTRY(glScissor);
    ENTRY(glEnable);
    ENTRY(glDisable);
    ENTRY(glBlendFunc);
    ENTRY(glClearColor);
    ENTRY(glClearStencil);
    ENTRY(glClear);
    ENTRY(glColorMask);
    ENTRY(glStencilFunc);
    ENTRY(glStencilOp);
    ENTRY(glStencilMask);
    ENTRY(glCreateShader);
    ENTRY(glShaderSource);
    ENTRY(glCompileShader);
    ENTRY(glGetShaderiv);
    ENTRY(glGetShaderInfoLog);
    ENTRY(glDeleteShader);
    ENTRY(glCreateProgram);
    ENTRY(glAttachShader);
    ENTRY(glLinkProgram);
    ENTRY(glGetProgramiv);
    ENTRY(glGetProgramInfoLog);
    ENTRY(glUseProgram);
    ENTRY(glDeleteProgram);
    ENTRY(glGetUniformLocation);
    ENTRY(glUniform1i);
    ENTRY(glUniform1f);
    ENTRY(glUniform4f);
    ENTRY(glUniform2f);
    ENTRY(glDrawArrays);
    ENTRY(glBlitFramebuffer);
    ENTRY(glGenVertexArrays);
    ENTRY(glBindVertexArray);
    ENTRY(glDeleteVertexArrays);
    ENTRY(glGenBuffers);
    ENTRY(glBindBuffer);
    ENTRY(glBufferData);
    ENTRY(glDeleteBuffers);
    ENTRY(glEnableVertexAttribArray);
    ENTRY(glVertexAttribPointer);
    ENTRY(glDrawElements);
    ENTRY(glGenTextures);
    ENTRY(glBindTexture);
    ENTRY(glActiveTexture);
    ENTRY(glTexImage2D);
    ENTRY(glTexSubImage2D);
    ENTRY(glTexParameteri);
    ENTRY(glDeleteTextures);
    ENTRY(glPixelStorei);
    ENTRY(glGenerateMipmap);
    ENTRY(glReadPixels);
    ENTRY(glGenFramebuffers);
    ENTRY(glBindFramebuffer);
    ENTRY(glFramebufferTexture2D);
    ENTRY(glCheckFramebufferStatus);
    ENTRY(glDeleteFramebuffers);
    ENTRY(glGenRenderbuffers);
    ENTRY(glBindRenderbuffer);
    ENTRY(glRenderbufferStorage);
    ENTRY(glFramebufferRenderbuffer);
    ENTRY(glDeleteRenderbuffers);
#undef ENTRY
    return NULL;
}
}
