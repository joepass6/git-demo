using UnityEngine;
using SkillSystem;

/// <summary>
/// 七件海神宝物。枚举值同时用作“宝物编号”。
/// </summary>
public enum TreasureId
{
    无 = 0,
    平安宝船 = 1,
    龙珠 = 2,
    符文 = 3,
    王冠 = 4,
    海豚 = 5,
    隐形斗篷 = 6,
    鱼钩 = 7,
}

/// <summary>
/// 一条宝物效果：改哪个变量、改多少、作用于几号鱼（仅概率类使用）。
/// 直接复用技能系统的 SkillVariable，保证走的是同一条数值通道。
/// </summary>
[System.Serializable]
public class TreasureEffect
{
    [Tooltip("要修改的变量（复用技能系统的变量表）")]
    public SkillVariable variable = SkillVariable.无;

    [Tooltip("变化量：鱼数量/概率权重/掉落数为整数，存在时间为秒")]
    public float amount = 0f;

    [Tooltip("仅“N号鱼概率”使用：1~4；填 0 表示不区分")]
    [Range(0, 4)] public int fishKind = 0;

    public bool IsValid => variable != SkillVariable.无;
}

/// <summary>
/// 宝物 → 场景固定位置编号 → 效果 的静态数据表。
/// 对应关系由策划给定（不随场景变化），场景里第 N 个海神就是第 N 号固定位置。
/// </summary>
public static class TreasureTable
{
    /// <summary>全部宝物（固定顺序，宝物栏按这个顺序排）</summary>
    public static readonly TreasureId[] All =
    {
        TreasureId.鱼钩,
        TreasureId.隐形斗篷,
        TreasureId.海豚,
        TreasureId.王冠,
        TreasureId.平安宝船,
        TreasureId.符文,
        TreasureId.龙珠,
    };

    /// <summary>宝物对应的场景固定位置编号（1~7，对应场景里第 N 位海神）</summary>
    public static int PositionIndex(TreasureId id)
    {
        switch (id)
        {
            case TreasureId.平安宝船: return 5;
            case TreasureId.龙珠: return 7;
            case TreasureId.符文: return 6;
            case TreasureId.王冠: return 4;
            case TreasureId.海豚: return 3;
            case TreasureId.隐形斗篷: return 2;
            case TreasureId.鱼钩: return 1;
            default: return 0;
        }
    }

    public static string DisplayName(TreasureId id)
    {
        switch (id)
        {
            case TreasureId.平安宝船: return "平安宝船";
            case TreasureId.龙珠: return "龙珠";
            case TreasureId.符文: return "符文";
            case TreasureId.王冠: return "王冠";
            case TreasureId.海豚: return "海豚";
            case TreasureId.隐形斗篷: return "隐形斗篷";
            case TreasureId.鱼钩: return "鱼钩";
            default: return "未命名宝物";
        }
    }

    /// <summary>
    /// 宝物效果默认值（预制体里没填时用这套）。
    /// 全部作用于带 coral 标签的珊瑚（即“全场 coral 的鱼”）。
    /// </summary>
    public static TreasureEffect[] DefaultEffects(TreasureId id)
    {
        switch (id)
        {
            // 平安宝船：全场 coral 的鱼数量 +1
            case TreasureId.平安宝船:
                return new[] { new TreasureEffect { variable = SkillVariable.鱼的数量, amount = 1f } };

            // 龙珠 / 符文 / 王冠 / 海豚：1/2/3/4 号鱼出现概率权重各 +1
            case TreasureId.龙珠:
                return new[] { new TreasureEffect { variable = SkillVariable.一号鱼概率, amount = 1f, fishKind = 1 } };
            case TreasureId.符文:
                return new[] { new TreasureEffect { variable = SkillVariable.二号鱼概率, amount = 1f, fishKind = 2 } };
            case TreasureId.王冠:
                return new[] { new TreasureEffect { variable = SkillVariable.三号鱼概率, amount = 1f, fishKind = 3 } };
            case TreasureId.海豚:
                return new[] { new TreasureEffect { variable = SkillVariable.四号鱼概率, amount = 1f, fishKind = 4 } };

            // 隐形斗篷：全场 coral 的鱼存在时间 +60 秒
            case TreasureId.隐形斗篷:
                return new[] { new TreasureEffect { variable = SkillVariable.鱼的存在时间, amount = 60f } };

            // 鱼钩：全场 coral 的鱼掉落物数量 +1
            case TreasureId.鱼钩:
                return new[] { new TreasureEffect { variable = SkillVariable.掉落物数量, amount = 1f } };

            default:
                return new TreasureEffect[0];
        }
    }
}
