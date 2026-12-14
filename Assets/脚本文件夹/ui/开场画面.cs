using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 开场画面（不再播视频）：透明背景的片头图 → 淡出 → 气泡自下涌起铺满 → 收幕进游戏。
///
/// 几条硬性约束（都是玩家反馈出来的）：
///   1. 不铺黑底：窗口是透明的桌面宠物，开场只画图，别的地方保持透明；
///   2. 图不能占大半屏：边长上限 = 窗口短边 × 44%，只占屏幕中间一小块；
///   3. 必须自己结束：纯计时推进（unscaled），不依赖读档/教程就绪，最长 4.5 秒强制收场，
///      以前那版卡在「等 初始教程UI.已判定 + 首次读档完成」上，最长能挂 20 秒；
///   4. 不能挡拖动：所有图形 raycastTarget 全关，DesktopWindowController 的窗口拖动照常生效；
///   5. 结束后给一次操作提示（拖动 / 滚轮缩放），玩家反馈"不知道能缩放"。
///
/// 换图：编辑器里读 Assets/预制体/片头图片（或素材目录里名字带 海报/片头/开场 的 png），
/// 打包版读 StreamingAssets/开头图/ 下的 png；都找不到就跳过开场（绝不黑屏卡住）。
/// </summary>
public static class 开场画面
{
    /// <summary>播放期间为 true，世界点击入口用它屏蔽误操作。</summary>
    public static bool 播放中 { get; private set; }

    internal static void 设为播放中(bool v) { 播放中 = v; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void 启动()
    {
        try
        {
            关闭场景残留视频();

            string 来源;
            Sprite 图 = 载入片头图(out 来源);
            if (图 == null)
                Debug.LogWarning("[开场画面] 没找到片头图片，跳过开场直接进入游戏（提示仍会显示）");

            播放中 = 图 != null;
            GameObject go = new GameObject("[开场画面]");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<开场画面播放器>().开始(图, 来源);
        }
        catch (Exception e)
        {
            播放中 = false;
            Debug.LogWarning($"[开场画面] 启动失败，已跳过开场：{e.Message}");
        }
    }

    /// <summary>
    /// 场景根上还挂着一个叫「开头视频」的物体，自带 VideoPlayer（PlayOnAwake + 直出音频），
    /// 播的是 Assets/素材/11月27日 (1)(1).mp4。开场视频脚本删掉后它还在自己播：
    /// 玩家听到的"片头那段音乐"就是它，跟 BGM 没关系。这里在进入第一帧前掐掉并销毁。
    /// </summary>
    static void 关闭场景残留视频()
    {
        try
        {
            UnityEngine.Video.VideoPlayer[] 视频 = UnityEngine.Object.FindObjectsOfType<UnityEngine.Video.VideoPlayer>(true);
            for (int i = 0; i < 视频.Length; i++)
            {
                UnityEngine.Video.VideoPlayer v = 视频[i];
                if (v == null) continue;
                string 名 = v.gameObject.name;
                if (v.audioTrackCount > 0) v.SetDirectAudioMute(0, true);
                v.audioOutputMode = UnityEngine.Video.VideoAudioOutputMode.None;
                v.playOnAwake = false;
                v.Stop();
                v.enabled = false;
                Debug.Log($"[开场画面] 已关掉场景里残留的 VideoPlayer（物体「{名}」，clip={(v.clip != null ? v.clip.name : "无")}）：开场只有图片+气泡，不再放视频/mp4 音轨");
                UnityEngine.Object.Destroy(v.gameObject);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[开场画面] 关闭残留视频失败：{e.Message}");
        }
    }

    // ==================== 片头图查找 ====================

    static readonly string[] 文件名关键词 =
    {
        "海报", "片头", "开场", "标题", "宣传", "title", "Title", "logo", "Logo", "opening"
    };

    static Sprite 载入片头图(out string 来源)
    {
        来源 = null;
        foreach (string 路径 in 候选图片())
        {
            Sprite s = 从文件载入(路径);
            if (s != null)
            {
                来源 = 路径;
                return s;
            }
        }
        return null;
    }

    static IEnumerable<string> 候选图片()
    {
#if UNITY_EDITOR
        // 编辑器 Play 直接读工程目录：换成新图后立刻生效，不用重新打包
        string 工程 = Application.dataPath;
        string p = 最新图片(Path.Combine(工程, "预制体/片头图片"), false);
        if (p != null) yield return p;
        p = 最新图片(Path.Combine(工程, "素材"), true);
        if (p != null) yield return p;
        p = 最新图片(Path.Combine(工程, "素材/UI"), true);
        if (p != null) yield return p;
#endif
        // 打包版：StreamingAssets 是唯一能在运行时读到原图的地方
        string 流 = Application.streamingAssetsPath;
        foreach (string 名 in new[] { "开头图", "片头", "开场" })
        {
            string q = 最新图片(Path.Combine(流, 名), false);
            if (q != null) yield return q;
        }
    }

    static string 最新图片(string 目录, bool 需关键词)
    {
        try
        {
            if (string.IsNullOrEmpty(目录) || !Directory.Exists(目录)) return null;

            string 最新 = null;
            DateTime 最新时间 = DateTime.MinValue;
            foreach (string f in Directory.GetFiles(目录))
            {
                string 扩展 = Path.GetExtension(f).ToLowerInvariant();
                if (扩展 != ".png" && 扩展 != ".jpg" && 扩展 != ".jpeg") continue;
                if (需关键词 && !像片头图(Path.GetFileNameWithoutExtension(f))) continue;

                DateTime 时间 = File.GetLastWriteTime(f);
                if (时间 > 最新时间) { 最新时间 = 时间; 最新 = f; }
            }
            return 最新;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[开场画面] 扫描目录失败（{目录}）：{e.Message}");
            return null;
        }
    }

    static bool 像片头图(string 名)
    {
        if (string.IsNullOrEmpty(名)) return false;
        for (int i = 0; i < 文件名关键词.Length; i++)
            if (名.IndexOf(文件名关键词[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    static Sprite 从文件载入(string 路径)
    {
        try
        {
            if (string.IsNullOrEmpty(路径) || !File.Exists(路径)) return null;

            byte[] 数据 = File.ReadAllBytes(路径);
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(数据))
            {
                UnityEngine.Object.Destroy(tex);
                Debug.LogWarning($"[开场画面] 解码失败，跳过：{路径}");
                return null;
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            Sprite s = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f),
                                     100f, 0u, SpriteMeshType.FullRect);
            s.name = Path.GetFileName(路径);
            Debug.Log($"[开场画面] 载入片头图 {路径} ({tex.width}x{tex.height})");
            return s;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[开场画面] 读图失败（{路径}）：{e.Message}");
            return null;
        }
    }
}

/// <summary>
/// 开场三段（严格串行，互不重叠）：
///   段1 文字：加载期，先出文字（淡入 → 停留 → 淡出），时长可配置，期间做资源准备
///   段2 气泡：自下涌起 → 铺满悬停
///   段3 收幕：气泡淡出 → 场景出现          → 结束后显示操作提示
/// </summary>
public class 开场画面播放器 : MonoBehaviour
{
    // 段1（文字 / 加载期）：时长可配置，PlayerPrefs["开场文字段秒"] 可覆盖
    public static float 文字段时长秒 = 2.4f;
    const float 文字淡入 = 0.30f;
    const float 文字淡出 = 0.28f;
    const float 文字段下限 = 1.2f;
    const float 文字段上限 = 8f;
    // 段2（气泡）
    const float 气泡涌秒 = 0.90f;    // 气泡段内：起涌时长
    const float 气泡悬停 = 0.60f;    // 气泡段内：涌满后铺屏停留，之后才收幕
    // 段3（收幕）
    const float 收幕时长 = 0.52f;    // 气泡淡出 → 场景出现
    // 段1 的主画面：宣传海报（Assets/预制体/片头图片/宣传海报.png；打包版读 StreamingAssets/开头图/片头.png）
    static bool 显示海报 = true;
    const float 气泡生成率 = 85f;
    const float 提示停留 = 4.2f;
    const int 池容量 = 110;          // 预热期一次性建完，播放期不再 Instantiate
    const int 单帧最多发射 = 8;      // 单帧峰值上限：低帧率时把生成量摊到后续几帧（8 个只赋值不建对象，开销可忽略）
    const int 预热帧数 = 2;          // 首批绘制至少先空跑两帧，把贴图上传/批次建好

    // 三段时间之和 + 2s 掉帧余量
    float 总上限 { get { return 文字段时长秒 + 气泡涌秒 + 气泡悬停 + 收幕时长 + 2f; } }

    enum 段 { 文字, 气泡, 收幕 }

    class 气泡
    {
        public RectTransform rect;
        public Image img;
        public Vector2 位置;
        public Vector2 速度;
        public float 直径;
        public float 寿命;
        public float 年龄;
        public float 摆动;
        public float 摆动频率;
        public float 相位;
        public float 透明度;
        public float 膨胀;
        public bool 使用中;
    }

    Canvas 画布;
    Camera 画布相机;
    RectTransform 根;
    Image 片头图;                 // 段1 的主画面：宣传海报
    Sprite 片头图资源;
    string 图片来源;
    Sprite[] 气泡贴图 = new Sprite[0];
    readonly List<气泡> 池 = new List<气泡>();

    TextMeshProUGUI 提示文字;

    段 当前段 = 段.文字;
    float 阶段时间;      // 当前段内的计时
    float 总时间;        // 从文字出现开始的总计时（仅用于日志/上限）
    float 图片出现实时;  // 段1 第一帧上屏的真实时刻，用来保证"真的被看见"
    float 提示时间;
    float 生成累计;
    bool 开场结束;
    bool 提示已结束;
    bool 已开始计时;
    bool 已记录等待;
    int 预热帧;
    float 启动时刻;
    Camera 场景相机;
    int 原相机遮罩;
    bool 场景已隐藏;
    const int UI层 = 5;

    public void 开始(Sprite 图, string 来源)
    {
        片头图资源 = 图;
        图片来源 = 来源;

        // 段1 时长可配置（StreamingAssets 之外的运行期配置入口，改完下一次开场直接生效）
        文字段时长秒 = Mathf.Clamp(PlayerPrefs.GetFloat("开场文字段秒", 文字段时长秒), 文字段下限, 文字段上限);

        // —— 段1 是加载期：下面这些都是"加载"，全部发生在文字挂着的时候 ——
        建画布();
        场景相机 = 画布相机 != null ? 画布相机 : Camera.main;
        隐藏场景();                  // 段1/段2 不显示塔/水/鱼，场景等气泡收幕后才出现
        隐藏普通UI(true);            // 段1/段2 也不显示游戏界面 UI（面板/按钮/提示），开场画布除外
        if (显示海报) 建片头图();
        气泡贴图 = 载入气泡贴图();   // 先拿到贴图，气泡池建的时候就把 sprite 定死，播放期不再换图
        建气泡池();
        预生成提示();                // 提示的字体/字形在加载期就烘好，避免收尾那一刻掉帧

        阶段时间 = 0f;
        总时间 = 0f;
        当前段 = 段.文字;
        启动时刻 = Time.realtimeSinceStartup;

        Debug.Log($"[开场画面] 开始：海报={(显示海报 ? (来源 ?? "无") : "不显示（画面内容待定）")} " +
                  $"画布={(画布 != null ? 画布.renderMode.ToString() : "无")} " +
                  $"相机={(画布 != null && 画布.worldCamera != null ? 画布.worldCamera.name : "空")} " +
                  $"文字段={文字段时长秒:F2}s 气泡贴图={气泡贴图.Length} 池={池.Count}");
    }

    // ==================== 构建 ====================

    void 建画布()
    {
        GameObject go = new GameObject("[开场画面画布]", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        go.layer = 5;   // Unity UI
        go.transform.SetParent(transform, false);

        画布 = go.GetComponent<Canvas>();
        // 优先用窗口控制器正在渲染到 RT 的那台相机，保证开场画面一定进得了 RT
        Camera cam = null;
        DesktopWindowController 窗口 = DesktopWindowController.实例;
        if (窗口 != null) cam = 窗口.zoomCamera;
        if (cam == null) cam = Camera.main != null ? Camera.main : FindObjectOfType<Camera>();
        画布相机 = cam;
#if UNITY_EDITOR
        // 编辑器里场景 UI 是 Overlay，这里保持一致，否则会被场景面板盖住
        画布.renderMode = RenderMode.ScreenSpaceOverlay;
#else
        // 打包版相机渲染到 RT：Overlay 不会进 RT，必须用 ScreenSpaceCamera
        if (cam != null)
        {
            画布.renderMode = RenderMode.ScreenSpaceCamera;
            画布.worldCamera = cam;
            画布.planeDistance = Mathf.Max(1f, cam.farClipPlane * 0.9f);
            cam.cullingMask |= (1 << go.layer);
        }
        else
        {
            画布.renderMode = RenderMode.ScreenSpaceOverlay;
        }
#endif
        画布.sortingOrder = 32767;
        SortingLayer[] layers = SortingLayer.layers;
        if (layers != null && layers.Length > 0) 画布.sortingLayerID = layers[layers.Length - 1].id;

        CanvasScaler scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;   // 1 画布单位 = 1 屏幕/RT 像素
        scaler.referencePixelsPerUnit = 100f;

        根 = go.GetComponent<RectTransform>();
        Canvas.ForceUpdateCanvases();   // 立刻拿到 rect，第一帧就能算尺寸
    }

    void 建片头图()
    {
        GameObject go = new GameObject("片头图", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(根, false);

        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;

        片头图 = go.GetComponent<Image>();
        片头图.sprite = 片头图资源;
        片头图.preserveAspect = true;
        片头图.raycastTarget = false;   // 不挡窗口拖动
        片头图.color = new Color(1f, 1f, 1f, 0f);
        布局片头图();

        if (片头图资源 == null) go.SetActive(false);
    }

    /// <summary>尺寸上限：短边 44%（横图再按 50% 窗宽、46% 窗高兜一层），保证只占屏幕中间一小块。</summary>
    void 布局片头图()
    {
        if (片头图 == null || 片头图.sprite == null || 根 == null) return;

        Vector2 画布尺寸 = 根.rect.size;
        if (画布尺寸.x < 4f || 画布尺寸.y < 4f)
        {
            // 画布还没排版（首帧）时的兜底：按屏幕像素 / 缩放系数反推，避免图被算成 0×0 而看不见
            float sf = 画布 != null && 画布.scaleFactor > 0.01f ? 画布.scaleFactor : 1f;
            画布尺寸 = new Vector2(Screen.width, Screen.height) / sf;
        }
        if (画布尺寸.x < 4f || 画布尺寸.y < 4f) return;

        Rect r = 片头图.sprite.rect;
        float 宽高比 = r.width / Mathf.Max(1f, r.height);

        float 上限 = Mathf.Min(画布尺寸.x, 画布尺寸.y) * 0.44f;
        float 宽, 高;
        if (宽高比 >= 1f) { 宽 = 上限; 高 = 上限 / 宽高比; }
        else { 高 = 上限; 宽 = 上限 * 宽高比; }

        float 限高 = 画布尺寸.y * 0.46f;
        if (高 > 限高) { 高 = 限高; 宽 = 高 * 宽高比; }
        float 限宽 = 画布尺寸.x * 0.50f;
        if (宽 > 限宽) { 宽 = 限宽; 高 = 宽 / 宽高比; }

        Vector2 目标 = new Vector2(宽, 高);
        if ((片头图.rectTransform.sizeDelta - 目标).sqrMagnitude > 0.5f)
            片头图.rectTransform.sizeDelta = 目标;
    }

    void 建气泡池()
    {
        // 预热式建池：这一整段都发生在“等窗口上屏”的空档里（看不见），目的是把以后每帧才做的
        // 一次性开销提前付掉：
        //   1. 110 个 UI Image 的 GameObject/组件创建；
        //   2. sprite 一次性绑定好（播放期绝不换图，避免 canvas 重新分批）；
        //   3. 全部保持在 active + alpha 0，让图形/材质/贴图在空档帧里就完成首次绘制与上传。
        // 之后播放期只改 anchoredPosition / sizeDelta / color，不再 SetActive、不再换 sprite，
        // 气泡冒出来那一下就没有“首次创建 + 首次绘制 + 重新分批”的峰值了。
        Vector2 画布尺寸 = 根 != null ? 根.rect.size : Vector2.zero;
        if (画布尺寸.x < 4f || 画布尺寸.y < 4f)
            画布尺寸 = new Vector2(Screen.width, Screen.height);

        for (int i = 0; i < 池容量; i++)
        {
            GameObject go = new GameObject("气泡", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(根, false);

            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);

            Image img = go.GetComponent<Image>();
            img.raycastTarget = false;
            img.color = new Color(1f, 1f, 1f, 0f);
            if (气泡贴图.Length > 0) img.sprite = 气泡贴图[i % 气泡贴图.Length];

            // 摆进可见区域（alpha=0，看不见），但确保这几帧真的被绘制一次：贴图上传、批次合并都在空档里完成。
            // 用和正式发射一致的尺寸范围，避免首帧出现新的批次/顶点规模。
            float 直径 = Mathf.Min(画布尺寸.x, 画布尺寸.y) * UnityEngine.Random.Range(0.035f, 0.115f);
            rt.sizeDelta = Vector2.one * 直径;
            rt.anchoredPosition = new Vector2(UnityEngine.Random.Range(-0.45f, 0.45f) * 画布尺寸.x,
                                              UnityEngine.Random.Range(-0.45f, 0.45f) * 画布尺寸.y);

            池.Add(new 气泡 { rect = rt, img = img });
        }
    }

    static Sprite[] 载入气泡贴图()
    {
        string[] 候选 = { "Effects/气泡2", "Effects/挂坠转场/bubble" };
        List<Sprite> 结果 = new List<Sprite>();
        for (int i = 0; i < 候选.Length; i++)
        {
            Sprite s = Resources.Load<Sprite>(候选[i]);
            if (s == null)
            {
                Texture2D t = Resources.Load<Texture2D>(候选[i]);
                if (t != null)
                    s = Sprite.Create(t, new Rect(0f, 0f, t.width, t.height), new Vector2(0.5f, 0.5f),
                                      100f, 0u, SpriteMeshType.FullRect);
            }
            if (s != null) 结果.Add(s);
        }
        if (结果.Count == 0) Debug.LogWarning("[开场画面] 没找到气泡贴图，过渡只剩文字段直接收场");
        return 结果.ToArray();
    }

    // ==================== 时间轴（严格三段，不重叠） ====================

    void Update()
    {
        float dt = Time.unscaledDeltaTime;

        if (!开场结束)
        {
            // 隐形窗口（还没上屏）里先把世界渲染的一次性开销付掉，别留到段3 恢复场景那一帧
            预热世界渲染();

            // 关键：打包版要等窗口真正上屏（ULW 起来，约第 3 帧）才开始计时。
            // 之前从 AfterSceneLoad 就开始跑，启动帧又特别长，等第一帧上屏时图已经淡出完了 → 玩家什么都看不到。
            if (!窗口已呈现()) return;

            同步画布相机();
            布局片头图();
            隐藏普通UI(false);   // 开场期间新冒出来的 Canvas 也一并藏掉（0.3s 扫一次）

            阶段时间 += dt;
            总时间 += dt;

            // 帧耗时：段2→段3 的"气泡切场景"卡顿就靠这条日志定位（哪一帧、哪一段、多长）
            if (总时间 > 0.1f && dt * 1000f > 25f)
                Debug.Log($"[开场画面] 掉帧 {dt * 1000f:F0} ms（段={当前段} 段内={阶段时间:F2}s 总={总时间:F2}s 帧={Time.frameCount}）");

            按段推进(dt);

            if (!开场结束 && 总时间 >= 总上限)
            {
                Debug.LogWarning($"[开场画面] 超过总上限 {总上限}s，强制收场（当前段={当前段}）");
                结束开场(true);
            }
            return;
        }

        if (!提示已结束) 更新提示(dt);
        if (提示已结束) Destroy(gameObject);
    }

    /// <summary>逐段推进：图片段完整播完（含真实屏显下限）之后才切气泡段，气泡段收幕之后场景才出现。</summary>
    void 按段推进(float dt)
    {
        switch (当前段)
        {
            case 段.文字:
            {
                float 时长 = Mathf.Clamp(文字段时长秒, 文字段下限, 文字段上限);
                float 淡出开始 = 时长 - 文字淡出;
                float a = 1f;
                if (阶段时间 < 文字淡入) a = Mathf.Clamp01(阶段时间 / 文字淡入);
                else if (阶段时间 > 淡出开始) a = Mathf.Clamp01((时长 - 阶段时间) / 文字淡出);

                if (片头图 != null)
                {
                    片头图.color = new Color(1f, 1f, 1f, a);
                    float s = Mathf.Lerp(0.94f, 1f, Mathf.Clamp01(阶段时间 / 文字淡入));
                    片头图.rectTransform.localScale = new Vector3(s, s, 1f);
                }

                if (阶段时间 >= 时长)
                {
                    if (片头图 != null)
                    {
                        片头图.color = new Color(1f, 1f, 1f, 0f);
                        片头图.gameObject.SetActive(false);
                    }
                    Debug.Log($"[开场画面] 段1/文字 结束（总 {总时间:F2}s，时长 {时长:F2}s，海报已完全消失），段2/气泡 开始");
                    切段(段.气泡, null);
                }
                break;
            }

            case 段.气泡:
            {
                生成气泡(dt, 阶段时间);
                更新气泡(dt, 1f);
                // 涌起结束、铺满悬停的第一帧：气泡覆盖率最高，此刻把 UI 预开（alpha=0.01 不可见）
                 if (阶段时间 >= 气泡涌秒) 预热UI();
                if (阶段时间 >= 气泡涌秒 + 气泡悬停)
                {
                    Debug.Log($"[开场画面] 段2/气泡 结束（总 {总时间:F2}s，涌起 {气泡涌秒:F2}s + 铺满悬停 {气泡悬停:F2}s），段3/收幕 开始");
                    恢复场景();   // 场景在气泡收幕的这一刻才出现（气泡正盖在上面，不会突兀）
                    切段(段.收幕, null);
                }
                break;
            }

            case 段.收幕:
            {
                更新气泡(dt, Mathf.Clamp01(1f - 阶段时间 / 收幕时长));
                if (阶段时间 >= 收幕时长)
                {
                    Debug.Log($"[开场画面] 段3/收幕 结束（总 {总时间:F2}s），场景出现");
                    结束开场(false);
                }
                break;
            }
        }
    }

    void 切段(段 下一段, string 原因)
    {
        if (原因 != null)
            Debug.Log($"[开场画面] {当前段} → {下一段}（{原因}，总 {总时间:F2}s）");
        当前段 = 下一段;
        阶段时间 = 0f;
    }

    /// <summary>打包版相机渲染到 RT：相机参数（远裁剪面/平面距离）可能被游戏侧改动，每帧跟一次。</summary>
    void 同步画布相机()
    {
        if (画布 == null || 画布.renderMode != RenderMode.ScreenSpaceCamera) return;
        Camera cam = 画布相机 != null ? 画布相机 : 画布.worldCamera;
        if (cam == null) return;
        if (画布.worldCamera != cam) 画布.worldCamera = cam;
        float 目标 = Mathf.Max(1f, cam.farClipPlane * 0.9f);
        if (!Mathf.Approximately(画布.planeDistance, 目标)) 画布.planeDistance = 目标;
    }

    /// <summary>
    /// 等窗口上屏 + 预热帧。预热帧的作用：气泡池在 开始() 里就建好且保持在 active + alpha 0，
    /// 这几帧让这批 Image 的材质/贴图完成首次绘制与上传、canvas 批次也建好，
    /// 等时间轴开始时（气泡真正冒出来那一刻）就没有一次性开销了。
    /// 第一次真正"已呈现"时把时间轴归零并打一条可定位的日志。
    /// </summary>
    bool 窗口已呈现()
    {
        if (已开始计时) return true;

        预热帧++;

        DesktopWindowController 窗口 = DesktopWindowController.实例;
        bool 窗口好了 = 窗口 == null || 窗口.已开始呈现;

        // 兜底：窗口 3 秒还没上屏（透明管线初始化失败等）就照常播，绝不能把开场永远卡住
        bool 超时 = Time.realtimeSinceStartup - 启动时刻 > 3f;

        if ((!窗口好了 || 预热帧 < 预热帧数) && !超时)
        {
            if (!已记录等待 && !窗口好了)
            {
                已记录等待 = true;
                Debug.Log($"[开场画面] 等窗口上屏再开始计时（帧={Time.frameCount}）");
            }
            return false;
        }
        if (!窗口好了) Debug.LogWarning("[开场画面] 等了 3 秒窗口仍未上屏，直接开始计时");

        已开始计时 = true;
        // 时间轴从这里才归零：段1 拿到的是完整时长，不会被启动帧吃掉
        阶段时间 = 0f;
        总时间 = 0f;
        当前段 = 段.文字;
        图片出现实时 = Time.realtimeSinceStartup;
        布局片头图();

        Vector2 画布尺寸 = 根 != null ? 根.rect.size : Vector2.zero;
        Debug.Log($"[开场画面] 预热完成，窗口已上屏，段1/文字 开始（帧={Time.frameCount} 预热={预热帧}帧）：画布={画布.renderMode} " +
                  $"画布尺寸={画布尺寸} sf={画布.scaleFactor:F3} " +
                  $"海报={(片头图 != null ? $"{片头图.rectTransform.sizeDelta.x:F0}x{片头图.rectTransform.sizeDelta.y:F0}" : "不显示")} " +
                  $"时长={文字段时长秒:F2}s 气泡池={池.Count}");
        return true;
    }

    void 生成气泡(float dt, float 段内时间)
    {
        if (气泡贴图.Length == 0) return;
        if (段内时间 > 气泡涌秒) return;   // 只在气泡段的前 气泡涌秒 内产生

        // 接近停涌时降速，避免突然断流
        float 剩余 = Mathf.Clamp01((气泡涌秒 - 段内时间) / 0.35f);
        float 速率 = 气泡生成率 * Mathf.Lerp(0.35f, 1f, 剩余);
        生成累计 += dt * 速率;

        // 按帧分摊：低帧率时一帧 dt 可能是 0.33s，全部吐出来就是十几二十个粒子
        // 同帧激活 + 同帧重建 canvas，正好卡在气泡出现那一刻。这里每帧最多发射 单帧最多发射 个，
        // 剩下的顺延到后面几帧（累计值上限也压住，避免后面憋出一个大爆发）。
        int 本帧已发射 = 0;
        while (生成累计 >= 1f && 本帧已发射 < 单帧最多发射)
        {
            生成累计 -= 1f;
            发射气泡();
            本帧已发射++;
        }
        生成累计 = Mathf.Min(生成累计, 单帧最多发射);
    }

    void 发射气泡()
    {
        if (根 == null) return;
        Vector2 画布尺寸 = 根.rect.size;
        float 短边 = Mathf.Min(画布尺寸.x, 画布尺寸.y);
        if (短边 < 8f) return;

        气泡 p = 取空闲气泡();
        if (p == null) return;

        p.直径 = 短边 * UnityEngine.Random.Range(0.035f, 0.115f);
        p.位置 = new Vector2(UnityEngine.Random.Range(-0.52f, 0.52f) * 画布尺寸.x,
                             -画布尺寸.y * 0.5f - p.直径);
        float 上速 = 短边 * UnityEngine.Random.Range(0.55f, 1.15f);
        p.速度 = new Vector2(UnityEngine.Random.Range(-0.10f, 0.10f) * 短边, 上速);
        p.寿命 = Mathf.Clamp((画布尺寸.y + p.直径 * 2f) / 上速 * UnityEngine.Random.Range(0.9f, 1.15f), 0.65f, 1.55f);
        p.年龄 = 0f;
        p.摆动 = p.直径 * UnityEngine.Random.Range(0.10f, 0.35f);
        p.摆动频率 = UnityEngine.Random.Range(1.6f, 3.4f);
        p.相位 = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
        p.透明度 = UnityEngine.Random.Range(0.45f, 0.9f);
        p.膨胀 = UnityEngine.Random.Range(0.05f, 0.20f);
        p.使用中 = true;

        // 不 SetActive、不换 sprite（建池时就绑好并保持 active）：只改数值，画面效果与原来一致
        p.img.color = new Color(1f, 1f, 1f, 0f);
        p.rect.sizeDelta = Vector2.one * p.直径;
        p.rect.anchoredPosition = p.位置;
    }

    气泡 取空闲气泡()
    {
        for (int i = 0; i < 池.Count; i++)
            if (!池[i].使用中) return 池[i];
        return null;
    }

    void 更新气泡(float dt, float 收幕系数)
    {
        float 收幕 = Mathf.Clamp01(收幕系数);

        for (int i = 0; i < 池.Count; i++)
        {
            气泡 p = 池[i];
            if (!p.使用中) continue;

            p.年龄 += dt;
            if (p.年龄 >= p.寿命 || 收幕 <= 0f)
            {
                // 回收：alpha 归零即可（图形保持 active，避免再次触发 canvas 分批/首次绘制）
                p.使用中 = false;
                p.img.color = new Color(1f, 1f, 1f, 0f);
                p.rect.anchoredPosition = new Vector2(0f, -100000f);
                continue;
            }

            p.位置 += p.速度 * dt;
            float x = p.位置.x + Mathf.Sin(p.年龄 * p.摆动频率 + p.相位) * p.摆动;
            p.rect.anchoredPosition = new Vector2(x, p.位置.y);
            p.rect.sizeDelta = Vector2.one * (p.直径 * (1f + p.膨胀 * p.年龄));

            float 淡入 = Mathf.Clamp01(p.年龄 / 0.14f);
            float 淡出 = Mathf.Clamp01((p.寿命 - p.年龄) / 0.26f);
            p.img.color = new Color(1f, 1f, 1f, p.透明度 * Mathf.Min(淡入, 淡出) * 收幕);
        }
    }

    void OnDestroy()
    {
        恢复场景();          // 任何时候被销毁都不能把场景遮罩留在"只剩 UI"
        立即恢复普通UI();    // UI 也必须立即打开，否则退出开场后整屏没有界面
    }

    void 结束开场(bool 超时强制)
    {
        if (开场结束) return;
        开场结束 = true;
        恢复场景();          // 内含 露出UI()：世界与 UI 同帧露出

        for (int i = 0; i < 池.Count; i++)
        {
            池[i].使用中 = false;
            池[i].img.color = new Color(1f, 1f, 1f, 0f);
        }
        if (片头图 != null) 片头图.gameObject.SetActive(false);

        开场画面.设为播放中(false);   // 世界点击 / BGM 立刻恢复正常
        显示提示();

        Debug.Log($"[开场画面] 结束（{(超时强制 ? "超时强制" : "正常")}，段={当前段}）：开场总用时 {总时间:F2}s，场景已出现，进入操作提示");
    }

    // ==================== 段1/段2 隐藏场景 ====================

    /// <summary>
    /// 开场前两段只允许出现文字和气泡，塔/水/鱼/珊瑚这些场景内容要等气泡收幕（段3）才出现。
    /// 做法：把相机 cullingMask 临时收成只剩 UI 层，窗口其余部分保持透明（不铺任何黑底），
    /// 段3 恢复原遮罩。原先开场只是叠在场景上，场景从第一帧就露着，和"最后场景出现"不符。
    /// </summary>
    void 隐藏场景()
    {
        if (场景相机 == null || 场景已隐藏) return;
        原相机遮罩 = 场景相机.cullingMask;
        场景相机.cullingMask = 1 << UI层;
        场景已隐藏 = true;
        Debug.Log($"[开场画面] 段1/段2 隐藏场景：相机「{场景相机.name}」遮罩 0x{原相机遮罩:X} → 0x{场景相机.cullingMask:X}（只留 UI 层）");
    }

    void 恢复场景()
    {
        if (场景相机 != null && 场景已隐藏)
        {
            场景相机.cullingMask = 原相机遮罩;
            场景已隐藏 = false;
        }
        露出UI();   // 同一帧：世界遮罩与 UI 一起恢复，玩家看到的是"场景和 UI 一起出现"
        Debug.Log($"[开场画面] 段3 恢复场景：相机「{(场景相机 != null ? 场景相机.name : "无")}」遮罩 → 0x{原相机遮罩:X}，场景出现");
    }

    // ==================== 段1/段2 隐藏游戏 UI（段2 末尾预开） ====================

    class UI项
    {
        public Canvas 画布根;
        public CanvasGroup 组;        // 只在预热期间存在
        public bool 组是新建;
        public float 原alpha;
    }

    readonly List<UI项> UI列表 = new List<UI项>();
    float 下次扫UI时刻;
    bool 已预热UI;
    bool UI已露出;
    bool 已预热世界;

    /// <summary>
    /// 段1/段2 只能看到开场自己的画布（海报、气泡），场景界面 UI 一律不显示。
    /// 做法：把场景里其它 Canvas 的 canvas.enabled 关掉（不动 GameObject → 面板脚本照常跑），
    /// 开场画布及其子节点（气泡、提示）按 IsChildOf(transform) 排除在外，不铺任何黑底。
    /// 一旦露出过 UI 就不再扫（否则收幕阶段会把刚露出的 UI 又藏回去）。
    /// </summary>
    void 隐藏普通UI(bool 强制扫)
    {
        if (UI已露出) return;
        if (!强制扫 && Time.unscaledTime < 下次扫UI时刻) return;
        下次扫UI时刻 = Time.unscaledTime + 0.3f;

        Canvas[] 全部 = FindObjectsOfType<Canvas>(true);
        int 本次 = 0;
        for (int i = 0; i < 全部.Length; i++)
        {
            Canvas c = 全部[i];
            if (c == null || c == 画布) continue;
            if (c.transform.IsChildOf(transform)) continue;   // 开场画布 / 气泡 / 提示
            if (找UI项(c) != null) continue;

            UI项 项 = new UI项();
            项.画布根 = c;
            UI列表.Add(项);
            if (已预热UI) 接入预热(项);   // 预热之后才出现的画布，也直接挂在 alpha≈0 上
            else c.enabled = false;
            本次++;
        }
        if (本次 > 0)
            Debug.Log($"[开场画面] 段1/段2 隐藏游戏 UI：本次处理 {本次} 个 Canvas（累计 {UI列表.Count}），开场画布保留");
    }

    UI项 找UI项(Canvas c)
    {
        for (int i = 0; i < UI列表.Count; i++)
            if (UI列表[i].画布根 == c) return UI列表[i];
        return null;
    }

    /// <summary>
    /// 段2 的"涌起完成、铺满悬停"那一刻（气泡覆盖率最高）把 UI 画布全部打开，
    /// 但立刻挂一个 CanvasGroup 把整块画布压到 alpha=0.01：
    /// uGUI 照常重建批次、上传图集/字体、编译 UI 着色器，屏幕上却看不见
    /// （1% 不透明度最多影响 2/255 个色阶，且此时气泡已经铺满）。
    /// 这样段3 那一帧不需要任何补帧，世界和 UI 可以同帧露出。
    /// </summary>
    void 预热UI()
    {
        if (已预热UI) return;
        已预热UI = true;
        for (int i = 0; i < UI列表.Count; i++) 接入预热(UI列表[i]);
        Debug.Log($"[开场画面] 段2 铺满悬停期预开 UI：{UI列表.Count} 个 Canvas（CanvasGroup alpha=0.01，不可见），批次与图集已提前建好");
    }

    void 接入预热(UI项 项)
    {
        if (项 == null || 项.画布根 == null) return;
        if (项.组 == null)
        {
            CanvasGroup g = 项.画布根.GetComponent<CanvasGroup>();
            if (g == null) { g = 项.画布根.gameObject.AddComponent<CanvasGroup>(); 项.组是新建 = true; }
            else { 项.原alpha = g.alpha; }
            项.组 = g;
            g.alpha = 0.01f;
            g.interactable = false;
            g.blocksRaycasts = false;
        }
        项.画布根.enabled = true;
    }

    /// <summary>段3 第 0 帧：世界与 UI 同帧露出。UI 只是把 alpha 拉回原值，不再有建批次的尖峰。</summary>
    void 露出UI()
    {
        int 数量 = 0;
        for (int i = 0; i < UI列表.Count; i++)
        {
            UI项 项 = UI列表[i];
            Canvas c = 项.画布根;
            if (c != null) { c.enabled = true; 数量++; }
            if (项.组 != null)
            {
                项.组.alpha = 项.组是新建 ? 1f : 项.原alpha;
                项.组.interactable = true;
                项.组.blocksRaycasts = true;
                if (项.组是新建) Destroy(项.组);
                项.组 = null;
            }
        }
        UI列表.Clear();
        已预热UI = true;
        UI已露出 = true;
        if (数量 > 0)
            Debug.Log($"[开场画面] 段3 世界与 UI 同帧露出：{数量} 个 Canvas（预热生效，无补帧）");
    }

    /// <summary>立即恢复（OnDestroy / 超时兜底）：绝不能把 UI 永久留在关闭状态</summary>
    void 立即恢复普通UI()
    {
        for (int i = 0; i < UI列表.Count; i++)
        {
            UI项 项 = UI列表[i];
            if (项.画布根 != null) 项.画布根.enabled = true;
            if (项.组 != null)
            {
                项.组.alpha = 项.组是新建 ? 1f : 项.原alpha;
                项.组.interactable = true;
                项.组.blocksRaycasts = true;
                if (项.组是新建) Destroy(项.组);
                项.组 = null;
            }
        }
        UI列表.Clear();
    }

    /// <summary>
    /// 段3 恢复 cullingMask 的那一帧，是本次运行里"世界"第一次被真正绘制：着色器变体编译、
    /// 贴图/材质上传、批次建立都攒在这一帧（开场前几秒世界一直被遮掉），这就是气泡切场景卡一下的主因。
    /// 修法不是延迟/伪异步，而是在【等窗口上屏的隐形窗口】里，用一台临时相机把世界层渲进一张
    /// 128×128 的离屏 RT，让这些一次性开销当场付掉。RT 从不呈现，屏幕上不会多出任何画面。
    /// </summary>
    void 预热世界渲染()
    {
        if (已预热世界) return;
        已预热世界 = true;
        if (场景相机 == null) return;

        RenderTexture 旧激活 = RenderTexture.active;
        RenderTexture 预热RT = RenderTexture.GetTemporary(128, 128, 0, RenderTextureFormat.ARGB32);
        GameObject go = new GameObject("[开场画面_世界预热]");
        go.transform.SetParent(transform, false);
        try
        {
            Camera c = go.AddComponent<Camera>();
            c.CopyFrom(场景相机);
            go.transform.position = 场景相机.transform.position;
            go.transform.rotation = 场景相机.transform.rotation;
            c.cullingMask = 原相机遮罩;     // 世界层（主相机此刻仍是遮掉状态）
            c.clearFlags = CameraClearFlags.SolidColor;
            c.backgroundColor = new Color(0f, 0f, 0f, 0f);
            c.allowHDR = false;
            c.allowMSAA = false;
            c.depth = -100f;
            c.targetTexture = 预热RT;
            c.enabled = false;              // 只手动 Render 一次，不参与每帧渲染

            float t0 = Time.realtimeSinceStartup;
            c.Render();
            float ms = (Time.realtimeSinceStartup - t0) * 1000f;
            c.targetTexture = null;
            Debug.Log($"[开场画面] 世界渲染预热：离屏 128x128 渲一帧耗时 {ms:F1} ms（不呈现，屏幕上看不到世界）");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[开场画面] 世界渲染预热失败（不影响开场）：" + e.Message);
        }
        finally
        {
            RenderTexture.active = 旧激活;
            Destroy(go);
            RenderTexture.ReleaseTemporary(预热RT);
        }
    }

    // ==================== 操作提示 ====================

    /// <summary>
    /// 加载期（段1）就把提示文字建好：字体图集/字形在文字段里烘完，
    /// 收尾那一刻只改 alpha，不会再有 TMP 首次排版掉帧。
    /// </summary>
    void 预生成提示()
    {
        if (根 == null || 提示文字 != null) return;

        Vector2 画布尺寸 = 根.rect.size;
        // 字号按"物理像素"定再换算回画布单位：否则缩放系数小时字会被缩成几个像素
        float sf = 画布 != null && 画布.scaleFactor > 0.01f ? 画布.scaleFactor : 1f;
        float 字号 = Mathf.Max(12f, Mathf.Min(Screen.width, Screen.height) * 0.022f) / sf;

        // 不再使用黑色底板（之前那块 34% 黑的 Image 就是玩家看到的"黑框"），
        // 改成纯文字 + 深色描边，桌面深浅背景都读得清，画面上不出现任何实心矩形。
        GameObject 文go = new GameObject("操作提示文字", typeof(RectTransform), typeof(TextMeshProUGUI));
        文go.transform.SetParent(根, false);
        RectTransform 文rt = 文go.GetComponent<RectTransform>();
        // 提示放在场景正中央（水平垂直居中），无底色，只有描边文字
        文rt.anchorMin = new Vector2(0.5f, 0.5f);
        文rt.anchorMax = new Vector2(0.5f, 0.5f);
        文rt.pivot = new Vector2(0.5f, 0.5f);
        文rt.sizeDelta = new Vector2(Mathf.Max(120f, 画布尺寸.x * 0.9f), 字号 * 2.2f);
        文rt.anchoredPosition = Vector2.zero;

        提示文字 = 文go.GetComponent<TextMeshProUGUI>();
        提示文字.font = 提示字体();
        提示文字.fontSize = 字号;
        提示文字.text = 提示文本();
        提示文字.alignment = TextAlignmentOptions.Center;
        提示文字.enableWordWrapping = false;
        提示文字.raycastTarget = false;
        提示文字.color = new Color(1f, 1f, 1f, 0f);
        提示文字.outlineWidth = 0.18f;
        提示文字.outlineColor = new Color32(0, 0, 0, 200);
    }

    void 显示提示()
    {
        预生成提示();
        if (提示文字 == null) { 提示已结束 = true; return; }

        提示时间 = 0f;
        Debug.Log($"[开场画面] 操作提示（纯文字描边，无黑底）：「{提示文字.text}」");
    }

    void 更新提示(float dt)
    {
        提示时间 += dt;

        float 进 = Mathf.Clamp01(提示时间 / 0.30f);
        float 出 = Mathf.Clamp01((提示停留 - 提示时间) / 0.55f);
        float a = Mathf.Min(进, 出);

        if (提示文字 != null) 提示文字.color = new Color(1f, 1f, 1f, a * 0.95f);

        if (提示时间 < 提示停留) return;

        提示已结束 = true;
        if (提示文字 != null) Destroy(提示文字.gameObject);
        Destroy(gameObject);
    }

    static string 提示文本()
    {
        const string 兜底 = "拖动空白水区移动窗口 · 滚轮缩放";
        LocalizationManager mgr = LocalizationManager.Instance;
        if (mgr != null)
        {
            string s = mgr.GetText("窗口操作提示", null);
            if (!string.IsNullOrEmpty(s)) return s;
        }
        return 兜底;
    }

    static TMP_FontAsset 提示字体()
    {
        TMP_FontAsset f = Resources.Load<TMP_FontAsset>("Fonts/TerrarumSansBitmap SDF");
        if (f == null) f = TMP_Settings.defaultFontAsset;
        return f;
    }
}
