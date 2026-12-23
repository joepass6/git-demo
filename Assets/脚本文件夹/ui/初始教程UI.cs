// 跨重装判定：优先 Steam 云标记（SteamRemoteStorage，跟账号走、Steam Cloud 同步），
// 不可用时退回 PlayerPrefs。Steam 未启动 / 未初始化时所有 Steam 调用安全 no-op。
#if !(UNITY_STANDALONE_WIN || UNITY_STANDALONE_LINUX || UNITY_STANDALONE_OSX || STEAMWORKS_WIN || STEAMWORKS_LIN_OSX)
#define DISABLESTEAMWORKS
#endif

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if !DISABLESTEAMWORKS
using Steamworks;
#endif

/// <summary>
/// 初始教程（操作驱动，不翻页、不生成 UI）。
///
/// 步骤（按场景里实际存在的 步骤N / 第X步 依次推进，步数不写死，缺节点只打一条日志并跳过）：
///   每一步的完成方式由「该步骤节点里有什么」自动决定（见 完成方式）：
///   - 节点里有「添加愿望单 / steam网址」按钮 → 点它：先隐藏整套并写完成标记，再跳 Steam 商店
///   - 节点里有「我知道了 / 继续 / 下一步 / 确定 / 好的」或任意 Button → 点它即完成并进入下一步
///   - 节点里没有任何按钮时，按“无按钮步骤”出现的顺序：
///       第 1 个 → 点场景里的「珊瑚界面」按钮（界面ui/显示面板/显示面板/珊瑚界面 的 Button.onClick）
///       第 2 个 → 珊瑚落位成功（DragAndPlaceSystem.OnCoralPlaced）
///       其余   → 点屏幕任意处推进（只读 Input，不新增 UI、不改 raycast，不会吃掉下层点击）
///   最后一步完成时才写完成标记。
///
/// 触发条件改为「场上有多少珊瑚」：
///   - 首次读档完成 + 窗口尺寸稳定后只判定一次；存档里没有珊瑚、场上也没有珊瑚 → 从第 1 步开始显示；
///     有珊瑚（读档恢复 / 场景自带）→ 整套隐藏，本次不弹。
///   - 「有珊瑚」看两个来源：SaveSystem.已恢复珊瑚数量（存档 placedObjects 恢复出来的个数）+ 场景扫描。
///     场景扫描用 Resources.FindObjectsOfTypeAll 并忽略 activeInHierarchy —— 缩小窗/挂坠形态会把
///     世界根整层 SetActive(false)，只看激活状态会把读档恢复的珊瑚误判成“没有珊瑚”，导致每局都弹教程。
///   - 教程开始后不再按帧轮询珊瑚：第 2 步本身就是「放珊瑚」，轮询会让教程在第 2 步自我终结，
///     所以教程一旦开始就继续走完。只有玩家在教程进行中手动读档（Ctrl+L/F9）且读档后场上有珊瑚时，
///     才整套隐藏。
///   - 旧「只出现一次」标记 InitialTutorialDoneV1 / tutorial_done_v1.txt 仍会在完整走完时写入，
///     但只用于统计/日志，不再拦截教程。
/// </summary>
[DisallowMultipleComponent]
public class 初始教程UI : MonoBehaviour
{
    /// <summary>单步的完成方式：由“该步骤节点里有什么”决定，不再按步骤序号写死。</summary>
    enum 完成方式 { 珊瑚按钮, 放珊瑚, 点按钮, 点任意处, 愿望单 }

    const string 完成键 = "InitialTutorialDoneV1";
    const string 云端标记文件 = "tutorial_done_v1.txt";
    const string 根名 = "初始教程";
    const string 珊瑚标签 = "coral";
    const string 商店AppId = "5385860";
    const string 商店网页 = "https://store.steampowered.com/app/5385860/%E7%8F%8A%E7%91%9A%E7%89%A7%E6%AD%8C/";

    static 初始教程UI 实例;
    static bool 待立即开始;

    /// <summary>教程是否已经完成“显示/隐藏”的最终判定（供开场遮罩判断首屏已定）。</summary>
    public static bool 已判定 { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void 自动创建()
    {
        if (实例 != null) return;

        // 「初始教程」节点在场景里是未激活的，若它身上还残留一份同类组件，
        // 启动时（节点未激活）Awake 不会跑；等教程流程把节点 SetActive(true) 时才首次 Awake，
        // 那时静态 实例 已被本驱动占用，它会把自己连同整个节点一起 Destroy（教程瞬间消失）。
        // 在创建驱动前先把场景里的同类组件全部卸掉，节点保持原样。
        销毁场景残留组件();

        var go = new GameObject("[初始教程UI]");
        // 驱动对象单独进 DontDestroyOnLoad：任何场景重载/读档都不会把它连带销毁，
        // 避免初始化中途“静默停摆”（日志里只到「收集步骤」就没有下文）。
        DontDestroyOnLoad(go);
        go.AddComponent<初始教程UI>();
        Debug.Log("[初始教程] 已创建驱动对象 [初始教程UI]");
    }

    /// <summary>
    /// 扫描场景里（含未激活对象）所有同类组件并销毁。只卸组件、不动节点，
    /// 避免节点之后被激活时那份残留组件在 Awake 里把节点删掉。
    /// 预制体资产里的组件（scene 无效）不算，不会被动到。
    /// </summary>
    static void 销毁场景残留组件()
    {
        var 全部 = Resources.FindObjectsOfTypeAll<初始教程UI>();
        int 数量 = 0;
        for (int i = 0; i < 全部.Length; i++)
        {
            var c = 全部[i];
            if (c == null) continue;
            if (!c.gameObject.scene.IsValid()) continue; // 排除预制体资产
            销毁组件(c);
            数量++;
        }
        if (数量 > 0) Debug.Log($"[初始教程] 已卸掉场景里残留的 {数量} 份同类组件（只删组件，节点保留）");
    }

    /// <summary>运行时延迟销毁；编辑器非播放态用立即销毁，避免改动被留在场景里。</summary>
    static void 销毁组件(初始教程UI 组件)
    {
        if (组件 == null) return;
#if UNITY_EDITOR
        if (!Application.isPlaying) { DestroyImmediate(组件); return; }
#endif
        Destroy(组件);
    }

    Transform 根;
    readonly List<GameObject> 步骤对象 = new List<GameObject>();
    readonly List<int> 步骤号 = new List<int>();
    readonly List<完成方式> 步骤完成 = new List<完成方式>();
    readonly List<Button> 步骤按钮 = new List<Button>();
    readonly List<UnityAction> 步骤动作 = new List<UnityAction>();
    float 本步进入时刻;
    int 上次推进帧 = -1;
    Graphic 当前框图形;
    bool 当前框原射线;

    Button 珊瑚界面按钮;

    int 当前下标 = -1;
    bool 已结束;
    bool 已订阅放置;
    bool 已订阅读档;

    // 初始化用 Update 状态机（不再依赖协程：协程一旦被静默停掉就完全查不到原因）
    enum 初始化阶段 { 找根, 等读档, 完成 }
    初始化阶段 阶段 = 初始化阶段.找根;
    float 阶段计时;
    bool 首次读档完成;
    float 读档完成时刻 = -1f;
    bool 等待读档中;
    bool 有保存系统;
    bool 跳过读档等待;

    UnityAction 珊瑚界面动作;

    void Awake()
    {
        if (实例 != null && 实例 != this) { Destroy(this); return; }
        实例 = this;
        跳过读档等待 = 待立即开始;
        待立即开始 = false;
        Debug.Log($"[初始教程] 驱动 Awake，进入初始化状态机（跳过读档={跳过读档等待}）");
    }

    /// <summary>
    /// 清除数据后调用：删完成标记并让教程重新判定、从第 1 步开始显示（等同新玩家）。
    /// 只由 ClearSaveSystem 显式调用，不接入任何自动流程，游戏中途卖光珊瑚不会触发。
    /// </summary>
    public static void 重新开始教程()
    {
        PlayerPrefs.DeleteKey(完成键);
        PlayerPrefs.Save();
        删除云端标记();

        if (实例 != null)
        {
            实例.重置状态(true);
            Debug.Log("[初始教程] 清除数据后：已在当前会话重新开始教程");
            return;
        }

        待立即开始 = true;
        自动创建();
        Debug.Log("[初始教程] 清除数据后：驱动不存在，已重新创建并立即判定");
    }

    /// <summary>清档相当于新玩家：本地/云端完成标记都不应保留（云端仅统计用途，失败只警告）。</summary>
    static void 删除云端标记()
    {
#if !DISABLESTEAMWORKS
        try
        {
            if (!SteamManager.Initialized) return;
            if (SteamRemoteStorage.FileExists(云端标记文件))
            {
                bool ok = SteamRemoteStorage.FileDelete(云端标记文件);
                Debug.Log($"[初始教程] 云端完成标记删除：{云端标记文件} → {ok}");
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[初始教程] 删除云端完成标记异常：" + e.Message);
        }
#endif
    }

    /// <summary>把状态机拉回“未判定”的起始点，让 Update 重新找根/收集步骤/判定。</summary>
    void 重置状态(bool 跳过读档)
    {
        退订();
        结束等读档();

        已结束 = false;
        已判定 = false;
        当前下标 = -1;
        阶段 = 初始化阶段.找根;
        阶段计时 = 0f;
        首次读档完成 = false;
        读档完成时刻 = -1f;
        等待读档中 = false;
        有保存系统 = false;
        跳过读档等待 = 跳过读档;
        根 = null;
        步骤对象.Clear();
        步骤号.Clear();
        步骤完成.Clear();
        步骤按钮.Clear();
        步骤动作.Clear();
        还原框射线();

        Debug.Log("[初始教程] 状态已重置，将重新判定并显示初始教程");
    }

    void OnDisable()
    {
        // 正常显示阶段不会走到这里；只有被外部停用（或退出播放）才会触发
        if (阶段 != 初始化阶段.完成)
            Debug.LogWarning("[初始教程] 驱动在初始化未完成时被 OnDisable（后续不会再执行）");
    }

    void OnDestroy()
    {
        Debug.Log("[初始教程] 驱动 OnDestroy");
        退订();
        结束等读档();
        if (实例 == this) 实例 = null;
    }

    void Update()
    {
        float dt = Time.unscaledDeltaTime;

        if (阶段 == 初始化阶段.找根)
        {
            阶段计时 += dt;
            根 = 找根();
            if (根 != null)
            {
                Debug.Log("[初始教程] 已找到「初始教程」节点，开始收集步骤");
                收集步骤();

                // 只关步骤节点，不动「初始教程」根：
                // 根上的占位图已由收集步骤隐藏，避免“先把根整套关掉再打开”牵连到别的东西。
                for (int i = 0; i < 步骤对象.Count; i++)
                    if (步骤对象[i] != null && 步骤对象[i].activeSelf) 步骤对象[i].SetActive(false);

                if (步骤对象.Count == 0)
                {
                    Debug.Log("[初始教程] 没有可用的步骤节点（支持「步骤N」或「第X步」），跳过");
                    已结束 = true;
                    已判定 = true;
                    阶段 = 初始化阶段.完成;
                    return;
                }

                开始等读档();
                阶段 = 初始化阶段.等读档;
                阶段计时 = 0f;
            }
            else if (阶段计时 >= 10f)
            {
                Debug.Log("[初始教程] 未找到「初始教程」节点，本次不显示");
                已结束 = true;
                已判定 = true;
                阶段 = 初始化阶段.完成;
            }
            return;
        }

        if (阶段 == 初始化阶段.等读档)
        {
            阶段计时 += dt;
            bool 可以判定;
            if (跳过读档等待) 可以判定 = 阶段计时 >= 0.2f; // 清档后：本会话已经完成过读档，无需再等
            else if (!有保存系统) 可以判定 = 阶段计时 >= 1f;
            else if (首次读档完成) 可以判定 = Time.realtimeSinceStartup - 读档完成时刻 >= 1f;
            else 可以判定 = 阶段计时 >= 11f;
            if (!可以判定) return;

            if (跳过读档等待)
                Debug.Log("[初始教程] 清除数据后重新开始：跳过读档等待，直接判定");
            else if (!有保存系统)
                Debug.Log("[初始教程] 场景没有 SaveSystem，窗口稳定后开始判定");
            else if (!首次读档完成)
                Debug.LogWarning("[初始教程] 等待首次读档超时（11 秒），按当前场景判定");
            else
                Debug.Log("[初始教程] 首次读档完成且窗口已稳定，开始判定");

            结束等读档();

            bool 有历史标记 = 已完成();
            int 存档珊瑚数 = SaveSystem.已恢复珊瑚数量;
            bool 场景有珊瑚 = 场上有珊瑚();
            bool 有珊瑚 = 存档珊瑚数 > 0 || 场景有珊瑚;
            Debug.Log($"[初始教程] 判定：历史完成标记={有历史标记}（仅统计/日志，不拦截），" +
                      $"存档珊瑚={存档珊瑚数}，场景珊瑚={场景有珊瑚} → 有珊瑚={有珊瑚}");
            已判定 = true;

            if (有珊瑚)
            {
                if (根 != null) 根.gameObject.SetActive(false);
                Debug.Log("[初始教程] 场上已有珊瑚（读档恢复或场景自带），本次不显示初始教程");
                已结束 = true;
                阶段 = 初始化阶段.完成;
                return;
            }

            订阅();
            当前下标 = 0;
            显示当前步();
            阶段 = 初始化阶段.完成;
            Debug.Log($"[初始教程] 开始：第 {步骤号[0]} 步（共 {步骤对象.Count} 个可用步骤）");
        }
        else if (阶段 == 初始化阶段.完成)
        {
            检测任意处点击();
        }
    }

    // ==================== 读档等待 ====================

    void 开始等读档()
    {
        if (等待读档中) return;
        有保存系统 = SaveSystem.Instance != null || FindObjectOfType<SaveSystem>() != null;
        if (跳过读档等待)
        {
            Debug.Log("[初始教程] 清除数据后重新开始：不订阅读档事件，0.2 秒后直接判定");
            return;
        }
        if (!有保存系统)
        {
            Debug.Log("[初始教程] 场景里没有 SaveSystem，只等窗口稳定");
            读档完成时刻 = Time.realtimeSinceStartup;
            return;
        }
        首次读档完成 = false;
        读档完成时刻 = -1f;
        SaveSystem.OnLoadComplete += 读档完成回调;
        等待读档中 = true;
        Debug.Log("[初始教程] 等待首次自动读档完成…");
    }

    void 结束等读档()
    {
        if (!等待读档中) return;
        SaveSystem.OnLoadComplete -= 读档完成回调;
        等待读档中 = false;
    }

    void 读档完成回调(int _)
    {
        首次读档完成 = true;
        读档完成时刻 = Time.realtimeSinceStartup;
    }

    // ==================== 珊瑚判定 ====================

    /// <summary>
    /// 场景里是否存在「真实放置的珊瑚」（含当前被失活的）。
    /// 依据：ObjectSpawner 组件 + 自身/子物体带 coral 标签。
    /// 过滤掉：
    ///   - 拖拽预览：珊瑚放置.cs 的 DisableSpawnComponents 会把预览体的 ObjectSpawner 置 enabled=false；
    ///   - 已卖出待销毁：SellFishItem.Sell 直接 Destroy，物体在当帧结束后就不存在；
    ///   - 预制体资产：scene 无效的（Resources.FindObjectsOfTypeAll 也会返回工程里的预制体）。
    /// ⚠️ 故意不检查 activeInHierarchy：缩小窗/挂坠形态会把世界根整层 SetActive(false)，
    ///    读档恢复的珊瑚在启动时就被收起，按激活状态判会得到“没有珊瑚”，于是每局都弹教程。
    /// 只查组件，不靠对象名，也不会把掉落物/UI 页面（它们没有 ObjectSpawner）算进来。
    /// </summary>
    static bool 场上有珊瑚()
    {
        // 1) 正常路径：ObjectSpawner.Awake 登记的静态表
        foreach (ObjectSpawner sp in ObjectSpawner.AllSpawners)
            if (是珊瑚挂载物(sp)) return true;

        // 2) 兜底：把未激活的珊瑚也算进来（世界根被缩小窗/挂坠收起时，静态表里的物体 activeInHierarchy=false）
        foreach (ObjectSpawner sp in Resources.FindObjectsOfTypeAll<ObjectSpawner>())
            if (是珊瑚挂载物(sp)) return true;

        return false;
    }

    /// <summary>排除拖拽预览体（enabled=false）和预制体资产（scene 无效），再按 coral 标签判定。</summary>
    static bool 是珊瑚挂载物(ObjectSpawner sp)
    {
        if (sp == null) return false;
        if (!sp.enabled) return false;
        GameObject go = sp.gameObject;
        if (go == null) return false;
        if (!go.scene.IsValid()) return false;
        return 有珊瑚标签(go);
    }

    /// <summary>递归查自身及子物体是否带 coral 标签（不少珊瑚预制体根节点是 Untagged，标签在子物体上）。</summary>
    static bool 有珊瑚标签(GameObject go)
    {
        if (go == null) return false;
        if (go.CompareTag(珊瑚标签)) return true;
        Transform t = go.transform;
        for (int i = 0; i < t.childCount; i++)
            if (有珊瑚标签(t.GetChild(i).gameObject)) return true;
        return false;
    }

    /// <summary>
    /// 教程进行中玩家手动读档（Ctrl+L / F9）时，如果读档后场上有珊瑚，就整套隐藏。
    /// 首次自动读档的 OnLoadComplete 在教程开始前已经消费掉，不会走到这里。
    /// </summary>
    void 读档后检查(int _)
    {
        if (已结束) return;
        if (!场上有珊瑚()) return;
        Debug.Log("[初始教程] 教程进行中读档，且读档后场上有珊瑚 → 隐藏整套");
        结束(false, "读档后场上有珊瑚");
    }

    // ==================== 查找 ====================

    static Transform 找根()
    {
        Transform[] all = Resources.FindObjectsOfTypeAll<Transform>();
        for (int i = 0; i < all.Length; i++)
        {
            Transform t = all[i];
            if (t == null || t.name != 根名) continue;
            if (!t.gameObject.scene.IsValid()) continue; // 排除预制体资产
            return t;
        }
        return null;
    }

    void 收集步骤()
    {
        步骤对象.Clear();
        步骤号.Clear();
        步骤完成.Clear();
        步骤按钮.Clear();
        步骤动作.Clear();

        // 按名字收集序号：步骤1~步骤9 / 第一步~第九步，两种写法可以混用
        var 候选 = new Dictionary<int, GameObject>();
        foreach (Transform t in 全部子孙(根))
        {
            if (t == null || t == 根) continue;
            int idx = 解析步骤序号(t.name);
            if (idx <= 0) continue;

            if (候选.ContainsKey(idx))
            {
                Debug.LogWarning($"[初始教程] 第 {idx} 步有重复节点：保留「{候选[idx].name}」，忽略「{t.name}」");
                continue;
            }
            候选[idx] = t.gameObject;
        }

        if (候选.Count == 0) return;

        // 缺步检查按实际最大步号走，不再写死 4 步
        int 最大步 = 0;
        foreach (int n in 候选.Keys)
            if (n > 最大步) 最大步 = n;

        var 缺 = new List<string>();
        for (int n = 1; n <= 最大步; n++)
            if (!候选.ContainsKey(n)) 缺.Add($"第{n}步");
        if (缺.Count > 0)
            Debug.Log($"[初始教程] 缺少节点：{string.Join("、", 缺)}（支持「步骤N」或「第X步」两种命名）");

        珊瑚界面按钮 = 找场景按钮("珊瑚界面");

        var 序号 = new List<int>(候选.Keys);
        序号.Sort(); // 按序号推进，不按名字字典序

        // 没有任何按钮的步骤，按出现顺序决定完成方式：
        // 第 1 个 = 点场景「珊瑚界面」按钮，第 2 个 = 放珊瑚成功，其余 = 点任意处
        int 无按钮序 = 0;
        var 已识别 = new List<string>();

        foreach (int n in 序号)
        {
            GameObject 节点 = 候选[n];

            // ① 愿望单按钮：名字仍是「添加愿望单」，场景里也可能叫「steam网址」
            Button 愿望单按钮 = 找子孙按钮(节点.transform, "添加愿望单")
                              ?? 找子孙按钮(节点.transform, "steam网址")
                              ?? 找子孙按钮(节点.transform, "Steam网址");

            // ② 普通推进按钮：先按常见名字找，找不到就用该步骤节点里的第一个 Button
            Button 推进按钮 = 找子孙按钮(节点.transform, "我知道了")
                           ?? 找子孙按钮(节点.transform, "继续")
                           ?? 找子孙按钮(节点.transform, "下一步")
                           ?? 找子孙按钮(节点.transform, "确定")
                           ?? 找子孙按钮(节点.transform, "好的")
                           ?? 找子孙第一个按钮(节点.transform);

            完成方式 方式;
            if (愿望单按钮 != null)
            {
                方式 = 完成方式.愿望单;
                步骤按钮.Add(愿望单按钮);
            }
            else if (推进按钮 != null)
            {
                方式 = 完成方式.点按钮;
                步骤按钮.Add(推进按钮);
            }
            else
            {
                无按钮序++;
                if (无按钮序 == 1)
                {
                    方式 = 珊瑚界面按钮 != null ? 完成方式.珊瑚按钮 : 完成方式.点任意处;
                    if (珊瑚界面按钮 == null)
                        Debug.LogWarning($"[初始教程] 第 {n} 步（{节点.name}）需要「珊瑚界面」按钮，但场景里没找到，改为点任意处推进");
                }
                else if (无按钮序 == 2)
                {
                    方式 = 完成方式.放珊瑚;
                }
                else
                {
                    方式 = 完成方式.点任意处;
                }
                步骤按钮.Add(null);
            }

            步骤完成.Add(方式);
            步骤对象.Add(节点);
            步骤号.Add(n);
            已识别.Add($"第{n}步（{节点.name}）→{方式}");
        }

        if (步骤对象.Count > 0)
            Debug.Log($"[初始教程] 识别到 {步骤对象.Count} 个步骤：{string.Join("、", 已识别)}");

        // 教程层只负责显示，默认不吃射线：否则第1步的高亮图会盖住「珊瑚界面」按钮，点击直接丢失
        关闭教程层射线();

        // 顺手隐藏不属于任何步骤的旧占位图（默认名 Image），避免它一直挂在画面上
        int 隐藏 = 0;
        foreach (Transform t in 全部子孙(根))
        {
            if (t == 根) continue;
            if (t.name != "Image") continue;
            bool 在步骤内 = false;
            foreach (var s in 步骤对象)
                if (s != null && t.IsChildOf(s.transform)) { 在步骤内 = true; break; }
            if (在步骤内) continue;
            if (t.gameObject.activeSelf) { t.gameObject.SetActive(false); 隐藏++; }
        }
        if (隐藏 > 0) Debug.Log($"[初始教程] 已隐藏 {隐藏} 个不在步骤内的占位图（名字为 Image）");
    }

    /// <summary>
    /// 教程层默认全部关闭 raycastTarget，避免任何教程图片（尤其第 1 步的高亮圈）
    /// 挡住下层「珊瑚界面」按钮；再给“需要点击的步骤按钮”逐个恢复点击区域（数量按步骤走，不写死）。
    /// </summary>
    void 关闭教程层射线()
    {
        if (根 == null) return;

        Graphic[] 图形 = 根.GetComponentsInChildren<Graphic>(true);
        for (int i = 0; i < 图形.Length; i++)
            if (图形[i] != null) 图形[i].raycastTarget = false;

        int 恢复 = 0;
        for (int i = 0; i < 步骤按钮.Count; i++)
        {
            if (步骤按钮[i] == null) continue;
            打开按钮射线(步骤按钮[i]);
            恢复++;
            Graphic tg = 步骤按钮[i].targetGraphic;
            Debug.Log($"[初始教程] 射线恢复 第{步骤号[i]}步 按钮「{步骤按钮[i].name}」 图形={(tg == null ? "<无>" : tg.name)} 射线={步骤按钮[i].targetGraphic != null && tg.raycastTarget}");
        }

        Debug.Log($"[初始教程] 已关闭教程层 {图形.Length} 个 Graphic 的射线，仅保留 {恢复} 个步骤按钮可点");
    }

    static void 打开按钮射线(Button 按钮)
    {
        if (按钮 == null) return;
        if (按钮.targetGraphic != null)
        {
            按钮.targetGraphic.raycastTarget = true;
            return;
        }
        Graphic g = 按钮.GetComponent<Graphic>();
        if (g != null) g.raycastTarget = true;
    }

    /// <summary>
    /// 步骤节点名解析：`步骤1`~`步骤9` 或 `第一步`~`第九步`，其它返回 -1。
    /// </summary>
    static int 解析步骤序号(string 名字)
    {
        if (string.IsNullOrEmpty(名字)) return -1;

        // 场景里真实存在「第二步 」这种带尾随空格的节点，先去空白再解析
        名字 = 去空白(名字);
        if (名字.Length == 0) return -1;

        if (名字.StartsWith("步骤", StringComparison.Ordinal))
        {
            int n;
            if (int.TryParse(名字.Substring(2), out n) && n >= 1 && n <= 9) return n;
            return -1;
        }

        if (名字.Length == 3 && 名字[0] == '第' && 名字[2] == '步')
            return 中文数字(名字[1]);

        return -1;
    }

    /// <summary>去掉首尾半角/全角空格、制表、换行、零宽字符。</summary>
    static string 去空白(string 名字)
    {
        if (string.IsNullOrEmpty(名字)) return "";
        return 名字.Trim(' ', '\t', '\r', '\n', '\u3000', '\u200B', '\uFEFF');
    }

    /// <summary>是否为“像步骤的直属子节点或附属引导元素”，用于非当前步兜底关闭。</summary>
    static bool 像步骤或附属(string 名字)
    {
        string n = 去空白(名字);
        if (n.Length == 0) return false;
        if (n.StartsWith("第", StringComparison.Ordinal)) return true;
        if (n.StartsWith("步骤", StringComparison.Ordinal)) return true;
        if (n.IndexOf("引导线", StringComparison.Ordinal) >= 0) return true;
        if (n.IndexOf("圆圈", StringComparison.Ordinal) >= 0) return true;
        if (n.IndexOf("高亮", StringComparison.Ordinal) >= 0) return true;
        return false;
    }

    static int 中文数字(char c)
    {
        switch (c)
        {
            case '一': return 1;
            case '二': return 2;
            case '三': return 3;
            case '四': return 4;
            case '五': return 5;
            case '六': return 6;
            case '七': return 7;
            case '八': return 8;
            case '九': return 9;
            default: return -1;
        }
    }

    static GameObject 找子孙(Transform root, string 名字)
    {
        foreach (Transform t in 全部子孙(root))
            if (t != null && t.name == 名字) return t.gameObject;
        return null;
    }

    static Button 找子孙按钮(Transform root, string 名字)
    {
        foreach (Transform t in 全部子孙(root))
        {
            if (t == null || t.name != 名字) continue;
            Button b = t.GetComponent<Button>();
            if (b != null) return b;
            b = t.GetComponentInParent<Button>();
            if (b != null) return b;
        }
        return null;
    }

    /// <summary>该节点下的第一个可用 Button（不按名字，作为“推进按钮”的兜底识别）。</summary>
    static Button 找子孙第一个按钮(Transform root)
    {
        foreach (Transform t in 全部子孙(root))
        {
            if (t == null || t == root) continue;
            Button b = t.GetComponent<Button>();
            if (b != null && b.isActiveAndEnabled) return b;
        }
        return null;
    }

    static Button 找场景按钮(string 名字)
    {
        foreach (GameObject go in SceneManager.GetActiveScene().GetRootGameObjects())
        {
            Transform hit = null;
            foreach (Transform t in 全部子孙(go.transform))
            {
                if (t.name == 名字) { hit = t; break; }
            }
            if (hit == null) continue;
            Button b = hit.GetComponent<Button>();
            if (b == null) b = hit.GetComponentInParent<Button>();
            if (b != null) return b;
        }
        return null;
    }

    static IEnumerable<Transform> 全部子孙(Transform root)
    {
        var 栈 = new Stack<Transform>();
        栈.Push(root);
        while (栈.Count > 0)
        {
            Transform 当前 = 栈.Pop();
            yield return 当前;
            for (int i = 当前.childCount - 1; i >= 0; i--) 栈.Push(当前.GetChild(i));
        }
    }

    // ==================== 订阅 / 推进 ====================

    void 订阅()
    {
        bool 需要珊瑚按钮 = false;
        int 珊瑚步号 = 0;
        for (int i = 0; i < 步骤完成.Count; i++)
        {
            if (步骤完成[i] != 完成方式.珊瑚按钮) continue;
            需要珊瑚按钮 = true;
            珊瑚步号 = 步骤号[i];
            break;
        }

        if (需要珊瑚按钮 && 珊瑚界面按钮 != null)
        {
            int 捕获步 = 珊瑚步号;
            珊瑚界面动作 = () =>
            {
                Debug.Log($"[初始教程] 「珊瑚界面」按钮 onClick 触发（第{捕获步}步规则）");
                收到点击(捕获步, "珊瑚界面按钮");
            };
            珊瑚界面按钮.onClick.RemoveListener(珊瑚界面动作);
            珊瑚界面按钮.onClick.AddListener(珊瑚界面动作);
            Debug.Log($"[初始教程] 订阅 第{捕获步}步 → 场景按钮「{珊瑚界面按钮.name}」 路径={路径(珊瑚界面按钮.transform)}");
        }
        else if (需要珊瑚按钮)
        {
            Debug.LogWarning("[初始教程] 需要「珊瑚界面」按钮但场景里没找到，该步只能靠点教程框推进");
        }

        // 每个步骤自己的按钮：按“这一步的序号”判定，不看数组下标，也不写死步号
        for (int i = 0; i < 步骤按钮.Count; i++)
        {
            Button 按钮 = 步骤按钮[i];
            if (按钮 == null)
            {
                Debug.Log($"[初始教程] 第{步骤号[i]}步 无按钮 方式={步骤完成[i]}（靠场景事件/点击推进）");
                continue;
            }

            int 步号 = 步骤号[i];
            完成方式 方式 = 步骤完成[i];
            UnityAction 动作 = () => 收到点击(步号, $"按钮「{按钮.name}」");

            按钮.onClick.RemoveListener(动作);
            按钮.onClick.AddListener(动作);
            步骤动作.Add(动作);

            Graphic 目标 = 按钮.targetGraphic;
            Debug.Log($"[初始教程] 订阅 第{步号}步 方式={方式} 按钮「{按钮.name}」 路径={路径(按钮.transform)} " +
                      $"目标图形={(目标 == null ? "<无>" : 目标.name)} 射线={(目标 != null && 目标.raycastTarget)} " +
                      $"激活={按钮.isActiveAndEnabled}");
        }

        DragAndPlaceSystem.OnCoralPlaced += 珊瑚放置成功;
        已订阅放置 = true;

        // 教程进行中手动读档：读档后场上有珊瑚就隐藏（之后的自动读档不会再触发首次判定）
        if (!已订阅读档 && (SaveSystem.Instance != null || FindObjectOfType<SaveSystem>() != null))
        {
            SaveSystem.OnLoadComplete += 读档后检查;
            已订阅读档 = true;
        }
    }

    /// <summary>
    /// 统一的点击入口：所有按钮点击、教程框点击都走这里，保证日志里能看到「谁点的、第几步、结果」。
    /// </summary>
    void 收到点击(int 步号, string 来源)
    {
        if (已结束)
        {
            Debug.Log($"[初始教程] 点击忽略（教程已结束）：{来源}");
            return;
        }

        int 当前 = 当前步号();
        if (当前 != 步号)
        {
            Debug.Log($"[初始教程] 点击忽略：{来源} 属于第{步号}步，当前在第{当前}步");
            return;
        }

        Debug.Log($"[初始教程] ✔ 点击命中：第{步号}步 来源={来源} 方式={当前完成方式()}");
        if (当前完成方式() == 完成方式.珊瑚按钮) 确保珊瑚界面面板打开();
        if (当前完成方式() == 完成方式.愿望单) { 点愿望单(); return; }
        完成当前步();
    }

    /// <summary>当前步的框（花环/气泡底图）被点到：兜底推进，不依赖按钮是否被点到。</summary>
    void 框被点击()
    {
        if (已结束) { Debug.Log("[初始教程] 框点击忽略：教程已结束"); return; }
        if (Time.frameCount == 上次推进帧) return; // 同一次点击已由按钮处理，避免一步跳两格
        Debug.Log($"[初始教程] ▶ 框点击：第{当前步号()}步 方式={当前完成方式()} → 推进");
        收到点击(当前步号(), "点教程框");
    }

    /// <summary>
    /// 给“需要点击”的当前步开一个框点击兜底：只把该步框图形的 raycastTarget 打开并挂点击转发，
    /// 不改锚点/尺寸/边距/字号/字体/对齐。「点任意处」和「放珊瑚」步不占用点击，避免挡场景。
    /// </summary>
    void 准备当前步点击区()
    {
        还原框射线();

        if (已结束 || 当前下标 < 0 || 当前下标 >= 步骤对象.Count) return;
        GameObject 节点 = 步骤对象[当前下标];
        if (节点 == null) return;

        完成方式? 方式 = 当前完成方式();
        if (方式 == null || 方式 == 完成方式.点任意处 || 方式 == 完成方式.放珊瑚) return;

        Image 框 = 节点.GetComponentInChildren<Image>(true);
        if (框 == null)
        {
            Debug.LogWarning($"[初始教程] 第{当前步号()}步（{节点.name}）找不到框图形，只靠按钮推进");
            return;
        }

        当前框图形 = 框;
        当前框原射线 = 框.raycastTarget;
        框.raycastTarget = true;

        // 用内置 EventTrigger 转发点击（不新增自定义 MonoBehaviour，避免 Unity 对嵌套脚本的限制）
        EventTrigger 触发 = 框.GetComponent<EventTrigger>();
        if (触发 == null)
        {
            触发 = 框.gameObject.AddComponent<EventTrigger>();
            EventTrigger.Entry 项 = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
            项.callback.AddListener(_ => 框被点击());
            触发.triggers.Add(项);
        }

        Debug.Log($"[初始教程] 第{当前步号()}步 已开启框点击兜底：{路径(框.transform)} 原射线={当前框原射线} → True");
    }

    void 还原框射线()
    {
        if (当前框图形 == null) return;
        当前框图形.raycastTarget = 当前框原射线;
        当前框图形 = null;
    }

    static string 路径(Transform 末)
    {
        if (末 == null) return "<null>";
        string p = 末.name;
        Transform cur = 末.parent;
        int n = 0;
        while (cur != null && n < 12) { p = cur.name + "/" + p; cur = cur.parent; n++; }
        return p;
    }

    void 退订()
    {
        if (珊瑚界面按钮 != null && 珊瑚界面动作 != null) 珊瑚界面按钮.onClick.RemoveListener(珊瑚界面动作);
        for (int i = 0; i < 步骤按钮.Count && i < 步骤动作.Count; i++)
        {
            if (步骤按钮[i] == null || 步骤动作[i] == null) continue;
            步骤按钮[i].onClick.RemoveListener(步骤动作[i]);
        }
        if (已订阅放置)
        {
            DragAndPlaceSystem.OnCoralPlaced -= 珊瑚放置成功;
            已订阅放置 = false;
        }
        if (已订阅读档)
        {
            SaveSystem.OnLoadComplete -= 读档后检查;
            已订阅读档 = false;
        }
    }

    int 当前步号()
    {
        if (已结束 || 当前下标 < 0 || 当前下标 >= 步骤号.Count) return -1;
        return 步骤号[当前下标];
    }

    /// <summary>当前步的完成方式；未开始/已结束时为 null。</summary>
    完成方式? 当前完成方式()
    {
        if (已结束 || 当前下标 < 0 || 当前下标 >= 步骤完成.Count) return null;
        return 步骤完成[当前下标];
    }

    /// <summary>
    /// 没有按钮、也没有专用事件的步骤（例如新加的纯图文步骤）：点屏幕任意处推进。
    /// 只读一次 Input，不新增 UI 对象、不改 raycast，所以不会吃掉下层点击；
    /// 进入本步后 0.3 秒内不响应，避免“上一步刚完成的那一下”把这一步一起点掉。
    /// </summary>
    void 检测任意处点击()
    {
        if (已结束) return;
        if (当前完成方式() != 完成方式.点任意处) return;
        if (Time.unscaledTime - 本步进入时刻 < 0.3f) return;
        if (!Input.GetMouseButtonDown(0)) return;
        Debug.Log("[初始教程] 点任意处 → 进入下一步");
        完成当前步();
    }

    void 珊瑚放置成功(GameObject _)
    {
        if (已结束) { Debug.Log("[初始教程] 放珊瑚事件：教程已结束，忽略"); return; }
        if (当前完成方式() != 完成方式.放珊瑚)
        {
            Debug.Log($"[初始教程] 放珊瑚事件：当前第{当前步号()}步 方式={当前完成方式()}，不需要放珊瑚 → 忽略");
            return;
        }
        Debug.Log($"[初始教程] ✔ 放珊瑚成功：第{当前步号()}步完成条件达成");
        完成当前步();
    }

    void 完成当前步()
    {
        if (已结束 || 当前下标 < 0 || 当前下标 >= 步骤对象.Count) return;

        上次推进帧 = Time.frameCount;
        int 完成步 = 步骤号[当前下标];
        步骤对象[当前下标].SetActive(false);
        当前下标++;

        if (当前下标 >= 步骤对象.Count)
        {
            Debug.Log($"[初始教程] 推进：第 {完成步} 步完成，已是最后一步 → 结束");
            结束(true, "所有步骤完成");
            return;
        }

        显示当前步();
        Debug.Log($"[初始教程] 推进：第 {完成步} 步完成 → 进入第 {步骤号[当前下标]} 步");
    }

    void 显示当前步()
    {
        for (int i = 0; i < 步骤对象.Count; i++)
            if (步骤对象[i] != null) 步骤对象[i].SetActive(i == 当前下标);

        // 兜底：根节点下的其他“步骤/附属元素”直属子节点（例如名字没解析成功的「第二步 」，
        // 以及直接挂在根上的引导线/圆圈/高亮），非当前步一律关闭。
        if (根 != null)
        {
            for (int i = 0; i < 根.childCount; i++)
            {
                Transform c = 根.GetChild(i);
                if (c == null) continue;
                GameObject go = c.gameObject;
                bool 是当前步 = 当前下标 >= 0 && 当前下标 < 步骤对象.Count && go == 步骤对象[当前下标];
                if (是当前步) { if (!go.activeSelf) go.SetActive(true); continue; }
                if (go.activeSelf && 像步骤或附属(c.name)) go.SetActive(false);
            }
        }

        // 记录进入时刻：点任意处推进的步骤用这个做 0.3 秒防抖
        本步进入时刻 = Time.unscaledTime;
        根.gameObject.SetActive(true);

        // 给当前步开“框点击兜底”（只动 raycastTarget / 加一个转发组件，不改任何排版）
        准备当前步点击区();

        if (当前下标 >= 0 && 当前下标 < 步骤对象.Count)
            Debug.Log($"[初始教程] 显示 第{步骤号[当前下标]}步（{步骤对象[当前下标].name}）方式={当前完成方式()}");
    }

    /// <summary>
    /// 第1步兜底：直接打开现有面板对象「珊瑚界面/珊瑚UI」。
    /// 构建版里 LocalTimeManager 的点击验证用的是原始 Input.mousePosition，
    /// 当 Screen(1184x1161) 与客户区(1200x1200) 不一致时，它会把“点到了”算成“点在外面”然后静默 return，
    /// 所以这里不依赖它的 toggle，只在面板未激活时补一次 SetActive(true)。
    /// 若 LocalTimeManager 已经正常打开（编辑器 / 移动过窗口后），这里检测到 activeSelf 就不会重复打开，不会和它抢状态。
    /// </summary>
    void 确保珊瑚界面面板打开()
    {
        if (珊瑚界面按钮 == null) return;

        GameObject 面板 = 找子孙(珊瑚界面按钮.transform, "珊瑚UI");
        if (面板 == null)
        {
            Debug.LogWarning("[初始教程] 第1步兜底：找不到 珊瑚界面/珊瑚UI");
            return;
        }

        if (面板.activeSelf)
        {
            Debug.Log("[初始教程] 第1步：珊瑚UI 已是打开状态，不再重复打开");
            return;
        }

        面板.SetActive(true);
        Debug.Log($"[初始教程] 第1步：已兜底打开珊瑚UI（active={面板.activeSelf}）");
    }

    void 点愿望单()
    {
        if (已结束 || 当前完成方式() != 完成方式.愿望单)
        {
            Debug.Log($"[初始教程] 愿望单点击忽略：已结束={已结束} 当前方式={当前完成方式()}");
            return;
        }

        上次推进帧 = Time.frameCount;
        Debug.Log($"[初始教程] ✔ 愿望单点击：第{当前步号()}步（最后一步={当前下标 == 步骤对象.Count - 1}）→ 收起教程并跳转商店");

        // 先收起整套再跳转；只有它是最后一步时才写完成标记
        结束(当前下标 == 步骤对象.Count - 1, "点击添加愿望单");

        // 有 Steam 客户端（SteamAPI 初始化成功）直接拉起商店页；否则用 https 网页兜底
        bool 有Steam = SteamManager.Initialized;
        string url = 有Steam ? $"steam://store/{商店AppId}" : 商店网页;
        Debug.Log($"[初始教程] 打开商店：{url}（AppID={商店AppId}，Steam初始化={有Steam}）");

        try { Application.OpenURL(url); }
        catch (Exception e) { Debug.LogWarning("[初始教程] 打开商店失败：" + e.Message); }
    }

    void 结束(bool 写完成标记, string 原因)
    {
        if (已结束) return;
        已结束 = true;
        还原框射线();
        if (根 != null) 根.gameObject.SetActive(false);
        退订();

        if (写完成标记)
        {
            PlayerPrefs.SetInt(完成键, 1);
            PlayerPrefs.Save();
            写云端标记();
        }
        string 根状态 = 根 == null ? "null" : (根.gameObject.activeInHierarchy ? "仍激活(异常)" : "已隐藏");
        Debug.Log($"[初始教程] 结束（{原因}），完成标记 {完成键}={(写完成标记 ? 1 : 0)}，根节点={根状态}（教程层射线已在启动时全关）");
    }

    // ==================== 跨重装标记 ====================

    /// <summary>
    /// 判定顺序：本地 PlayerPrefs → Steam 云端标记文件。
    /// 任一命中即视为已完成；云端命中时顺手补写本地标记。
    /// </summary>
    static bool 已完成()
    {
        if (PlayerPrefs.GetInt(完成键, 0) == 1) return true;

        if (云端已完成())
        {
            PlayerPrefs.SetInt(完成键, 1);
            PlayerPrefs.Save();
            return true;
        }
        return false;
    }

    /// <summary>
    /// Steam 未初始化 / 云同步关闭 / 调用异常时一律返回 false，不阻塞启动。
    /// </summary>
    static bool 云端已完成()
    {
#if !DISABLESTEAMWORKS
        try
        {
            if (!SteamManager.Initialized) return false;
            if (SteamRemoteStorage.FileExists(云端标记文件))
            {
                Debug.Log($"[初始教程] 云端标记存在：{云端标记文件}（Steam 账号维度，重装后仍然有效）");
                return true;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[初始教程] 读取云端标记异常，按未完成处理：" + e.Message);
        }
#endif
        return false;
    }

    /// <summary>
    /// 教程结束时写云端标记（小文件，走 Steam Cloud）。
    /// 失败（未初始化 / 云未开启 / 配额不足）只 warning，本地 PlayerPrefs 仍有效。
    /// </summary>
    static void 写云端标记()
    {
#if !DISABLESTEAMWORKS
        try
        {
            if (!SteamManager.Initialized)
            {
                Debug.Log("[初始教程] Steam 未初始化，跳过云端标记（仅本地标记）");
                return;
            }

            byte[] data = System.Text.Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("u"));
            if (SteamRemoteStorage.FileWrite(云端标记文件, data, data.Length))
                Debug.Log($"[初始教程] 云端标记已写入：{云端标记文件}");
            else
                Debug.LogWarning("[初始教程] 云端标记写入失败（云同步未开启/配额不足），本地标记仍有效");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[初始教程] 写云端标记异常，已退回本地标记：" + e.Message);
        }
#endif
    }
}
