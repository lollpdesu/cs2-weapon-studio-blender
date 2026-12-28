using System.Numerics;
using System.Globalization;
using ValveKeyValue;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>Material values by name; names ignore case, like the engine's. Values are float (numbers), float[4] (vectors)
/// or string (textures and paths).</summary>
public sealed class Params : Dictionary<string, object>
{
    public Params() : base(StringComparer.OrdinalIgnoreCase) { }
    public Params(Params src) : base(src, StringComparer.OrdinalIgnoreCase)
    {
        foreach (var (k, v) in src.Expressions) Expressions[k] = v;
        (Path, Shader) = (src.Path, src.Shader);
        foreach (var (k, v) in src.Attrs) Attrs[k] = v;
    }

    /// <summary>The material's attributes (composite_inputs, left, seed_offset ...).</summary>
    public Dictionary<string, object> Attrs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string Path { get; set; } = "";
    public string Shader { get; set; } = "";

    public float F(string name, float dflt = 0) => TryGetValue(name, out var v) ? v switch { float f => f, float[] a when a.Length > 0 => a[0], _ => dflt } : dflt;
    public int I(string name, int dflt = 0) => (int)MathF.Round(F(name, dflt));
    public bool On(string name) => F(name) != 0;
    public float[] V(string name, params float[] dflt)
    {
        if (TryGetValue(name, out var v))
        {
            if (v is float[] a) return Four(a);
            if (v is float f) return [f, 0, 0, 0];
        }
        return Four(dflt);
    }
    public string? Tex(string name) => TryGetValue(name, out var v) && v is string { Length: > 0 } s ? s : null;
    public void Merge(IEnumerable<KeyValuePair<string, object>> src) { foreach (var (k, v) in src) this[k] = v; }

    /// <summary>The expressions a material computes values with while it is drawn (its m_dynamicParams).</summary>
    public Dictionary<string, byte[]> Expressions { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts in what the expressions give for these render attributes ("$name"). What fails keeps its fixed value.</summary>
    public void Derive(params (string Name, Vector4 Value)[] attributes)
    {
        var vars = new Dictionary<uint, object>();
        foreach (var (k, v) in this)
            if (v is string s) vars[VfxExpr.Hash(k)] = s;
            else if (v is float f) vars[VfxExpr.Hash(k)] = new Vector4(f);
            else if (v is float[] a) vars[VfxExpr.Hash(k)] = new Vector4(a[0], a[1], a[2], a[3]);
        foreach (var (k, v) in attributes) vars[VfxExpr.Hash(k)] = v;
        foreach (var (name, code) in Expressions)
            try
            {
                var r = VfxExpr.Run(code, vars)[0];
                this[name] = name.StartsWith("g_v") ? new[] { r.X, r.Y, r.Z, r.W } : r.X;
            }
            catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidDataException) { Console.Error.WriteLine($"{Path}, {name}: {e.Message}"); }
    }

    /// <summary>Reads a compiled material. Null if the game has no such file.</summary>
    public static Params? Read(GameFiles game, string path, bool perfectWorld)
    {
        var kv = Kv.Data(game, path, perfectWorld);
        if (kv == null) return null;
        var p = new Params { Path = Kv.Path(path), Shader = kv.Str("m_shaderName") };
        foreach (var (list, key) in new[] { ("m_intParams", "m_nValue"), ("m_floatParams", "m_flValue"), ("m_vectorParams", "m_value"), ("m_textureParams", "m_pValue") })
            foreach (var item in kv.List(list))
            {
                var name = item.Str("m_name");
                if (name.Length == 0) continue;
                p[name] = list switch
                {
                    "m_textureParams" => Kv.Path(item.Str(key)),
                    "m_vectorParams" => Four(item.Floats(key)),
                    _ => (float)item.Num(key),
                };
            }
        foreach (var d in kv.List("m_dynamicParams"))
            if (d.Get("m_value") is { } code && Kv.Blob(code) is { Length: > 0 } bytes) p.Expressions[d.Str("m_name")] = bytes;
        foreach (var a in kv.List("m_stringAttributes")) p.Attrs[a.Str("m_name")] = Kv.Path(a.Str("m_value"));
        foreach (var a in kv.List("m_intAttributes")) if (a.Str("m_name").Length > 0) p.Attrs.TryAdd(a.Str("m_name"), (float)a.Num("m_nValue"));
        return p;
    }

    static float[] Four(float[] v) => [v.Length > 0 ? v[0] : 0, v.Length > 1 ? v[1] : 0, v.Length > 2 ? v[2] : 0, v.Length > 3 ? v[3] : 0];
}

/// <summary>The engine's CUniformRandomStream ("ran1"): the pattern seed rolls every placement with it.</summary>
public sealed class UniformRandomStream(int seed)
{
    const int NTAB = 32;
    const long IA = 16807, IM = 2147483647, IQ = 127773, IR = 2836, NDIV = 1 + (IM - 1) / NTAB;
    const double AM = 1.0 / IM;
    const float RNMX = (float)(1.0 - 1.2e-7);
    long _idum = seed < 0 ? seed : -(long)seed, _iy;
    readonly long[] _iv = new long[NTAB];

    void Step()
    {
        long k = _idum / IQ;
        _idum = IA * (_idum - k * IQ) - IR * k;
        if (_idum < 0) _idum += IM;
    }

    public long NextInt()
    {
        if (_idum <= 0 || _iy == 0)
        {
            _idum = -_idum < 1 ? 1 : -_idum;
            for (int i = NTAB + 7; i >= 0; i--)
            {
                Step();
                if (i < NTAB) _iv[i] = _idum;
            }
            _iy = _iv[0];
        }
        Step();
        long j = _iy / NDIV;
        if (j is >= NTAB or < 0) j = ((j % NTAB) + NTAB) % NTAB;
        _iy = _iv[j];
        _iv[j] = _idum;
        return _iy;
    }

    public float Next(float lo, float hi)
    {
        float fl = (float)(AM * NextInt());
        if (fl > RNMX) fl = RNMX;
        return fl * (hi - lo) + lo;
    }
}

/// <summary>Evaluates a paint kit's composite material (.vcompmat) as the engine does: the pattern seed rolls the placement, the
/// mutators fill the parameters of the colour and the roughness pass and set values on the weapon's own material.
/// The same steps as the add-on's composite.py.</summary>
public sealed class CompositeMaterial
{
    sealed class LooseVar
    {
        public readonly string Name, Type;
        public readonly object? Value;
        public readonly float[] Mins = new float[4], Maxs = new float[4];
        public readonly bool Bounds;

        public LooseVar(KVObject d)
        {
            Name = d.Str("m_strName");
            Type = d.Str("m_nVariableType");
            Bounds = d.Bool("m_bHasFloatBounds");
            if (Type.StartsWith("LOOSE_VARIABLE_TYPE_FLOAT"))
            {
                var v = new float[4];
                for (int i = 0; i < 4; i++)
                {
                    var c = "XYZW"[i];
                    v[i] = (float)d.Num("m_flValueFloat" + c);
                    Mins[i] = (float)d.Num($"m_flValueFloat{c}_Min");
                    Maxs[i] = (float)d.Num($"m_flValueFloat{c}_Max");
                }
                Value = v;
            }
            else
                Value = Type switch
                {
                    "LOOSE_VARIABLE_TYPE_INTEGER1" => (float)d.Num("m_nValueIntX"),
                    "LOOSE_VARIABLE_TYPE_BOOLEAN" => d.Bool("m_bValueBoolean") ? 1f : 0f,
                    "LOOSE_VARIABLE_TYPE_COLOR4" => Color(d.Floats("m_cValueColor4")),
                    "LOOSE_VARIABLE_TYPE_RESOURCE_TEXTURE" => Kv.Path(d.Str("m_strTextureRuntimeResourcePath")),
                    "LOOSE_VARIABLE_TYPE_RESOURCE_MATERIAL" => Kv.Path(d.Str("m_strResourceMaterial") is { Length: > 0 } m ? m : d.Str("m_strMaterialPath")),
                    _ => null,
                };
        }

        static float[] Color(float[] c)
        {
            float At(int i) => i < c.Length ? c[i] / 255f : 1f;
            return [At(0), At(1), At(2), At(3)];
        }

        public object? Param => Type == "LOOSE_VARIABLE_TYPE_FLOAT1" ? ((float[])Value!)[0] : Value is float[] a ? a.ToArray() : Value;
    }

    sealed class Container
    {
        public readonly string Alias;
        public string Source, Material, Attr, AttrVar;
        public readonly Dictionary<string, LooseVar> Vars = new(StringComparer.OrdinalIgnoreCase);

        public Container(KVObject d)
        {
            Alias = d.Str("m_strAlias");
            Source = d.Str("m_nCompositeMaterialInputContainerSourceType");
            Material = Kv.Path(d.Str("m_strSpecificContainerMaterial"));
            Attr = d.Str("m_strAttrName");
            AttrVar = d.Str("m_strAttrNameForVar");
            foreach (var v in d.List("m_vecLooseVariables"))
            {
                var lv = new LooseVar(v);
                if (lv.Name.Length > 0) Vars[lv.Name] = lv;
            }
        }

        public void Merge(Container o)
        {
            if (o.Source.Length > 0) Source = o.Source;
            if (o.Material.Length > 0) Material = o.Material;
            if (o.Attr.Length > 0) Attr = o.Attr;
            if (o.AttrVar.Length > 0) AttrVar = o.AttrVar;
            foreach (var (k, v) in o.Vars) Vars[k] = v;
        }
    }

    readonly Dictionary<string, Container> _containers = new();
    readonly List<KVObject> _mutators = new(), _filters = new();

    public static CompositeMaterial Load(GameFiles game, string path, bool perfectWorld, int depth = 0)
    {
        var kv = Kv.Data(game, path, perfectWorld) ?? throw new FileNotFoundException("composite material not found: " + path);
        var cm = new CompositeMaterial();
        var proc = kv.List("m_Points").SelectMany(p => p.List("m_vecCompositeMaterialAssemblyProcedures")).FirstOrDefault()
                   ?? throw new InvalidDataException("composite material has no procedure: " + path);
        if (depth < 8)
            foreach (var inc in proc.List("m_vecCompMatIncludes"))
            {
                var b = Load(game, Kv.Path(inc.ToString(CultureInfo.InvariantCulture)), perfectWorld, depth + 1);
                foreach (var (alias, c) in b._containers) cm._containers[alias] = c;
                cm._mutators.AddRange(b._mutators);
                cm._filters.AddRange(b._filters);
            }
        foreach (var d in proc.List("m_vecCompositeInputContainers"))
        {
            var c = new Container(d);
            if (cm._containers.TryGetValue(c.Alias, out var old)) old.Merge(c);
            else cm._containers[c.Alias] = c;
        }
        cm._mutators.AddRange(proc.List("m_vecPropertyMutators"));
        cm._filters.AddRange(proc.List("m_vecMatchFilters"));
        return cm;
    }

    /// <summary>Is the finish meant for this weapon material? Some finishes leave the scope out.</summary>
    public bool Matches(Params target)
    {
        foreach (var f in _filters)
        {
            var what = f.Str("m_strMatchFilter");
            bool hit;
            switch (f.Str("m_nCompositeMaterialMatchFilterType"))
            {
                case "MATCH_FILTER_MATERIAL_ATTRIBUTE_EXISTS": hit = target.Attrs.ContainsKey(what); break;
                case "MATCH_FILTER_MATERIAL_ATTRIBUTE_EQUALS":
                    hit = target.Attrs.TryGetValue(what, out var v) && Convert.ToString(v, CultureInfo.InvariantCulture) == f.Str("m_strMatchValue");
                    break;
                case "MATCH_FILTER_MATERIAL_NAME_SUBSTR": hit = target.Path.Contains(what); break;
                default: continue;
            }
            if (hit != f.Bool("m_bPassWhenTrue", true)) return false;
        }
        return true;
    }

    public sealed class Result
    {
        public Dictionary<string, Params> Passes { get; } = new();
        /// <summary>Values the finish sets on the weapon's own material (normal map, pearlescence, glitter ...).</summary>
        public Params Target { get; } = new();
        public Dictionary<string, Params> Values { get; } = new();
        public Params Color => Passes.TryGetValue("g_tColor", out var p) ? p : new Params();
        public Params Metal => Passes.TryGetValue("g_tMetalness", out var p) ? p : Color;
    }

    /// <summary>Runs the composite for one weapon material.</summary>
    public Result Evaluate(GameFiles game, Params target, int seed, float wear, bool perfectWorld, int? seedAlt = null)
    {
        var values = new Dictionary<string, Params>();
        var loose = new Dictionary<string, Dictionary<string, (LooseVar Var, object? Value)>>();
        var targetVars = new Params();
        Params Mat(string p) => p.Length > 0 ? Params.Read(game, p, perfectWorld) ?? new Params() : new Params();
        foreach (var (alias, c) in _containers)
        {
            var vals = new Params();
            switch (c.Source)
            {
                case "CONTAINER_SOURCE_TYPE_LOOSE_VARIABLES":
                    var copy = new Dictionary<string, (LooseVar, object?)>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (n, v) in c.Vars)
                    {
                        copy[n] = (v, v.Value is float[] a ? a.ToArray() : v.Value);
                        if (v.Param is { } pv) vals[n] = pv;
                    }
                    loose[alias] = copy;
                    if (alias == "econ_instance")
                    {
                        vals["g_nRandomSeed"] = (float)seed;
                        vals["g_nRandomSeedAlt"] = (float)(seedAlt ?? seed + 1);
                        vals["g_flWearAmount"] = wear;
                    }
                    if (c.Vars.TryGetValue("m_strResourceMaterial", out var res) && res.Value is string { Length: > 0 } rp) vals.Merge(Mat(rp));
                    break;
                case "CONTAINER_SOURCE_TYPE_VARIABLE_FROM_TARGET_ATTR":
                    if (target.Attrs.TryGetValue(c.AttrVar, out var raw) && raw is not "")
                    {
                        object val = raw is string s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : raw;
                        vals[c.AttrVar] = val;
                        targetVars[c.AttrVar] = val;
                    }
                    break;
                case "CONTAINER_SOURCE_TYPE_TARGET_MATERIAL":
                case "CONTAINER_SOURCE_TYPE_TARGET_INSTANCE_MATERIAL":
                    vals = new Params(target);
                    break;
                case "CONTAINER_SOURCE_TYPE_MATERIAL_FROM_TARGET_ATTR":
                    if (target.Attrs.TryGetValue(c.Attr, out var mp) && mp is string ms) vals = Mat(ms);
                    break;
                case "CONTAINER_SOURCE_TYPE_SPECIFIC_MATERIAL":
                    vals = Mat(c.Material);
                    break;
            }
            values[alias] = vals;
        }

        var ev = new Result();
        object? Value(string alias, string name) => values.TryGetValue(alias, out var p) && p.TryGetValue(name, out var v) ? v : null;
        static bool Truthy(object v) => v switch
        {
            string s => s.Trim().ToLowerInvariant() is "1" or "true" or "yes",
            float[] a => a.Length > 0 && a[0] != 0,
            float f => f != 0,
            _ => false,
        };

        bool Ok(KVObject m)
        {
            foreach (var c in m.List("m_vecConditions"))
            {
                var name = c.Str("m_strMutatorConditionContainerVarName");
                var v = Value(c.Str("m_strMutatorConditionContainerName"), name);
                bool r;
                switch (c.Str("m_nMutatorCondition"))
                {
                    case "COMP_MAT_MUTATOR_CONDITION_INPUT_CONTAINER_VALUE_EQUALS":
                        var want = c.Str("m_strMutatorConditionContainerVarValue");
                        v ??= targetVars.TryGetValue(name, out var tv) ? tv : null;
                        if (v == null) r = false;
                        else if (v is float f)
                        {
                            var w = want.ToLowerInvariant();
                            r = w == "true" ? f == 1 : w == "false" ? f == 0 : float.TryParse(want, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n == f;
                        }
                        else r = v is string vs && vs == want || Truthy(v) == Truthy(want);
                        break;
                    case "COMP_MAT_MUTATOR_CONDITION_INPUT_CONTAINER_VALUE_EXISTS": r = v != null; break;
                    default: r = true; break;
                }
                if (r != c.Bool("m_bPassWhenTrue", true)) return false;
            }
            return true;
        }

        void Run(IEnumerable<KVObject> mutators, Params dest)
        {
            foreach (var m in mutators)
            {
                if (!Ok(m)) continue;
                switch (m.Str("m_nMutatorCommandType"))
                {
                    case "COMP_MAT_PROPERTY_MUTATOR_CONDITIONAL_MUTATORS": Run(m.List("m_vecConditionalMutators"), dest); break;
                    case "COMP_MAT_PROPERTY_MUTATOR_RANDOM_ROLL_INPUT_VARIABLES": Roll(m); break;
                    case "COMP_MAT_PROPERTY_MUTATOR_GENERATE_TEXTURE":
                        var p = values.TryGetValue(m.Str("m_strGenerateTexture_InitialContainer"), out var init) ? new Params(init) : new Params();
                        Run(m.List("m_vecTexGenInstructions"), p);
                        ev.Passes[m.Str("m_strGenerateTexture_TargetParam")] = p;
                        break;
                    case "COMP_MAT_PROPERTY_MUTATOR_COPY_MATCHING_KEYS":
                        if (values.TryGetValue(m.Str("m_strCopyMatchingKeys_InputContainerSrc"), out var src))
                            foreach (var (k, v) in src) if (dest.ContainsKey(k)) dest[k] = v;
                        break;
                    case "COMP_MAT_PROPERTY_MUTATOR_COPY_PROPERTY":
                        var name = m.Str("m_strCopyProperty_InputContainerProperty");
                        if (Value(m.Str("m_strCopyProperty_InputContainerSrc"), name) is { } cv)
                            dest[m.Str("m_strCopyProperty_TargetProperty") is { Length: > 0 } t ? t : name] = cv;
                        break;
                    case "COMP_MAT_PROPERTY_MUTATOR_SET_VALUE":
                        if (m.Get("m_nSetValue_Value") is { } sv)
                        {
                            var lv = new LooseVar(sv);
                            if (lv.Name.Length > 0 && lv.Param is { } spv) dest[lv.Name] = spv;
                        }
                        break;
                }
            }
        }

        void Roll(KVObject m)
        {
            var parts = m.Str("m_strRandomRollInputVars_SeedInputVar", "econ_instance.g_nRandomSeed").Split('.');
            var rng = new UniformRandomStream(parts.Length > 1 && Value(parts[0], parts[1]) is float sf ? (int)sf : 0);
            foreach (var r in m.List("m_vecRandomRollInputVars_InputVarsToRoll"))
            {
                var p = r.ToString(CultureInfo.InvariantCulture).Split('.');
                if (p.Length < 2) continue;
                LooseVar? lv = null;
                float[]? arr = null;
                if (loose.TryGetValue(p[0], out var vars) && vars.TryGetValue(p[1], out var found)) (lv, arr) = (found.Var, found.Value as float[]);
                foreach (var ch in p.Length > 2 ? p[2] : "x")
                {
                    if (lv == null || arr == null) { rng.NextInt(); continue; }      // the roll happens even for a missing variable
                    int i = "xyzw".IndexOf(ch);
                    if (i < 0) i = Math.Max(0, "rgba".IndexOf(ch));
                    var v = rng.Next(lv.Mins[i], lv.Maxs[i]);
                    if (lv.Bounds) arr[i] = v;
                }
                if (lv != null && arr != null) values[p[0]][p[1]] = lv.Type == "LOOSE_VARIABLE_TYPE_FLOAT1" ? arr[0] : arr.ToArray();
            }
        }

        Run(_mutators, ev.Target);
        foreach (var (k, v) in values) ev.Values[k] = v;
        return ev;
    }

    // ------------------------------------------------------------------ texture coordinate transforms

    static double Round2(double v) => Math.Floor((v + 0.005) * 100.0) / 100.0;

    static (float[], float[]) Xf(double scale, double rotation, float[] offset, bool ignoreSize, double size, double extra = 0)
    {
        double r = Round2(rotation + extra), s = Round2(scale * (ignoreSize ? 1 : size)), ox = Round2(offset[0]), oy = Round2(offset[1]);
        double th = r * 3.14159 / 180, c = Math.Cos(th), sn = Math.Sin(th), h = 0.5 / (s != 0 ? s : 1), c2 = Math.Cos(-th), s2 = Math.Sin(-th);
        double l9 = h * c2 - h * s2, l10 = l9 * s2 + h * c2;
        return ([(float)(c * s), (float)(-sn * s), (float)(s * c * l9 + s * -sn * l10 + (ox - 0.5))],
                [(float)(sn * s), (float)(c * s), (float)(s * sn * l9 + s * c * l10 + (oy - 0.5))]);
    }

    /// <summary>The placement rows of the colour pass: pattern, wear, grunge, overlay and the three halftone screens.</summary>
    public static (float[] Row0, float[] Row1)[] Transforms(Params p)
    {
        int style = p.I("F_PAINT_STYLE");
        double size = style is 2 or 5 ? p.F("g_flWeaponLength1", 36) / 36.0 : p.F("g_flUvScale1", 1);
        bool ign = p.On("g_bIgnoreWeaponSizeScale");
        var r = new List<(float[], float[])>();
        foreach (var b in new[] { "Pattern", "Wear", "Grunge", "Overlay" })
            r.Add(Xf(p.F($"g_fl{b}TexCoordScale", 1), p.F($"g_fl{b}TexCoordRotation"), p.V($"g_v{b}TexCoordOffset"), ign, size));
        foreach (var k in "ABC")
            r.Add(Xf(p.F("g_flPatternTexCoordScale", 1), p.F("g_flPatternTexCoordRotation"), p.V("g_vPatternTexCoordOffset"), ign, size, p.F("g_flHalftoneRotationOffset" + k)));
        return r.ToArray();
    }
}
