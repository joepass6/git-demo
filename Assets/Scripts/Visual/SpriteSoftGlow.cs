using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 给带 SpriteRenderer 的珊瑚/鱼追加一层柔和外发光。
/// 实现方式：在精灵后面放一个略大的加法混合面片，用径向双层衰减画出光晕，
/// 不采样精灵贴图，所以不会出现硬边描边，也不受图集 UV 影响。
/// 参数统一由 Assets/Resources/SpriteGlowSettings.asset 控制。
/// </summary>
[DisallowMultipleComponent]
public class SpriteSoftGlow : MonoBehaviour
{
    const string GlowChildName = "柔光光晕";

    static Material _sharedMaterial;
    static Mesh _quadMesh;

    SpriteRenderer source;
    MeshRenderer glowRenderer;
    Transform glowTransform;

    MaterialPropertyBlock mpb;
    Sprite lastSprite;
    bool lastFlipX;
    bool lastFlipY;
    Color glowColor = Color.white;
    string colorKey;
    float phase;
    float auraIntensityMultiplier = 1f;
    float auraSpreadMultiplier = 1f;

    /// <summary>当前实例实际使用的光晕颜色，供鱼的其它特效取色。</summary>
    public Color GlowColor => glowColor;
    int lastLayer;
    int lastOrder;

    static readonly int GlowColorId = Shader.PropertyToID("_GlowColor");
    static readonly int IntensityId = Shader.PropertyToID("_Intensity");
    static readonly int FalloffId = Shader.PropertyToID("_Falloff");
    static readonly int HaloStrengthId = Shader.PropertyToID("_HaloStrength");
    static readonly int HaloFalloffId = Shader.PropertyToID("_HaloFalloff");
    static readonly int PulseSpeedId = Shader.PropertyToID("_PulseSpeed");
    static readonly int PulseAmountId = Shader.PropertyToID("_PulseAmount");
    static readonly int OpacityId = Shader.PropertyToID("_Opacity");
    static readonly int AlphaStrengthId = Shader.PropertyToID("_AlphaStrength");
    static readonly int PhaseId = Shader.PropertyToID("_Phase");
    static readonly int GlowBoundsId = Shader.PropertyToID("_GlowBounds");

    // ===================== 自动挂载 =====================

    /// <summary>
    /// 给珊瑚/鱼挂上柔光组件。传根物体即可：珊瑚的 SpriteRenderer 在根上，
    /// 鱼的 SpriteRenderer 在“图片动画”子物体上，这里会自动找到。
    /// 已经挂过则直接返回，可重复调用。
    /// </summary>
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
                if (all[i].GetComponent<SpriteSoftGlow>() != null) continue;
                if (all[i].gameObject.name == GlowChildName) continue;
                sr = all[i];
                break;
            }
        }
        if (sr == null) return;
        if (sr.GetComponent<SpriteSoftGlow>() != null) return;

        sr.gameObject.AddComponent<SpriteSoftGlow>();
    }

    // 场景里已有的珊瑚/鱼：场景加载后扫一遍兜底。
    // 运行时新生成的珊瑚/鱼由 ObjectSpawner / fishAnimator 在 Awake 里即时挂上。
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void BootstrapScene()
    {
        ScanTagged();
        UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
    }

    static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
    {
        ScanTagged();
    }

    static void ScanTagged()
    {
        ScanTag("coral");
        ScanTag("fish");
    }

    static void ScanTag(string tag)
    {
        GameObject[] roots;
        try { roots = GameObject.FindGameObjectsWithTag(tag); }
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
                if (all[i].GetComponent<SpriteSoftGlow>() != null) continue;
                if (all[i].gameObject.name == GlowChildName) continue;
                source = all[i];
                break;
            }
        }
        if (source == null)
        {
            enabled = false;
            return;
        }

        SpriteGlowSettings settings = SpriteGlowSettings.Get();
        colorKey = GetSpeciesName(transform);
        // 颜色按「种类名」固定；呼吸相位按实例错开，避免所有同类同频闪动
        phase = Hash01(colorKey + "|" + GetInstanceID()) * 6.2831853f;
        glowColor = ResolveColor(settings, colorKey);
        CreateGlow(settings);
    }

    void OnEnable()
    {
        if (glowRenderer != null && source != null)
            glowRenderer.enabled = source.enabled && source.sprite != null;
    }

    void OnDisable()
    {
        if (glowRenderer != null) glowRenderer.enabled = false;
    }

    void LateUpdate()
    {
        if (source == null || glowRenderer == null) return;

        SpriteGlowSettings settings = SpriteGlowSettings.Get();
        bool show = settings.enabled && source.enabled && source.sprite != null;
        if (glowRenderer.enabled != show) glowRenderer.enabled = show;
        if (!show) return;

        // 鱼是逐帧换 sprite 的，这里只在 sprite / 翻转变化时更新大小/中心
        if (source.sprite != lastSprite || source.flipX != lastFlipX || source.flipY != lastFlipY)
            SyncToSprite(settings);

        if (source.sortingLayerID != lastLayer || source.sortingOrder != lastOrder)
        {
            lastLayer = source.sortingLayerID;
            lastOrder = source.sortingOrder;
            glowRenderer.sortingLayerID = lastLayer;
            glowRenderer.sortingOrder = lastOrder - 1;
        }
    }

    // ===================== 构建 =====================

    void CreateGlow(SpriteGlowSettings settings)
    {
        Material mat = GetSharedMaterial();
        if (mat == null)
        {
            enabled = false;
            return;
        }

        GameObject go = new GameObject(GlowChildName);
        go.layer = gameObject.layer;
        glowTransform = go.transform;
        glowTransform.SetParent(transform, false);
        glowTransform.localRotation = Quaternion.identity;
        glowTransform.localPosition = new Vector3(0f, 0f, 0.02f);

        MeshFilter filter = go.AddComponent<MeshFilter>();
        filter.sharedMesh = QuadMesh;

        glowRenderer = go.AddComponent<MeshRenderer>();
        glowRenderer.sharedMaterial = mat;
        glowRenderer.shadowCastingMode = ShadowCastingMode.Off;
        glowRenderer.receiveShadows = false;
        glowRenderer.lightProbeUsage = LightProbeUsage.Off;
        glowRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

        lastLayer = source.sortingLayerID;
        lastOrder = source.sortingOrder;
        glowRenderer.sortingLayerID = lastLayer;
        glowRenderer.sortingOrder = lastOrder - 1;

        mpb = new MaterialPropertyBlock();
        ApplySettings(settings);

        SyncToSprite(settings);
        glowRenderer.enabled = settings.enabled && source.enabled && source.sprite != null;
    }

    void ApplySettings(SpriteGlowSettings s)
    {
        if (mpb == null || glowRenderer == null) return;
        mpb.SetColor(GlowColorId, glowColor);
        mpb.SetFloat(IntensityId, s.intensity * auraIntensityMultiplier);
        mpb.SetFloat(FalloffId, s.falloff);
        mpb.SetFloat(HaloStrengthId, s.haloStrength);
        mpb.SetFloat(HaloFalloffId, s.haloFalloff);
        mpb.SetFloat(PulseSpeedId, s.pulseSpeed);
        mpb.SetFloat(PulseAmountId, s.pulseAmount);
        mpb.SetFloat(OpacityId, s.opacity);
        mpb.SetFloat(AlphaStrengthId, s.alphaStrength);
        mpb.SetFloat(PhaseId, phase);
        // 面片固定为 -0.5..0.5 的单位方块，这里告诉 Shader 半宽高，保证径向衰减稳定
        mpb.SetVector(GlowBoundsId, new Vector4(0f, 0f, 0.5f, 0.5f));
        glowRenderer.SetPropertyBlock(mpb);
    }

    /// <summary>让光晕面片贴合当前 sprite 的包围盒，并按 spread 放大。</summary>
    void SyncToSprite(SpriteGlowSettings s)
    {
        Sprite sp = source.sprite;
        if (sp == null || glowTransform == null) return;
        lastSprite = sp;
        lastFlipX = source.flipX;
        lastFlipY = source.flipY;

        float spread = Mathf.Max(1f, s.spread) * auraSpreadMultiplier;
        Bounds b = sp.bounds;
        Vector3 size = b.size;
        if (size.x < 0.0001f) size.x = 0.0001f;
        if (size.y < 0.0001f) size.y = 0.0001f;

        // 翻转时精灵会绕 pivot 镜像，包围盒中心也跟着镜像
        float cx = lastFlipX ? -b.center.x : b.center.x;
        float cy = lastFlipY ? -b.center.y : b.center.y;

        glowTransform.localPosition = new Vector3(cx, cy, 0.02f);
        glowTransform.localScale = new Vector3(size.x * spread, size.y * spread, 1f);
    }

    // ===================== 颜色 =====================

    Color ResolveColor(SpriteGlowSettings s, string key)
    {
        bool isFish = IsFish();
        Color baseColor = isFish ? s.fishColor : s.coralColor;
        if (s.hueVariation <= 0.01f) return baseColor;

        Color.RGBToHSV(baseColor, out float h, out float sat, out float val);
        float n = Hash01(key) * 2f - 1f;
        h = Mathf.Repeat(h + n * (s.hueVariation / 360f), 1f);
        sat = Mathf.Clamp01(Mathf.Max(sat, s.minSaturation));
        return Color.HSVToRGB(h, sat, val);
    }

    bool IsFish()
    {
        Transform root = transform.root;
        if (root != null && root.CompareTag("fish")) return true;
        return CompareTag("fish");
    }

    /// <summary>取「鱼种/珊瑚种」名字：去掉 (Clone) 与 ObjectSpawner 追加的 [编号]。</summary>
    public static string GetSpeciesName(Transform t)
    {
        Transform root = t != null ? t.root : null;
        string n = root != null ? root.name : (t != null ? t.name : string.Empty);
        n = n.Replace("(Clone)", string.Empty);
        int bracket = n.LastIndexOf('[');
        if (bracket > 0) n = n.Substring(0, bracket);
        return n.Trim();
    }

    /// <summary>稀有鱼：在原有柔光上做更宽、更亮的柔光增强（不是硬描边）。</summary>
    public void SetAura(float intensityMultiplier, float spreadMultiplier)
    {
        auraIntensityMultiplier = Mathf.Max(0.01f, intensityMultiplier);
        auraSpreadMultiplier = Mathf.Max(1f, spreadMultiplier);
        SpriteGlowSettings s = SpriteGlowSettings.Get();
        ApplySettings(s);
        SyncToSprite(s);
    }

    /// <summary>FNV-1a，保证同一种珊瑚/鱼每次运行得到相同的色相。</summary>
    static float Hash01(string s)
    {
        unchecked
        {
            uint h = 2166136261u;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= s[i];
                h *= 16777619u;
            }
            return (h & 0xFFFFFF) / 16777215f;
        }
    }

    // ===================== 资源 =====================

    static Material GetSharedMaterial()
    {
        if (_sharedMaterial != null) return _sharedMaterial;

        _sharedMaterial = Resources.Load<Material>("M_SpriteSoftGlow");
        if (_sharedMaterial == null)
        {
            Shader sh = Shader.Find("Custom/SpriteSoftGlow");
            if (sh != null)
            {
                _sharedMaterial = new Material(sh);
                _sharedMaterial.name = "M_SpriteSoftGlow (Runtime)";
            }
        }

        if (_sharedMaterial == null)
            Debug.LogWarning("[SpriteSoftGlow] 找不到 M_SpriteSoftGlow 材质或 Custom/SpriteSoftGlow Shader，柔光不会显示");
        return _sharedMaterial;
    }

    static Mesh QuadMesh
    {
        get
        {
            if (_quadMesh != null) return _quadMesh;

            _quadMesh = new Mesh();
            _quadMesh.name = "SpriteSoftGlowQuad";
            _quadMesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3( 0.5f, -0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f),
                new Vector3(-0.5f,  0.5f, 0f),
            };
            _quadMesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
            };
            _quadMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            _quadMesh.RecalculateBounds();
            _quadMesh.hideFlags = HideFlags.DontSave;
            return _quadMesh;
        }
    }
}
