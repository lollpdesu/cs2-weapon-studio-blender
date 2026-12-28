using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>The maps of a surface, by their number in the shaders.</summary>
public enum TextureMap { BaseColor = 1, Roughness = 2, Metallic = 3, Normal = 4, AO = 5 }

public sealed unsafe partial class Renderer
{
    /// <summary>A square that shows a whole texture.</summary>
    static readonly MeshData Sheet = new()
    {
        Vertices = [.. new Vector2[] { new(0, 0), new(1, 0), new(1, 1), new(0, 1) }.Select(uv => new Vertex { Pos = new(uv, 0), Normal = Vector3.UnitZ, Tangent = new(1, 0, 0, 1), Uv0 = uv, Uv1 = new(-9, -9) })],
        Indices = [0, 1, 2, 0, 2, 3], Parts = [new("", 0, 6)],
    };

    /// <summary>How far a sticker reaches over the edges of the mesh's pieces, in pixels: smaller sizes of the picture mix them with what lies beside.</summary>
    static readonly int[] Bleed = [8, 4, 2, 1];

    /// <summary>One map of a material of the shown item, as its first UV map has it: the rows from the top, four bytes a pixel. What changes with the
    /// view (pearlescence, glitter, holograms) isn't in it. parts: the parts of this drawing that wear the material.</summary>
    public void DrawMap(int draw, IReadOnlyList<int> parts, TextureMap map, int size, IReadOnlyList<StickerPlace> stickers, Span<byte> into)
    {
        if (_scene is not { } s || Use("mesh") is not { } p) throw new InvalidOperationException("the item isn't ready");
        var mesh = s.Meshes[draw];
        var m = mesh.Source.Materials[parts[0]];
        var bake = m.Bake >= 0 && m.Bake < s.Bakes.Count ? s.Bakes[m.Bake].Front : null;
        var bare = m.WithoutEffects();
        var v = new FrameView { Model = Matrix4x4.Identity, View = Matrix4x4.Identity, Projection = Matrix4x4.Identity, Stickers = [], Outlines = [], Eye = new(0, 0, 1000), Map = (int)map };
        int texture = _gl.GenTexture(), fbo = _gl.GenFramebuffer();
        _gl.BindTexture(Gl.TEXTURE_2D, texture);
        // colours are mixed as light, everything else as the plain numbers they are
        _gl.TexStorage2D(Gl.TEXTURE_2D, 1, map == TextureMap.BaseColor ? Gl.SRGB8_ALPHA8 : Gl.RGBA8, size, size);
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, fbo);
        _gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0, Gl.TEXTURE_2D, texture, 0);
        var sheet = Upload(new DrawData { Mesh = Sheet, Materials = [bare] });
        var flat = Upload(new DrawData { Mesh = mesh.Source.Mesh, Materials = [.. mesh.Source.Materials.Select(x => x == m ? bare : x)] });
        try
        {
            if (_gl.CheckFramebuffer() != Gl.FRAMEBUFFER_COMPLETE) throw new InvalidOperationException($"this graphics card can't draw a texture of {size} pixels");
            _gl.Viewport(0, 0, size, size);
            foreach (var off in new[] { Gl.DEPTH_TEST, Gl.CULL_FACE, Gl.SCISSOR_TEST, Gl.BLEND }) _gl.Disable(off);
            _gl.BindBufferBase(Gl.UNIFORM_BUFFER, 0, _ubo);

            void Start(Program q, int env)
            {
                Use(q.Name);            // the other one was drawing until now
                Common(q, v, Matrix4x4.Identity, Matrix4x4.Identity, env);
                foreach (var (name, on) in new[] { ("uFlat", 1), ("uFile", 1), ("uSkinned", 0) }) _gl.Uniform(q.Loc(_gl, name), on);
                _gl.Uniform(q.Loc(_gl, "uShift"), 0f, 0f);
            }
            // some pieces lie a whole picture further along, where it repeats: they are brought back
            Vector2 Uv(int k) => mesh.Source.Mesh.Vertices[mesh.Source.Mesh.Indices[k]].Uv0;
            var turns = new HashSet<(int X, int Y)>();
            foreach (int i in parts)
            {
                var part = mesh.Source.Mesh.Parts[i];
                for (int t = part.Start; t < part.Start + part.Count; t += 3)
                {
                    var mid = (Uv(t) + Uv(t + 1) + Uv(t + 2)) / 3;
                    turns.Add(((int)MathF.Floor(mid.X), (int)MathF.Floor(mid.Y)));
                }
            }
            void Shift(Program q, (int X, int Y) turn, float dx = 0, float dy = 0) => _gl.Uniform(q.Loc(_gl, "uShift"), dx * 2 / size - turn.X * 2, dy * 2 / size - turn.Y * 2);
            void Pieces(GpuMesh g, IEnumerable<int> which, IEnumerable<(int X, int Y)> at)
            {
                Start(p, 5);
                _gl.BindVertexArray(g.Vao);
                foreach (var turn in at)
                {
                    Shift(p, turn);
                    foreach (int i in which) DrawPart(p, g, i, bake, v, -1);
                }
            }

            Pieces(sheet, [0], [(0, 0)]);
            if (stickers.Count > 0 && m.TakesStickers && Use("sticker") is { } st)
            {
                void Lay(float dx, float dy)
                {
                    Start(st, 9);
                    // straight from the front: the edge of a sticker isn't shifted
                    _gl.Uniform(st.Loc(_gl, "uCamRight"), 0f, 0f, 0f, 0f);
                    _gl.Uniform(st.Loc(_gl, "uCamUp"), 0f, 0f, 0f, 0f);
                    _gl.Uniform(st.Loc(_gl, "uDim"), 1f);
                    Weather(st, v, -1);
                    _gl.Enable(Gl.BLEND);
                    _gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA, Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA);
                    _gl.BindVertexArray(flat.Vao);
                    foreach (var turn in turns)
                    {
                        Shift(st, turn, dx, dy);
                        foreach (var place in stickers) if (_stickers.TryGetValue(place.Id, out var d)) DrawSticker(st, s, flat, d, place, parts);
                    }
                    _gl.Disable(Gl.BLEND);
                }
                // first a little over the edges to every side, then the pieces themselves once more, then the stickers where they belong
                foreach (int far in Bleed.Select(b => Math.Max(1, b * size / 2048)).Distinct())
                    for (int k = 0; k < 8; k++) Lay(MathF.Round(MathF.Cos(k * MathF.PI / 4)) * far, MathF.Round(MathF.Sin(k * MathF.PI / 4)) * far);
                Pieces(flat, parts, turns);
                Lay(0, 0);
            }
            _gl.ReadPixels(0, 0, size, size, Gl.RGBA, Gl.UNSIGNED_BYTE, into);
        }
        finally
        {
            foreach (var name in new[] { "mesh", "sticker" })
                if (Use(name) is { } q) foreach (var u in new[] { "uFlat", "uFile" }) _gl.Uniform(q.Loc(_gl, u), 0);
            Free(sheet);
            Free(flat);
            _gl.BindFramebuffer(Gl.FRAMEBUFFER, 0);
            _gl.DeleteFramebuffer(fbo);
            _gl.DeleteTexture(texture);
        }
    }
}
