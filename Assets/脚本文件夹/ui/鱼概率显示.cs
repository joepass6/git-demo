using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Text.RegularExpressions;
using System.Collections.Generic;

/// <summary>
/// 鱼图鉴页面显示组件（挂在每个鱼槽位上）
/// </summary>
public class FishJournalPage : MonoBehaviour
{
    [Header("必选")]
    public GameObject fishPrefab;
    public ObjectSpawner spawner;

    [Header("可选 UI 绑定（留空自动扫）")]
    public Image fishImage;                    // 鱼图（本格 鱼N 节点上的 Image；手动绑定优先保留）
    public TextMeshProUGUI probabilityText;   // 出现概率
    public TextMeshProUGUI stayTimeText;      // 停留时间
    public TextMeshProUGUI catchTimeText;     // 掉宝时间
    public Image dropItemImage;               // 掉落物图片
    public TextMeshProUGUI pageNumberText;    // 页码

    [Header("悬停信息卡 —— 图鉴 32 格统一")]
    [Tooltip("旧版：把三块独立数值气泡收进鱼格右上角的深色卡片。图鉴已统一为单张 250x400 气泡卡，必须保持关闭，否则卡片会被搬到 (118,190) 并关掉气泡底图")]
    public bool 启用旧数值重排 = false;

    [Tooltip("把卡片死死钉在本格正下方：每帧写回场景设计位置，不受悬停缩放/页面下落动画影响")]
    public bool 卡面吸附 = true;

    // ===== 图鉴收集：哪些鱼被发现过 =====
    static readonly string FoundPrefix = "FishFound_";
    // 追踪所有登记过的 PlayerPrefs key（兼容 Unity 旧版本没有 PlayerPrefs.Count/GetKey）
    static readonly HashSet<string> s_registeredKeys = new HashSet<string>();

    public static void MarkFound(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        string fullKey = FoundPrefix + key;
        s_registeredKeys.Add(fullKey);   // 先登记，保证 ClearAllFound 仍能删到（与写盘无关）
        if (PlayerPrefs.GetInt(fullKey, 0) != 1)   // 旧的 PlayerPrefs 标记继续维护，清档时一并删除
        {
            PlayerPrefs.SetInt(fullKey, 1);
            PlayerPrefs.Save();
        }
        // 自动刷新所有 FishJournalPage（图鉴页面跟着变色）。
        // 不能因为"旧标记已存在"就跳过刷新：标记可能和当前存档进度不一致，
        // 跳过会让本局新出现的鱼在图鉴里不当场点亮。
        foreach (var page in FindObjectsOfType<FishJournalPage>(true))
        {
            if (page != null && page.fishPrefab != null && page.fishPrefab.name == key)
                page.Refresh();
        }
    }

    /// <summary>
    /// 是否已解锁。以存档进度（GameStats 的 seenFish，随 save.json/云存档保存和回滚）为准，
    /// 不能只看 PlayerPrefs 的 FishFound_*：该标记不随存档重置/云存档回滚同步，
    /// 旧标记残留时会把从未发现的鱼也判成已发现，图鉴就不变黑了。
    /// </summary>
    public static bool IsFound(string key) { return GameStats.HasSeenFish(key); }

    /// <summary>技能/热更改完权重后，刷新所有鱼格的概率显示。</summary>
    public static void RefreshAll()
    {
        foreach (var page in FindObjectsOfType<FishJournalPage>(true))
            if (page != null) page.Refresh();
    }

    /// <summary>
    /// 所有“已知鱼种”的 FishFound_* 标记 key。
    /// 不能只靠运行时登记的 key：重启后 s_registeredKeys 是空的，旧会话写下的标记会残留。
    /// 因此同时扫描图鉴页与所有珊瑚生成器的鱼预制体，按名字重建 key 集合。
    /// </summary>
    static HashSet<string> CollectFoundKeys()
    {
        var keys = new HashSet<string>(s_registeredKeys);

        foreach (var page in FindObjectsOfType<FishJournalPage>(true))
            if (page != null && page.fishPrefab != null)
                keys.Add(FoundPrefix + page.fishPrefab.name);

        foreach (var spawner in FindObjectsOfType<ObjectSpawner>(true))
        {
            if (spawner == null || spawner.spawnEntries == null) continue;
            foreach (var entry in spawner.spawnEntries)
                if (entry != null && entry.prefab != null)
                    keys.Add(FoundPrefix + entry.prefab.name);
        }

        return keys;
    }

    /// <summary>
    /// 清除所有 FishFound_* 图鉴标记。
    /// </summary>
    public static void ClearAllFound()
    {
        var keys = CollectFoundKeys();

        // 存档里记录过的鱼种也要删旧标记：图鉴页/生成器可能因为热更换预制体、
        // 鱼种下架而扫不到它的 key，残留标记会在下次读档被 MigrateLegacyFoundMarks 灌回图鉴。
        foreach (string name in GameStats.GetSeenFishSnapshot())
            if (!string.IsNullOrEmpty(name)) keys.Add(FoundPrefix + name);

        foreach (var k in keys) PlayerPrefs.DeleteKey(k);
        s_registeredKeys.Clear();
        PlayerPrefs.Save();
        Debug.Log($"[FishJournalPage] 已清除 {keys.Count} 个 FishFound_* 图鉴标记");
    }

    // 旧标记迁移只许成功一次：迁完后写这个标记，之后图鉴只认 save.json 的 seenFish。
    // 否则清档（或一键打包清空 save.json）后残留的 FishFound_* 会在每次读档被重新并回
    // GameStats.seenFish，图鉴又亮回清档前的样子（= 清除记录没生效）。
    const string MigratedKey = "FishFound_MigratedV1";

    /// <summary>
    /// 旧存档迁移：把 PlayerPrefs 里的 FishFound_* 旧解锁标记并入 GameStats.seenFish，
    /// 让老玩家读档后图鉴里已经见过的鱼直接是亮的。
    /// 只认当前图鉴页/珊瑚生成器里真实存在的鱼种，且必须有实际标记（不会凭空点亮）；
    /// 只登记图鉴、不解锁 Steam 成就。仅在首次运行时执行一次，之后以存档为准。
    /// </summary>
    /// <returns>本次新并入的鱼种数量。</returns>
    public static int MigrateLegacyFoundMarks()
    {
        if (PlayerPrefs.GetInt(MigratedKey, 0) == 1) return 0;   // 已迁移过：不再读旧标记

        int migrated = 0;
        foreach (string fullKey in CollectFoundKeys())
        {
            if (fullKey.Length <= FoundPrefix.Length) continue;
            if (PlayerPrefs.GetInt(fullKey, 0) != 1) continue;

            string key = fullKey.Substring(FoundPrefix.Length);
            if (GameStats.HasSeenFish(key)) continue;   // 存档里已有，跳过（去重）

            GameStats.MarkFishSeen(key);
            鱼运动.RegisterFish(key);   // 同步另一份图鉴登记（详情/搬家面板的颜色判定用）
            migrated++;
        }

        if (migrated > 0)
            Debug.Log($"[FishJournalPage] 旧图鉴标记迁移：{migrated} 种鱼并入已见列表");

        // 无论有没有迁出东西都记为“已迁移”，避免之后残留/新建的旧标记再把图鉴点亮
        PlayerPrefs.SetInt(MigratedKey, 1);
        PlayerPrefs.Save();
        return migrated;
    }

    void Reset() { AutoBind(); Refresh(); }
    void OnValidate() { AutoBind(); Refresh(); }
    void OnEnable()
    {
        HotUpdateManager.Applied += Refresh;
        HoverTooltip.OnHoverEnter -= 悬停提层;
        HoverTooltip.OnHoverEnter += 悬停提层;
        HoverTooltip.OnHoverExit -= 悬停还原层级;
        HoverTooltip.OnHoverExit += 悬停还原层级;
        缓存卡片基准();
        AutoBind();
        Refresh();
    }
    void OnDisable()
    {
        HotUpdateManager.Applied -= Refresh;
        HoverTooltip.OnHoverEnter -= 悬停提层;
        HoverTooltip.OnHoverExit -= 悬停还原层级;
        还原层级(卡片父级);          // 悬停中被隐藏（翻页/关面板）也要把鱼格层级还回去
    }
    void Start()   { AutoBind(); Refresh(); }

    void AutoBind()
    {
        // 鱼图：Inspector 里已手动绑定且确实属于本格时，绝不重新查找；
        // 只有为空、被销毁、或明显绑到了别的格子（如误拖 3页/鱼4 的 Image）时，
        // 才回退到本格自己的 Image（结构：Image 在 鱼N 节点，本组件在 鱼N/容器）。
        if (!属于本格(fishImage)) fishImage = 本格鱼图();
        if (probabilityText == null) probabilityText = FindTmp(new[] { "概率", "几率" });
        if (stayTimeText == null)    stayTimeText    = FindTmp(new[] { "停留", "存在" });
        if (catchTimeText == null)   catchTimeText   = FindTmp(new[] { "捕鱼", "筑宝", "掉宝", "掉落" });
        if (dropItemImage == null)   dropItemImage   = FindImg(new[] { "掉落", "物品" });
        if (pageNumberText == null)  pageNumberText  = FindTmp(new[] { "页数", "页码" });
        if (pageNumberText == null)
        {
            Transform t = transform.Find("页数");
            if (t != null) pageNumberText = t.GetComponent<TextMeshProUGUI>();
        }
        if (pageNumberText != null)
        {
            var m = Regex.Match(gameObject.name, @"\d+");
            if (m.Success) pageNumberText.text = m.Value;
        }
    }

    /// <summary>
    /// 判断 fishImage 是否属于本格：本格节点是父级（鱼N），
    /// Image 允许挂在鱼N 自身或其子节点（不含别的鱼N）。
    /// 没有父级结构时不做限制，保留原有绑定。
    /// </summary>
    bool 属于本格(Image img)
    {
        if (img == null) return false;
        Transform 本格 = transform.parent;
        if (本格 == null) return true;
        return img.transform == 本格 || img.transform.IsChildOf(本格);
    }

    /// <summary>本格自己的鱼图：优先 鱼N 节点上的 Image，再退回本组件所在节点。</summary>
    Image 本格鱼图()
    {
        Transform 本格 = transform.parent;
        if (本格 != null)
        {
            Image img = 本格.GetComponent<Image>();
            if (img != null) return img;
        }
        return GetComponent<Image>();
    }

    TextMeshProUGUI FindTmp(string[] kws)
    {
        for (int i = 0; i < transform.childCount; i++)
        {
            var hit = FindTmpDeep(transform.GetChild(i), kws);
            if (hit != null) return hit;
        }
        return null;
    }
    static TextMeshProUGUI FindTmpDeep(Transform t, string[] kws)
    {
        foreach (var kw in kws)
            if (t.name.Contains(kw))
            {
                var tmp = t.GetComponent<TextMeshProUGUI>();
                if (tmp != null) return tmp;
                tmp = t.GetComponentInChildren<TextMeshProUGUI>(true);
                if (tmp != null) return tmp;
            }
        for (int i = 0; i < t.childCount; i++)
        {
            var hit = FindTmpDeep(t.GetChild(i), kws);
            if (hit != null) return hit;
        }
        return null;
    }
    Image FindImg(string[] kws)
    {
        for (int i = 0; i < transform.childCount; i++)
        {
            var hit = FindImgDeep(transform.GetChild(i), kws);
            if (hit != null) return hit;
        }
        return null;
    }
    static Image FindImgDeep(Transform t, string[] kws)
    {
        foreach (var kw in kws)
            if (t.name.Contains(kw))
            {
                var img = t.GetComponent<Image>();
                if (img != null) return img;
                img = t.GetComponentInChildren<Image>(true);
                if (img != null) return img;
            }
        for (int i = 0; i < t.childCount; i++)
        {
            var hit = FindImgDeep(t.GetChild(i), kws);
            if (hit != null) return hit;
        }
        return null;
    }

    public void Refresh()
    {
        if (fishPrefab == null) { ClearAll(); return; }

        // 有热更版本时按远端预制体展示贴图/寿命/掉宝时间
        GameObject displayPrefab = HotUpdateManager.ResolvePrefab(fishPrefab);
        HotUpdateManager.ApplyFishConfig(displayPrefab);
        鱼运动 fish = displayPrefab.GetComponent<鱼运动>();
        if (fish == null) { ClearAll(); return; }

        ApplyReadableStatLayout();

        string key = fishPrefab.name;
        bool found = IsFound(key);

        // ========== 鱼图 ==========
        if (fishImage != null)
        {
            // 不管有没有发现，sprite 都设成鱼的图（保证有图可显示/变黑）
            Sprite 图 = fish.fishSprite;
            if (图 == null)
            {
                // fishSprite 没填时回退到预制体自带的 SpriteRenderer 首帧，
                // 避免沿用可能被别格写脏的 sprite（如 3页/鱼4 被 2页/鱼4 覆盖）。
                SpriteRenderer sr = displayPrefab.GetComponentInChildren<SpriteRenderer>(true);
                if (sr != null) 图 = sr.sprite;
            }
            if (图 != null)
                fishImage.sprite = 图;
            else if (fishImage.sprite == null)
                fishImage.enabled = false;

            // 发现了：正常颜色；没发现：纯黑
            fishImage.color = found ? Color.white : Color.black;

            Debug.Log($"[FishJournalPage] {gameObject.name} → 鱼预制体={key} → found={found} → fishImage.color={(found ? "白" : "黑")}");
        }

        // ========== 停留时间 ==========
        if (stayTimeText != null)
            stayTimeText.text = fish.destroyTime <= 0f ? "∞" : $"{Mathf.RoundToInt(fish.destroyTime)}s";

        // ========== 掉宝时间 ==========
        if (catchTimeText != null)
            catchTimeText.text = $"{Mathf.RoundToInt(fish.dropInterval)}s";

        // ========== 掉落物图片 ==========
        if (dropItemImage != null)
        {
            Sprite drop = null;
            if (fish.itemPrefab != null)
            {
                var sr = fish.itemPrefab.GetComponent<SpriteRenderer>();
                if (sr != null) drop = sr.sprite;
                if (drop == null)
                {
                    var img = fish.itemPrefab.GetComponent<Image>();
                    if (img != null) drop = img.sprite;
                }
                if (drop == null) drop = fish.itemPrefab.GetComponentInChildren<Image>(true)?.sprite;
            }
            dropItemImage.sprite = drop;
            dropItemImage.enabled = drop != null;
            // 掉落物不做解锁隐藏/变黑：未解锁也照常显示（只有鱼本体走上面的黑白表现）
            dropItemImage.color = Color.white;
        }

        // ========== 出现概率 ==========
        if (probabilityText != null && spawner != null)
        {
            HotUpdateManager.ApplyToSpawner(spawner);
            var entries = spawner.GetSpawnEntries();
            float total = 0f, mine = 0f;
            foreach (var e in entries)
            {
                if (e.prefab == null) continue;
                total += e.weight;
                var ef = e.prefab.GetComponent<鱼运动>();
                if (e.prefab.name == fishPrefab.name
                    || (ef != null && ef.fishName == fish.fishName))
                    mine += e.weight;
            }
            float pct = total > 0f ? mine / total * 100f : 0f;
            probabilityText.text = $"{Mathf.RoundToInt(pct)}%";
        }
        else if (probabilityText != null)
        {
            probabilityText.text = "";
        }
    }

    void ClearAll()
    {
        if (fishImage != null) { fishImage.sprite = null; fishImage.enabled = false; fishImage.color = Color.white; }
        if (probabilityText != null) probabilityText.text = "";
        if (stayTimeText != null)    stayTimeText.text = "";
        if (catchTimeText != null)   catchTimeText.text = "";
        if (dropItemImage != null) { dropItemImage.sprite = null; dropItemImage.enabled = false; dropItemImage.color = Color.white; }
    }

    Image m_statCard;

    // ===== 悬停信息卡：锁死在本格正下方 + 悬停时提到本页最上层 =====
    // 图鉴 32 格的气泡卡是「容器/Image」这一层（三行文字共用一张 250x400 卡）。
    // 卡片本体在设计值上是“鱼格中心 + (-4.8,-290.8)”，运行时一律锁回设计值：
    // 旧数值重排、HoverTooltip 的悬停钉住、页面下落动画都可能把这一层改走。
    RectTransform 卡片;
    RectTransform 卡片父级;
    Vector2 卡片基准位置;
    Vector3 卡片基准缩放;
    Vector3 父级基准本地位置;
    Vector3 父级基准缩放;
    int 悬停前层级 = -1;

    void 缓存卡片基准()
    {
        if (卡片 != null) return;
        Transform img = transform.Find("Image");          // 容器/Image = 三行文字共用的气泡卡
        if (img == null) return;
        卡片 = img as RectTransform;
        卡片父级 = transform as RectTransform;
        if (卡片 != null) { 卡片基准位置 = 卡片.anchoredPosition; 卡片基准缩放 = 卡片.localScale; }
        if (卡片父级 != null)
        {
            // 「容器」此刻可能已被 HoverTooltip 按 1/m 补偿过（悬停中重新激活时），
            // 乘回 m 才是场景设计值；鱼格本身没缩放时 m=1，等于直接读设计值。
            float m = 鱼格缩放();
            父级基准本地位置 = 卡片父级.localPosition * m;
            父级基准缩放 = 卡片父级.localScale * m;
        }
    }

    /// <summary>本格「鱼N」当前的悬停放大倍数（设计值 1，悬停时 HoverTooltip 会写到 hoverScale）。</summary>
    float 鱼格缩放()
    {
        Transform 鱼格 = transform.parent;
        if (鱼格 == null) return 1f;
        float m = 鱼格.localScale.x;
        return m > 0.0001f ? m : 1f;
    }

    void LateUpdate()
    {
        if (!卡面吸附 || !Application.isPlaying) return;
        缓存卡片基准();
        if (卡片 == null || 卡片父级 == null) return;
        if (!卡片.gameObject.activeInHierarchy) return;   // 卡片未显示（未悬停）时不动

        // 卡片本体（容器/Image）：只在被搬走时才写回设计值，避免每帧无谓写入
        if (卡片.anchoredPosition != 卡片基准位置) 卡片.anchoredPosition = 卡片基准位置;
        if (卡片.localScale != 卡片基准缩放) 卡片.localScale = 卡片基准缩放;

        var bg = 卡片.GetComponent<Image>();
        if (bg != null && !bg.enabled) bg.enabled = true;  // 旧数值重排会关掉气泡底图

        // 「容器」刚性贴住本格鱼格：按 1/m 反向补偿鱼格悬停放大的 m 倍。
        //   世界尺寸 = m × (设计 ÷ m) = 设计（卡片永远是 250x400，不会被放大 1.1）
        //   世界位置 = 鱼格当前位置 + 设计偏移（0,-6.4），随页面下落动画一起走
        // 这样 HoverTooltip 把世界坐标冻在半空、旧数值重排把卡片搬到 (118,190)，
        // 都会被这一帧的写回覆盖 → 8 页 32 格严格贴在自己格子正下方。
        float m = 鱼格缩放();
        Vector3 期望缩放 = 父级基准缩放 / m;
        Vector3 期望位置 = 父级基准本地位置 / m;
        if (卡片父级.localScale != 期望缩放) 卡片父级.localScale = 期望缩放;
        if (卡片父级.localPosition != 期望位置) 卡片父级.localPosition = 期望位置;
    }

    void 悬停提层(HoverTooltip t)
    {
        if (t == null || 卡片父级 == null) return;
        if (t.transform != transform.parent) return;      // 只认本格「鱼N」上的悬停
        if (悬停前层级 < 0) 悬停前层级 = transform.parent.GetSiblingIndex();
        transform.parent.SetAsLastSibling();              // 卡片不再被后绘制的鱼格/珊瑚图像盖住
    }

    void 悬停还原层级(HoverTooltip t)
    {
        if (t == null || 卡片父级 == null) return;
        if (t.transform != transform.parent) return;
        还原层级(卡片父级);
    }

    void 还原层级(RectTransform 父级)
    {
        if (父级 == null || 悬停前层级 < 0) return;
        var 页 = 父级.parent;
        int max = 页 != null ? 页.childCount - 1 : 悬停前层级;
        父级.SetSiblingIndex(Mathf.Clamp(悬停前层级, 0, max));
        悬停前层级 = -1;
    }

    /// <summary>
    /// 图鉴里的“出现概率 / 停留时间 / 掉宝时间”原本是三个独立小气泡，挂在鱼格正下方。
    /// 三个气泡的底图是浅色的『气泡框』贴图，而数值文字是白色，叠在一起几乎看不见；
    /// 而且它们位于图鉴页面的下边缘之外，悬停鱼格时也容易被窗口/页面裁掉。
    /// 这里在运行时把三块气泡收进鱼格右上方的一张深色卡片里（文字保持白色），
    /// 已经按美术设计改成“三行共用一张卡片”的格子（鱼格4）保持原样不动。
    /// 只在运行时生效，不改场景/预制体资产。
    /// </summary>
    void ApplyReadableStatLayout()
    {
        if (!Application.isPlaying) return;
        // 图鉴 32 格已统一成“三行共用一张 250x400 气泡卡”，这 32 格必须严格贴在各自鱼格正下方，
        // 绝不能再走旧版“三块独立气泡”重排（旧版会把卡片搬到鱼格右上 (118,190) 并关掉气泡底图）。
        if (!启用旧数值重排) return;

        Transform pProb  = probabilityText != null ? probabilityText.transform.parent : null;
        Transform pStay  = stayTimeText    != null ? stayTimeText.transform.parent    : null;
        Transform pCatch = catchTimeText   != null ? catchTimeText.transform.parent   : null;

        // 三行共用同一个父节点 = 已经是卡片式布局，保留美术设定
        if (pProb != null && pProb == pStay && pProb == pCatch) return;

        EnsureStatCard();

        LayoutStatGroup(pProb,  new Vector2(118f, 190f));
        LayoutStatGroup(pStay,  new Vector2(118f, 128f));
        LayoutStatGroup(pCatch, new Vector2(118f, 66f));
    }

    void EnsureStatCard()
    {
        if (m_statCard != null) return;

        Transform t = transform.Find("数值卡片");
        if (t != null) m_statCard = t.GetComponent<Image>();
        if (m_statCard != null) return;

        var go = new GameObject("数值卡片", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(transform, false);
        go.transform.SetAsFirstSibling();   // 画在三块数值文字后面

        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(168f, 200f);
        rt.anchoredPosition = new Vector2(118f, 128f);

        m_statCard = go.GetComponent<Image>();
        m_statCard.sprite = null;
        m_statCard.color = new Color(0.07f, 0.13f, 0.22f, 0.92f);
        m_statCard.raycastTarget = false;
    }

    static void LayoutStatGroup(Transform group, Vector2 position)
    {
        if (group == null) return;

        var rt = group as RectTransform;
        if (rt != null) rt.anchoredPosition = position;

        // 浅色气泡底图会盖住白色文字，统一关掉，改由深色卡片提供背景
        var bg = group.GetComponent<Image>();
        if (bg != null) bg.enabled = false;
    }
}
