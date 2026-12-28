using System.Numerics;
using System.Runtime.InteropServices;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>Checks of the maps' looks: what the graphics card shows against the game's formulas on the processor.</summary>
static class SelfTestLook
{
    /// --look-test [file.json] : the second also writes what every look shows for some colours, to compare Blender with
    public static int Run(string[] a)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        Check("every look's file is there", GameLook.In(game).Length == GameLook.All.Length, string.Join(", ", GameLook.All.Except(GameLook.In(game)).Select(l => l.Path)));
        using var off = new Offscreen(96, 64);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        var view = new FrameView { View = Matrix4x4.Identity, Projection = Matrix4x4.Identity, Model = Matrix4x4.Identity, Stickers = [], Outlines = [] };
        Vector3[] colors = [new(0), new(0.003f), new(0.02f), new(0.18f), new(0.5f), new(0.69f), new(0.4f, 0.1f, 0.02f), new(0.05f, 0.2f, 0.5f), new(0.1f, 0.35f, 0.08f), new(0.6f, 0.5f, 0.1f),
            // bright light, as the picture keeps it between 0.7 and 1
            new(1.5f), new(4f), new(3f, 0.9f, 0.2f)];
        static float Kept(float c) => c <= 0.7f ? c : 0.7f + 0.3f * (c - 0.7f) / (c - 0.4f);
        byte[] px = new byte[4];
        float[] Shown()
        {
            // the shaders are made once
            for (int i = 0; i < 4000 && (r.Compiling || i < 3) && r.Error == null; i++) { r.Render(off.Fbo, off.Width, off.Height, view); off.Gl.Finish(); if (r.Compiling) Thread.Sleep(2); }
            for (int i = 0; i < 2; i++) { r.Render(off.Fbo, off.Width, off.Height, view); off.Gl.Finish(); }
            off.Gl.BindFramebuffer(Gl.FRAMEBUFFER, off.Fbo);
            off.Gl.ReadPixels(off.Width / 2, off.Height / 2, 1, 1, Gl.RGBA, Gl.UNSIGNED_BYTE, px);
            return [px[0] / 255f, px[1] / 255f, px[2] / 255f];
        }
        var table = new List<string>();
        foreach (var look in GameLook.All)
        {
            var d = LookData.Read(game, look);
            r.SetLook(d);
            Check($"{look.Name}: read", d != null || look.Path.Length == 0);
            if (d != null) Check($"{look.Name}: the values make sense", d.White is > 1 and < 40 && d.Curve(d.White) != 0 && d.Weights.Length == 5 && MathF.Abs(d.Weights.Sum() - 1) < 0.02f && d.Strongest < 3, $"{d.White} {d.Weights.Sum()} {d.Strongest}");
            float most = 0;
            foreach (var c in colors)
            {
                r.Top = r.Bottom = new(Kept(c.X), Kept(c.Y), Kept(c.Z));
                var shown = Shown();
                float[] want;
                if (d != null) want = d.Show(c.X, c.Y, c.Z);
                else
                {
                    static float N(float x) { x = Math.Min(x, 0.7f) + 0.3f * (1 - MathF.Exp(-Math.Max(x - 0.7f, 0) / 0.3f)); return x <= 0.0031308f ? x * 12.92f : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f; }
                    want = [N(c.X), N(c.Y), N(c.Z)];
                }
                float off1 = shown.Zip(want, (x, y) => MathF.Abs(x - Math.Clamp(y, 0, 1))).Max() * 255;
                most = Math.Max(most, off1);
                // the background's dithering alone moves dark colours by up to two steps
                Check($"{look.Name}: {c}", off1 < 3.2f, $"shows {string.Join(" ", shown.Select(x => (x * 255).ToString("0")))}, the game {string.Join(" ", want.Select(x => (x * 255).ToString("0.0")))}");
                table.Add($"{{\"look\":\"{look.Name}\",\"scene\":[{F(c.X)},{F(c.Y)},{F(c.Z)}],\"screen\":[{string.Join(",", want.Select(x => F(Math.Clamp(x, 0, 1))))}]}}");
            }
            Console.WriteLine($"{look.Name,-16} largest difference {most:0.0} of 255");
        }
        if (a.Length > 0) File.WriteAllText(a[0], "[\n" + string.Join(",\n", table) + "\n]");
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad == 0 ? 0 : 1;
        static string F(float x) => x.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
    }
}
