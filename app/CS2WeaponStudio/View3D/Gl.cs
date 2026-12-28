using System.Runtime.CompilerServices;
using System.Text;

namespace CS2WeaponStudio.View3D;

/// <summary>The OpenGL ES 3.0 functions the 3D view uses (they exist with the same names in desktop OpenGL 3.3+). On Windows
/// the window's own ANGLE (Direct3D 11) provides them, on Linux the graphics driver.</summary>
public sealed unsafe class Gl
{
    public const int COLOR_BUFFER_BIT = 0x4000, DEPTH_BUFFER_BIT = 0x100;
    public const int TRIANGLES = 4, TRIANGLE_STRIP = 5;
    public const int BYTE = 0x1400, UNSIGNED_BYTE = 0x1401, UNSIGNED_SHORT = 0x1403, UNSIGNED_INT = 0x1405, FLOAT = 0x1406, HALF_FLOAT = 0x140B;
    public const int RED = 0x1903, RG = 0x8227, RGB = 0x1907, RGBA = 0x1908;
    public const int R8 = 0x8229, RG8 = 0x822B, RGBA8 = 0x8058, SRGB8_ALPHA8 = 0x8C43, RGBA16F = 0x881A, RGBA32F = 0x8814, RG16F = 0x822F, R16F = 0x822D;
    public const int DEPTH_COMPONENT24 = 0x81A6;
    public const int BC1 = 0x83F1, BC1_SRGB = 0x8C4D, BC3 = 0x83F3, BC3_SRGB = 0x8C4F, BC4 = 0x8DBB, BC5 = 0x8DBD, BC6H = 0x8E8F, BC7 = 0x8E8C, BC7_SRGB = 0x8E8D;
    public const int TEXTURE_2D = 0x0DE1, TEXTURE_3D = 0x806F, TEXTURE_CUBE_MAP = 0x8513, TEXTURE_CUBE_MAP_POSITIVE_X = 0x8515, TEXTURE0 = 0x84C0;
    public const int TEXTURE_MAG_FILTER = 0x2800, TEXTURE_MIN_FILTER = 0x2801, TEXTURE_WRAP_S = 0x2802, TEXTURE_WRAP_T = 0x2803, TEXTURE_WRAP_R = 0x8072;
    public const int TEXTURE_BASE_LEVEL = 0x813C, TEXTURE_MAX_LEVEL = 0x813D, TEXTURE_MAX_ANISOTROPY = 0x84FE, MAX_TEXTURE_MAX_ANISOTROPY = 0x84FF;
    public const int NEAREST = 0x2600, LINEAR = 0x2601, LINEAR_MIPMAP_LINEAR = 0x2703, REPEAT = 0x2901, CLAMP_TO_EDGE = 0x812F;
    public const int ARRAY_BUFFER = 0x8892, ELEMENT_ARRAY_BUFFER = 0x8893, UNIFORM_BUFFER = 0x8A11, STATIC_DRAW = 0x88E4, DYNAMIC_DRAW = 0x88E8, STREAM_DRAW = 0x88E0;
    public const int FRAGMENT_SHADER = 0x8B30, VERTEX_SHADER = 0x8B31, COMPILE_STATUS = 0x8B81, LINK_STATUS = 0x8B82, INFO_LOG_LENGTH = 0x8B84, COMPLETION_STATUS = 0x91B1;
    public const int FRAMEBUFFER = 0x8D40, READ_FRAMEBUFFER = 0x8CA8, DRAW_FRAMEBUFFER = 0x8CA9, RENDERBUFFER = 0x8D41, COLOR_ATTACHMENT0 = 0x8CE0, DEPTH_ATTACHMENT = 0x8D00, FRAMEBUFFER_COMPLETE = 0x8CD5;
    public const int DEPTH_TEST = 0x0B71, CULL_FACE = 0x0B44, BLEND = 0x0BE2, SCISSOR_TEST = 0x0C11, FRAMEBUFFER_SRGB = 0x8DB9, TEXTURE_CUBE_MAP_SEAMLESS = 0x884F, SAMPLE_ALPHA_TO_COVERAGE = 0x809E;
    public const int LESS = 0x0201, LEQUAL = 0x0203, ONE = 1, ZERO = 0, SRC_ALPHA = 0x0302, ONE_MINUS_SRC_ALPHA = 0x0303, BACK = 0x0405;
    public const int MAX_SAMPLES = 0x8D57, EXTENSIONS = 0x1F03, NUM_EXTENSIONS = 0x821D, RENDERER = 0x1F01, VERSION = 0x1F02;
    public const int SYNC_GPU_COMMANDS_COMPLETE = 0x9117, ALREADY_SIGNALED = 0x911A, CONDITION_SATISFIED = 0x911C;

    readonly Func<string, IntPtr> _load;
    public bool Es { get; }
    public HashSet<string> Extensions { get; } = new();
    public string RendererName { get; }
    public string Version { get; }

    void* P(string name)
    {
        var p = _load(name);
        if (p == IntPtr.Zero) throw new InvalidOperationException("OpenGL function missing: " + name);
        return (void*)p;
    }

    void* Opt(string name) => (void*)_load(name);

    public Gl(Func<string, IntPtr> load, bool es)
    {
        _load = load;
        Es = es;
        _getIntegerv = (delegate* unmanaged<int, int*, void>)P("glGetIntegerv");
        _getFloatv = (delegate* unmanaged<int, float*, void>)P("glGetFloatv");
        _getString = (delegate* unmanaged<int, byte*>)P("glGetString");
        _getStringi = (delegate* unmanaged<int, int, byte*>)P("glGetStringi");
        _getError = (delegate* unmanaged<int>)P("glGetError");
        _enable = (delegate* unmanaged<int, void>)P("glEnable");
        _disable = (delegate* unmanaged<int, void>)P("glDisable");
        _viewport = (delegate* unmanaged<int, int, int, int, void>)P("glViewport");
        _scissor = (delegate* unmanaged<int, int, int, int, void>)P("glScissor");
        _clearColor = (delegate* unmanaged<float, float, float, float, void>)P("glClearColor");
        _clear = (delegate* unmanaged<int, void>)P("glClear");
        _depthFunc = (delegate* unmanaged<int, void>)P("glDepthFunc");
        _depthMask = (delegate* unmanaged<byte, void>)P("glDepthMask");
        _blendEquation = (delegate* unmanaged<int, void>)P("glBlendEquation");
        _blendFuncSeparate = (delegate* unmanaged<int, int, int, int, void>)P("glBlendFuncSeparate");
        _genTextures = (delegate* unmanaged<int, int*, void>)P("glGenTextures");
        _deleteTextures = (delegate* unmanaged<int, int*, void>)P("glDeleteTextures");
        _bindTexture = (delegate* unmanaged<int, int, void>)P("glBindTexture");
        _activeTexture = (delegate* unmanaged<int, void>)P("glActiveTexture");
        _texParameteri = (delegate* unmanaged<int, int, int, void>)P("glTexParameteri");
        _texParameterf = (delegate* unmanaged<int, int, float, void>)P("glTexParameterf");
        _texStorage2D = (delegate* unmanaged<int, int, int, int, int, void>)P("glTexStorage2D");
        _texStorage3D = (delegate* unmanaged<int, int, int, int, int, int, void>)P("glTexStorage3D");
        _texSubImage3D = (delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void*, void>)P("glTexSubImage3D");
        _texSubImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void>)P("glTexSubImage2D");
        _compressedTexSubImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void>)P("glCompressedTexSubImage2D");
        _generateMipmap = (delegate* unmanaged<int, void>)P("glGenerateMipmap");
        _genBuffers = (delegate* unmanaged<int, int*, void>)P("glGenBuffers");
        _deleteBuffers = (delegate* unmanaged<int, int*, void>)P("glDeleteBuffers");
        _bindBuffer = (delegate* unmanaged<int, int, void>)P("glBindBuffer");
        _bindBufferBase = (delegate* unmanaged<int, int, int, void>)P("glBindBufferBase");
        _bufferData = (delegate* unmanaged<int, nint, void*, int, void>)P("glBufferData");
        _bufferSubData = (delegate* unmanaged<int, nint, nint, void*, void>)P("glBufferSubData");
        _genVertexArrays = (delegate* unmanaged<int, int*, void>)P("glGenVertexArrays");
        _deleteVertexArrays = (delegate* unmanaged<int, int*, void>)P("glDeleteVertexArrays");
        _bindVertexArray = (delegate* unmanaged<int, void>)P("glBindVertexArray");
        _enableVertexAttribArray = (delegate* unmanaged<int, void>)P("glEnableVertexAttribArray");
        _vertexAttribPointer = (delegate* unmanaged<int, int, int, byte, int, nint, void>)P("glVertexAttribPointer");
        _vertexAttribIPointer = (delegate* unmanaged<int, int, int, int, nint, void>)P("glVertexAttribIPointer");
        _drawElements = (delegate* unmanaged<int, int, int, nint, void>)P("glDrawElements");
        _drawArrays = (delegate* unmanaged<int, int, int, void>)P("glDrawArrays");
        _createShader = (delegate* unmanaged<int, int>)P("glCreateShader");
        _shaderSource = (delegate* unmanaged<int, int, byte**, int*, void>)P("glShaderSource");
        _compileShader = (delegate* unmanaged<int, void>)P("glCompileShader");
        _getShaderiv = (delegate* unmanaged<int, int, int*, void>)P("glGetShaderiv");
        _getShaderInfoLog = (delegate* unmanaged<int, int, int*, byte*, void>)P("glGetShaderInfoLog");
        _deleteShader = (delegate* unmanaged<int, void>)P("glDeleteShader");
        _createProgram = (delegate* unmanaged<int>)P("glCreateProgram");
        _attachShader = (delegate* unmanaged<int, int, void>)P("glAttachShader");
        _linkProgram = (delegate* unmanaged<int, void>)P("glLinkProgram");
        _getProgramiv = (delegate* unmanaged<int, int, int*, void>)P("glGetProgramiv");
        _getProgramInfoLog = (delegate* unmanaged<int, int, int*, byte*, void>)P("glGetProgramInfoLog");
        _useProgram = (delegate* unmanaged<int, void>)P("glUseProgram");
        _deleteProgram = (delegate* unmanaged<int, void>)P("glDeleteProgram");
        _getUniformLocation = (delegate* unmanaged<int, byte*, int>)P("glGetUniformLocation");
        _getUniformBlockIndex = (delegate* unmanaged<int, byte*, int>)P("glGetUniformBlockIndex");
        _uniformBlockBinding = (delegate* unmanaged<int, int, int, void>)P("glUniformBlockBinding");
        _uniform1i = (delegate* unmanaged<int, int, void>)P("glUniform1i");
        _uniform1f = (delegate* unmanaged<int, float, void>)P("glUniform1f");
        _uniform1fv = (delegate* unmanaged<int, int, float*, void>)P("glUniform1fv");
        _uniform2f = (delegate* unmanaged<int, float, float, void>)P("glUniform2f");
        _uniform3f = (delegate* unmanaged<int, float, float, float, void>)P("glUniform3f");
        _uniform4f = (delegate* unmanaged<int, float, float, float, float, void>)P("glUniform4f");
        _uniform4fv = (delegate* unmanaged<int, int, float*, void>)P("glUniform4fv");
        _uniformMatrix4fv = (delegate* unmanaged<int, int, byte, float*, void>)P("glUniformMatrix4fv");
        _genFramebuffers = (delegate* unmanaged<int, int*, void>)P("glGenFramebuffers");
        _deleteFramebuffers = (delegate* unmanaged<int, int*, void>)P("glDeleteFramebuffers");
        _bindFramebuffer = (delegate* unmanaged<int, int, void>)P("glBindFramebuffer");
        _framebufferTexture2D = (delegate* unmanaged<int, int, int, int, int, void>)P("glFramebufferTexture2D");
        _framebufferRenderbuffer = (delegate* unmanaged<int, int, int, int, void>)P("glFramebufferRenderbuffer");
        _checkFramebufferStatus = (delegate* unmanaged<int, int>)P("glCheckFramebufferStatus");
        _blitFramebuffer = (delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void>)P("glBlitFramebuffer");
        _drawBuffers = (delegate* unmanaged<int, int*, void>)P("glDrawBuffers");
        _genRenderbuffers = (delegate* unmanaged<int, int*, void>)P("glGenRenderbuffers");
        _deleteRenderbuffers = (delegate* unmanaged<int, int*, void>)P("glDeleteRenderbuffers");
        _bindRenderbuffer = (delegate* unmanaged<int, int, void>)P("glBindRenderbuffer");
        _renderbufferStorageMultisample = (delegate* unmanaged<int, int, int, int, int, void>)P("glRenderbufferStorageMultisample");
        _readPixels = (delegate* unmanaged<int, int, int, int, int, int, void*, void>)P("glReadPixels");
        _finish = (delegate* unmanaged<void>)P("glFinish");
        _flush = (delegate* unmanaged<void>)P("glFlush");
        _pixelStorei = (delegate* unmanaged<int, int, void>)P("glPixelStorei");
        _fenceSync = (delegate* unmanaged<int, int, nint>)P("glFenceSync");
        _clientWaitSync = (delegate* unmanaged<nint, int, ulong, int>)P("glClientWaitSync");
        _deleteSync = (delegate* unmanaged<nint, void>)P("glDeleteSync");
        _invalidateFramebuffer = (delegate* unmanaged<int, int, int*, void>)Opt("glInvalidateFramebuffer");
        int n = GetInteger(NUM_EXTENSIONS);
        for (int i = 0; i < n; i++) Extensions.Add(Str(_getStringi(EXTENSIONS, i)));
        RendererName = Str(_getString(RENDERER));
        Version = Str(_getString(VERSION));
        _getProgramBinary = (delegate* unmanaged<int, int, int*, int*, void*, void>)Opt("glGetProgramBinary");
        _programBinary = (delegate* unmanaged<int, int, void*, int, void>)Opt("glProgramBinary");
    }

    static string Str(byte* p)
    {
        if (p == null) return "";
        int n = 0;
        while (p[n] != 0) n++;
        return Encoding.UTF8.GetString(p, n);
    }

    public bool Has(params string[] names) => names.Any(n => Extensions.Contains("GL_" + n));

    readonly delegate* unmanaged<int, int*, void> _getIntegerv;
    readonly delegate* unmanaged<int, float*, void> _getFloatv;
    readonly delegate* unmanaged<int, byte*> _getString;
    readonly delegate* unmanaged<int, int, byte*> _getStringi;
    readonly delegate* unmanaged<int> _getError;
    readonly delegate* unmanaged<int, void> _enable, _disable, _clear, _depthFunc, _activeTexture, _generateMipmap, _bindVertexArray,
        _enableVertexAttribArray, _compileShader, _deleteShader, _linkProgram, _useProgram, _deleteProgram;
    readonly delegate* unmanaged<int, void> _blendEquation;
    readonly delegate* unmanaged<int, int, int, int, void> _viewport, _scissor, _blendFuncSeparate, _framebufferRenderbuffer;
    readonly delegate* unmanaged<float, float, float, float, void> _clearColor;
    readonly delegate* unmanaged<byte, void> _depthMask;
    readonly delegate* unmanaged<int, int*, void> _genTextures, _deleteTextures, _genBuffers, _deleteBuffers, _genVertexArrays, _deleteVertexArrays,
        _genFramebuffers, _deleteFramebuffers, _drawBuffers, _genRenderbuffers, _deleteRenderbuffers;
    readonly delegate* unmanaged<int, int, void> _bindTexture, _bindBuffer, _attachShader, _uniform1i, _bindFramebuffer, _bindRenderbuffer, _pixelStorei;
    readonly delegate* unmanaged<int, int, int, void> _texParameteri, _bindBufferBase, _uniformBlockBinding, _drawArrays;
    readonly delegate* unmanaged<int, int, float, void> _texParameterf;
    readonly delegate* unmanaged<int, int, int, int, int, void> _texStorage2D, _framebufferTexture2D, _renderbufferStorageMultisample;
    readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void> _texSubImage2D, _compressedTexSubImage2D;
    readonly delegate* unmanaged<int, nint, void*, int, void> _bufferData;
    readonly delegate* unmanaged<int, nint, nint, void*, void> _bufferSubData;
    readonly delegate* unmanaged<int, int, int, byte, int, nint, void> _vertexAttribPointer;
    readonly delegate* unmanaged<int, int, int, int, nint, void> _vertexAttribIPointer;
    readonly delegate* unmanaged<int, int, int, nint, void> _drawElements;
    readonly delegate* unmanaged<int, int> _createShader, _checkFramebufferStatus;
    readonly delegate* unmanaged<int, int, byte**, int*, void> _shaderSource;
    readonly delegate* unmanaged<int, int, int*, void> _getShaderiv, _getProgramiv, _invalidateFramebuffer;
    readonly delegate* unmanaged<int, int, int*, byte*, void> _getShaderInfoLog, _getProgramInfoLog;
    readonly delegate* unmanaged<int> _createProgram;
    readonly delegate* unmanaged<int, byte*, int> _getUniformLocation, _getUniformBlockIndex;
    readonly delegate* unmanaged<int, float, void> _uniform1f;
    readonly delegate* unmanaged<int, int, float*, void> _uniform1fv, _uniform4fv;
    readonly delegate* unmanaged<int, float, float, void> _uniform2f;
    readonly delegate* unmanaged<int, float, float, float, void> _uniform3f;
    readonly delegate* unmanaged<int, float, float, float, float, void> _uniform4f;
    readonly delegate* unmanaged<int, int, byte, float*, void> _uniformMatrix4fv;
    readonly delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void> _blitFramebuffer;
    readonly delegate* unmanaged<int, int, int, int, int, int, void*, void> _readPixels;
    readonly delegate* unmanaged<void> _finish, _flush;
    readonly delegate* unmanaged<int, int, nint> _fenceSync;
    readonly delegate* unmanaged<nint, int, ulong, int> _clientWaitSync;
    readonly delegate* unmanaged<nint, void> _deleteSync;
    readonly delegate* unmanaged<int, int, int*, int*, void*, void> _getProgramBinary;
    readonly delegate* unmanaged<int, int, void*, int, void> _programBinary;

    /// <summary>The compiled form of a linked program.</summary>
    public (int Format, byte[] Data)? ProgramBinary(int p)
    {
        int size = GetProgram(p, 0x8741), n = 0, format = 0;
        if (_getProgramBinary == null || size <= 0) return null;
        var b = new byte[size];
        fixed (byte* d = b) _getProgramBinary(p, size, &n, &format, d);
        return n > 0 ? (format, b[..n]) : null;
    }

    public void LoadBinary(int p, int format, byte[] data) { fixed (byte* d = data) _programBinary(p, format, d, data.Length); }

    public int GetInteger(int name) { int v = 0; _getIntegerv(name, &v); return v; }
    public float GetFloat(int name) { float v = 0; _getFloatv(name, &v); return v; }
    public int GetError() => _getError();
    public void Enable(int cap) => _enable(cap);
    public void Disable(int cap) => _disable(cap);
    public void Set(int cap, bool on) { if (on) _enable(cap); else _disable(cap); }
    public void Viewport(int x, int y, int w, int h) => _viewport(x, y, w, h);
    public void Scissor(int x, int y, int w, int h) => _scissor(x, y, w, h);
    public void ClearColor(float r, float g, float b, float a) => _clearColor(r, g, b, a);
    public void Clear(int mask) => _clear(mask);
    public void DepthFunc(int f) => _depthFunc(f);
    public void DepthMask(bool on) => _depthMask(on ? (byte)1 : (byte)0);
    public const int FUNC_ADD = 0x8006, MAX = 0x8008;
    public void BlendEquation(int mode) => _blendEquation(mode);
    public void BlendFunc(int src, int dst, int srcA, int dstA) => _blendFuncSeparate(src, dst, srcA, dstA);

    public int GenTexture() { int t; _genTextures(1, &t); return t; }
    public void DeleteTexture(int t) { if (t != 0) _deleteTextures(1, &t); }
    public void ActiveTexture(int unit) => _activeTexture(TEXTURE0 + unit);
    public void BindTexture(int target, int t) => _bindTexture(target, t);
    public void TexParameter(int target, int name, int v) => _texParameteri(target, name, v);
    public void TexParameter(int target, int name, float v) => _texParameterf(target, name, v);
    public void TexStorage2D(int target, int levels, int format, int w, int h) => _texStorage2D(target, levels, format, w, h);
    readonly delegate* unmanaged<int, int, int, int, int, int, void> _texStorage3D;
    readonly delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void*, void> _texSubImage3D;
    /// <summary>A cube of colours (size x size x size, RGBA8), for lookups between its points.</summary>
    public int ColorCube(int size, ReadOnlySpan<byte> data)
    {
        int t = GenTexture();
        BindTexture(TEXTURE_3D, t);
        _texStorage3D(TEXTURE_3D, 1, RGBA8, size, size, size);
        fixed (byte* p = data) _texSubImage3D(TEXTURE_3D, 0, 0, 0, 0, size, size, size, RGBA, UNSIGNED_BYTE, p);
        TexParameter(TEXTURE_3D, TEXTURE_MIN_FILTER, LINEAR);
        TexParameter(TEXTURE_3D, TEXTURE_MAG_FILTER, LINEAR);
        TexParameter(TEXTURE_3D, TEXTURE_WRAP_S, CLAMP_TO_EDGE);
        TexParameter(TEXTURE_3D, TEXTURE_WRAP_T, CLAMP_TO_EDGE);
        TexParameter(TEXTURE_3D, TEXTURE_WRAP_R, CLAMP_TO_EDGE);
        return t;
    }
    public void TexSubImage2D(int target, int level, int x, int y, int w, int h, int format, int type, ReadOnlySpan<byte> data)
    {
        fixed (byte* p = data) _texSubImage2D(target, level, x, y, w, h, format, type, p);
    }
    public void CompressedTexSubImage2D(int target, int level, int x, int y, int w, int h, int format, ReadOnlySpan<byte> data)
    {
        fixed (byte* p = data) _compressedTexSubImage2D(target, level, x, y, w, h, format, data.Length, p);
    }
    public void GenerateMipmap(int target) => _generateMipmap(target);

    public int GenBuffer() { int t; _genBuffers(1, &t); return t; }
    public void DeleteBuffer(int t) { if (t != 0) _deleteBuffers(1, &t); }
    public void BindBuffer(int target, int b) => _bindBuffer(target, b);
    public void BindBufferBase(int target, int index, int b) => _bindBufferBase(target, index, b);
    public void BufferData<T>(int target, ReadOnlySpan<T> data, int usage) where T : unmanaged
    {
        fixed (T* p = data) _bufferData(target, (nint)data.Length * sizeof(T), p, usage);
    }
    public void BufferData(int target, int bytes, int usage) => _bufferData(target, bytes, null, usage);
    public void BufferSubData<T>(int target, int offset, ReadOnlySpan<T> data) where T : unmanaged
    {
        fixed (T* p = data) _bufferSubData(target, offset, (nint)data.Length * sizeof(T), p);
    }
    public int GenVertexArray() { int t; _genVertexArrays(1, &t); return t; }
    public void DeleteVertexArray(int t) { if (t != 0) _deleteVertexArrays(1, &t); }
    public void BindVertexArray(int v) => _bindVertexArray(v);
    public void VertexAttrib(int index, int size, int type, bool normalized, int stride, int offset)
    {
        _enableVertexAttribArray(index);
        _vertexAttribPointer(index, size, type, normalized ? (byte)1 : (byte)0, stride, offset);
    }
    public void VertexAttribI(int index, int size, int type, int stride, int offset)
    {
        _enableVertexAttribArray(index);
        _vertexAttribIPointer(index, size, type, stride, offset);
    }
    public void DrawElements(int mode, int count, int type, int byteOffset) => _drawElements(mode, count, type, byteOffset);
    public void DrawArrays(int mode, int first, int count) => _drawArrays(mode, first, count);

    public int CreateShader(int type, string source)
    {
        int s = _createShader(type);
        var bytes = Encoding.UTF8.GetBytes(source);
        fixed (byte* p = bytes)
        {
            byte* ptr = p;
            int len = bytes.Length;
            _shaderSource(s, 1, &ptr, &len);
        }
        _compileShader(s);
        return s;
    }
    public int GetShader(int s, int name) { int v = 0; _getShaderiv(s, name, &v); return v; }
    public int GetProgram(int s, int name) { int v = 0; _getProgramiv(s, name, &v); return v; }
    public string ShaderLog(int s) { var b = stackalloc byte[8192]; int n = 0; _getShaderInfoLog(s, 8191, &n, b); return Encoding.UTF8.GetString(b, n); }
    public string ProgramLog(int s) { var b = stackalloc byte[8192]; int n = 0; _getProgramInfoLog(s, 8191, &n, b); return Encoding.UTF8.GetString(b, n); }
    public void DeleteShader(int s) => _deleteShader(s);
    public int CreateProgram() => _createProgram();
    public void AttachShader(int p, int s) => _attachShader(p, s);
    public void LinkProgram(int p) => _linkProgram(p);
    public void UseProgram(int p) => _useProgram(p);
    public void DeleteProgram(int p) { if (p != 0) _deleteProgram(p); }
    public int UniformLocation(int p, string name) { fixed (byte* b = Encoding.UTF8.GetBytes(name + "\0")) return _getUniformLocation(p, b); }
    public void UniformBlock(int p, string name, int binding)
    {
        fixed (byte* b = Encoding.UTF8.GetBytes(name + "\0"))
        {
            int i = _getUniformBlockIndex(p, b);
            if (i >= 0) _uniformBlockBinding(p, i, binding);
        }
    }
    public void Uniform(int l, int v) => _uniform1i(l, v);
    public void Uniform(int l, float v) => _uniform1f(l, v);
    public void Uniform(int l, float x, float y) => _uniform2f(l, x, y);
    public void Uniform(int l, float x, float y, float z) => _uniform3f(l, x, y, z);
    public void Uniform(int l, float x, float y, float z, float w) => _uniform4f(l, x, y, z, w);
    public void Uniform4(int l, ReadOnlySpan<System.Numerics.Vector4> v) { fixed (System.Numerics.Vector4* p = v) _uniform4fv(l, v.Length, (float*)p); }
    /// <summary>A System.Numerics matrix (row vectors) is what GLSL's column vectors need without transposing.</summary>
    public void UniformMatrix(int l, in System.Numerics.Matrix4x4 m) { fixed (System.Numerics.Matrix4x4* p = &m) _uniformMatrix4fv(l, 1, 0, (float*)p); }

    public int GenFramebuffer() { int t; _genFramebuffers(1, &t); return t; }
    public void DeleteFramebuffer(int t) { if (t != 0) _deleteFramebuffers(1, &t); }
    public void BindFramebuffer(int target, int f) => _bindFramebuffer(target, f);
    public void FramebufferTexture(int attachment, int target, int tex, int level) => _framebufferTexture2D(FRAMEBUFFER, attachment, target, tex, level);
    public void FramebufferRenderbuffer(int attachment, int rb) => _framebufferRenderbuffer(FRAMEBUFFER, attachment, RENDERBUFFER, rb);
    public int CheckFramebuffer() => _checkFramebufferStatus(FRAMEBUFFER);
    public void Blit(int sw, int sh, int dw, int dh, int mask, int filter) => _blitFramebuffer(0, 0, sw, sh, 0, 0, dw, dh, mask, filter);
    public void DrawBuffers(int count) { var b = stackalloc int[4] { COLOR_ATTACHMENT0, COLOR_ATTACHMENT0 + 1, COLOR_ATTACHMENT0 + 2, COLOR_ATTACHMENT0 + 3 }; _drawBuffers(count, b); }
    public void Invalidate(int target, int attachment) { if (_invalidateFramebuffer != null) _invalidateFramebuffer(target, 1, &attachment); }
    public int GenRenderbuffer() { int t; _genRenderbuffers(1, &t); return t; }
    public void DeleteRenderbuffer(int t) { if (t != 0) _deleteRenderbuffers(1, &t); }
    public void RenderbufferStorage(int rb, int samples, int format, int w, int h)
    {
        _bindRenderbuffer(RENDERBUFFER, rb);
        _renderbufferStorageMultisample(RENDERBUFFER, samples, format, w, h);
    }
    public void ReadPixels(int x, int y, int w, int h, int format, int type, Span<byte> data) { fixed (byte* p = data) _readPixels(x, y, w, h, format, type, p); }
    public void Finish() => _finish();
    public void Flush() => _flush();
    public void PixelStore(int name, int v) => _pixelStorei(name, v);
    public nint Fence() => _fenceSync(SYNC_GPU_COMMANDS_COMPLETE, 0);
    public bool FenceDone(nint f) { int r = _clientWaitSync(f, 0, 0); return r is ALREADY_SIGNALED or CONDITION_SATISFIED; }
    public void DeleteFence(nint f) { if (f != 0) _deleteSync(f); }
}
