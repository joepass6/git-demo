using UnityEngine;

/// <summary>
/// 挂在宝物预制体上：说明“我是哪件宝物、放到第几号固定位置、放好以后改什么数值”。
/// 预制体放在 Resources/宝物/ 下，海神宝物系统启动时按名字加载。
/// </summary>
[DisallowMultipleComponent]
public class TreasureItem : MonoBehaviour
{
    [Header("身份")]
    [Tooltip("宝物编号；位置编号由 TreasureTable 决定，不要在这里改")]
    public TreasureId id = TreasureId.无;

    [Tooltip("显示名（留空自动按编号取中文名）")]
    public string displayName = "";

    [Header("美术")]
    [Tooltip("宝物栏图标；留空时用自身 SpriteRenderer 的图")]
    public Sprite icon;

    [Tooltip("拎在手上时的缩放倍数")]
    public float dragScale = 1.1f;

    [Tooltip("插到固定位置后的缩放倍数")]
    public float placedScale = 0.85f;

    [Header("效果（留空 = 用 TreasureTable 的默认值）")]
    public TreasureEffect[] effects;

    /// <summary>宝物→固定位置编号（1~7）</summary>
    public int PositionIndex => TreasureTable.PositionIndex(id);

    public string Title => string.IsNullOrEmpty(displayName) ? TreasureTable.DisplayName(id) : displayName;

    public Sprite IconSprite
    {
        get
        {
            if (icon != null) return icon;
            var sr = GetComponent<SpriteRenderer>();
            if (sr == null) sr = GetComponentInChildren<SpriteRenderer>();
            return sr != null ? sr.sprite : null;
        }
    }

    /// <summary>实际生效的效果列表（预制体没填时退回数据表默认值）</summary>
    public TreasureEffect[] EffectiveEffects()
    {
        if (effects != null && effects.Length > 0) return effects;
        return TreasureTable.DefaultEffects(id);
    }

    void Awake()
    {
        // 预制体没填编号时按 GameObject 名字兜底（例如“宝物_龙珠”）
        if (id == TreasureId.无)
        {
            foreach (TreasureId t in TreasureTable.All)
            {
                if (name.Contains(TreasureTable.DisplayName(t))) { id = t; break; }
            }
        }
    }
}
