using System;
using System.Collections.Generic;

/// <summary>
/// 远端数值配置表（JSON）。字段值为 -1 表示“不覆盖，保留工程内原值”。
/// 表由 StreamingAssets/HotUpdate/game_config.json 提供默认值，远端同名文件优先。
/// </summary>
[Serializable]
public class HotUpdateGameConfig
{
    public string _comment;
    public int version = 1;
    public HotUpdateGlobal global = new HotUpdateGlobal();
    public List<HotUpdateCoral> corals = new List<HotUpdateCoral>();
    public List<HotUpdateFish> fish = new List<HotUpdateFish>();
    public List<HotUpdateSkill> skills = new List<HotUpdateSkill>();
}

[Serializable]
public class HotUpdateGlobal
{
    public int maxFishCount = -1;
    public int maxDropItemCount = -1;
}

/// <summary>某种珊瑚（按预制体名匹配）的生成数值</summary>
[Serializable]
public class HotUpdateCoral
{
    public string name;
    public int spawnCount = -1;
    public float respawnInterval = -1f;
    public List<HotUpdateCoralEntry> entries = new List<HotUpdateCoralEntry>();
}

/// <summary>珊瑚里的一个鱼槽位；kindId 优先，找不到时按 fish 预制体名匹配</summary>
[Serializable]
public class HotUpdateCoralEntry
{
    public int kindId = -1;
    public string fish;
    public float weight = -1f;
}

/// <summary>鱼预制体上的数值</summary>
[Serializable]
public class HotUpdateFish
{
    public string name;
    public string fishName;
    public float destroyTime = -1f;
    public float dropInterval = -1f;
    public int dropCount = -1;
    public float moveSpeed = -1f;
}

/// <summary>技能定义 ScriptableObject 的数值（按资产名匹配）</summary>
[Serializable]
public class HotUpdateSkill
{
    public string name;
    public List<HotUpdateSkillEffect> effects = new List<HotUpdateSkillEffect>();
}

/// <summary>技能效果槽；slot=1 对应 effect1，slot=2 对应 effect2</summary>
[Serializable]
public class HotUpdateSkillEffect
{
    public int slot = 1;
    public int variable;
    public int target;
    public string targetName;
    public float amount;
}

/// <summary>热更启动设置，从 StreamingAssets/HotUpdate/hotupdate_settings.json 读取</summary>
[Serializable]
public class HotUpdateSettings
{
    public bool enableAddressables = true;
    public string hotUpdateLabel = "hotupdate";
    public string configUrl = "";
    public float configTimeoutSeconds = 5f;
    public float catalogTimeoutSeconds = 8f;
    public float downloadTimeoutSeconds = 120f;
    public float assetLoadTimeoutSeconds = 30f;
}
