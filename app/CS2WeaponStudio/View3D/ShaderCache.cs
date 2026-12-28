using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace CS2WeaponStudio.View3D;

/// <summary>Builds shader programs on a thread of its own, with its own graphics context, and draws with each once: the last part
/// of the compiling happens at the first draw and would stop the window for up to a fifth of a second. The window then loads
/// the finished program. They are kept on disk, so later starts don't compile at all. Windows only (ANGLE); elsewhere the
/// driver's own compiler threads do this.</summary>
public sealed class ShaderCache : IDisposable
{
    /// <summary>What the program draws to: the skin's two textures, the multisampled scene, or the window.</summary>
    public enum Use { Bake, Scene, Window }

    const string Layout = "1";          // a new number throws away programs built by an older version of this class

    sealed record Job(string Vertex, string Fragment, Use Use, TaskCompletionSource<(int Format, byte[] Data)?> Done);

    readonly BlockingCollection<Job> _jobs = new();
    readonly string _folder, _stamp;
    readonly Thread _thread;
    bool _broken;

    readonly (IntPtr, int) _device;

    ShaderCache(string folder, string stamp, (IntPtr, int) device)
    {
        _device = device;
        _folder = folder;
        _stamp = stamp;
        _thread = new Thread(Work) { IsBackground = true, Name = "shader compiler", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public static ShaderCache? Start(Gl gl, string folder)
    {
        if (!OperatingSystem.IsWindows() || !gl.Es || !gl.RendererName.Contains("ANGLE")) return null;
        try
        {
            Directory.CreateDirectory(folder);
            return Offscreen.CurrentDevice() is { } d ? new ShaderCache(folder, $"{gl.RendererName}{gl.Version}{d.Level}", d) : null;
        }
        catch (Exception) { return null; }
    }

    public Task<(int Format, byte[] Data)?> Get(string vertex, string fragment, Use use)
    {
        var done = new TaskCompletionSource<(int, byte[])?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_broken || _jobs.IsAddingCompleted) done.SetResult(null);
        else _jobs.Add(new Job(vertex, fragment, use, done));
        return done.Task;
    }

    string PathOf(Job j) => Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_stamp + Layout + j.Use + j.Vertex + "|" + j.Fragment)))[..32] + ".bin");

    void Work()
    {
        Offscreen? off = null;
        int[] fbos = [];
        foreach (var j in _jobs.GetConsumingEnumerable())
        {
            try
            {
                var path = PathOf(j);
                if (File.Exists(path))
                {
                    var all = File.ReadAllBytes(path);
                    if (all.Length > 8) { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); j.Done.SetResult((BitConverter.ToInt32(all), all[4..])); continue; }
                }
                if (_broken) { j.Done.SetResult(null); continue; }
                if (off == null) { off = new Offscreen(16, 16, _device); fbos = Targets(off.Gl); }
                var r = Build(off.Gl, fbos, j);
                if (r is { } b)
                {
                    var part = $"{path}.{Environment.CurrentManagedThreadId}.tmp";           // the renderer that bakes textures may save the same one
                    File.WriteAllBytes(part, [.. BitConverter.GetBytes(b.Format), .. b.Data]);
                    File.Move(part, path, true);
                }
                j.Done.SetResult(r);
            }
            catch (Exception e)
            {
                // without this thread's context the window compiles itself
                Console.Error.WriteLine("shader thread: " + e.Message);
                _broken = off == null;
                j.Done.TrySetResult(null);
            }
        }
        off?.Dispose();
        try
        {
            foreach (var f in new DirectoryInfo(_folder).EnumerateFiles()) if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-60)) f.Delete();
        }
        catch (Exception) { }
    }

    static int[] Targets(Gl gl)
    {
        int Texture(int format)
        {
            int t = gl.GenTexture();
            gl.BindTexture(Gl.TEXTURE_2D, t);
            gl.TexStorage2D(Gl.TEXTURE_2D, 1, format, 16, 16);
            return t;
        }
        int Bake(int outputs)
        {
            int f = gl.GenFramebuffer();
            gl.BindFramebuffer(Gl.FRAMEBUFFER, f);
            for (int i = 0; i < outputs; i++) gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0 + i, Gl.TEXTURE_2D, Texture(i == 0 ? Gl.SRGB8_ALPHA8 : Gl.RGBA8), 0);
            gl.DrawBuffers(outputs);
            return f;
        }
        int bake = Bake(2), bake3 = Bake(3);
        int scene = gl.GenFramebuffer(), color = gl.GenRenderbuffer(), depth = gl.GenRenderbuffer(), samples = Math.Min(4, gl.GetInteger(Gl.MAX_SAMPLES));
        gl.RenderbufferStorage(color, samples, Gl.SRGB8_ALPHA8, 16, 16);
        gl.RenderbufferStorage(depth, samples, Gl.DEPTH_COMPONENT24, 16, 16);
        gl.BindFramebuffer(Gl.FRAMEBUFFER, scene);
        gl.FramebufferRenderbuffer(Gl.COLOR_ATTACHMENT0, color);
        gl.FramebufferRenderbuffer(Gl.DEPTH_ATTACHMENT, depth);
        int window = gl.GenFramebuffer();
        gl.BindFramebuffer(Gl.FRAMEBUFFER, window);
        gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0, Gl.TEXTURE_2D, Texture(Gl.RGBA8), 0);
        // a triangle in the meshes' vertex layout
        int vao = gl.GenVertexArray();
        gl.BindVertexArray(vao);
        gl.BindBuffer(Gl.ARRAY_BUFFER, gl.GenBuffer());
        gl.BufferData<Vertex>(Gl.ARRAY_BUFFER, new Vertex[3], Gl.STATIC_DRAW);
        gl.BindBuffer(Gl.ELEMENT_ARRAY_BUFFER, gl.GenBuffer());
        gl.BufferData<int>(Gl.ELEMENT_ARRAY_BUFFER, [0, 1, 2], Gl.STATIC_DRAW);
        Renderer.Layout(gl);
        int ubo = gl.GenBuffer();
        gl.BindBuffer(Gl.UNIFORM_BUFFER, ubo);
        gl.BufferData(Gl.UNIFORM_BUFFER, 600 * 16, Gl.STREAM_DRAW);
        gl.BindBufferBase(Gl.UNIFORM_BUFFER, 0, ubo);
        gl.Viewport(0, 0, 16, 16);
        return [bake, scene, window, vao, gl.GenVertexArray(), bake3];
    }

    static (int Format, byte[] Data)? Build(Gl gl, int[] fbos, Job j)
    {
        int vs = gl.CreateShader(Gl.VERTEX_SHADER, j.Vertex), fs = gl.CreateShader(Gl.FRAGMENT_SHADER, j.Fragment), p = gl.CreateProgram();
        gl.AttachShader(p, vs);
        gl.AttachShader(p, fs);
        gl.LinkProgram(p);
        try
        {
            if (gl.GetProgram(p, Gl.LINK_STATUS) == 0) return null;         // the window compiles it and reports what is wrong
            gl.UseProgram(p);
            gl.UniformBlock(p, "Bones", 0);
            gl.BindFramebuffer(Gl.FRAMEBUFFER, j.Use == Use.Bake && j.Fragment.Contains("location = 2") ? fbos[5] : fbos[(int)j.Use]);
            // exactly as the renderer draws: anything else compiles another variant
            bool mesh = j.Use == Use.Scene && j.Vertex.Contains("aPos");
            gl.BindVertexArray(mesh ? fbos[3] : fbos[4]);
            if (mesh) gl.DrawElements(Gl.TRIANGLES, 3, Gl.UNSIGNED_INT, 0);
            else gl.DrawArrays(Gl.TRIANGLES, 0, 3);
            gl.Finish();
            return gl.ProgramBinary(p);
        }
        finally
        {
            gl.DeleteShader(vs);
            gl.DeleteShader(fs);
            gl.DeleteProgram(p);
        }
    }

    public void Dispose() => _jobs.CompleteAdding();
}
