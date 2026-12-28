using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using SkillSystem;

/// <summary>
/// 海神宝物系统：7 件宝物的拖动 / 吸附 / 位置发光 / 海神点亮 / 数值效果。
///
/// 设计要点：
/// 1. 场景里 7 位海神就是 7 个“固定位置”（神明 根节点下的 7 个精灵子物体）。
///    编号 1~7 按子物体名字末尾的数字升序（精灵-0001_0/_1/_2/_5/_6/_7/_8 → 1~7 号），
///    如需换顺序直接在 Inspector 的 godsByIndex 里拖。
/// 2. 拿起宝物 → 对应编号的海神位置亮起光圈；松手时只有“自己那一位”附近才吸附放置，
///    放到别的位置不放置（宝物回到宝物栏），避免玩家摆错导致点亮错位。
/// 3. 放置成功 → 对应海神从半透明剪影变成实色（幂等，可反复开关），并执行该宝物的数值效果。
/// 4. 数值效果走技能系统同一条通道 SkillExecutor，只作用于 tag=coral 的珊瑚，不新造数值逻辑。
///
/// 整个系统运行时自举：不改场景文件，不依赖预制体挂在场景里。
/// </summary>
[DisallowMultipleComponent]
public class SeaGodTreasureSystem : MonoBehaviour
{
    public static SeaGodTreasureSystem Instance { get; private set; }

    /// <summary>某件宝物放好时触发（参数=宝物编号）</summary>
    public static event System.Action<TreasureId> OnTreasurePlaced;

    // ==================== Inspector ====================

    [Header("场景绑定（留空自动按名字找）")]
    [Tooltip("海神根节点名字；运行时按这个名字去场景根节点里找")]
    public string godRootName = "神明";
    public GameObject godRoot;

    [Header("编号 1~7 对应的海神（自动解析，可手动覆盖）")]
    [Tooltip("数组第 0 位 = 1 号位置。留空项会自动按解析结果补齐")]
    public GameObject[] godsByIndex = new GameObject[0];

    [Header("宝物栏")]
    [Tooltip("没有现成宝物栏 UI 时，运行时自动在屏幕左侧生成一条")]
    public bool autoBuildBar = true;
    public float barSlotSize = 104f;
    public float barSpacing = 10f;
    public float barLeftMargin = 24f;
    public Color barSlotColor = new Color(0.08f, 0.22f, 0.3f, 0.55f);

    [Header("拖放")]
    [Tooltip("松手时，离固定位置多近才吸附（世界单位）")]
    public float snapRadius = 1.1f;
    [Tooltip("拖动中的预览排序值")]
    public int dragSortingOrder = 4000;
    [Tooltip("放好之后的排序值")]
    public int placedSortingOrder = 3200;
    [Tooltip("放置点相对海神位置的世界偏移")]
    public Vector2 placedOffset = new Vector2(0f, -0.15f);

    [Header("发光 / 点亮")]
    public Color glowColor = new Color(1f, 0.84f, 0f, 0.95f);
    public float glowScale = 2.4f;
    [Tooltip("点亮后的排序值相对原值抬高多少，保证盖在半透明剪影上")]
    public int litSortingBoost = 1;

    [Header("数值效果")]
    [Tooltip("关掉=只打日志不改数值（数据接线已留好的降级开关）")]
    public bool applyEffects = true;
    [Tooltip("效果作用对象：带这个 Tag 的珊瑚")]
    public string coralTag = "coral";

    // ==================== 运行时状态 ====================

    class GodSlot
    {
        public int index;                 // 1~7
        public GameObject god;
        public SpriteRenderer sr;
        public Color originalColor;
        public int originalOrder;
        public bool lit;

        // 与 RockCapacity.HighlightChildren 同款的状态记录（幂等）
        public Dictionary<GameObject, bool> originalChildActive = new Dictionary<GameObject, bool>();
        public Dictionary<SpriteRenderer, int> originalChildOrders = new Dictionary<SpriteRenderer, int>();

        public GameObject glow;
        public SpriteRenderer glowSr;
        public bool glowOn;
        public float glowAlpha;
    }

    readonly List<GodSlot> slots = new List<GodSlot>();
    readonly Dictionary<TreasureId, bool> placed = new Dictionary<TreasureId, bool>();
    readonly Dictionary<TreasureId, GameObject> placedObjects = new Dictionary<TreasureId, GameObject>();
    readonly HashSet<ObjectSpawner> effectAppliedSpawners = new HashSet<ObjectSpawner>();
    readonly List<TreasureEffect> activeEffects = new List<TreasureEffect>();
    readonly Dictionary<TreasureId, TreasureItem> prefabCache = new Dictionary<TreasureId, TreasureItem>();
    readonly Dictionary<TreasureId, TreasureDraggable> barSlots = new Dictionary<TreasureId, TreasureDraggable>();

    GameObject barRoot;
    GameObject dragPreview;
    TreasureItem dragItem;
    GodSlot hoverSlot;                    // 拖动中吸附命中的位置（仅正确位置会赋值）
    bool resolved;
    static Sprite glowSprite;

    // ==================== 自举 ====================

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void 场景加载后自举()
    {
        if (Instance != null) return;
        // 场景里没有海神就不启动（别的关卡/测试场景不受影响）
        bool hasGod = false;
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        foreach (var root in scene.GetRootGameObjects())
        {
            if (root != null && root.name == "神明") { hasGod = true; break; }
        }
        if (!hasGod) return;

        var go = new GameObject("海神宝物系统");
        DontDestroyOnLoad(go);
        go.AddComponent<SeaGodTreasureSystem>();
    }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    void OnDestroy()
    {
        DragAndPlaceSystem.OnCoralPlaced -= 珊瑚放置成功;
        if (Instance == this) Instance = null;
    }

    void OnEnable()
    {
        DragAndPlaceSystem.OnCoralPlaced -= 珊瑚放置成功;
        DragAndPlaceSystem.OnCoralPlaced += 珊瑚放置成功;
    }

    void OnDisable()
    {
        DragAndPlaceSystem.OnCoralPlaced -= 珊瑚放置成功;
        SetAllGlow(false);
    }

    void Start()
    {
        ResolveGods();
        if (!enabled) return;                 // 场景里没有海神：不建宝物栏
        if (prefabCache.Count == 0) LoadTreasures();
        if (autoBuildBar) BuildBar();
    }

    // ==================== 海神解析 ====================

    /// <summary>找 神明 根节点，按名字末尾数字升序排成 1~7 号固定位置</summary>
    void ResolveGods()
    {
        if (resolved) return;

        if (godRoot == null)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root != null && root.name == godRootName) { godRoot = root; break; }
            }
        }
        if (godRoot == null)
        {
            Debug.LogWarning($"[海神宝物] 场景里找不到根节点“{godRootName}”，宝物系统不启用。");
            enabled = false;
            return;
        }

        // 收集所有带 SpriteRenderer 的子物体
        var found = new List<SpriteRenderer>();
        foreach (var sr in godRoot.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (sr != null) found.Add(sr);
        }
        if (found.Count == 0)
        {
            Debug.LogWarning("[海神宝物] 神明 下没有任何 SpriteRenderer，宝物系统不启用。");
            enabled = false;
            return;
        }

        // 按名字末尾数字升序，保证编号稳定（精灵-0001_0/1/2/5/6/7/8）
        found.Sort((a, b) => NameNumber(a.name).CompareTo(NameNumber(b.name)));

        // 可选：Resources/宝物/编号对应.txt 里用 “编号=海神物体名” 手动指定 1~7 的对应关系
        ApplyIndexOverride(found);

        int count = Mathf.Min(7, found.Count);
        if (found.Count != 7)
            Debug.LogWarning($"[海神宝物] 神明 下找到 {found.Count} 个海神，预期 7 个；按前 7 个处理。");

        slots.Clear();
        for (int i = 0; i < count; i++)
        {
            var slot = new GodSlot
            {
                index = i + 1,
                god = found[i].gameObject,
                sr = found[i],
                originalColor = found[i].color,
                originalOrder = found[i].sortingOrder,
                lit = false,
            };
            slots.Add(slot);

            if (i < godsByIndex.Length && godsByIndex[i] != null)
            {
                slot.god = godsByIndex[i];
                slot.sr = godsByIndex[i].GetComponentInChildren<SpriteRenderer>(true);
                if (slot.sr != null)
                {
                    slot.originalColor = slot.sr.color;
                    slot.originalOrder = slot.sr.sortingOrder;
                }
            }
            CreateGlow(slot);
        }

        resolved = true;
        Debug.Log($"[海神宝物] 已绑定 {slots.Count} 个固定位置：" +
            string.Join(" | ", slots.ConvertAll(s => $"{s.index}号={s.god.name}")));
    }

    static int NameNumber(string n)
    {
        if (string.IsNullOrEmpty(n)) return int.MaxValue;
        int i = n.LastIndexOf('_');
        if (i < 0) return int.MaxValue;
        int v;
        if (int.TryParse(n.Substring(i + 1), out v)) return v;
        return int.MaxValue;
    }

    /// <summary>
    /// 读取 Resources/宝物/编号对应.txt（每行 “编号=海神物体名”），
    /// 按里面的顺序重排 1~7 号位置。没写到的编号保持自动顺序。
    /// 这样“第几号位置是哪个海神”不用改代码、也不用改场景。
    /// </summary>
    void ApplyIndexOverride(List<SpriteRenderer> found)
    {
        var txt = Resources.Load<TextAsset>("宝物/编号对应");
        if (txt == null) return;

        var ordered = new List<SpriteRenderer>();
        string[] lines = txt.text.Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            int idx;
            if (!int.TryParse(line.Substring(0, eq).Trim(), out idx)) continue;
            if (idx < 1 || idx > 7) continue;
            string godName = line.Substring(eq + 1).Trim();

            SpriteRenderer hit = null;
            for (int k = 0; k < found.Count; k++)
            {
                if (found[k] != null && found[k].name == godName) { hit = found[k]; break; }
            }
            if (hit == null)
            {
                Debug.LogWarning($"[海神宝物] 编号对应.txt 里写的海神“{godName}”在 神明 下找不到，忽略该行");
                continue;
            }
            if (ordered.Contains(hit)) continue;
            while (ordered.Count < idx - 1) ordered.Add(null);
            ordered.Add(hit);
        }
        if (ordered.Count == 0) return;

        // 没被指定的海神按原顺序补到空位，保证 7 个位置不丢
        for (int i = 0; i < found.Count; i++)
        {
            if (ordered.Contains(found[i])) continue;
            for (int k = 0; k < ordered.Count; k++)
                if (ordered[k] == null) { ordered[k] = found[i]; break; }
            if (!ordered.Contains(found[i])) ordered.Add(found[i]);
        }
        found.Clear();
        for (int i = 0; i < ordered.Count; i++)
            if (ordered[i] != null) found.Add(ordered[i]);

        Debug.Log("[海神宝物] 已按 Resources/宝物/编号对应.txt 指定 1~7 号位置");
    }

    GodSlot SlotOf(int index)
    {
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].index == index) return slots[i];
        return null;
    }

    // ==================== 位置光圈 ====================

    void CreateGlow(GodSlot slot)
    {
        if (slot.sr == null) return;
        if (glowSprite == null) glowSprite = BuildRadialSprite();

        var go = new GameObject("宝物位置光圈");
        go.transform.SetParent(slot.sr.transform, false);
        go.transform.localPosition = new Vector3(0f, 0f, -0.05f);
        go.transform.localScale = Vector3.one * glowScale;

        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = glowSprite;
        sr.color = new Color(glowColor.r, glowColor.g, glowColor.b, 0f);
        sr.sortingLayerID = slot.sr.sortingLayerID;
        sr.sortingOrder = slot.originalOrder + 20;
        go.SetActive(false);

        slot.glow = go;
        slot.glowSr = sr;
        slot.glowOn = false;
        slot.glowAlpha = 0f;
    }

    static Sprite BuildRadialSprite()
    {
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) / size * 2f - 1f;
                float dy = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                byte a = r >= 1f ? (byte)0 : (byte)Mathf.RoundToInt(Mathf.Pow(1f - r, 1.6f) * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, a);
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, false);
        return Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    /// <summary>打开/关闭某号固定位置的光圈（拿起宝物时亮，放下/放置后灭）</summary>
    public void SetGlow(int index, bool on)
    {
        var slot = SlotOf(index);
        if (slot == null || slot.glow == null) return;
        slot.glowOn = on;
        slot.glow.SetActive(on);
        if (!on)
        {
            slot.glowAlpha = 0f;
            if (slot.glowSr != null)
                slot.glowSr.color = new Color(glowColor.r, glowColor.g, glowColor.b, 0f);
        }
    }

    void SetAllGlow(bool on)
    {
        for (int i = 0; i < slots.Count; i++) SetGlow(slots[i].index, on);
    }

    // ==================== 海神点亮 ====================

    /// <summary>
    /// 点亮/熄灭某号海神。幂等：
    /// - 点亮：剪影色 alpha 抬到 1（实色）+ 排序值抬高，并临时激活默认隐藏的子物体；
    /// - 熄灭：按点之前的原始颜色 / 原始排序值 / 原始 activeSelf 原样写回。
    /// 和 RockCapacity.HighlightChildren 是同一套“先记原始状态再还原”的做法。
    /// </summary>
    public void LightGod(int index, bool on)
    {
        var slot = SlotOf(index);
        if (slot == null || slot.sr == null) return;
        if (slot.lit == on) return;

        if (on)
        {
            Color c = slot.originalColor;
            slot.sr.color = new Color(c.r, c.g, c.b, 1f);
            slot.sr.sortingOrder = slot.originalOrder + Mathf.Max(0, litSortingBoost);

            slot.originalChildActive.Clear();
            slot.originalChildOrders.Clear();
            for (int i = 0; i < slot.sr.transform.childCount; i++)
            {
                Transform child = slot.sr.transform.GetChild(i);
                // 光圈自己是系统生成的，不参与点亮状态记录
                if (slot.glow != null && child.gameObject == slot.glow) continue;
                slot.originalChildActive[child.gameObject] = child.gameObject.activeSelf;
                if (!child.gameObject.activeSelf) child.gameObject.SetActive(true);
                foreach (var childSr in child.GetComponentsInChildren<SpriteRenderer>(true))
                {
                    if (childSr == null) continue;
                    slot.originalChildOrders[childSr] = childSr.sortingOrder;
                    childSr.sortingOrder = slot.sr.sortingOrder + 5;
                }
            }
            slot.lit = true;
            Debug.Log($"[海神宝物] {slot.index}号海神已点亮：{slot.god.name}");
        }
        else
        {
            slot.sr.color = slot.originalColor;
            slot.sr.sortingOrder = slot.originalOrder;
            foreach (var kv in slot.originalChildActive)
                if (kv.Key != null) kv.Key.SetActive(kv.Value);
            foreach (var kv in slot.originalChildOrders)
                if (kv.Key != null) kv.Key.sortingOrder = kv.Value;
            slot.originalChildActive.Clear();
            slot.originalChildOrders.Clear();
            slot.lit = false;
            Debug.Log($"[海神宝物] {slot.index}号海神已熄灭：{slot.god.name}");
        }
    }

    public bool IsGodLit(int index)
    {
        var slot = SlotOf(index);
        return slot != null && slot.lit;
    }

    // ==================== 宝物加载 ====================

    void LoadTreasures()
    {
        foreach (TreasureId id in TreasureTable.All)
        {
            string path = "宝物/宝物_" + TreasureTable.DisplayName(id);
            var prefab = Resources.Load<GameObject>(path);
            if (prefab == null)
            {
                Debug.LogWarning($"[海神宝物] 找不到预制体 Resources/{path}.prefab");
                continue;
            }
            var item = prefab.GetComponent<TreasureItem>();
            if (item == null)
            {
                Debug.LogWarning($"[海神宝物] {path} 上没有 TreasureItem 组件");
                continue;
            }
            prefabCache[id] = item;
        }
        Debug.Log($"[海神宝物] 宝物预制体加载 {prefabCache.Count}/7");
    }

    public TreasureItem GetPrefab(TreasureId id)
    {
        TreasureItem item;
        return prefabCache.TryGetValue(id, out item) ? item : null;
    }

    public bool IsPlaced(TreasureId id)
    {
        bool v;
        return placed.TryGetValue(id, out v) && v;
    }

    // ==================== 拖动 ====================

    bool CanPick(TreasureId id)
    {
        if (id == TreasureId.无) return false;
        if (IsPlaced(id)) return false;
        if (!prefabCache.ContainsKey(id)) return false;
        return true;
    }

    /// <summary>从宝物栏拿起：生成拖动预览 + 点亮该宝物对应的固定位置</summary>
    public void BeginDrag(TreasureId id)
    {
        if (!CanPick(id)) { Debug.LogWarning($"[海神宝物] {id} 不能拿起（已放置或没有预制体）"); return; }

        dragItem = prefabCache[id];
        var worldPos = PointerWorld();

        dragPreview = Instantiate(dragItem.gameObject);
        dragPreview.name = "宝物拖动预览_" + dragItem.Title;
        dragPreview.transform.position = new Vector3(worldPos.x, worldPos.y, 0f);
        dragPreview.transform.localScale = dragItem.transform.localScale * Mathf.Max(0.01f, dragItem.dragScale);
        ApplySorting(dragPreview, dragSortingOrder);
        SetAlpha(dragPreview, 0.75f);
        // 预览不参与任何物理/触发
        foreach (var c in dragPreview.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;

        SetGlow(dragItem.PositionIndex, true);
        Debug.Log($"[海神宝物] 拿起 {dragItem.Title} → 位置 {dragItem.PositionIndex} 发光");
    }

    /// <summary>拖动中：跟随鼠标；靠近正确位置时吸附并给出提示</summary>
    public void Drag()
    {
        if (dragPreview == null) return;
        Vector2 world = PointerWorld();
        dragPreview.transform.position = new Vector3(world.x, world.y, 0f);

        hoverSlot = null;
        GodSlot near = NearestSlot(world);
        if (near != null && near.index == dragItem.PositionIndex)
        {
            hoverSlot = near;
            Vector3 snap = near.god.transform.position + (Vector3)placedOffset;
            dragPreview.transform.position = snap;
        }
    }

    /// <summary>松手：只有落在自己那一位附近才放置，放到别处不收</summary>
    public void EndDrag()
    {
        if (dragItem == null) return;

        TreasureId id = dragItem.id;
        int wantIndex = dragItem.PositionIndex;
        SetGlow(wantIndex, false);

        bool ok = hoverSlot != null && hoverSlot.index == wantIndex;
        if (ok)
        {
            Place(id, hoverSlot);
        }
        else
        {
            GodSlot near = NearestSlot(PointerWorld());
            if (near != null && near.index != wantIndex)
                Debug.Log($"[海神宝物] {dragItem.Title} 应该放在 {wantIndex} 号位置，这里是最接近的 {near.index} 号位置 → 不放置");
            else
                Debug.Log($"[海神宝物] {dragItem.Title} 离固定位置太远 → 不放置");
            // 放错了就回到宝物栏：图标不变，宝物并未消耗
            if (barSlots.ContainsKey(id)) barSlots[id].SetDim(false);
        }

        if (dragPreview != null) Destroy(dragPreview);
        dragPreview = null;
        dragItem = null;
        hoverSlot = null;
    }

    public void CancelDrag()
    {
        if (dragItem != null) SetGlow(dragItem.PositionIndex, false);
        if (dragPreview != null) Destroy(dragPreview);
        dragPreview = null;
        dragItem = null;
        hoverSlot = null;
    }

    GodSlot NearestSlot(Vector2 world)
    {
        GodSlot best = null;
        float bestD = snapRadius;
        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i].god == null) continue;
            Vector2 p = slots[i].god.transform.position;
            float d = Vector2.Distance(p, world);
            if (d <= bestD) { bestD = d; best = slots[i]; }
        }
        return best;
    }

    void Place(TreasureId id, GodSlot slot)
    {
        placed[id] = true;
        LightGod(slot.index, true);

        var item = prefabCache[id];
        Vector3 pos = slot.god.transform.position + (Vector3)placedOffset;
        GameObject placedGo = Instantiate(item.gameObject, pos, Quaternion.identity);
        placedGo.name = "海神宝物_" + item.Title;
        placedGo.transform.localScale = item.transform.localScale * Mathf.Max(0.01f, item.placedScale);
        ApplySorting(placedGo, placedSortingOrder);
        placedObjects[id] = placedGo;

        if (barSlots.ContainsKey(id)) barSlots[id].gameObject.SetActive(false);

        ApplyTreasureEffects(item);
        OnTreasurePlaced?.Invoke(id);
        Debug.Log($"[海神宝物] ✅ {item.Title} 放到 {slot.index} 号固定位置，{slot.index} 号海神点亮");

        if (godRoot != null && !godRoot.activeInHierarchy)
            Debug.LogWarning("[海神宝物] 「神明」根节点当前是隐藏状态（设置里的“是否显示神明”被关掉了），点亮效果看不到；打开后会立刻补亮。");
    }

    static void ApplySorting(GameObject go, int order)
    {
        foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>(true))
            if (sr != null) sr.sortingOrder = order;
    }

    static void SetAlpha(GameObject go, float a)
    {
        foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (sr == null) continue;
            Color c = sr.color;
            sr.color = new Color(c.r, c.g, c.b, a);
        }
    }

    static Vector2 PointerWorld()
    {
        Camera cam = Camera.main;
        if (cam == null) return Vector2.zero;
        Vector3 p = DesktopWindowController.ScreenToWorldPointCorrect(cam, Input.mousePosition);
        return new Vector2(p.x, p.y);
    }

    // ==================== 数值效果 ====================

    void ApplyTreasureEffects(TreasureItem item)
    {
        var effects = item.EffectiveEffects();
        if (effects == null || effects.Length == 0) return;

        for (int i = 0; i < effects.Length; i++)
        {
            if (effects[i] == null || !effects[i].IsValid) continue;
            activeEffects.Add(effects[i]);
        }

        if (!applyEffects)
        {
            foreach (var e in effects)
                if (e != null && e.IsValid)
                    Debug.Log($"[海神宝物]（仅数据，未生效）{item.Title}：{e.variable} {e.amount:+0;-0;0}");
            return;
        }

        foreach (var sp in ObjectSpawner.AllSpawners)
            ApplyEffectsTo(sp);
    }

    /// <summary>把已生效的宝物效果作用到一棵珊瑚上（同一棵只加一次，搬家不会叠加）</summary>
    void ApplyEffectsTo(ObjectSpawner spawner)
    {
        if (spawner == null || !spawner.enabled) return;
        if (!string.IsNullOrEmpty(coralTag) && !spawner.CompareTag(coralTag)) return;
        if (activeEffects.Count == 0) return;
        if (!effectAppliedSpawners.Add(spawner)) return;

        for (int i = 0; i < activeEffects.Count; i++)
        {
            var e = activeEffects[i];
            var entry = new SkillEffectEntry
            {
                variable = e.variable,
                amount = e.amount,
                target = SkillTargetType.只作用于自己,
            };
            SkillExecutor.Apply(entry, spawner, "海神宝物");
        }
    }

    void 珊瑚放置成功(GameObject coral)
    {
        if (!applyEffects || coral == null) return;
        var sp = coral.GetComponent<ObjectSpawner>();
        if (sp != null) ApplyEffectsTo(sp);
    }

    /// <summary>
    /// 把已生效的宝物效果补套到场上还没套过的珊瑚（读档后新生成的珊瑚用）。
    /// 内部按珊瑚实例去重，重复调用不会叠加数值。
    /// </summary>
    public void ReapplyAllEffects()
    {
        if (!applyEffects) return;
        foreach (var sp in ObjectSpawner.AllSpawners)
            ApplyEffectsTo(sp);
    }

    // ==================== 宝物栏（没有现成 UI 时自动生成）====================

    void BuildBar()
    {
        if (barRoot != null) return;

        var canvasGo = new GameObject("宝物栏Canvas", typeof(RectTransform));
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 800;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        barRoot = canvasGo;

        float total = TreasureTable.All.Length * barSlotSize + (TreasureTable.All.Length - 1) * barSpacing;
        var panel = new GameObject("宝物栏", typeof(RectTransform));
        var panelRt = (RectTransform)panel.transform;
        panelRt.SetParent(canvasGo.transform, false);
        panelRt.anchorMin = new Vector2(0f, 0.5f);
        panelRt.anchorMax = new Vector2(0f, 0.5f);
        panelRt.pivot = new Vector2(0f, 0.5f);
        panelRt.sizeDelta = new Vector2(barSlotSize + 16f, total + 16f);
        panelRt.anchoredPosition = new Vector2(barLeftMargin, 0f);

        for (int i = 0; i < TreasureTable.All.Length; i++)
        {
            TreasureId id = TreasureTable.All[i];
            var slotGo = new GameObject("宝物槽_" + TreasureTable.DisplayName(id), typeof(RectTransform));
            var rt = (RectTransform)slotGo.transform;
            rt.SetParent(panelRt, false);
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(barSlotSize, barSlotSize);
            rt.anchoredPosition = new Vector2(0f, -8f - i * (barSlotSize + barSpacing));

            var bg = slotGo.AddComponent<Image>();
            bg.color = barSlotColor;
            bg.raycastTarget = false;   // 不吃射线，避免挡住珊瑚拖拽判定

            var iconGo = new GameObject("图标", typeof(RectTransform));
            var iconRt = (RectTransform)iconGo.transform;
            iconRt.SetParent(rt, false);
            iconRt.anchorMin = new Vector2(0.5f, 0.5f);
            iconRt.anchorMax = new Vector2(0.5f, 0.5f);
            iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.sizeDelta = new Vector2(barSlotSize - 16f, barSlotSize - 16f);
            iconRt.anchoredPosition = Vector2.zero;

            var img = iconGo.AddComponent<Image>();
            img.raycastTarget = false;
            img.preserveAspect = true;

            var item = GetPrefab(id);
            if (item != null) img.sprite = item.IconSprite;

            var drag = slotGo.AddComponent<TreasureDraggable>();
            drag.Setup(this, id, rt);
            barSlots[id] = drag;
        }

        Debug.Log($"[海神宝物] 宝物栏已生成：{TreasureTable.All.Length} 个槽位");
    }

    /// <summary>外部 UI 想自己当宝物槽时用：把某个 UI 节点注册成某件宝物的拿起入口</summary>
    public void RegisterSlot(TreasureId id, TreasureDraggable draggable)
    {
        if (draggable == null) return;
        barSlots[id] = draggable;
        draggable.Setup(this, id, draggable.GetComponent<RectTransform>());
        if (IsPlaced(id)) draggable.gameObject.SetActive(false);
    }

    // ==================== 每帧 ====================

    void LateUpdate()
    {
        // 光圈呼吸
        if (slots.Count > 0)
        {
            float k = (Mathf.Sin(Time.unscaledTime * 3.4f - Mathf.PI * 0.5f) + 1f) * 0.5f;
            float a = Mathf.Lerp(0.28f, 0.9f, k);
            float s = glowScale * Mathf.Lerp(1f, 1.12f, k);
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot.glowOn && slot.glowSr != null)
                {
                    slot.glowSr.color = new Color(glowColor.r, glowColor.g, glowColor.b, a);
                    slot.glow.transform.localScale = Vector3.one * s;
                }
            }
        }

        // 神明 根节点被设置面板整体关掉又打开时，把已点亮的重新点上
        if (godRoot != null && godRoot.activeInHierarchy)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (placed.ContainsKey(IdOfIndex(slot.index)) && !slot.lit) LightGod(slot.index, true);
            }
        }
    }

    TreasureId IdOfIndex(int index)
    {
        foreach (TreasureId id in TreasureTable.All)
            if (TreasureTable.PositionIndex(id) == index) return id;
        return TreasureId.无;
    }

    // ==================== 对外查询 ====================

    public int SlotCount => slots.Count;
    public int PlacedCount()
    {
        int n = 0;
        foreach (var kv in placed) if (kv.Value) n++;
        return n;
    }
}
