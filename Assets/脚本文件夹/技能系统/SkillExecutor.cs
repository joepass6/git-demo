using UnityEngine;

namespace SkillSystem
{
    /// <summary>
    /// 技能效果执行器（无状态静态核心）—— 只负责"把一个效果槽真正作用到一个目标生成器上"。
    /// 不关心是谁施放、目标怎么找，与 Unity 组件完全解耦，方便单元测试和以后复用。
    /// </summary>
    public static class SkillExecutor
    {
        /// <summary>把单个效果槽应用到一个目标 ObjectSpawner</summary>
        public static void Apply(SkillEffectEntry entry, ObjectSpawner target, string skillName)
        {
            if (entry == null || !entry.IsValid || target == null) return;

            switch (entry.variable)
            {
                case SkillVariable.鱼的数量:
                {
                    int v = Mathf.RoundToInt(entry.amount);
                    int before = target.spawnCount;
                    target.AddSkillSpawnDelta(v);
                    target.ApplySkillModifiers();
                    Log(skillName, entry, target, $"鱼数量 {before} → {target.spawnCount}（技能增量 {target.skillSpawnDelta}）");
                    break;
                }

                case SkillVariable.一号鱼概率:
                case SkillVariable.二号鱼概率:
                case SkillVariable.三号鱼概率:
                case SkillVariable.四号鱼概率:
                {
                    int kindId = (int)entry.variable - 1;   // 枚举 2~5 → 鱼编号 1~4
                    var spawnEntry = target.GetSpawnEntryById(kindId);
                    if (spawnEntry == null)
                    {
                        Debug.LogWarning($"[技能:{skillName}] {target.gameObject.name} 没有编号为{kindId}的鱼条目");
                        return;
                    }
                    float beforeW = spawnEntry.weight;
                    target.AddSkillWeightDelta(kindId, entry.amount);
                    target.ApplySkillModifiers();
                    Log(skillName, entry, target, $"{kindId}号鱼权重 {beforeW} → {spawnEntry.weight}（技能增量已记录）");
                    break;
                }

                case SkillVariable.鱼的存在时间:
                {
                    // 永久修正：之后生成/对象池复用的鱼按 基础值+修正
                    target.bonusDestroyTime += entry.amount;
                    // 即时生效：场上已有的鱼立刻加/减寿命（减到过期会马上回池）
                    var aliveFish = target.GetSpawnedFish();
                    foreach (var fish in aliveFish)
                        if (fish != null) fish.ExtendLife(entry.amount);
                    Log(skillName, entry, target, $"寿命修正累计 {target.bonusDestroyTime}秒，影响 {aliveFish.Count} 条存活鱼");
                    break;
                }

                case SkillVariable.掉落物数量:
                {
                    int v = Mathf.RoundToInt(entry.amount);
                    // 永久修正
                    target.bonusDropCount = Mathf.Max(0, target.bonusDropCount + v);
                    // 即时生效
                    var aliveFish = target.GetSpawnedFish();
                    foreach (var fish in aliveFish)
                        if (fish != null) fish.dropCount = Mathf.Max(0, fish.dropCount + v);
                    Log(skillName, entry, target, $"掉落数修正累计 {target.bonusDropCount}，影响 {aliveFish.Count} 条存活鱼");
                    break;
                }

                // 下面三项的目标不是某棵珊瑚，由 ApplyGlobal / ApplyToRock 统一执行一次：
                case SkillVariable.转化得到数量:
                case SkillVariable.转化消耗数量:
                case SkillVariable.石头上可放置数量:
                    break;
            }
        }

        /// <summary>
        /// 全局效果（只执行一次，与“同石头所有珊瑚/自己/指定名字”无关）：
        /// 转化得到数量 → 交换宝每次换得的个数；转化消耗数量 → 交换宝每次消耗的个数。
        /// </summary>
        public static void ApplyGlobal(SkillEffectEntry entry, string skillName)
        {
            if (entry == null || !entry.IsValid) return;

            int v = Mathf.RoundToInt(entry.amount);
            if (entry.variable == SkillVariable.转化得到数量)
            {
                交换宝.技能修正得到(v);
                Debug.Log($"[技能:{skillName}] 转化得到数量 {entry.amount:+0;-0;0} → 交换宝每次换得个数");
            }
            else if (entry.variable == SkillVariable.转化消耗数量)
            {
                交换宝.技能修正消耗(v);
                Debug.Log($"[技能:{skillName}] 转化消耗数量 {entry.amount:+0;-0;0} → 交换宝每次消耗个数");
            }
        }

        /// <summary>
        /// 石头容量效果：直接改“珊瑚脚下这块石头”的可放置上限（不作用于任何珊瑚）。
        /// 石头没挂 RockCapacity 时返回 null，静默跳过。
        /// </summary>
        public static void ApplyToRock(SkillEffectEntry entry, GameObject rock, string skillName)
        {
            if (entry == null || !entry.IsValid || rock == null) return;
            if (entry.variable != SkillVariable.石头上可放置数量) return;

            int v = Mathf.RoundToInt(entry.amount);
            int? now = RockCapacity.AddMax(rock, v);
            Debug.Log($"[技能:{skillName}] 石头上可放置数量 {entry.amount:+0;-0;0} → {rock.name}：上限 {(now.HasValue ? now.Value.ToString() : "无容量组件(跳过)")}");
        }

        /// <summary>目标匹配用名：用 GameObject 名字（预制体名去掉 Clone 后缀后包含匹配）</summary>
        public static string GetTargetName(ObjectSpawner spawner)
        {
            if (spawner == null) return "";
            return spawner.gameObject.name;
        }

        static void Log(string skillName, SkillEffectEntry entry, ObjectSpawner target, string result)
        {
            Debug.Log($"[技能:{skillName}] {entry.variable} {entry.amount:+0;-0;0} → {target.gameObject.name}：{result}");
        }
    }
}
