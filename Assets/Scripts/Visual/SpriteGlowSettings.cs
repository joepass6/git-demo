using UnityEngine;

/// <summary>
/// 珊瑚/鱼柔和发光参数。默认放在 Assets/Resources/SpriteGlowSettings.asset，
/// 运行时由 SpriteSoftGlow 自动读取；没有该资产时使用脚本内默认值。
/// 只想改观感时，直接调这里即可，不需要动预制体。
/// </summary>
[CreateAssetMenu(fileName = "SpriteGlowSettings", menuName = "海洞/柔和发光设置")]
public class SpriteGlowSettings : ScriptableObject
{
    [Header("总开关")]
    [Tooltip("关闭后珊瑚和鱼都不再额外发光（不影响原图）")]
    public bool enabled = true;

    [Header("颜色倾向")]
    [Tooltip("珊瑚的基础光晕颜色")]
    public Color coralColor = new Color(0.45f, 0.95f, 0.88f, 1f);

    [Tooltip("鱼的基础光晕颜色")]
    public Color fishColor = new Color(0.55f, 0.88f, 1f, 1f);

    [Tooltip("按名字给每个种类做色相偏移，0=统一颜色，180=五颜六色。同一种珊瑚/鱼颜色固定")]
    [Range(0f, 180f)] public float hueVariation = 70f;

    [Tooltip("最低饱和度，避免颜色太淡变成白光")]
    [Range(0f, 1f)] public float minSaturation = 0.55f;

    [Header("辉光强度与扩散")]
    [Tooltip("整体亮度。过曝时优先调低这里")]
    [Range(0f, 4f)] public float intensity = 0.9f;

    [Tooltip("光晕相对精灵的放大倍数，越大扩散越远（1.2~2.0 比较自然）")]
    [Range(1f, 3f)] public float spread = 1.6f;

    [Tooltip("近处核心的衰减速度，越大光晕越集中")]
    [Range(1f, 10f)] public float falloff = 2.4f;

    [Tooltip("远处大范围光晕的强度，0=只有近处核心")]
    [Range(0f, 2f)] public float haloStrength = 0.55f;

    [Tooltip("远处大范围光晕的衰减，越小扩散越远越柔")]
    [Range(0.5f, 6f)] public float haloFalloff = 1f;

    [Tooltip("整体透明度倍数，用于统一压暗或加强")]
    [Range(0f, 2f)] public float opacity = 1f;

    [Tooltip("桌面透明窗口里的遮挡程度；越大光晕在桌面上越「实」，一般 0.3~0.6")]
    [Range(0f, 1f)] public float alphaStrength = 0.5f;

    [Header("呼吸")]
    [Tooltip("呼吸速度，0=不呼吸")]
    [Range(0f, 8f)] public float pulseSpeed = 1.2f;

    [Tooltip("呼吸幅度，建议 0.03~0.10，太大像闪烁")]
    [Range(0f, 0.5f)] public float pulseAmount = 0.06f;

    static SpriteGlowSettings _instance;

    /// <summary>取全局设置：优先 Resources 资产，缺失时创建一份运行时默认值。</summary>
    public static SpriteGlowSettings Get()
    {
        if (_instance == null)
        {
            _instance = Resources.Load<SpriteGlowSettings>("SpriteGlowSettings");
            if (_instance == null)
            {
                _instance = CreateInstance<SpriteGlowSettings>();
                _instance.name = "SpriteGlowSettings (Runtime Default)";
            }
        }
        return _instance;
    }
}
