using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 在柔和光晕之外，为指定鱼种追加可选特效：光点、游动拖尾、水波涟漪、稀有柔光增强。
/// 只对 FishEffectSettings 里列出的鱼种生效，参数全部在 Resources/FishEffectSettings.asset 里调。
/// </summary>
[DisallowMultipleComponent]
public class FishEffects : MonoBehaviour
{
    const string SparkleName = "鱼光点";
    const string TrailName = "鱼影拖尾";
    const string RippleName = "鱼水波";

    static Material _sparkleMaterial;
    static Material _trailMaterial;
    static Material _rippleMaterial;
    static Texture2D _dotTexture;
    static Texture2D _ringTexture;
    static bool _warnedNoShader;

    SpriteRenderer source;
    ParticleSystemRenderer sparkleRenderer;
    ParticleSystemRenderer rippleRenderer;
    TrailRenderer trailRenderer;
    Transform sparkleTransform;
    Transform trailTransform;
    Transform rippleTransform;

    Sprite lastSprite;
    bool lastFlipX;
    bool lastFlipY;
    int lastLayer;
    int lastOrder;

    // ===================== 自动挂载 =====================

    public static void EnsureOn(GameObject host)
    {
        if (host == null) return;

        SpriteRenderer sr = host.GetComponent<SpriteRenderer>();
        if (sr == null)
        {
            SpriteRenderer[] all = host.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                if (all[i].GetComponent<FishEffects>() != null) continue;
                sr = all[i];
                break;
            }
        }
        if (sr == null) return;
        if (sr.GetComponent<FishEffects>() != null) return;

        sr.gameObject.AddComponent<FishEffects>();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        GameObject[] roots;
        try { roots = GameObject.FindGameObjectsWithTag("fish"); }
        catch { return; }
        for (int i = 0; i < roots.Length; i++) EnsureOn(roots[i]);
    }

    // ===================== 生命周期 =====================

    void Awake()
    {
        source = GetComponent<SpriteRenderer>();
        if (source == null)
        {
            SpriteRenderer[] all = GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                if (all[i].GetComponent<FishEffects>() != null) continue;
                source = all[i];
                break;
            }
        }
        if (source == null)
        {
            enabled = false;
            return;
        }

        // 保证先有柔光；稀有鱼会在柔光上做增强
        SpriteSoftGlow.EnsureOn(gameObject);
        SpriteSoftGlow glow = GetComponent<SpriteSoftGlow>();

        FishEffectSettings settings = FishEffectSettings.Get();
        if (settings == null || !settings.enabled)
        {
            enabled = false;
            return;
        }

        string species = SpriteSoftGlow.GetSpeciesName(transform);
        int tier = settings.GetTier(species);

        // 柔光本身也按档位递进：普通更淡，稀有/传说更亮更宽
        if (glow != null)
            glow.SetAura(settings.GetGlowIntensity(tier), settings.GetGlowSpread(tier));

        // 0档普通：只保留这层较淡的柔光，不额外加粒子
        if (tier <= 0)
        {
            enabled = false;
            return;
        }

        float strength = settings.GetStrength(tier);
        bool wantSparkles = tier == 1 ? settings.tier1Sparkles
                          : tier == 2 ? settings.tier2Sparkles
                          : settings.tier3Sparkles;
        bool wantTrail = tier == 2 ? settings.tier2Trail
                       : tier == 3 ? settings.tier3Trail
                       : false;
        bool wantRipple = tier == 3 && settings.tier3Ripple;

        bool any = false;
        if (wantSparkles && CreateSparkles(settings, strength)) any = true;
        if (wantTrail && CreateTrail(settings, strength)) any = true;
        if (wantRipple && CreateRipple(settings, strength)) any = true;

        if (!any)
        {
            enabled = false;
            return;
        }

        lastLayer = source.sortingLayerID;
        lastOrder = source.sortingOrder;
        UpdatePositions();
        ApplySorting();
    }

    void OnEnable()
    {
        if (trailRenderer != null) trailRenderer.Clear();
    }

    void LateUpdate()
    {
        if (source == null) return;

        if (source.sprite != lastSprite || source.flipX != lastFlipX || source.flipY != lastFlipY)
            UpdatePositions();

        if (source.sortingLayerID != lastLayer || source.sortingOrder != lastOrder)
            ApplySorting();
    }

    // ===================== 创建各特效 =====================

    bool CreateSparkles(FishEffectSettings s, float strength)
    {
        Material mat = GetSparkleMaterial();
        if (mat == null) return false;

        // 各特效尺寸按「鱼体大小」的比例换算，42 种鱼都能得到合适的大小
        float body = GetBodyWorldSize();

        GameObject go = new GameObject(SparkleName);
        go.AddComponent<FishAmbientEffect>();
        sparkleTransform = go.transform;
        sparkleTransform.SetParent(transform, false);

        ParticleSystem ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        ParticleSystem.MainModule main = ps.main;
        main.loop = true;
        main.duration = 1f;
        main.startLifetime = s.sparkleLifetime;
        main.startSpeed = s.sparkleSpeed;
        main.startSize = s.sparkleSize * body;
        main.startColor = FadeColor(s.sparkleColor, strength);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Local;
        main.maxParticles = 80;
        main.gravityModifier = 0f;
        main.emitterVelocityMode = ParticleSystemEmitterVelocityMode.Rigidbody;

        ParticleSystem.EmissionModule emission = ps.emission;
        emission.enabled = true;
        emission.rateOverTime = s.sparkleRate * Mathf.Max(0.05f, strength);

        ParticleSystem.ShapeModule shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = s.sparkleRadius * body;
        shape.radiusThickness = 1f;

        ParticleSystem.ColorOverLifetimeModule color = ps.colorOverLifetime;
        color.enabled = true;
        color.color = new ParticleSystem.MinMaxGradient(FadeGradient(false));

        ParticleSystem.SizeOverLifetimeModule size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, ShrinkCurve());

        sparkleRenderer = go.GetComponent<ParticleSystemRenderer>();
        sparkleRenderer.sharedMaterial = mat;
        sparkleRenderer.renderMode = ParticleSystemRenderMode.Billboard;
        sparkleRenderer.sortingLayerID = source.sortingLayerID;
        sparkleRenderer.sortingOrder = source.sortingOrder + 1;

        ps.Play();
        ps.Emit(3);
        return true;
    }

    bool CreateTrail(FishEffectSettings s, float strength)
    {
        Material mat = GetTrailMaterial();
        if (mat == null) return false;

        GameObject go = new GameObject(TrailName);
        trailTransform = go.transform;
        trailTransform.SetParent(transform, false);

        TrailRenderer tr = go.AddComponent<TrailRenderer>();
        tr.sharedMaterial = mat;
        tr.time = s.trailTime;
        tr.widthMultiplier = s.trailWidth * GetBodyWorldSize() * Mathf.Clamp(strength, 0.5f, 1.2f);
        tr.widthCurve = ShrinkCurve();
        tr.colorGradient = TrailGradient(FadeColor(s.trailColor, strength));
        tr.minVertexDistance = 0.04f;
        tr.textureMode = LineTextureMode.Stretch;
        tr.alignment = LineAlignment.View;
        tr.numCapVertices = 2;
        tr.numCornerVertices = 2;
        tr.shadowCastingMode = ShadowCastingMode.Off;
        tr.receiveShadows = false;
        tr.sortingLayerID = source.sortingLayerID;
        tr.sortingOrder = source.sortingOrder - 1;
        tr.emitting = true;
        tr.autodestruct = false;
        tr.Clear();

        trailRenderer = tr;
        return true;
    }

    bool CreateRipple(FishEffectSettings s, float strength)
    {
        Material mat = GetRippleMaterial();
        if (mat == null) return false;

        GameObject go = new GameObject(RippleName);
        go.AddComponent<FishAmbientEffect>();
        rippleTransform = go.transform;
        rippleTransform.SetParent(transform, false);

        ParticleSystem ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        ParticleSystem.MainModule main = ps.main;
        main.loop = true;
        main.duration = 1f;
        main.startLifetime = s.rippleLifetime;
        main.startSpeed = 0f;
        main.startSize = s.rippleStartSize * GetBodyWorldSize();
        main.startColor = FadeColor(s.rippleColor, strength);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Local;
        main.maxParticles = 6;
        main.gravityModifier = 0f;
        main.emitterVelocityMode = ParticleSystemEmitterVelocityMode.Rigidbody;

        ParticleSystem.EmissionModule emission = ps.emission;
        emission.enabled = true;
        emission.rateOverTime = (1f / Mathf.Max(0.1f, s.rippleInterval)) * Mathf.Clamp(strength, 0.5f, 2f);

        ParticleSystem.ShapeModule shape = ps.shape;
        shape.enabled = false;

        float endScale = Mathf.Max(0.1f, s.rippleEndSize) / Mathf.Max(0.01f, s.rippleStartSize);
        ParticleSystem.SizeOverLifetimeModule size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 1f), new Keyframe(1f, endScale)));

        ParticleSystem.ColorOverLifetimeModule color = ps.colorOverLifetime;
        color.enabled = true;
        color.color = new ParticleSystem.MinMaxGradient(FadeGradient(true));

        rippleRenderer = go.GetComponent<ParticleSystemRenderer>();
        rippleRenderer.sharedMaterial = mat;
        rippleRenderer.renderMode = ParticleSystemRenderMode.Billboard;
        rippleRenderer.sortingLayerID = source.sortingLayerID;
        rippleRenderer.sortingOrder = source.sortingOrder - 2;

        ps.Play();
        ps.Emit(1);
        return true;
    }

    // ===================== 跟随与排序 =====================

    float GetBodyWorldSize()
    {
        if (source == null || source.sprite == null) return 0.3f;
        Vector3 scale = transform.lossyScale;
        float sx = source.sprite.bounds.size.x * Mathf.Abs(scale.x);
        float sy = source.sprite.bounds.size.y * Mathf.Abs(scale.y);
        return Mathf.Max(0.02f, Mathf.Max(sx, sy));
    }

    void UpdatePositions()
    {
        Sprite sp = source.sprite;
        if (sp == null) return;

        lastSprite = sp;
        lastFlipX = source.flipX;
        lastFlipY = source.flipY;

        Vector3 center = sp.bounds.center;
        if (lastFlipX) center.x = -center.x;
        if (lastFlipY) center.y = -center.y;
        center.z = 0f;

        if (sparkleTransform != null) sparkleTransform.localPosition = center;
        if (trailTransform != null) trailTransform.localPosition = center;
        if (rippleTransform != null) rippleTransform.localPosition = center;
    }

    void ApplySorting()
    {
        lastLayer = source.sortingLayerID;
        lastOrder = source.sortingOrder;

        if (sparkleRenderer != null)
        {
            sparkleRenderer.sortingLayerID = lastLayer;
            sparkleRenderer.sortingOrder = lastOrder + 1;
        }
        if (trailRenderer != null)
        {
            trailRenderer.sortingLayerID = lastLayer;
            trailRenderer.sortingOrder = lastOrder - 1;
        }
        if (rippleRenderer != null)
        {
            rippleRenderer.sortingLayerID = lastLayer;
            rippleRenderer.sortingOrder = lastOrder - 2;
        }
    }

    // ===================== 曲线/渐变 =====================

    static Color FadeColor(Color c, float mul)
    {
        c.a = Mathf.Clamp01(c.a * Mathf.Max(0f, mul));
        return c;
    }

    static Gradient FadeGradient(bool fadeIn)
    {
        Gradient g = new Gradient();
        if (fadeIn)
        {
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.12f), new GradientAlphaKey(0f, 1f) });
        }
        else
        {
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.15f), new GradientAlphaKey(0f, 1f) });
        }
        return g;
    }

    static Gradient TrailGradient(Color c)
    {
        Color rgb = new Color(c.r, c.g, c.b, 1f);
        Gradient g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(rgb, 0f), new GradientColorKey(rgb, 0.65f), new GradientColorKey(rgb, 1f) },
            new[] { new GradientAlphaKey(c.a, 0f), new GradientAlphaKey(c.a * 0.8f, 0.35f), new GradientAlphaKey(0f, 1f) });
        return g;
    }

    static AnimationCurve ShrinkCurve()
    {
        return new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.12f));
    }

    // ===================== 材质与程序化贴图 =====================

    static Material GetSparkleMaterial()
    {
        if (_sparkleMaterial != null) return _sparkleMaterial;
        Shader sh = GetShader();
        if (sh == null) return null;
        _sparkleMaterial = new Material(sh);
        _sparkleMaterial.hideFlags = HideFlags.DontSave;
        _sparkleMaterial.mainTexture = DotTexture;
        _sparkleMaterial.SetFloat("_AlphaStrength", 0.55f);
        return _sparkleMaterial;
    }

    static Material GetTrailMaterial()
    {
        if (_trailMaterial != null) return _trailMaterial;
        Shader sh = GetShader();
        if (sh == null) return null;
        _trailMaterial = new Material(sh);
        _trailMaterial.hideFlags = HideFlags.DontSave;
        _trailMaterial.mainTexture = Texture2D.whiteTexture;
        _trailMaterial.SetFloat("_AlphaStrength", 0.4f);
        return _trailMaterial;
    }

    static Material GetRippleMaterial()
    {
        if (_rippleMaterial != null) return _rippleMaterial;
        Shader sh = GetShader();
        if (sh == null) return null;
        _rippleMaterial = new Material(sh);
        _rippleMaterial.hideFlags = HideFlags.DontSave;
        _rippleMaterial.mainTexture = RingTexture;
        _rippleMaterial.SetFloat("_AlphaStrength", 0.5f);
        return _rippleMaterial;
    }

    static Shader GetShader()
    {
        Shader sh = Shader.Find("Custom/SoftAdditive");
        if (sh == null && !_warnedNoShader)
        {
            _warnedNoShader = true;
            Debug.LogWarning("[FishEffects] 找不到 Custom/SoftAdditive Shader，鱼的附加特效不会显示");
        }
        return sh;
    }

    static Texture2D DotTexture
    {
        get
        {
            if (_dotTexture != null) return _dotTexture;

            const int size = 64;
            _dotTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            _dotTexture.name = "FishEffectDot";
            _dotTexture.wrapMode = TextureWrapMode.Clamp;
            _dotTexture.filterMode = FilterMode.Bilinear;
            _dotTexture.hideFlags = HideFlags.DontSave;

            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float ny = (y + 0.5f) / size * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float a = Mathf.Pow(Mathf.Clamp01(1f - r), 2.2f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            _dotTexture.SetPixels32(pixels);
            _dotTexture.Apply(false, true);
            return _dotTexture;
        }
    }

    static Texture2D RingTexture
    {
        get
        {
            if (_ringTexture != null) return _ringTexture;

            const int size = 128;
            const float radius = 0.72f;
            const float halfWidth = 0.2f;
            _ringTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            _ringTexture.name = "FishEffectRing";
            _ringTexture.wrapMode = TextureWrapMode.Clamp;
            _ringTexture.filterMode = FilterMode.Bilinear;
            _ringTexture.hideFlags = HideFlags.DontSave;

            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float ny = (y + 0.5f) / size * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float band = 1f - Mathf.Clamp01(Mathf.Abs(r - radius) / halfWidth);
                    float a = band * band * (3f - 2f * band);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            _ringTexture.SetPixels32(pixels);
            _ringTexture.Apply(false, true);
            return _ringTexture;
        }
    }
}

/// <summary>
/// 标记组件：让鱼自身的点击/掉落粒子系统收集逻辑跳过这层环境特效。
/// </summary>
public class FishAmbientEffect : MonoBehaviour
{
}
