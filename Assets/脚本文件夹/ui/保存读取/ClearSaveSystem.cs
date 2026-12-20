using UnityEngine;
using UnityEngine.UI;
using System.IO;
using System.Collections.Generic;
using System.Reflection;

/// <summary>
/// 清除玩法进度（保留窗口等显示状态）
///
/// 清掉：库存、图鉴、玩家放置的珊瑚、累计统计、场景掉落物。
/// 保留：窗口位置/缩放（save.json 的 windowState）、置顶、时钟微调、
///       语言、音量等 PlayerPrefs 中的显示与偏好设置。
///
/// 使用方式：
///   1. 把你场景里已有的按钮拖到 Inspector 的 "targetButton" 字段
///   2. 或者在 Button 的 OnClick() 里手动加 ClearSaveSystem → ClearAll() 引用
///   3. 快捷键 Delete / Ctrl+Delete 也可以触发
///   4. 顶部菜单 Tools → 清除玩法进度
/// </summary>
public class ClearSaveSystem : MonoBehaviour
{
    [Header("绑定你的按钮")]
    [Tooltip("把你场景里想用来清除存档的 Button 拖进来（可选，拖了会自动绑 OnClick）")]
    public Button targetButton;

    [Header("快捷键")]
    public bool enableKeyboardShortcut = true;
    public KeyCode shortcutKey = KeyCode.Delete;
    public bool alsoNeedCtrl = true;

    void Awake()
    {
        // 自动绑定 targetButton.OnClick → ClearAll()
        if (targetButton != null)
        {
            targetButton.onClick.AddListener(ClearAll);
            Debug.Log("[清除存档] ✅ 已自动绑定 targetButton.onClick → ClearAll()");
        }
        else
        {
            Debug.Log("[清除存档] ⚠️ targetButton 为空 —— 请在 Inspector 把你的按钮拖进来，或手动在 Button.OnClick 里绑 ClearAll()");
        }
    }

    void Update()
    {
        if (!enableKeyboardShortcut) return;

        bool ctrlOK = !alsoNeedCtrl ||
                      Input.GetKey(KeyCode.LeftControl) ||
                      Input.GetKey(KeyCode.RightControl);

        if (ctrlOK && Input.GetKeyDown(shortcutKey))
        {
            Debug.Log($"[清除存档] 快捷键 {shortcutKey}{(alsoNeedCtrl ? "+Ctrl" : "")} 触发");
            ClearAll();
        }
    }

    [ContextMenu("清除所有存档")]
    public void ClearAll()
    {
        Debug.Log("============================================");
        Debug.Log("======== [清除存档] 开始执行 ============");
        Debug.Log("============================================");

        SaveSystem saveSys = SaveSystem.Instance;
        float oldAutoSave = 0f;
        bool oldSaveOnQuit = false;

        // -------- 0. 前置诊断 --------
        string pdp = Application.persistentDataPath;
        string savePath = Path.Combine(pdp, "save.json");
        Debug.Log($"[清除存档] ① persistentDataPath = \"{pdp}\"");
        Debug.Log($"[清除存档] ② savePath = \"{savePath}\"");
        Debug.Log($"[清除存档] ③ File.Exists(savePath) = {File.Exists(savePath)}");
        Debug.Log($"[清除存档] ④ SaveSystem.Instance = {(saveSys != null ? "存在" : "NULL！")}");

        // -------- Step 1: 暂停所有反写系统 --------
        if (saveSys != null)
        {
            oldAutoSave = saveSys.autoSaveInterval;
            oldSaveOnQuit = saveSys.saveOnQuit;
            saveSys.autoSaveInterval = 0f;
            saveSys.saveOnQuit = false;
            Debug.Log($"[清除存档] 已暂停 SaveSystem（原 {oldAutoSave}s，OnQuit={oldSaveOnQuit}）");
        }

        var pausedSpawners = new List<ObjectSpawner>();
        foreach (var s in ObjectSpawner.AllSpawners)
        {
            if (s != null && s.enabled) { s.enabled = false; pausedSpawners.Add(s); }
        }
        Debug.Log($"[清除存档] 已暂停 {pausedSpawners.Count} 个 ObjectSpawner");

        // -------- Step 1.5: 先抓取窗口显示状态（清档只清玩法进度，窗口位置/缩放要保留）--------
        SaveSystem.WindowStateData keptWindow = CaptureKeptWindowState(savePath);
        if (keptWindow != null)
        {
            Debug.Log($"[清除存档] 将保留窗口状态: pos=({keptWindow.posX:F0},{keptWindow.posY:F0}) scale={keptWindow.windowScale:F2}");
        }

        // -------- Step 2: 删 Steam 云端 --------
        bool cloudDeleted = SteamCloudStorage.DeleteCloudSave();
        Debug.Log($"[清除存档] 云端删除: {(cloudDeleted ? "✅" : "❌（空存档会兜底）")}");

        // -------- Step 3: 清 DropItem --------
        DropItem.ClearAllCounts();
        ClearDropItemSeededTypes();
        Debug.Log("[清除存档] 已清 DropItem 库存 + _seededTypes");

        // -------- Step 4: 只清图鉴标记，保留显示与偏好设置 --------
        // 不能 DeleteAll()：那会把 WindowTopMost、ClockNudgeOffsetX/Y、语言、音量一起清掉。
        // 图鉴有两份存储：save.json 的 seenFish（真正显示依据）+ PlayerPrefs 的 FishFound_* 旧标记，
        // 这里先把旧标记删干净，Step 5 再清内存里的 seenFish，Step 11 写空存档。
        FishJournalPage.ClearAllFound();
        Debug.Log("[清除存档] 已清 FishFound_* 图鉴标记（PlayerPrefs 其余键保留）");

        // -------- Step 5: 清 GameStats --------
        Debug.Log($"[清除存档] GameStats 清前: seen={GameStats.SeenFishCount} placed={GameStats.TotalCoralsPlaced} sold={GameStats.TotalCoralsSold}");
        GameStats.Reset();
        Debug.Log($"[清除存档] GameStats 清后: seen={GameStats.SeenFishCount} placed={GameStats.TotalCoralsPlaced} sold={GameStats.TotalCoralsSold}");

        // -------- Step 6: 不删除 save.json，Step 11 用空玩法数据重写（windowState 保留）--------
        Debug.Log($"[清除存档] 保留 save.json（存在={File.Exists(savePath)}），稍后用空玩法数据覆盖");

        // -------- Step 7: 销毁场景中所有 DropItem 实例 --------
        var drops = FindObjectsOfType<DropItem>();
        foreach (var d in drops) if (d != null) Destroy(d.gameObject);
        Debug.Log($"[清除存档] 已销毁 {drops.Length} 个 DropItem 实例");

        // -------- Step 7.5: 销毁场上所有鱼（含无 鱼运动、只有 fishAnimator 的鱼）--------
        ClearAllFish();

        // 图鉴 UI 的刷新放到 Step 10 之后（见 Step 8），保证鱼/珊瑚都清完后最后刷一次。

        // -------- Step 9: 重置珊瑚数量文本（多框需求时每个框的值都要清） --------
        var placers = FindObjectsOfType<DragAndPlaceSystem>();
        int resetCount = 0;
        foreach (var placer in placers)
        {
            if (placer == null) continue;
            bool any = false;

            if (placer.需求列表 != null && placer.需求列表.Count > 0)
            {
                for (int i = 0; i < placer.需求列表.Count; i++)
                {
                    var req = placer.需求列表[i];
                    if (req == null || req.coralCountText == null) continue;
                    req.coralCountText.text = "0";
                    any = true;
                }
            }
            else if (placer.coralCountText != null)
            {
                // 老配置（只有单个 coralCountText）保持原行为
                placer.coralCountText.text = "0";
                any = true;
            }

            if (any) resetCount++;
        }
        Debug.Log($"[清除存档] 已重置 {resetCount} 个珊瑚气泡的数量文本");

        // -------- Step 10: 🔥 清除场景中所有珊瑚（ObjectSpawner）--------
        // ⚠️ 这是之前漏掉的关键一步！
        // 存档文件清了，但场景里玩家放的珊瑚还活着，SaveSystem.Save() 会把它们重新写回 placedObjects！
        ClearPlayerPlacedCorals();

        // 珊瑚没了，详情面板/当前挂载物引用也要一起清，否则界面残留脏引用
        ObjectSpawner.CloseAllPanels();
        ObjectSpawner.ClearCurrentSpawner();
        Debug.Log("[清除存档] 已关闭珊瑚详情面板并清空 CurrentSpawner");

        // -------- Step 8: 刷新图鉴 UI（放在清完鱼/珊瑚之后，本次会话立刻全部变黑）--------
        // 图鉴显示依据是 GameStats.seenFish，Step 5 已清空；这里把 32 个图鉴格重新按空档刷黑。
        var allPages = FindObjectsOfType<FishJournalPage>(true);
        foreach (var page in allPages) page.Refresh();
        Debug.Log($"[清除存档] 已刷新 {allPages.Length} 个图鉴页面（seen={GameStats.SeenFishCount}）");

        // -------- Step 11: 写空玩法存档覆盖本地 + 云端（显式带回保留的窗口状态）--------
        if (saveSys != null)
        {
            saveSys.Save(keptWindow);
            Debug.Log("[清除存档] ✅ 已保存空存档（窗口状态已保留）");
        }
        else
        {
            try { SaveEmptyJson(savePath, keptWindow); Debug.Log("[清除存档] ✅ 手动写入空存档（窗口状态已保留）"); }
            catch (System.Exception e) { Debug.LogError($"[清除存档] ❌ 写空存档失败: {e.Message}"); }
        }

        // -------- Step 12: 恢复 --------
        foreach (var s in pausedSpawners) if (s != null) s.enabled = true;
        if (saveSys != null)
        {
            saveSys.autoSaveInterval = oldAutoSave;
            saveSys.saveOnQuit = oldSaveOnQuit;
        }

        // -------- Step 13: 重置初始教程（等同新玩家）--------
        // 清掉完成标记并让教程驱动重新判定；场上已无珊瑚，会从第 1 步重新显示。
        初始教程UI.重新开始教程();
        Debug.Log("[清除存档] 已重置初始教程（等同新玩家）");

        Debug.Log("============================================");
        Debug.Log("============ [清除存档] 全部完成 ============");
        Debug.Log("============================================");
    }

    // ==================== 辅助方法 ====================

    /// <summary>
    /// 🔥 删掉场景里所有珊瑚（ObjectSpawner），让界面回到“没有珊瑚”的初始状态。
    /// 当前场景没有策划预设珊瑚（日志固定 0 个），所以“全部删掉”不会误删场景内容；
    /// 即使以后加了预设，清档也应当回到全新玩家状态，因此这里不再跳过初始集合。
    ///   - 只删带 coral tag 的（递归检查子物体）
    ///   - 同时清掉 _playerPlacedSpawners 注册表
    ///   - 最后触发 RockCapacity 重算
    /// </summary>
    static void ClearPlayerPlacedCorals()
    {
        const string CoralTag = "coral";

        // 用反射拿 ClearPlacedSpawnersRegistry（清注册表）
        var clearRegistryMethod = typeof(SaveSystem).GetMethod("ClearPlacedSpawnersRegistry",
            BindingFlags.Public | BindingFlags.Static);

        // 递归检查 coral tag（和 SaveSystem.HasTagInHierarchy 一致）
        bool HasTag(GameObject go)
        {
            if (go == null) return false;
            if (go.CompareTag(CoralTag)) return true;
            for (int i = 0; i < go.transform.childCount; i++)
                if (HasTag(go.transform.GetChild(i).gameObject)) return true;
            return false;
        }

        // 收集要删的 ObjectSpawner
        var toDestroy = new List<ObjectSpawner>();
        foreach (var sp in ObjectSpawner.AllSpawners)
        {
            if (sp == null) continue;
            if (!HasTag(sp.gameObject)) continue; // 不是珊瑚的留着
            toDestroy.Add(sp);
        }

        // 6. 销毁
        foreach (var sp in toDestroy)
        {
            if (sp != null) UnityEngine.Object.Destroy(sp.gameObject);
        }

        // 7. 清注册表（防止 SaveSystem 下次 Save() 还扫到这些）
        clearRegistryMethod?.Invoke(null, null);

        // 8. 重算 RockCapacity（如果存在）
        try
        {
            var refreshAllMethod = System.Type.GetType("RockCapacity, Assembly-CSharp")
                ?.GetMethod("RefreshAll", BindingFlags.Public | BindingFlags.Static);
            if (refreshAllMethod != null)
            {
                refreshAllMethod.Invoke(null, new object[] { CoralTag, CoralTag });
            }
        }
        catch { /* 没有 RockCapacity 就算了 */ }

        Debug.Log($"[清除存档] 🪸 已清除 {toDestroy.Count} 个珊瑚 + 注册表");
    }

    /// <summary>
    /// 清掉场上所有鱼：
    ///   - 有 鱼运动 的鱼（对象池里隐藏的也一并清掉，保证池子干净）；
    ///   - 只有 fishAnimator、没有 鱼运动 的鱼（如白猫猫鱼），销毁它所在根节点；
    /// 用 HashSet 去重，避免父子对象被重复 Destroy。
    /// </summary>
    static void ClearAllFish()
    {
        var seen = new HashSet<GameObject>();
        int destroyed = 0;

        var fishes = FindObjectsOfType<鱼运动>(true);
        foreach (var f in fishes)
        {
            if (f == null) continue;
            GameObject go = f.gameObject;
            if (go != null && seen.Add(go)) { Destroy(go); destroyed++; }
        }

        var animators = FindObjectsOfType<fishAnimator>(true);
        foreach (var a in animators)
        {
            if (a == null) continue;
            if (a.GetComponentInParent<鱼运动>(true) != null) continue; // 已由上面处理
            GameObject go = a.transform.root.gameObject;
            if (go != null && seen.Add(go)) { Destroy(go); destroyed++; }
        }

        Debug.Log($"[清除存档] 🐟 已销毁 {destroyed} 条在场鱼（鱼运动 {fishes.Length} + fishAnimator {animators.Length}）");
    }

    static void ClearDropItemSeededTypes()
    {
        try
        {
            var field = typeof(DropItem).GetField("_seededTypes", BindingFlags.NonPublic | BindingFlags.Static);
            if (field == null) { Debug.LogWarning("[清除存档] 反射找不到 DropItem._seededTypes"); return; }
            var set = field.GetValue(null) as HashSet<string>;
            if (set != null) set.Clear();
        }
        catch (System.Exception e) { Debug.LogWarning($"[清除存档] 清 _seededTypes 反射异常: {e.Message}"); }
    }

    /// <summary>
    /// 读取要保留的窗口状态：优先用运行时 DesktopWindowController 的实时值（打包环境最准）；
    /// 编辑器里 GetWindowPosition() 固定返回 0,0，则回退到 save.json 里已有的 windowState。
    /// </summary>
    static SaveSystem.WindowStateData CaptureKeptWindowState(string savePath)
    {
        SaveSystem.WindowStateData disk = null;
        try
        {
            if (File.Exists(savePath))
            {
                var data = JsonUtility.FromJson<SaveSystem.SaveData>(File.ReadAllText(savePath));
                disk = data != null ? data.windowState : null;
            }
        }
        catch (System.Exception e) { Debug.LogWarning($"[清除存档] 读取旧 windowState 失败: {e.Message}"); }

        DesktopWindowController dwc = FindObjectOfType<DesktopWindowController>();
        if (dwc == null) return disk ?? new SaveSystem.WindowStateData();

        Vector2 pos = dwc.GetWindowPosition();
        var live = new SaveSystem.WindowStateData
        {
            posX = pos.x,
            posY = pos.y,
            windowScale = dwc.GetWindowScale()
        };

        // 编辑器里窗口位置恒为 0,0，用磁盘值兜底，避免清档把位置重置到左上角
        if (live.posX == 0f && live.posY == 0f && disk != null)
        {
            live.posX = disk.posX;
            live.posY = disk.posY;
        }
        if (live.windowScale <= 0.01f && disk != null)
            live.windowScale = disk.windowScale;

        return live;
    }

    static void SaveEmptyJson(string path, SaveSystem.WindowStateData windowState)
    {
        var empty = new SaveSystem.SaveData();
        if (windowState != null) empty.windowState = windowState;
        File.WriteAllText(path, JsonUtility.ToJson(empty, true));
        try { SteamCloudStorage.UploadFromLocal(path); } catch { }
    }
}
