using UnityEngine;
using UnityEngine.UI;
using System.Collections.Generic;

/// <summary>
/// 物体生成器
/// 在指定区域按概率生成多种物体，物体消失后自动按概率重新生成
/// 点击挂载物自身会弹出指定的UI面板，面板自动显示已生成物体的信息
/// </summary>
public class ObjectSpawner : MonoBehaviour
{
    // ===== 全局实例集合（供 RockCapacity 等遍历所有珊瑚生成器）=====
    static readonly HashSet<ObjectSpawner> s_all = new HashSet<ObjectSpawner>();
    public static System.Collections.Generic.IEnumerable<ObjectSpawner> AllSpawners => s_all;
    void Awake()
    {
        s_all.Add(this);
        CaptureBaseSpawnValues();
        // 初始化：牌堆留空，第一次抽牌时按“最终的”权重现建
        InvalidateShuffleBag();
    }
    void OnDestroy() { s_all.Remove(this); }

    /// <summary>
    /// 生成物体的条目配置（预制件+概率权重）
    /// </summary>
    [System.Serializable]
    public class SpawnEntry
    {
        [Tooltip("种类编号（可自定义，代码里用这个编号调用）")]
        public int kindId;

        [Tooltip("要生成的物体预制件")]
        public GameObject prefab;

        [Tooltip("生成概率权重（数值越大，生成概率越高）")]
        public float weight = 1f;
    }

    [Header("生成配置")]
    [Tooltip("物体生成的位置（不设置则使用挂载物体位置）")]
    public Transform spawnPoint;

    [Tooltip("生成区域的BoxCollider2D（场景中固定位置的物体），物体只会在这个框内生成。不设置时会自动查找 Tag=SpawnArea 的物体")]
    public BoxCollider2D spawnArea;

    [Tooltip("自动查找的活动框 Tag 名称（用于场景中固定的生成区域）")]
    public string spawnAreaTag = "SpawnArea";

    [Tooltip("不同物体的预制件和概率配置")]
    public List<SpawnEntry> spawnEntries = new List<SpawnEntry>();

    [Tooltip("要生成的物体数量")]
    public int spawnCount = 4;

    [Tooltip("读档恢复的珊瑚在首次补鱼时跳过「鱼首次出现」成就统计。由 SaveSystem 在 Start 前设置，运行时不要手改")]
    public bool suppressInitialAchievements = false;

    // ===== 珊瑚技能永久修正（增量）=====
    // 技能只记录“相对基础值的变化量”，基础值由预制体/热更数值表提供。
    // 这样热更在 Start 后再套一次基础值时，不会把技能加的鱼数量/权重覆盖掉。
    [Header("珊瑚技能的永久修正（运行时自动记录，不要手填）")]
    [HideInInspector] public int skillSpawnDelta;
    [HideInInspector] public List<int> skillWeightKindIds = new List<int>();
    [HideInInspector] public List<float> skillWeightDeltas = new List<float>();

    int baseSpawnCount;
    float[] baseWeights;

    void CaptureBaseSpawnValues()
    {
        baseSpawnCount = spawnCount;
        if (spawnEntries == null) { baseWeights = null; return; }
        baseWeights = new float[spawnEntries.Count];
        for (int i = 0; i < spawnEntries.Count; i++)
            baseWeights[i] = spawnEntries[i] != null ? spawnEntries[i].weight : 0f;
    }

    public void SetBaseSpawnCount(int value) { baseSpawnCount = value; }

    public void SetBaseWeight(SpawnEntry entry, float value)
    {
        if (spawnEntries == null || entry == null) return;
        if (baseWeights == null || baseWeights.Length != spawnEntries.Count)
            CaptureBaseSpawnValues();
        int idx = spawnEntries.IndexOf(entry);
        if (idx >= 0 && idx < baseWeights.Length) baseWeights[idx] = value;
    }

    public void AddSkillSpawnDelta(int delta) { skillSpawnDelta += delta; }

    public void AddSkillWeightDelta(int kindId, float delta)
    {
        // 技能增量变了 → 最终权重要变，旧牌堆立刻作废（真正重建在下次抽牌时按最终权重做）
        InvalidateShuffleBag();
        for (int i = 0; i < skillWeightKindIds.Count; i++)
        {
            if (skillWeightKindIds[i] != kindId) continue;
            skillWeightDeltas[i] += delta;
            return;
        }
        skillWeightKindIds.Add(kindId);
        skillWeightDeltas.Add(delta);
    }

    /// <summary>按 基础值 + 技能增量 重新计算最终值；可重复调用。</summary>
    public void ApplySkillModifiers()
    {
        spawnCount = Mathf.Max(0, baseSpawnCount + skillSpawnDelta);
        if (spawnEntries == null) return;
        if (baseWeights == null || baseWeights.Length != spawnEntries.Count)
            CaptureBaseSpawnValues();

        // 先还原所有条目的热更/预制体基础权重
        for (int i = 0; i < spawnEntries.Count; i++)
        {
            var e = spawnEntries[i];
            if (e != null) e.weight = Mathf.Max(0f, baseWeights[i]);
        }
        // 再把技能增量叠到对应鱼种（与 SkillExecutor 一样，只作用于该 kindId 的第一个条目）
        for (int i = 0; i < skillWeightKindIds.Count && i < skillWeightDeltas.Count; i++)
        {
            var entry = GetSpawnEntryById(skillWeightKindIds[i]);
            if (entry == null) continue;
            int idx = spawnEntries.IndexOf(entry);
            float baseWeight = (idx >= 0 && idx < baseWeights.Length) ? baseWeights[idx] : entry.weight;
            entry.weight = Mathf.Max(0f, baseWeight + skillWeightDeltas[i]);
        }

        if (skillSpawnDelta != 0 || skillWeightDeltas.Count > 0)
        {
            string weightText = "";
            for (int i = 0; i < spawnEntries.Count; i++)
            {
                var e = spawnEntries[i];
                if (e == null) continue;
                if (weightText.Length > 0) weightText += ", ";
                weightText += $"{e.kindId}号={e.weight:0.##}";
            }
            Debug.Log($"[技能修正] {gameObject.name}: 最终鱼数量={spawnCount}，权重 [{weightText}]（技能数量增量 {skillSpawnDelta}）");
        }

        // 最终权重变了 → 旧牌按旧比例，作废。用指纹比对而不是无脑失效，
        // 这样“原样重套权重”（查看鱼详情刷新概率、重复热更同一份数值表）不会把进行中的牌堆洗掉。
        if (ComputeWeightSignature() != bagSignature)
            InvalidateShuffleBag();
    }

    // ==================== 不放回牌堆（shuffle bag）====================
    // 按 spawnEntries[].weight 的比例摊成固定张数的牌堆，每抽一张少一张，抽空自动重洗；
    // 每株珊瑚实例各持一份（全部是实例字段），weight<=0 的槽位不进牌堆。

    const int BagMaxSize = 200;       // 牌堆总张数上限，避免权重数值很大时牌堆爆炸
    const int BagFallbackTicks = 100; // 权重不是整数比时的归一化刻度（总张数≈该值）

    readonly List<int> bagCards = new List<int>(); // 剩余牌：每张记 spawnEntries 的下标
    bool bagValid;
    int bagSignature;             // 建袋时的权重指纹，权重变了就作废
    int bagLastDrawnIndex = -1;   // 上一张抽到的条目下标（跨轮次避免连出 + 存档用）

    // 读档待恢复的牌堆：先暂存，等热更/技能把权重最终确定后由 EnsureBag 决定采纳还是重洗
    bool bagRestorePending;
    readonly List<int> bagRestoreCards = new List<int>();
    int bagRestoreLastIndex = -1;
    int bagRestoreSignature;

    /// <summary>权重变了 / 初始化时调用：旧牌堆作废，下次抽牌按当前权重重洗。</summary>
    public void InvalidateShuffleBag()
    {
        bagValid = false;
        bagCards.Clear();
        bagSignature = 0;
    }

    /// <summary>权重指纹：条目数 + 每条最终权重（按 IEEE754 位比较，避免浮点误差误判）。</summary>
    int ComputeWeightSignature()
    {
        unchecked
        {
            int hash = 17;
            if (spawnEntries == null) return hash;
            hash = hash * 31 + spawnEntries.Count;
            for (int i = 0; i < spawnEntries.Count; i++)
            {
                var e = spawnEntries[i];
                float w = (e == null || e.prefab == null) ? 0f : Mathf.Max(0f, e.weight);
                hash = hash * 31 + System.BitConverter.ToInt32(System.BitConverter.GetBytes(w), 0);
            }
            return hash;
        }
    }

    /// <summary>确保牌堆可用：优先采纳读档恢复的牌堆（指纹一致才采纳），否则按当前权重重建。</summary>
    void EnsureBag()
    {
        if (bagRestorePending)
        {
            bagRestorePending = false;
            if (CanAdoptRestoredBag())
            {
                bagCards.Clear();
                bagCards.AddRange(bagRestoreCards);
                bagLastDrawnIndex = bagRestoreLastIndex;
                bagSignature = bagRestoreSignature;
                bagValid = true;
                bagRestoreCards.Clear();
                return;
            }
            // 权重和存档时不一致（热更改了数值表等）→ 静默丢弃旧牌，按新权重重洗
            InvalidateShuffleBag();
            bagRestoreCards.Clear();
        }

        // 兜底：绕过 ApplySkillModifiers 直接改了权重（Inspector/脚本）也能发现
        if (bagValid && bagSignature != ComputeWeightSignature())
            InvalidateShuffleBag();
        if (!bagValid) RebuildBag();
    }

    bool CanAdoptRestoredBag()
    {
        if (spawnEntries == null) return false;
        if (bagRestoreSignature != ComputeWeightSignature()) return false;
        for (int i = 0; i < bagRestoreCards.Count; i++)
        {
            int idx = bagRestoreCards[i];
            if (idx < 0 || idx >= spawnEntries.Count) return false;
            var e = spawnEntries[idx];
            if (e == null || e.prefab == null || e.weight <= 0f) return false;
        }
        if (bagRestoreLastIndex < -1 || bagRestoreLastIndex >= spawnEntries.Count) return false;
        return true;
    }

    /// <summary>按当前权重比例摊牌 → 洗牌 → 避免新牌堆第一张等于上一轮最后一张。</summary>
    void RebuildBag()
    {
        bagCards.Clear();
        bagSignature = ComputeWeightSignature();
        bagValid = true;
        if (spawnEntries == null || spawnEntries.Count == 0) return;

        int n = spawnEntries.Count;
        int[] counts = new int[n];
        float minWeight = float.MaxValue;
        float totalWeight = 0f;
        for (int i = 0; i < n; i++)
        {
            var e = spawnEntries[i];
            if (e == null || e.prefab == null || e.weight <= 0f) continue;
            totalWeight += e.weight;
            if (e.weight < minWeight) minWeight = e.weight;
        }
        if (totalWeight <= 0f) return; // 没有可抽的槽位

        // 先按“最大公约数”思路：各权重 ÷ 最小权重 得到整数比例（40/30/20/10 → 4/3/2/1）
        bool integerRatios = true;
        for (int i = 0; i < n; i++)
        {
            var e = spawnEntries[i];
            if (e == null || e.prefab == null || e.weight <= 0f) { counts[i] = 0; continue; }
            float ratio = e.weight / minWeight;
            int k = Mathf.Max(1, Mathf.RoundToInt(ratio));
            if (Mathf.Abs(ratio - k) > 0.0001f * Mathf.Max(1f, ratio)) integerRatios = false;
            counts[i] = k;
        }
        // 比例不是整数时（技能加成/热更改成 45/30/20/10 这类）：统一归一化到固定刻度
        if (!integerRatios)
        {
            for (int i = 0; i < n; i++)
            {
                var e = spawnEntries[i];
                if (e == null || e.prefab == null || e.weight <= 0f) { counts[i] = 0; continue; }
                counts[i] = Mathf.Max(1, Mathf.RoundToInt(e.weight / totalWeight * BagFallbackTicks));
            }
        }
        CompressBagCounts(counts);

        for (int i = 0; i < n; i++)
            for (int c = 0; c < counts[i]; c++)
                bagCards.Add(i);

        // Fisher-Yates 洗牌
        for (int i = bagCards.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            int t = bagCards[i]; bagCards[i] = bagCards[j]; bagCards[j] = t;
        }
        AvoidRepeatAcrossShuffle();
    }

    /// <summary>按最大公约数压缩；超过上限时按比例缩小（每档至少 1 张）。</summary>
    static void CompressBagCounts(int[] counts)
    {
        int gcd = 0;
        for (int i = 0; i < counts.Length; i++)
            if (counts[i] > 0) gcd = Gcd(gcd, counts[i]);
        if (gcd > 1)
            for (int i = 0; i < counts.Length; i++) counts[i] /= gcd;

        int total = 0;
        for (int i = 0; i < counts.Length; i++) total += counts[i];
        if (total <= BagMaxSize) return;

        float factor = (float)BagMaxSize / total;
        total = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] <= 0) continue;
            counts[i] = Mathf.Max(1, Mathf.RoundToInt(counts[i] * factor));
            total += counts[i];
        }
        // 极端情况（种类太多）仍超上限：从张数最多的一档往下削
        while (total > BagMaxSize)
        {
            int pick = -1;
            for (int i = 0; i < counts.Length; i++)
                if (counts[i] > 1 && (pick < 0 || counts[i] > counts[pick])) pick = i;
            if (pick < 0) break;
            counts[pick]--;
            total--;
        }
    }

    static int Gcd(int a, int b)
    {
        while (b != 0) { int t = a % b; a = b; b = t; }
        return a < 0 ? -a : a;
    }

    /// <summary>新牌堆的下一张如果正好是上一轮最后抽到的那只，和另一张牌换个位置。</summary>
    void AvoidRepeatAcrossShuffle()
    {
        int count = bagCards.Count;
        if (count <= 1 || bagLastDrawnIndex < 0) return;
        int nextPos = count - 1; // 从尾部抽牌
        if (bagCards[nextPos] != bagLastDrawnIndex) return;

        for (int attempt = 0; attempt < 8; attempt++)
        {
            int j = Random.Range(0, nextPos); // 不含 nextPos 自身
            if (bagCards[j] == bagLastDrawnIndex) continue;
            int t = bagCards[nextPos]; bagCards[nextPos] = bagCards[j]; bagCards[j] = t;
            return;
        }
        // 随机没换到就线性找一张不同的（牌堆里只有一种鱼时换不了，直接放过）
        for (int j = 0; j < nextPos; j++)
        {
            if (bagCards[j] == bagLastDrawnIndex) continue;
            int t = bagCards[nextPos]; bagCards[nextPos] = bagCards[j]; bagCards[j] = t;
            return;
        }
    }

    /// <summary>抽一张：抽空自动重洗；返回 false 表示没有可抽的槽位。</summary>
    bool DrawFromBag(out int kindIndex)
    {
        kindIndex = -1;
        EnsureBag();
        if (bagCards.Count == 0)
        {
            RebuildBag(); // 抽空 → 重洗（保留 bagLastDrawnIndex 用于避免跨轮连出）
            if (bagCards.Count == 0) return false;
        }
        int last = bagCards.Count - 1;
        kindIndex = bagCards[last];
        bagCards.RemoveAt(last);
        bagLastDrawnIndex = kindIndex;
        return true;
    }

    /// <summary>
    /// 存档用：交出牌堆剩余内容、上一张抽到的条目下标、权重指纹。
    /// 返回 false 表示没有可用牌堆（不写存档字段）。
    /// </summary>
    public bool CaptureShuffleBagState(List<int> remaining, out int lastDrawnIndex, out int signature)
    {
        if (remaining == null) { lastDrawnIndex = -1; signature = 0; return false; }
        remaining.Clear();
        EnsureBag();
        if (!bagValid) { lastDrawnIndex = -1; signature = 0; return false; }
        remaining.AddRange(bagCards);
        lastDrawnIndex = bagLastDrawnIndex;
        signature = bagSignature;
        return true;
    }

    /// <summary>
    /// 读档用：先暂存，等热更/技能把权重最终确定后，由 EnsureBag 决定“指纹一致就采纳、否则静默重洗”。
    /// 老存档没有这段字段时根本不会调用这里，牌堆按当前权重自然重建。
    /// </summary>
    public void RestoreShuffleBagState(List<int> remaining, int lastDrawnIndex, int signature)
    {
        bagRestorePending = true;
        bagRestoreCards.Clear();
        if (remaining != null) bagRestoreCards.AddRange(remaining);
        bagRestoreLastIndex = lastDrawnIndex;
        bagRestoreSignature = signature;
        InvalidateShuffleBag();
    }

    [Header("珊瑚技能的永久修正（运行时由技能系统累加，不要手动填）")]
    [Tooltip("鱼存在时间的永久加成（秒）。每次在此珊瑚上放置有'存在时间±'技能的珊瑚时累加；之后新生成/复用的鱼都用 预制体基础值+此修正")]
    public float bonusDestroyTime = 0f;

    [Tooltip("每次掉落数量的永久加成。之后新生成/复用的鱼都用 预制体基础值+此修正（最小为0）")]
    public int bonusDropCount = 0;

    [Tooltip("物体消失后重新生成的检查间隔（秒）")]
    public float respawnInterval = 0.5f;

    [Tooltip("生成位置的随机偏移范围（未设置spawnArea时使用）")]
    public float spawnOffset = 0.5f;

    [Header("点击交互")]
    [Tooltip("点击挂载物时，通过Tag查找要打开的物体（在Project Settings → Tags里添加自定义Tag，比如 'DetailPanel'）")]
    public string uiPanelTag = "";

    [Tooltip("是否关闭其他挂载物打开的面板（只显示当前点击的那个）")]
    public bool closeOtherPanels = true;

    [Tooltip("页面弹出位置相对挂载物的偏移（屏幕像素），如(0,200)表示在挂载物上方200像素")]
    public Vector2 popupOffset = new Vector2(0f, 200f);

    [Header("点击选中效果")]
    [Tooltip("点击时珊瑚变暗的程度（0=不变暗，1=全黑，建议0.4左右）")]
    [Range(0f, 1f)] public float clickDarkenAmount = 0.45f;

    [Tooltip("变暗后恢复原色的时长（秒）")]
    public float clickFlashDuration = 0.25f;

    // 点击闪烁协程（防止重复启动）
    private Coroutine flashCoroutine;

    // 已找到的面板（缓存，避免每次都搜索）
    private GameObject cachedPanel;

    // 所有已打开的面板（用于关闭其他面板）
    private static List<GameObject> openedPanels = new List<GameObject>();

    // 当前打开页面的挂载物（供 FishInfoPanelButtons 读取）
    public static ObjectSpawner CurrentSpawner { get; private set; }

    /// <summary>
    /// 清掉当前打开的挂载物引用。出售/清档销毁珊瑚后必须调用，
    /// 否则静态 CurrentSpawner 会残留一个已销毁对象，后续面板/搬家读到脏引用。
    /// </summary>
    public static void ClearCurrentSpawner()
    {
        CurrentSpawner = null;
    }

    // 上一次激活的面板（用于关闭）
    private GameObject lastOpenedPanel;

    // 当前已生成的物体列表
    private List<GameObject> spawnedObjects = new List<GameObject>();
    private float respawnTimer;

    // ==================== 生命周期 ====================

    private void Start()
    {
        Debug.Log("[ObjectSpawner] Start: " + gameObject.name + ", enabled=" + enabled + ", Collider=" + (GetComponent<Collider2D>() != null || GetComponentInChildren<Collider2D>() != null));
        StartCoroutine(StartWhenHotUpdateReady());
    }

    System.Collections.IEnumerator StartWhenHotUpdateReady()
    {
        // 等启动热更检查完（资源替换 + 数值表套用）再生成，避免首屏先用旧概率
        yield return HotUpdateManager.WaitUntilReady();

        // 预制体实例化后自动查找丢失的场景引用
        AutoFindMissingReferences();

        // 后放置/读档恢复的珊瑚也套用远端数值表
        // 后放置/读档恢复的珊瑚也套用远端数值表；ApplyToSpawner 内部会在基础值后重新叠加技能增量
        HotUpdateManager.ApplyToSpawner(this);
        if (skillSpawnDelta != 0 || skillWeightDeltas.Count > 0)
            FishJournalPage.RefreshAll();

        SpawnInitialObjects();
    }

    /// <summary>
    /// 通过Tag查找要打开的面板物体
    /// </summary>
    void AutoFindMissingReferences()
    {
        // 已经有缓存的有效引用
        if (cachedPanel != null && cachedPanel.activeInHierarchy)
        {
            return;
        }

        // 通过Tag查找
        if (!string.IsNullOrEmpty(uiPanelTag))
        {
            GameObject found = GameObject.FindGameObjectWithTag(uiPanelTag);
            if (found != null)
            {
                cachedPanel = found;
                Debug.Log("[ObjectSpawner] " + gameObject.name + ": 通过Tag '" + uiPanelTag + "' 找到面板: " + cachedPanel.name);
            }
            else
            {
                // 尝试查找inactive的物体
                GameObject[] allObjects = Resources.FindObjectsOfTypeAll<GameObject>();
                foreach (var obj in allObjects)
                {
                    if (obj != null && obj.CompareTag(uiPanelTag) && obj.scene.IsValid())
                    {
                        cachedPanel = obj;
                        Debug.Log("[ObjectSpawner] " + gameObject.name + ": 通过Tag '" + uiPanelTag + "' 找到inactive面板: " + cachedPanel.name);
                        break;
                    }
                }
            }

            if (cachedPanel == null)
            {
                Debug.LogWarning("[ObjectSpawner] " + gameObject.name + ": 没找到Tag为 '" + uiPanelTag + "' 的物体");
            }
        }
        else
        {
            Debug.LogError("[ObjectSpawner] " + gameObject.name + ": 没有指定Tag！请在Inspector的 'UI Panel Tag' 字段填Tag名");
        }

        // 自动查找生成区域
        if (spawnArea == null)
        {
            GameObject areaObj = GameObject.FindGameObjectWithTag(spawnAreaTag);
            if (areaObj != null)
            {
                spawnArea = areaObj.GetComponent<BoxCollider2D>();
                if (spawnArea == null)
                {
                    Debug.LogWarning($"[ObjectSpawner] 找到 Tag={spawnAreaTag} 的物体 '{areaObj.name}'，但没有 BoxCollider2D 组件!");
                }
                else
                {
                    Debug.Log($"[ObjectSpawner] 自动绑定生成区域: {areaObj.name}");
                }
            }
        }
    }

    private void Update()
    {
        CheckAndRespawnObjects();
        CheckClick();
    }

    private void OnEnable()
    {
        Debug.Log("[ObjectSpawner] 已启用: " + gameObject.name + ", Collider=" + (GetComponent<Collider2D>() != null || GetComponentInChildren<Collider2D>() != null));
        DesktopWindowController.OnWindowScaleChanged += HandleWindowScaleChanged;
    }

    private void OnDisable()
    {
        DesktopWindowController.OnWindowScaleChanged -= HandleWindowScaleChanged;
    }

    /// <summary>
    /// 窗口缩放（scaleFactor 变化）后，一次性定位的面板不会自己回到珊瑚上方，
    /// 这里把当前打开的面板重新贴回它的挂载物。
    /// </summary>
    private void HandleWindowScaleChanged(float _)
    {
        if (CurrentSpawner != this) return;
        if (cachedPanel == null || !cachedPanel.activeInHierarchy || !isActiveAndEnabled) return;
        SetPanelPositionToSpawner();
    }

    // ==================== 点击检测 ====================

    /// <summary>
    /// 检测鼠标点击是否在挂载物自身上
    /// 点击挂载物会直接显示 uiPanelToShow 指定的物体
    /// </summary>
    void CheckClick()
    {
        if (!Input.GetMouseButtonDown(0)) return;

        // 拖拽放置 / 搬家期间鼠标正压在被搬的珊瑚本体上：
        // 此时左键的语义是“落位”，不能再顺带触发点击弹面板/变暗闪烁
        if (MoveSystem.isInMoveMode || DragAndPlaceSystem.IsCarryingObject) return;

        if (UnityEngine.EventSystems.EventSystem.current != null
            && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject())
        {
            // 鼠标在UI上，跳过
            return;
        }

        if (cachedPanel == null)
        {
            AutoFindMissingReferences();
        }

        // 点击判定只认“大碰撞体”（面积最大的那个）：小碰撞体是落位检测专用的，
        // 用 GetComponent 在两者之间拿到哪个是随机的，会出现点不中/两个圈抢射线。
        Collider2D col = DragAndPlaceSystem.GetClickCollider(gameObject);
        if (col == null) col = GetComponent<Collider2D>();
        if (col == null) col = GetComponentInChildren<Collider2D>();
        if (col == null)
        {
            Debug.LogError("[ObjectSpawner] CheckClick: 没找到Collider2D（本体和子物体都没有）! " + gameObject.name);
            return;
        }

        if (Camera.main == null)
        {
            Debug.LogError("[ObjectSpawner] CheckClick: Camera.main 为 null!");
            return;
        }

        Vector3 worldPos = DesktopWindowController.ScreenToWorldPointCorrect(Camera.main, Input.mousePosition);
        Vector2 mousePos2D = new Vector2(worldPos.x, worldPos.y);

        if (col.OverlapPoint(mousePos2D))
        {
            Debug.Log("[ObjectSpawner] 点击命中: " + gameObject.name);

            // 点击选中效果：变暗一下再恢复
            ShowClickFlash();

            if (cachedPanel == null)
            {
                Debug.LogError("[ObjectSpawner] 点击命中了但cachedPanel为null！请检查: 1) uiPanelTag字段是否填了 2) 场景面板是否有对应Tag");
                return;
            }

            OpenPanel();
        }
    }

    /// <summary>
    /// 打开指定的面板物体
    /// </summary>
    public void OpenPanel()
    {
        if (cachedPanel == null)
        {
            Debug.LogError("[ObjectSpawner] OpenPanel: cachedPanel为null!");
            return;
        }

        Debug.Log($"[ObjectSpawner] OpenPanel: 打开面板 {cachedPanel.name}, spawner={gameObject.name}");

        // 记录当前挂载物（供 FishInfoPanelButtons 等读取）
        CurrentSpawner = this;

        // 关闭其他面板
        if (closeOtherPanels)
        {
            CloseAllPanelsExcept(cachedPanel);
        }

        // 激活面板
        cachedPanel.SetActive(true);

        // 如果有 CanvasGroup，恢复显示状态
        CanvasGroup cg = cachedPanel.GetComponent<CanvasGroup>();
        if (cg != null)
        {
            cg.alpha = 1f;
            cg.interactable = true;
            cg.blocksRaycasts = true;
        }

        // ====== 强制确保 FishInfoPanelButtons 存在并正确初始化 ======
        FishInfoPanelButtons buttons = EnsureFishInfoPanelButtons();
        if (buttons != null)
        {
            buttons.OnPanelShown(this);
            Debug.Log($"[ObjectSpawner] FishInfoPanelButtons 已绑定, followSpawner={buttons.followSpawner}");
        }

        // ====== 立即设置面板位置 ======
        SetPanelPositionToSpawner();

        // 通知 FishTagScanner 重新扫描更新
        FishTagScanner scanner = FindObjectOfType<FishTagScanner>();
        if (scanner != null)
        {
            scanner.ManualScan();
        }

        // 记录已打开的面板
        if (!openedPanels.Contains(cachedPanel))
        {
            openedPanels.Add(cachedPanel);
        }
        lastOpenedPanel = cachedPanel;

        Debug.Log("[ObjectSpawner] 面板打开完成: " + cachedPanel.name);
    }

    /// <summary>
    /// 确保面板上有 FishInfoPanelButtons 组件，没有则自动添加
    /// </summary>
    FishInfoPanelButtons EnsureFishInfoPanelButtons()
    {
        FishInfoPanelButtons buttons = cachedPanel.GetComponent<FishInfoPanelButtons>();
        if (buttons == null) buttons = cachedPanel.GetComponentInChildren<FishInfoPanelButtons>(true);
        if (buttons == null) buttons = cachedPanel.GetComponentInParent<FishInfoPanelButtons>();

        if (buttons == null)
        {
            Debug.LogWarning("[ObjectSpawner] 面板上没找到 FishInfoPanelButtons，自动添加");
            buttons = cachedPanel.AddComponent<FishInfoPanelButtons>();
        }

        Debug.Log($"[ObjectSpawner] FishInfoPanelButtons 已就绪: followSpawner={buttons.followSpawner}");
        return buttons;
    }

    /// <summary>
    /// 将面板定位到挂载物位置
    /// </summary>
    void SetPanelPositionToSpawner()
    {
        RectTransform rt = cachedPanel.GetComponent<RectTransform>();
        if (rt == null) return;

        // 找到根RectTransform（Canvas的直接子物体）
        RectTransform rootRect = rt;
        Canvas canvas = rt.GetComponentInParent<Canvas>();
        if (canvas != null && canvas.transform != rt.parent)
        {
            Transform t = rt;
            while (t.parent != null && t.parent != canvas.transform) t = t.parent;
            rootRect = t as RectTransform;
        }

        // 屏幕坐标 → Canvas局部坐标 → anchoredPosition
        // 用渲染画布的相机做世界→屏幕投影，和画布保持一致，缩放时位置才不会偏
        Camera projCam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay && canvas.worldCamera != null)
            ? canvas.worldCamera : Camera.main;
        Vector2 screenPos = projCam.WorldToScreenPoint(transform.position);
        // popupOffset 是“1 倍档位下的屏幕像素”：场景在屏幕上的尺寸 ∝ windowScale，
        // 固定像素偏移会在缩小时把面板推得离珊瑚越来越远，所以必须乘当前档位。
        Vector2 targetScreenPos = screenPos + popupOffset * DesktopWindowController.CurrentWindowScale;

        Camera cam = null;
        if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
            cam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;

        // 坐标换算的基准矩形必须是 rootRect 的父矩形（anchoredPosition 就是相对它的），
        // 之前用整个 Canvas 矩形换算，rootRect 不在 Canvas 第一层时也会整体偏。
        RectTransform parentRect = rootRect != null ? rootRect.parent as RectTransform : null;
        if (parentRect == null)
            parentRect = canvas != null ? canvas.transform as RectTransform : rootRect;
        if (parentRect == null) return;

        Vector2 localPos;
        bool ok = RectTransformUtility.ScreenPointToLocalPointInRectangle(
            parentRect,
            targetScreenPos,
            cam,
            out localPos);

        if (ok && rootRect != null)
        {
            // localPos 相对父矩形轴心，必须换算成 anchoredPosition（锚点可能在左上角）
            Vector2 anchored = UIFollower.LocalPointToAnchoredPosition(parentRect, rootRect, localPos);
            rootRect.anchoredPosition = anchored;
            Debug.Log($"[ObjectSpawner] 面板定位成功: anchoredPosition={anchored}");
        }
        else
        {
            Debug.LogWarning($"[ObjectSpawner] ScreenPointToLocalPoint失败");
        }
    }

    // 首次点击时保存的"真正原始颜色"（快速点击时不会被覆盖丢失）
    List<Color> cachedOrigSrs = new List<Color>();
    List<Color> cachedOrigImgs = new List<Color>();
    bool cachedOrigInited = false;

    /// <summary>
    /// 点击选中效果：把珊瑚所有图片变暗一下，clickFlashDuration 秒后恢复
    /// </summary>
    void ShowClickFlash()
    {
        // 杀旧协程（如果有）
        if (flashCoroutine != null) { StopCoroutine(flashCoroutine); flashCoroutine = null; }

        // 先恢复颜色（防止 StopCoroutine 后颜色卡在变暗状态，下一次 ClickFlashRoutine 会保存变暗色当原始色）
        RestoreCachedColors();

        // 启动新闪烁
        flashCoroutine = StartCoroutine(ClickFlashRoutine());
    }

    void RestoreCachedColors()
    {
        if (!cachedOrigInited) return;
        var srs = new List<SpriteRenderer>(GetComponentsInChildren<SpriteRenderer>(true));
        for (int i = 0; i < srs.Count && i < cachedOrigSrs.Count; i++)
            if (srs[i] != null) srs[i].color = cachedOrigSrs[i];
        var imgs = new List<Image>(GetComponentsInChildren<Image>(true));
        for (int i = 0; i < imgs.Count && i < cachedOrigImgs.Count; i++)
            if (imgs[i] != null) imgs[i].color = cachedOrigImgs[i];
    }

    System.Collections.IEnumerator ClickFlashRoutine()
    {
        // 收集本珊瑚的所有 SpriteRenderer（含子物体和自身）
        List<SpriteRenderer> srs = new List<SpriteRenderer>(GetComponentsInChildren<SpriteRenderer>(true));
        SpriteRenderer self = GetComponent<SpriteRenderer>();
        if (self != null && !srs.Contains(self)) srs.Insert(0, self);

        // 兜底：珊瑚如果是UI物体则收集 Image
        List<Image> imgs = new List<Image>(GetComponentsInChildren<Image>(true));

        // ===== 首次点击时缓存真正的原始颜色（之后永不覆盖）=====
        if (!cachedOrigInited)
        {
            cachedOrigSrs.Clear();
            for (int i = 0; i < srs.Count; i++)
                cachedOrigSrs.Add(srs[i] != null ? srs[i].color : Color.white);
            cachedOrigImgs.Clear();
            for (int i = 0; i < imgs.Count; i++)
                cachedOrigImgs.Add(imgs[i] != null ? imgs[i].color : Color.white);
            cachedOrigInited = true;
        }

        // 从缓存的原始颜色向黑插值（保证每次变暗前的基准色都是真正的原始色）
        for (int i = 0; i < srs.Count && i < cachedOrigSrs.Count; i++)
        {
            if (srs[i] != null) srs[i].color = Color.Lerp(cachedOrigSrs[i], Color.black, clickDarkenAmount);
        }
        for (int i = 0; i < imgs.Count && i < cachedOrigImgs.Count; i++)
        {
            if (imgs[i] != null) imgs[i].color = Color.Lerp(cachedOrigImgs[i], Color.black, clickDarkenAmount);
        }

        yield return new WaitForSeconds(clickFlashDuration);

        // 恢复真正的原始颜色（从缓存里拿）
        for (int i = 0; i < srs.Count && i < cachedOrigSrs.Count; i++)
            if (srs[i] != null) srs[i].color = cachedOrigSrs[i];
        for (int i = 0; i < imgs.Count && i < cachedOrigImgs.Count; i++)
            if (imgs[i] != null) imgs[i].color = cachedOrigImgs[i];

        flashCoroutine = null;
    }

    /// <summary>
    /// 关闭指定的面板物体
    /// </summary>
    public void ClosePanel()
    {
        if (cachedPanel == null) return;

        cachedPanel.SetActive(false);

        CanvasGroup cg = cachedPanel.GetComponent<CanvasGroup>();
        if (cg != null)
        {
            cg.alpha = 0f;
            cg.interactable = false;
            cg.blocksRaycasts = false;
        }

        openedPanels.Remove(cachedPanel);
        Debug.Log("[ObjectSpawner] 关闭面板: " + cachedPanel.name);
    }

    /// <summary>
    /// 关闭所有面板（静态方法，可从外部调用）
    /// </summary>
    public static void CloseAllPanels()
    {
        foreach (var panel in openedPanels)
        {
            if (panel != null && panel.activeSelf)
            {
                panel.SetActive(false);
                CanvasGroup cg = panel.GetComponent<CanvasGroup>();
                if (cg != null)
                {
                    cg.alpha = 0f;
                    cg.interactable = false;
                    cg.blocksRaycasts = false;
                }
            }
        }
        openedPanels.Clear();
    }

    /// <summary>
    /// 关闭除了指定面板之外的所有面板
    /// </summary>
    static void CloseAllPanelsExcept(GameObject keepPanel)
    {
        List<GameObject> toRemove = new List<GameObject>();
        foreach (var panel in openedPanels)
        {
            if (panel != null && panel != keepPanel && panel.activeSelf)
            {
                panel.SetActive(false);
                CanvasGroup cg = panel.GetComponent<CanvasGroup>();
                if (cg != null)
                {
                    cg.alpha = 0f;
                    cg.interactable = false;
                    cg.blocksRaycasts = false;
                }
                toRemove.Add(panel);
            }
        }
        foreach (var p in toRemove) openedPanels.Remove(p);
    }

    /// <summary>
    /// 获取当前挂载物生成的所有活着的鱼
    /// </summary>
    public List<鱼运动> GetSpawnedFish()
    {
        List<鱼运动> fishList = new List<鱼运动>();
        for (int i = spawnedObjects.Count - 1; i >= 0; i--)
        {
            if (spawnedObjects[i] == null || !spawnedObjects[i].activeInHierarchy)
            {
                spawnedObjects.RemoveAt(i);
                continue;
            }
            鱼运动 fish = spawnedObjects[i].GetComponent<鱼运动>();
            if (fish != null) fishList.Add(fish);
        }
        return fishList;
    }

    // ==================== 生成逻辑 ====================

    /// <summary>
    /// 初始生成物体
    /// </summary>
    void SpawnInitialObjects()
    {
        if (spawnEntries == null || spawnEntries.Count == 0) return;

        for (int i = 0; i < spawnCount; i++)
        {
            SpawnOneObject();
        }

        // 只抑制读档后的首轮补鱼；之后自然补生的鱼算真实出现，正常计入成就
        suppressInitialAchievements = false;
    }

    /// <summary>
    /// 生成一个物体
    /// </summary>
    /// <param name="forceKindIndex">>=0 时强制生成第 N 种；-1（默认）时按概率随机生成</param>
    void SpawnOneObject(int forceKindIndex = -1)
    {
        if (spawnEntries == null || spawnEntries.Count == 0) return;

        // 根据 forceKindIndex 决定是指定种类还是随机
        GameObject prefab;
        int kindIndex;
        if (forceKindIndex >= 0 && forceKindIndex < spawnEntries.Count && spawnEntries[forceKindIndex].prefab != null)
        {
            prefab = spawnEntries[forceKindIndex].prefab;
            kindIndex = forceKindIndex;
        }
        else
        {
            if (!GetRandomPrefab(out prefab, out kindIndex)) return;
        }

        // 有远端热更版本时用远端预制体（贴图/音效/参数随之更新），没有就用包内原预制体
        prefab = HotUpdateManager.ResolvePrefab(prefab);
        if (prefab == null) return;
        HotUpdateManager.ApplyFishConfig(prefab);

        // 全局鱼数量上限检查：要生成的是鱼、且场上鱼已满时不再生成
        // 否则多个珊瑚互相抢名额：上限杀最老的鱼 → 生成器立刻补 → 再杀再补 = 快速瞎刷鱼
        if (prefab.GetComponent<鱼运动>() != null && 鱼运动.AliveFishCount >= 鱼运动.maxFishCount) return;

        Vector3 spawnPosition;

        if (spawnArea != null)
        {
            // 在BoxCollider2D框内随机位置生成
            Vector2 center = spawnArea.bounds.center;
            Vector2 size = spawnArea.bounds.size;
            spawnPosition = new Vector3(
                Random.Range(center.x - size.x / 2f, center.x + size.x / 2f),
                Random.Range(center.y - size.y / 2f, center.y + size.y / 2f),
                0f
            );
        }
        else
        {
            // 使用基础位置+随机偏移
            Vector3 basePos = spawnPoint != null ? spawnPoint.position : transform.position;
            spawnPosition = basePos + new Vector3(
                Random.Range(-spawnOffset, spawnOffset),
                Random.Range(-spawnOffset, spawnOffset),
                0f
            );
        }

        // 鱼：走对象池（复用隐藏的鱼，省掉反复Instantiate/Destroy的开销）；其他物体照旧直接实例化
        // 鱼的预制体基础值（每个 prefab 共享），技能修正按 "基础值 + bonus" 重新算，
        // 这样池里复用过的旧鱼也不会带着上一次的旧修正
        鱼运动 fishComp = prefab.GetComponent<鱼运动>();
        float baseDestroyTime = fishComp != null ? fishComp.destroyTime : 0f;
        int baseDropCount = fishComp != null ? fishComp.dropCount : 0;

        GameObject obj = fishComp != null
            ? 鱼运动.SpawnFromPool(prefab, spawnPosition, Quaternion.identity, fish =>
            {
                // destroyTime=0 在鱼运动里表示"永不销毁"，这种鱼不吃寿命修正；
                // 有寿命的鱼扣到负数时压到 1 秒下限（快速消失），不能给 0 否则会变永生
                fish.destroyTime = baseDestroyTime <= 0f ? 0f : Mathf.Max(1f, baseDestroyTime + bonusDestroyTime);
                fish.dropCount = Mathf.Max(0, baseDropCount + bonusDropCount);
            }).gameObject
            : Instantiate(prefab, spawnPosition, Quaternion.identity);
        obj.transform.SetParent(null);  // 确保鱼成为独立物体，不跟随生成器移动

        // 只纠正排序层；粒子寿命保持 prefab 原值，不做全局覆盖
        纠正鱼排序层(obj);

        // 把编号写到名字里，方便在 Hierarchy 里辨认
        string cleanName = prefab.name.Replace("(Clone)", "").Trim();
        obj.name = $"{cleanName} [{spawnEntries[kindIndex].kindId}]";

        // 缩小窗展示用：记录"最近出现的鱼种"（预制体名，去重、最近优先）
        bool isFish = fishComp != null || obj.GetComponentInChildren<fishAnimator>(true) != null;
        if (isFish)
        {
            鱼运动.RegisterAppearance(cleanName);

            // 图鉴解锁：鱼出现在场景里就要登记（读档恢复的珊瑚补鱼也算，否则图鉴一直黑着）。
            // 成就统计只认真实行为，读档恢复的首轮补鱼跳过。
            if (suppressInitialAchievements)
                GameStats.MarkFishSeen(cleanName);
            else
                GameStats.OnFishSeen(cleanName);
        }

        spawnedObjects.Add(obj);

        // 图鉴收集：鱼生成出来就标记为已发现
        if (fishComp != null)
            FishJournalPage.MarkFound(prefab.name);
    }

    /// <summary>
    /// 白猫猫鱼没有 鱼运动 组件（用 fishAnimator），本体也在 coral 层 order 6，
    /// 会被 珊瑚放置.BringToFront 抬到 100+ 的珊瑚盖住。生成时把它切到 fish 层。
    /// 有 鱼运动 的鱼由 鱼运动.InitFish → 纠正鱼排序层 自己处理。
    /// </summary>
    void 纠正鱼排序层(GameObject obj)
    {
        if (obj == null) return;
        if (obj.GetComponentInChildren<fishAnimator>(true) == null) return;

        int 珊瑚层 = SortingLayer.NameToID("coral");
        int 鱼层 = SortingLayer.NameToID("fish");
        if (鱼层 == 珊瑚层) return;

        SpriteRenderer[] all = obj.GetComponentsInChildren<SpriteRenderer>(true);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != null && all[i].sortingLayerID == 珊瑚层)
                all[i].sortingLayerID = 鱼层;
        }
    }

    /// <summary>
    /// 从“不放回牌堆”里抽一张，返回该条目在 spawnEntries 中的索引（即种类编号）。
    /// 牌堆按权重比例预摊好张数，抽空自动重洗，长期比例不变但短期内不会反复抽到同一只。
    /// </summary>
    /// <returns>是否成功选中（有可用 prefab）</returns>
    bool GetRandomPrefab(out GameObject prefab, out int kindIndex)
    {
        prefab = null;
        kindIndex = -1;

        int bagIndex;
        if (!DrawFromBag(out bagIndex)) return false;
        if (bagIndex < 0 || bagIndex >= spawnEntries.Count) return false;

        var entry = spawnEntries[bagIndex];
        if (entry == null || entry.prefab == null) return false;

        prefab = entry.prefab;
        kindIndex = bagIndex;
        return true;
    }

    /// <summary>
    /// 检查物体是否消失，消失则按概率重新生成
    /// </summary>
    void CheckAndRespawnObjects()
    {
        respawnTimer += Time.deltaTime;
        if (respawnTimer < respawnInterval) return;
        respawnTimer = 0f;

        // 清理已销毁/已回池（隐藏）的物体引用
        for (int i = spawnedObjects.Count - 1; i >= 0; i--)
        {
            if (!spawnedObjects[i] || !spawnedObjects[i].activeInHierarchy) spawnedObjects.RemoveAt(i);
        }

        // 数量不足则补充生成
        int missingCount = spawnCount - spawnedObjects.Count;
        for (int i = 0; i < missingCount; i++)
        {
            SpawnOneObject();
        }
    }

    // ==================== 公共API ====================

    /// <summary>获取配置的所有 SpawnEntry 列表</summary>
    public List<SpawnEntry> GetSpawnEntries() => spawnEntries;

    // ---- 按列表索引（第几种）----

    /// <summary>按列表索引获取条目（0 = 第一种），超出范围返回 null</summary>
    public SpawnEntry GetSpawnEntryByIndex(int index)
    {
        if (spawnEntries == null || index < 0 || index >= spawnEntries.Count) return null;
        return spawnEntries[index];
    }

    /// <summary>按列表索引获取该种类所有活着的生成物体</summary>
    public List<GameObject> GetSpawnedByIndex(int index)
    {
        List<GameObject> result = new List<GameObject>();
        var entry = GetSpawnEntryByIndex(index);
        if (entry == null || entry.prefab == null) return result;
        string needle = $"[{entry.kindId}]";
        foreach (var obj in spawnedObjects)
            if (obj != null && obj.activeInHierarchy && obj.name.Contains(needle))
                result.Add(obj);
        return result;
    }

    // ---- 按自定义 kindId（你在 Inspector 里填的编号）----

    /// <summary>根据自定义 kindId 查找条目（返回第一个匹配的；找不到返回 null）</summary>
    public SpawnEntry GetSpawnEntryById(int kindId)
    {
        if (spawnEntries == null) return null;
        for (int i = 0; i < spawnEntries.Count; i++)
            if (spawnEntries[i].kindId == kindId) return spawnEntries[i];
        return null;
    }

    /// <summary>按自定义 kindId 获取该种类所有活着的生成物体</summary>
    public List<GameObject> GetSpawnedById(int kindId)
    {
        List<GameObject> result = new List<GameObject>();
        var entry = GetSpawnEntryById(kindId);
        if (entry == null || entry.prefab == null) return result;
        string needle = $"[{kindId}]";
        foreach (var obj in spawnedObjects)
            if (obj != null && obj.activeInHierarchy && obj.name.Contains(needle))
                result.Add(obj);
        return result;
    }

    // ==================== 编辑器可视化 ====================

    private void OnDrawGizmos()
    {
        if (spawnArea != null)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireCube(spawnArea.bounds.center, spawnArea.bounds.size);
        }
    }
}