using UnityEngine;

/// <summary>
/// 鱼群特效分档配置。默认放在 Assets/Resources/FishEffectSettings.asset。
///
/// 分档按现有鱼数据（game_config.json 的 destroyTime 寿命）预填：
///   普通(0档)：未列出的鱼，只保留较淡的柔光
///   少见(1档)：轻量光点
///   稀有(2档)：光点 + 游动拖尾
///   传说(3档)：光点 + 拖尾 + 水波涟漪 + 更强更宽的柔光
/// 想调整稀有度，只需把鱼种名在三个数组之间移动；未列出的自动算普通。
/// </summary>
[CreateAssetMenu(fileName = "FishEffectSettings", menuName = "海洞/鱼群特效设置")]
public class FishEffectSettings : ScriptableObject
{
    [Header("总开关")]
    public bool enabled = true;

    [Header("鱼种分档（鱼种名 = 预制体根名）")]
    [Tooltip("1档 少见（寿命约 600~1200 秒）：只有轻量光点")]
    public string[] tier1Species =
    {
        "蓝丝绒雀鲷", "白星石斑鱼", "白鳍鲨", "翱翔真豹鲂鮄",
        "三棱糙身鲀", "蠕纹篮子鱼", "大西洋蓝枪鱼",
    };

    [Tooltip("2档 稀有（寿命约 1200~2400 秒）：光点 + 拖尾")]
    public string[] tier2Species =
    {
        "凹纹炮弹鱼", "澳大利亚雀鲷", "黑炮弹鱼", "黑炮弹鱼 1", "白点宽吻鲀",
        "翱翔飞鱼", "奥特曼青蛙鱼", "斑鮟鱇", "澳洲草莓鱼", "澳洲珍珠蝴蝶鱼",
        "白口裸胸鳝", "圆斑星鲽", "三间火箭蝶鱼", "八带蝴蝶鱼", "澳洲帝王蝶鱼", "澳洲龙虾",
    };

    [Tooltip("3档 传说（寿命 2400 秒以上）：光点 + 拖尾 + 涟漪 + 最强柔光")]
    public string[] tier3Species =
    {
        "白点神仙鱼", "白尾倒吊", "白边纤齿鲈", "班达乌贼", "澳洲叶海马",
    };

    [Header("各档额外特效开关与强度")]
    public bool tier1Sparkles = true;
    [Range(0f, 2f)] public float tier1Strength = 0.5f;

    public bool tier2Sparkles = true;
    public bool tier2Trail = true;
    [Range(0f, 2f)] public float tier2Strength = 0.8f;

    public bool tier3Sparkles = true;
    public bool tier3Trail = true;
    public bool tier3Ripple = true;
    [Range(0f, 2f)] public float tier3Strength = 1.15f;

    [Header("各档柔光强度/扩散（普通也会应用，用来拉开层次）")]
    [Range(0f, 3f)] public float tier0GlowIntensity = 0.7f;
    [Range(1f, 2f)] public float tier0GlowSpread = 1f;

    [Range(0f, 3f)] public float tier1GlowIntensity = 0.9f;
    [Range(1f, 2f)] public float tier1GlowSpread = 1f;

    [Range(0f, 3f)] public float tier2GlowIntensity = 1.1f;
    [Range(1f, 2f)] public float tier2GlowSpread = 1.1f;

    [Range(0f, 3f)] public float tier3GlowIntensity = 1.45f;
    [Range(1f, 2f)] public float tier3GlowSpread = 1.3f;

    [Header("光点粒子（1/2/3档共用）")]
    [Tooltip("颜色 alpha 就是粒子透明度，会再乘分档强度")]
    public Color sparkleColor = new Color(1f, 0.92f, 0.65f, 0.7f);
    [Range(0f, 30f)] public float sparkleRate = 3.5f;
    [Range(0.02f, 1f)] public float sparkleSize = 0.28f;
    [Range(0.2f, 5f)] public float sparkleLifetime = 1.6f;
    [Range(0f, 4f)] public float sparkleRadius = 0.9f;
    [Range(0f, 2f)] public float sparkleSpeed = 0.08f;

    [Header("游动拖尾（2/3档）")]
    [Tooltip("颜色 alpha 就是拖尾透明度，会再乘分档强度")]
    public Color trailColor = new Color(0.5f, 0.9f, 1f, 0.5f);
    [Range(0.05f, 1.5f)] public float trailTime = 0.45f;
    [Range(0.02f, 1.5f)] public float trailWidth = 0.3f;

    [Header("水波涟漪（3档）")]
    [Tooltip("颜色 alpha 就是涟漪透明度，会再乘分档强度")]
    public Color rippleColor = new Color(0.6f, 0.9f, 1f, 0.4f);
    [Range(0.3f, 10f)] public float rippleInterval = 2.2f;
    [Range(0.2f, 4f)] public float rippleLifetime = 1.4f;
    [Range(0.1f, 3f)] public float rippleStartSize = 0.9f;
    [Range(0.5f, 15f)] public float rippleEndSize = 5f;

    public int GetTier(string species)
    {
        if (Contains(tier3Species, species)) return 3;
        if (Contains(tier2Species, species)) return 2;
        if (Contains(tier1Species, species)) return 1;
        return 0;
    }

    public float GetStrength(int tier)
    {
        if (tier >= 3) return tier3Strength;
        if (tier == 2) return tier2Strength;
        if (tier == 1) return tier1Strength;
        return 0f;
    }

    public float GetGlowIntensity(int tier)
    {
        if (tier >= 3) return tier3GlowIntensity;
        if (tier == 2) return tier2GlowIntensity;
        if (tier == 1) return tier1GlowIntensity;
        return tier0GlowIntensity;
    }

    public float GetGlowSpread(int tier)
    {
        if (tier >= 3) return tier3GlowSpread;
        if (tier == 2) return tier2GlowSpread;
        if (tier == 1) return tier1GlowSpread;
        return tier0GlowSpread;
    }

    static bool Contains(string[] list, string species)
    {
        if (list == null || string.IsNullOrEmpty(species)) return false;
        for (int i = 0; i < list.Length; i++)
        {
            if (list[i] != null && list[i].Trim() == species) return true;
        }
        return false;
    }

    static FishEffectSettings _instance;

    public static FishEffectSettings Get()
    {
        if (_instance == null)
        {
            _instance = Resources.Load<FishEffectSettings>("FishEffectSettings");
            if (_instance == null)
            {
                _instance = CreateInstance<FishEffectSettings>();
                _instance.name = "FishEffectSettings (Runtime Default)";
            }
        }
        return _instance;
    }
}
