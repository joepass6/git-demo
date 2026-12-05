// Steam 成就封装（Steamworks.NET 2025.164.1）。
// 新版 SDK 中成就数据由 Steam 客户端在游戏进程启动前同步完成，
// SteamManager 初始化成功后即可直接解锁，无需 RequestCurrentStats/回调等待。
// 成就 API 名（下方常量与映射表）必须与 Steamworks 合作伙伴后台
// 「统计与成就 → 成就」里填写的 API 名称完全一致，否则解锁无效。
// Steam 不可用时所有调用安全 no-op，游戏照常纯本地运行。
#if !(UNITY_STANDALONE_WIN || UNITY_STANDALONE_LINUX || UNITY_STANDALONE_OSX || STEAMWORKS_WIN || STEAMWORKS_LIN_OSX)
#define DISABLESTEAMWORKS
#endif

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
#if !DISABLESTEAMWORKS
using Steamworks;
#endif

public static class SteamAchievements
{
    // ==================== 成就 API 名（改这里要同步改 Steamworks 后台）====================

    public const string FirstCoral = "FIRST_CORAL";       // 放置第一个珊瑚
    public const string Corals10 = "CORALS_10";           // 累计放置 10 个珊瑚
    public const string FirstFish = "FIRST_FISH";         // 第一条鱼出现
    public const string FishTypes10 = "FISH_TYPES_10";    // 发现 10 种鱼
    public const string FishTypes30 = "FISH_TYPES_30";    // 发现 30 种鱼
    public const string FishTypes50 = "FISH_TYPES_50";    // 发现 50 种鱼
    public const string FirstSell = "FIRST_SELL";         // 第一次卖出珊瑚

    // ==================== 按鱼种 / 珊瑚种的成就 API 名 ====================
    // key = 预制体名（去掉 (Clone) 与首尾空白），value = Steamworks 后台成就 API 名。
    // 新增内容时在这里追加一行即可；API 名一经上线不要再改（会丢失玩家已解锁记录）。
    // 鱼种范围 = 当前热更表 game_config.json 里实际会出现的 32 种鱼。
    static readonly Dictionary<string, string> FishAchievements =
        new Dictionary<string, string>(StringComparer.Ordinal)
    {
        { "凹纹炮弹鱼", "FISH_001" },
        { "凹吻篮子鱼", "FISH_002" },
        { "凹指招潮蟹", "FISH_003" },
        { "翱翔飞鱼", "FISH_004" },
        { "翱翔真豹鲂鮄", "FISH_005" },
        { "奥特曼青蛙鱼", "FISH_006" },
        { "澳大利亚雀鲷", "FISH_007" },
        { "澳大利亚箱形水母", "FISH_008" },
        { "澳洲彩虹蝴蝶鱼", "FISH_009" },
        { "澳洲帝王蝶鱼", "FISH_010" },
        { "澳洲龙虾", "FISH_011" },
        { "澳洲叶海马", "FISH_012" },
        { "澳洲珍珠蝴蝶鱼", "FISH_013" },
        { "八带蝴蝶鱼", "FISH_014" },
        { "白边纤齿鲈", "FISH_015" },
        { "白点宽吻鲀", "FISH_016" },
        { "白点神仙鱼", "FISH_017" },
        { "白尾倒吊", "FISH_018" },
        { "白线鲈", "FISH_019" },
        { "白星石斑鱼", "FISH_020" },
        { "白针狮子鱼", "FISH_021" },
        { "班达乌贼", "FISH_022" },
        { "斑鮟鱇", "FISH_023" },
        { "斑点九棘鲈", "FISH_024" },
        { "斑点鹦鹉鱼", "FISH_025" },
        { "黑炮弹鱼", "FISH_026" },
        { "蓝丝绒雀鲷", "FISH_027" },
        { "蠕纹篮子鱼", "FISH_028" },
        { "三角炮弹鱼", "FISH_029" },
        { "三棱糙身鲀", "FISH_030" },
        { "小丑鱼", "FISH_031" },
        { "圆斑星鲽", "FISH_032" },
    };

    // 珊瑚种范围 = 珊瑚预制体目录里的全部 56 种可摆放物（含建筑/摆件）。
    static readonly Dictionary<string, string> CoralAchievements =
        new Dictionary<string, string>(StringComparer.Ordinal)
    {
        { "丛生管虫", "CORAL_001" },
        { "亡灵珊瑚", "CORAL_002" },
        { "信号塔", "CORAL_003" },
        { "农神庙", "CORAL_004" },
        { "千手佛海葵", "CORAL_005" },
        { "叉枝干星珊瑚", "CORAL_006" },
        { "图腾海葵", "CORAL_007" },
        { "土象魔法珊瑚", "CORAL_008" },
        { "多腕葵花海星", "CORAL_009" },
        { "大榔头珊瑚", "CORAL_010" },
        { "大砗磲", "CORAL_011" },
        { "寺庙", "CORAL_012" },
        { "摇钱树", "CORAL_013" },
        { "教堂", "CORAL_014" },
        { "日本黑珊瑚", "CORAL_015" },
        { "气泡珊瑚", "CORAL_016" },
        { "气泡藻", "CORAL_017" },
        { "水象魔法珊瑚", "CORAL_018" },
        { "沉船", "CORAL_019" },
        { "法维亚棘星珊瑚", "CORAL_020" },
        { "洞穴珊瑚", "CORAL_021" },
        { "海带", "CORAL_022" },
        { "海盗宝箱", "CORAL_023" },
        { "海胆", "CORAL_024" },
        { "海膜", "CORAL_025" },
        { "海菖蒲", "CORAL_026" },
        { "深红海葵", "CORAL_027" },
        { "澳大利亚沙群海葵", "CORAL_028" },
        { "澳洲球形海绵", "CORAL_029" },
        { "火珊瑚", "CORAL_030" },
        { "火箭", "CORAL_031" },
        { "火象魔法珊瑚", "CORAL_032" },
        { "牧场", "CORAL_033" },
        { "狗狗珊瑚", "CORAL_034" },
        { "猫尾海葵", "CORAL_035" },
        { "猫爪海葵", "CORAL_036" },
        { "球珊瑚", "CORAL_037" },
        { "瓣叶状珊瑚", "CORAL_038" },
        { "白珊瑚", "CORAL_039" },
        { "短须飞盘珊瑚", "CORAL_040" },
        { "竹子", "CORAL_041" },
        { "竹笋凤凰螺", "CORAL_042" },
        { "羽毛藻", "CORAL_043" },
        { "自动贩卖机", "CORAL_044" },
        { "葡萄藻 33", "CORAL_045" },
        { "葡萄藻", "CORAL_046" },
        { "许愿井", "CORAL_047" },
        { "长须飞盘珊瑚", "CORAL_048" },
        { "雕像", "CORAL_049" },
        { "雷达", "CORAL_050" },
        { "非洲馒头海星", "CORAL_051" },
        { "面包海星", "CORAL_052" },
        { "风象魔法珊瑚", "CORAL_053" },
        { "餐具", "CORAL_054" },
        { "餐刀海葵", "CORAL_055" },
        { "餐叉海葵", "CORAL_056" },
    };

    // ==================== 本地留底（防重复解锁 / Steam 未就绪时补发）====================
    // 文件放在 persistentDataPath，不随「清除存档」删除，也不依赖 save.json。
    // unlocked：已确认解锁（Steam 侧已 SetAchievement，或 GetAchievement 返回已解锁）
    // pending ：本局触发时 Steam 尚未初始化/暂不可用，等 Steam 就绪后补发

    const string LocalLedgerFileName = "steam_achievements_local.json";

    [Serializable]
    class LocalLedger
    {
        public List<string> unlocked = new List<string>();
        public List<string> pending = new List<string>();
    }

    static HashSet<string> s_unlocked;
    static HashSet<string> s_pending;
    static bool s_loaded;
    static readonly HashSet<string> s_warnedUnknown = new HashSet<string>(StringComparer.Ordinal);

    static string LedgerPath => Path.Combine(Application.persistentDataPath, LocalLedgerFileName);

    static void EnsureLedgerLoaded()
    {
        if (s_loaded) return;
        s_loaded = true;
        s_unlocked = new HashSet<string>(StringComparer.Ordinal);
        s_pending = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            if (!File.Exists(LedgerPath)) return;
            LocalLedger data = JsonUtility.FromJson<LocalLedger>(File.ReadAllText(LedgerPath));
            if (data == null) return;
            if (data.unlocked != null)
                foreach (string id in data.unlocked)
                    if (!string.IsNullOrEmpty(id)) s_unlocked.Add(id);
            if (data.pending != null)
                foreach (string id in data.pending)
                    if (!string.IsNullOrEmpty(id)) s_pending.Add(id);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Steam成就] 读取本地成就记录失败，按空记录处理：{e.Message}");
        }
    }

    static void SaveLedger()
    {
        try
        {
            var data = new LocalLedger
            {
                unlocked = new List<string>(s_unlocked),
                pending = new List<string>(s_pending),
            };
            File.WriteAllText(LedgerPath, JsonUtility.ToJson(data, true));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Steam成就] 写入本地成就记录失败：{e.Message}");
        }
    }

    // ==================== 对外接口 ====================

    /// <summary>鱼首次出现时调用：按鱼种解锁对应成就（未配置的鱼种只警告一次）。</summary>
    public static void UnlockFish(string fishName)
    {
        string id;
        if (TryResolve(FishAchievements, fishName, "鱼", out id)) Unlock(id);
    }

    /// <summary>珊瑚首次摆放成功时调用：按珊瑚种解锁对应成就。</summary>
    public static void UnlockCoral(string coralName)
    {
        string id;
        if (TryResolve(CoralAchievements, coralName, "珊瑚", out id)) Unlock(id);
    }

    /// <summary>解锁一个成就（重复解锁安全；Steam 不可用时静默）。</summary>
    public static void Unlock(string achievementId)
    {
        if (string.IsNullOrEmpty(achievementId)) return;
        EnsureLedgerLoaded();

        // 本地已确认解锁：直接跳过，避免重复 SetAchievement/StoreStats
        if (s_unlocked.Contains(achievementId)) return;

#if !DISABLESTEAMWORKS
        // Steam 还没初始化（首帧生成鱼时很常见）：先记 pending，初始化后补发
        if (!SteamManager.Initialized)
        {
            AddPending(achievementId);
            return;
        }

        if (SteamUserStats.GetAchievement(achievementId, out bool already) && already)
        {
            MarkUnlocked(achievementId);
            return;
        }

        if (SteamUserStats.SetAchievement(achievementId))
        {
            SteamUserStats.StoreStats();
            MarkUnlocked(achievementId);
            Debug.Log($"[Steam成就] 解锁: {achievementId}");
        }
        else
        {
            // 后台未配置同名成就等失败：留 pending，Steam 就绪/后台修正后可再次尝试
            AddPending(achievementId);
            Debug.LogWarning($"[Steam成就] SetAchievement 失败（API名与后台不一致？）: {achievementId}");
        }
#endif
    }

    /// <summary>Steam 初始化成功后调用：把初始化前触发的成就记录补发一遍。</summary>
    public static void FlushPending()
    {
        EnsureLedgerLoaded();
        if (s_pending.Count == 0) return;
        foreach (string id in new List<string>(s_pending))
        {
            Unlock(id);
        }
    }

    /// <summary>清除一个成就（仅开发调试用，正式游戏不要调用）。</summary>
    public static void ClearForDebug(string achievementId)
    {
        if (string.IsNullOrEmpty(achievementId)) return;
        EnsureLedgerLoaded();

        s_unlocked.Remove(achievementId);
        s_pending.Remove(achievementId);
        SaveLedger();

#if !DISABLESTEAMWORKS
        if (!SteamManager.Initialized) return;
        SteamUserStats.ClearAchievement(achievementId);
        SteamUserStats.StoreStats();
        Debug.Log($"[Steam成就] 调试清除: {achievementId}");
#endif
    }

    // ==================== 内部工具 ====================

    static void AddPending(string id)
    {
        if (s_unlocked.Contains(id) || !s_pending.Add(id)) return;
        SaveLedger();
    }

    static void MarkUnlocked(string id)
    {
        if (!s_unlocked.Add(id)) return;
        s_pending.Remove(id);
        SaveLedger();
    }

    static bool TryResolve(Dictionary<string, string> map, string rawName, string kind, out string id)
    {
        id = null;
        string key = NormalizeKey(rawName);
        if (key.Length == 0) return false;

        if (map.TryGetValue(key, out id)) return true;

        // 只警告一次，避免同一种未配置的鱼/珊瑚反复刷 Console
        if (s_warnedUnknown.Add(kind + ":" + key))
            Debug.LogWarning($"[Steam成就] {kind}「{key}」还没有配置成就 API 名，已跳过");
        return false;
    }

    /// <summary>统一 key：去掉实例后缀 (Clone) 和首尾空白（部分预制体名末尾带空格）。</summary>
    static string NormalizeKey(string rawName)
    {
        if (string.IsNullOrEmpty(rawName)) return string.Empty;
        return rawName.Replace("(Clone)", "").Trim();
    }
}
