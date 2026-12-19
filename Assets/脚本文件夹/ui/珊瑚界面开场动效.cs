using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 珊瑚界面（界面ui/显示面板/显示面板/珊瑚界面/珊瑚UI）打开时的四段动效，严格按用户要求的顺序：
///
///   段1 女神：场景世界对象「倒水女神」淡入 + 轻微上浮（CoralGoddessVisibility 已经在同一帧把她 SetActive）
///   段2 按钮 / 气泡：「转盘UI/按钮」「转盘UI/气泡」由小变大（错峰 0.10s）
///   段3 转换宝：「交换」按钮旋转着由小变大（旋转只落在「交换/Image」图标上，转完停在设计角度）
///   段4 气泡爆开：复用 Resources/Effects 里现成的气泡 + 星星贴图，在气泡中心爆开一簇
///   段5 持续旋转：默认关闭（启用持续旋转 = false）。打开时：段3 转完后图标继续缓慢逆时针转（% 360 归一）
///
/// 约定（和 UI落下动画.cs 保持同一套风格）：
///   1. 只写 localScale / localRotation / SpriteRenderer 的 alpha，外加女神的 localPosition；
///      **绝不写 UI 的 anchoredPosition** —— 「交换」的父级「珊瑚界面」挂着 HoverTooltip，
///      它会每帧改写直接子级的位置，两套一起写必然出现「第一次打开偏移、动鼠标才回正」。
///   2. 全用 Time.unscaledDeltaTime 驱动，暂停（timeScale=0）时照常播。
///   3. 每段结束时精确还原到动效开始前记下的值；中途关面板（OnDisable）也立刻还原。
///   4. 不改场景、不改预制体：运行时由本文件底部的 安装器 自动挂到「珊瑚UI」和「交换宝」上。
///   5. 一键关闭：把下面的 <see cref="启用"/> 改成 false（连组件都不会挂，任何属性都不动）。
/// </summary>
public class 珊瑚界面开场动效 : MonoBehaviour
{
    // ==================== 总开关 ====================

    /// <summary>总开关。false = 整套动效不安装、不播放、不改任何属性。</summary>
    public static readonly bool 启用 = true;

    /// <summary>段1：女神淡入 + 上浮。</summary>
    public static readonly bool 启用女神 = true;

    /// <summary>段2：按钮 / 气泡缩放入场。</summary>
    public static readonly bool 启用按钮气泡 = true;

    /// <summary>段3：转换宝（交换）按钮旋转着由小变大（旋转只落在图标上，转完停在设计角度）。</summary>
    public static readonly bool 启用转换宝按钮 = true;

    /// <summary>段4：气泡爆开粒子。</summary>
    public static readonly bool 启用气泡爆开 = true;

    // ==================== 段1 女神 ====================

    const float 女神时长 = 0.45f;
    /// <summary>上浮距离（世界单位，从下方浮到原位）。</summary>
    const float 女神上浮高度 = 0.12f;
    /// <summary>起始缩放（1 = 不缩）。</summary>
    const float 女神起始缩放 = 0.97f;

    // ==================== 段2 按钮 / 气泡 ====================

    const float 按钮开始 = 0.40f;
    const float 按钮时长 = 0.30f;
    const float 按钮起始缩放 = 0.55f;

    const float 气泡开始 = 0.50f;
    const float 气泡时长 = 0.34f;
    const float 气泡起始缩放 = 0.62f;

    // ==================== 段3 转换宝按钮（交换） ====================

    const float 转换开始 = 0.56f;
    const float 转换时长 = 0.42f;
    const float 转换起始缩放 = 0.18f;
    const float 转换起始角度 = -150f;   // 逆时针转进来，1 = 回到设计角度

    // ==================== 段5 持续旋转（接在段3 之后） ====================

    /// <summary>持续旋转开关。当前 false：段3 转完就停在设计角度，不再一直转。
    /// 改回 true 即恢复「段3 播完后图标一直缓慢逆时针转」。</summary>
    public static readonly bool 启用持续旋转 = false;

    /// <summary>持续旋转速度（度/秒），建议 18~30。</summary>
    const float 持续旋转速度 = 20f;

    /// <summary>旋转方向：+1 = 逆时针（角度递增，Unity Z 轴正方向），-1 = 顺时针。</summary>
    const float 持续旋转方向 = 1f;

    /// <summary>段3 入场旋转结束后的等待（秒）。0 = 无缝接上。</summary>
    const float 持续旋转起始延迟 = 0f;

    // ==================== 段4 气泡爆开 ====================

    const float 爆发开始 = 0.84f;
    const float 爆发时长 = 0.55f;
    const int 爆发粒子数 = 18;
    const float 爆发根起始缩放 = 0.12f;   // 整簇从很小长到 1，粒子被"甩"出去的感觉全靠这一个缩放
    const float 爆发半径系数 = 0.34f;      // 半径 = 气泡宽度 × 这个系数
    const float 爆发最小尺寸 = 0.07f;      // 单个粒子尺寸 = 气泡宽度 × 区间
    const float 爆发最大尺寸 = 0.16f;

    // ==================== 状态 ====================

    /// <summary>跟随珊瑚页显隐的场景对象（倒水女神），由安装器从 CoralGoddessVisibility 取。</summary>
    public GameObject 女神;

    class 轨
    {
        public RectTransform 目标;        // 缩放目标
        public RectTransform 旋转目标;    // 旋转目标（可以不是同一个节点：交换 只放大根节点，图标才转）
        public Vector3 基准缩放;
        public Quaternion 基准旋转;       // 旋转目标 的设计旋转
        public float 起始缩放;
        public float 起始角度;
        public float 角度偏移;      // 入场旋转的起点：接着上次停下时的持续旋转角度转进来
        public float 开始;
        public float 时长;
        public HoverTooltip 悬停;   // 有它的话：玩家一悬停就把控制权全交还（它也会写 localScale）
        public bool 完成;
    }

    class 粒子
    {
        public RectTransform rect;
        public Image img;
        public float 自转;
        public bool 中心闪光;
    }

    readonly List<轨> 轨列表 = new List<轨>();
    readonly List<粒子> 粒子列表 = new List<粒子>();

    GameObject 女神对象;
    SpriteRenderer[] 女神渲染;
    Color[] 女神原色;
    Vector3 女神原位置;
    Vector3 女神原缩放;
    float 女神本地浮距;

    RectTransform 气泡;
    RectTransform 爆发根;

    // 段5 持续旋转：只转「交换」里那张图标（直接子级 Image），按钮根与「交换宝」弹出面板都不动
    RectTransform 交换目标;        // 交换 根节点（只做缩放，不转）
    RectTransform 交换图标;        // 真正旋转的图标节点
    Quaternion 图标基准旋转 = Quaternion.identity;
    bool 已记图标基准;
    float 旋转角;
    float 旋转可开始时刻;

    float 计时;
    bool 播放中;
    bool 爆发结束;
    bool 待起手;
    bool 已警告找不到;
    bool 已警告找不到图标;

    // ==================== 生命周期 ====================

    void OnEnable()
    {
        if (!启用) return;

        if (女神 == null)
        {
            var 显隐 = GetComponent<CoralGoddessVisibility>();
            if (显隐 != null) 女神 = 显隐.goddess;
        }

        计时 = 0f;
        播放中 = true;
        爆发结束 = false;
        待起手 = true;
    }

    void OnDisable()
    {
        // 面板被关掉（或退出播放）时立刻还原，下一次打开才是干净起点
        播放中 = false;
        待起手 = false;
        还原全部();
    }

    void Update()
    {
        if (!启用 || !播放中) return;

        // 起手放到第一帧 Update：这时子物体上的 HoverTooltip.Awake 已经跑完，
        // 记下的原始缩放是设计值，不会被本动效的"小"状态污染（渲染在 Update 之后，不会闪一帧全尺寸）
        if (待起手)
        {
            待起手 = false;
            建轨();
            应用起点();
            记录女神();
            准备气泡();
        }

        float dt = Time.unscaledDeltaTime;
        // 计时封顶：所有定时段都过去之后不再无上限增长（持续旋转只看"当前帧增量"，不需要越来越大的 t）
        计时 = Mathf.Min(计时 + dt, 爆发开始 + 爆发时长 + 1f);

        更新女神();
        更新轨();
        更新爆发(dt);
        更新持续旋转(dt);

        // 持续旋转开着就一直跑（转的时候必须保持启用），其余情况下播完就停
        bool 持续 = 启用持续旋转 && 交换图标 != null;
        if (!持续 && 计时 >= 爆发开始 + 爆发时长 && 轨全部完成()) 播放中 = false;
    }

    // ==================== 建轨 ====================

    void 建轨()
    {
        轨列表.Clear();

        Transform 转盘 = 找子(transform, "转盘UI");
        Transform 按钮 = 转盘 != null ? 找子(转盘, "按钮") : null;
        Transform 气泡节点 = 转盘 != null ? 找子(转盘, "气泡") : null;
        Transform 交换 = 找子(transform, "交换");
        if (交换 == null && 转盘 != null) 交换 = 找子(转盘, "交换");   // 层级如果挪到转盘UI 下也能找到

        // 段5 用：图标节点的设计旋转只记一次（之后每次都还原到它，避免"关面板时停在哪就记成基准"越叠越偏）
        交换目标 = 交换 as RectTransform;
        交换图标 = 交换目标 != null ? 找交换图标(交换目标) : null;
        if (交换图标 != null)
        {
            if (!已记图标基准)
            {
                图标基准旋转 = 交换图标.localRotation;
                已记图标基准 = true;
            }
            交换图标.localRotation = 图标基准旋转;   // 起手前先摆正，段3 的基准旋转 也才是设计值
        }
        else if (交换目标 != null && !已警告找不到图标)
        {
            已警告找不到图标 = true;
            Debug.LogWarning("[珊瑚界面动效] 「交换」下没找到承载图片的图标子物体，段3 只缩放不转、段5 跳过（不会去转整块按钮/弹出面板）");
        }
        旋转可开始时刻 = 转换开始 + 转换时长 + 持续旋转起始延迟;

        // 段3 关掉时没有入场旋转来带角度，这里直接把上次停下的角度摆上，避免开面板先正着、0.98s 才跳一下
        if (!启用转换宝按钮 && 启用持续旋转 && 交换图标 != null)
            交换图标.localRotation = 图标基准旋转 * Quaternion.Euler(0f, 0f, 旋转角);

        if (启用按钮气泡)
        {
            加轨(按钮, 按钮, 按钮开始, 按钮时长, 按钮起始缩放, 0f);
            加轨(气泡节点, 气泡节点, 气泡开始, 气泡时长, 气泡起始缩放, 0f);
        }
        // 段3：放大落在整个「交换」按钮上，旋转只落在图标上（按钮根与 交换宝 面板都不转）
        if (启用转换宝按钮) 加轨(交换, 交换图标, 转换开始, 转换时长, 转换起始缩放, 转换起始角度);

        if (轨列表.Count == 0 && !已警告找不到)
        {
            已警告找不到 = true;
            Debug.LogWarning("[珊瑚界面动效] 没找到「转盘UI/按钮」「转盘UI/气泡」或「交换」，本套动效跳过（请检查层级名是否改过）");
        }
    }

    void 加轨(Transform 目标, Transform 旋转目标, float 开始, float 时长, float 起始缩放, float 起始角度)
    {
        RectTransform rt = 目标 as RectTransform;
        if (rt == null) return;

        RectTransform 旋 = 旋转目标 as RectTransform;
        // 要转而找不到图标：宁可不转，也绝不把整块按钮（连带 交换宝 弹出面板）转起来；缩放入场照旧
        if (旋 == null) 起始角度 = 0f;

        轨列表.Add(new 轨
        {
            目标 = rt,
            旋转目标 = 旋,
            基准缩放 = rt.localScale,
            基准旋转 = 旋 != null ? 旋.localRotation : Quaternion.identity,
            起始缩放 = 起始缩放,
            起始角度 = 起始角度,
            开始 = 开始,
            时长 = Mathf.Max(0.01f, 时长),
            悬停 = rt.GetComponent<HoverTooltip>()
        });
    }

    /// <summary>
    /// 「交换」直接子级里承载图片的那一层：实际是名为 Image 的节点（挂 按钮银 图，里面再套 逆时针旋转 的箭头）。
    /// 必须排除「交换宝」这个弹出面板和「弹出页面」——它们也是 Image，一旦被选中就会把整块面板转起来。
    /// </summary>
    static RectTransform 找交换图标(RectTransform 交换根)
    {
        if (交换根 == null) return null;

        RectTransform 备选 = null;
        for (int i = 0; i < 交换根.childCount; i++)
        {
            Transform c = 交换根.GetChild(i);
            if (c.name.IndexOf("交换宝", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
            if (c.name.IndexOf("页面", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;

            RectTransform rt = c as RectTransform;
            if (rt == null || c.GetComponent<Image>() == null) continue;
            if (c.name == "Image") return rt;      // 场景里的实际名字
            if (备选 == null) 备选 = rt;
        }
        return 备选;
    }

    /// <summary>把每个目标先压到起始值：面板激活的第一帧就是"小"的状态，不会先闪一帧全尺寸。</summary>
    void 应用起点()
    {
        for (int i = 0; i < 轨列表.Count; i++)
        {
            // 入场旋转从"上次停下时的持续旋转角度"接着转，关闭再打开不会跳回 0°
            轨 t = 轨列表[i];
            if (t.起始角度 != 0f) t.角度偏移 = 旋转角;
            应用轨(t, 0f);
        }
    }

    // ==================== 每帧 ====================

    void 更新轨()
    {
        for (int i = 0; i < 轨列表.Count; i++)
        {
            轨 t = 轨列表[i];
            if (t.完成 || t.目标 == null) continue;
            if (计时 < t.开始) continue;

            // 玩家在动效期间就悬停上去了：HoverTooltip 也要写这个 localScale，交给它，立刻归位收工
            if (t.悬停 != null && t.悬停.IsHoveringNow)
            {
                if (t.目标 == 交换目标 && 交换图标 != null)
                {
                    // 交接时从"当前实际角度"接着转，不跳回旧值（再打开时也从这里继续）
                    旋转角 = Mathf.Repeat(交换图标.localEulerAngles.z, 360f);
                    旋转可开始时刻 = 计时 + 持续旋转起始延迟;
                }
                完成轨(t);
                continue;
            }

            float k = Mathf.Clamp01((计时 - t.开始) / t.时长);
            应用轨(t, k);
            if (k >= 1f) 完成轨(t);
        }
    }

    static void 应用轨(轨 t, float k)
    {
        if (t.目标 == null) return;

        // 缩放：带回弹的缓出（途中最多过冲约 4%，和 UI落下动画 的落下同一口味）
        float e = 回弹缓出(k);
        float s = Mathf.LerpUnclamped(t.起始缩放, 1f, e);
        Vector3 b = t.基准缩放;
        t.目标.localScale = new Vector3(b.x * s, b.y * s, b.z);

        // 旋转：只叠 z 轴，只写旋转目标（交换 的图标），基准角度原样保留
        if (t.起始角度 != 0f && t.旋转目标 != null)
        {
            float ea = 1f - Mathf.Pow(1f - k, 3f);
            float 角 = t.角度偏移 + Mathf.LerpUnclamped(t.起始角度, 0f, ea);
            t.旋转目标.localRotation = t.基准旋转 * Quaternion.Euler(0f, 0f, 角);
        }
    }

    static void 完成轨(轨 t)
    {
        if (t.目标 != null) t.目标.localScale = t.基准缩放;

        // 没动过旋转的轨（按钮被 PageTurner 点一下就转 90°）绝不写回旋转，免得吞掉玩家的翻页
        if (t.起始角度 != 0f && t.旋转目标 != null) t.旋转目标.localRotation = t.基准旋转;

        t.完成 = true;
    }

    bool 轨全部完成()
    {
        for (int i = 0; i < 轨列表.Count; i++) if (!轨列表[i].完成) return false;
        return true;
    }

    // ==================== 段5 持续旋转 ====================

    /// <summary>
    /// 关闭时（启用持续旋转 = false）整段直接返回，一帧都不写 rotation：段3 的 −150°→0 转完就停在设计角度。
    /// 打开时：段3 的入场旋转播完后，「交换/Image」图标继续缓慢逆时针转。
    /// 只写图标节点的 localRotation（按钮根与 交换宝 面板完全不动，缩放仍交给段3 / HoverTooltip）；
    /// 角度每次 % 360 归一，长时间挂着也不会掉精度。
    /// 面板隐藏后 Update 提前返回 → 自然停转，旋转角 保留，下次打开从该角度接着转。
    /// </summary>
    void 更新持续旋转(float dt)
    {
        if (!启用持续旋转 || 交换图标 == null) return;
        if (计时 < 旋转可开始时刻) return;

        旋转角 += 持续旋转速度 * 持续旋转方向 * dt;
        旋转角 %= 360f;
        if (旋转角 < 0f) 旋转角 += 360f;

        交换图标.localRotation = 图标基准旋转 * Quaternion.Euler(0f, 0f, 旋转角);
    }

    // ==================== 段1 女神 ====================

    void 记录女神()
    {
        if (!启用女神 || 女神 == null) return;

        女神渲染 = 女神.GetComponentsInChildren<SpriteRenderer>(true);
        if (女神渲染 == null || 女神渲染.Length == 0)
        {
            if (!已警告找不到)
            {
                已警告找不到 = true;
                Debug.LogWarning("[珊瑚界面动效] 女神对象上没有 SpriteRenderer，段1 跳过");
            }
            女神 = null;
            return;
        }

        女神对象 = 女神;
        女神原色 = new Color[女神渲染.Length];
        for (int i = 0; i < 女神渲染.Length; i++) 女神原色[i] = 女神渲染[i].color;

        女神原位置 = 女神.transform.localPosition;
        女神原缩放 = 女神.transform.localScale;

        // 上浮高度按"世界单位"写，换算成父级的本地单位（女神自己缩放过，直接加本地值会偏）
        Transform 父 = 女神.transform.parent;
        float 父缩放 = 父 != null ? Mathf.Abs(父.lossyScale.y) : 1f;
        女神本地浮距 = 女神上浮高度 / Mathf.Max(0.0001f, 父缩放);

        应用女神(0f);
    }

    void 更新女神()
    {
        if (!启用女神 || 女神对象 == null) return;
        float k = Mathf.Clamp01(计时 / 女神时长);
        应用女神(k);
        if (k >= 1f) 女神对象 = null;   // 已经到位，之后不再碰她
    }

    void 应用女神(float k)
    {
        if (女神对象 == null || 女神渲染 == null) return;

        float e = 1f - Mathf.Pow(1f - k, 3f);

        for (int i = 0; i < 女神渲染.Length; i++)
        {
            if (女神渲染[i] == null) continue;
            Color c = 女神原色[i];
            c.a = 女神原色[i].a * e;   // 只乘透明度，保留美术自己调的颜色
            女神渲染[i].color = c;
        }

        // 浮入：从下方一点点升到原位（女神是场景世界物体，父级链上没有 HoverTooltip）
        女神对象.transform.localPosition = 女神原位置 + Vector3.down * (女神本地浮距 * (1f - e));

        float s = Mathf.LerpUnclamped(女神起始缩放, 1f, e);
        女神对象.transform.localScale = 女神原缩放 * s;
    }

    void 还原女神()
    {
        if (女神对象 == null) return;

        if (女神渲染 != null && 女神原色 != null)
            for (int i = 0; i < 女神渲染.Length; i++)
                if (女神渲染[i] != null) 女神渲染[i].color = 女神原色[i];

        女神对象.transform.localPosition = 女神原位置;
        女神对象.transform.localScale = 女神原缩放;
        女神对象 = null;
    }

    // ==================== 段4 气泡爆开 ====================

    void 准备气泡()
    {
        if (!启用气泡爆开) return;

        Transform 转盘 = 找子(transform, "转盘UI");
        气泡 = (转盘 != null ? 找子(转盘, "气泡") : null) as RectTransform;
        if (气泡 == null) return;

        确保爆发根();
        if (爆发根 != null) 爆发根.gameObject.SetActive(false);
    }

    /// <summary>
    /// 建一次，之后反复复用。整簇挂在「气泡」正中心：子粒子的偏移只在建池时算一次，
    /// 播放期间只改【根节点的 localScale + 每个粒子的 alpha / 自转】，一个位置都不逐帧写。
    /// </summary>
    void 确保爆发根()
    {
        if (爆发根 != null || 气泡 == null) return;

        GameObject go = new GameObject("[珊瑚界面气泡爆开]", typeof(RectTransform));
        go.layer = 气泡.gameObject.layer;

        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(气泡, false);
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;   // 只定位一次，不是动画
        rt.sizeDelta = Vector2.zero;
        rt.localScale = Vector3.one;
        爆发根 = rt;

        Sprite 气泡图 = 载入精灵("Effects/气泡2");
        if (气泡图 == null) 气泡图 = 载入精灵("Effects/挂坠转场/bubble");
        Sprite 星大 = 载入精灵("Effects/挂坠转场/star_big");
        Sprite 星中 = 载入精灵("Effects/挂坠转场/star_mid");
        Sprite 星小 = 载入精灵("Effects/挂坠转场/star_small");
        Sprite[] 星图 = { 星大, 星中, 星小 };

        if (气泡图 == null && 星大 == null)
        {
            Debug.LogWarning("[珊瑚界面动效] 气泡/星星贴图都没加载到，段4 跳过");
            爆发根 = null;
            Destroy(go);
            return;
        }

        float 直径 = 气泡.rect.width > 1f ? 气泡.rect.width : 200f;

        for (int i = 0; i < 爆发粒子数; i++)
        {
            bool 用星星 = 星图[i % 3] != null && i % 3 == 0;   // 每 3 个里 1 颗星星，其余气泡
            Sprite 图 = 用星星 ? 星图[(i / 3) % 3] : 气泡图;
            if (图 == null) 图 = 气泡图 != null ? 气泡图 : 星大;
            if (图 == null) continue;

            粒子 p = 建粒子(rt, 图, "粒子" + i);
            if (p == null) continue;

            // 下面这些偏移只写这一次（建池时摆位），播放期不再改
            float 角 = Random.Range(0f, Mathf.PI * 2f);
            float 半径 = 直径 * 爆发半径系数 * Random.Range(0.5f, 1f);
            p.rect.anchoredPosition = new Vector2(Mathf.Cos(角), Mathf.Sin(角)) * 半径;
            p.rect.sizeDelta = Vector2.one * (直径 * Random.Range(爆发最小尺寸, 爆发最大尺寸));
            p.rect.localEulerAngles = new Vector3(0f, 0f, Random.Range(-40f, 40f));
            p.自转 = Random.Range(-120f, 120f);
            p.img.color = new Color(1f, 1f, 1f, 0f);
            粒子列表.Add(p);
        }

        // 中心闪光：爆开的"核心"
        if (气泡图 != null)
        {
            粒子 核心 = 建粒子(rt, 气泡图, "中心闪光");
            if (核心 != null)
            {
                核心.rect.anchoredPosition = Vector2.zero;   // 一次性摆位
                核心.rect.sizeDelta = Vector2.one * (直径 * 0.5f);
                核心.中心闪光 = true;
                核心.img.color = new Color(1f, 1f, 1f, 0f);
                粒子列表.Add(核心);
            }
        }
    }

    粒子 建粒子(RectTransform 父, Sprite 图, string 名)
    {
        GameObject go = new GameObject(名, typeof(RectTransform), typeof(Image));
        go.layer = 父.gameObject.layer;
        go.transform.SetParent(父, false);

        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);

        Image img = go.GetComponent<Image>();
        img.sprite = 图;
        img.raycastTarget = false;
        img.preserveAspect = true;

        return new 粒子 { rect = rt, img = img };
    }

    void 更新爆发(float dt)
    {
        if (!启用气泡爆开 || 爆发根 == null || 粒子列表.Count == 0 || 爆发结束) return;

        float 段内 = 计时 - 爆发开始;
        if (段内 < 0f)
        {
            爆发根.gameObject.SetActive(false);
            return;
        }

        if (!爆发根.gameObject.activeSelf) 爆发根.gameObject.SetActive(true);

        float k = Mathf.Clamp01(段内 / 爆发时长);
        float e = 1f - Mathf.Pow(1f - k, 3f);

        // 整簇从很小长到 1：子粒子的固定偏移被一起放大 = 向外爆开
        爆发根.localScale = Vector3.one * Mathf.LerpUnclamped(爆发根起始缩放, 1f, e);

        float 淡入 = Mathf.Clamp01(k * 6f);
        float 淡出 = Mathf.Clamp01((1f - k) / 0.45f);
        float 总透明 = Mathf.Min(淡入, 淡出);

        for (int i = 0; i < 粒子列表.Count; i++)
        {
            粒子 p = 粒子列表[i];
            if (p == null || p.img == null || p.rect == null) continue;

            if (p.中心闪光)
            {
                float 闪 = Mathf.Clamp01(段内 / 0.22f);
                float 尺寸 = Mathf.LerpUnclamped(0.35f, 1.6f, 1f - Mathf.Pow(1f - 闪, 3f));
                p.rect.localScale = Vector3.one * 尺寸;
                p.img.color = new Color(1f, 1f, 1f, 0.85f * (1f - 闪));
                continue;
            }

            // 每个粒子自己的大小/自转（不涉及位置）
            p.rect.localScale = Vector3.one * Mathf.LerpUnclamped(0.55f, 1.1f, e);
            p.rect.localEulerAngles = new Vector3(0f, 0f, p.自转 * k);
            p.img.color = new Color(1f, 1f, 1f, 0.95f * 总透明);
        }

        if (k >= 1f)
        {
            爆发根.localScale = Vector3.one;
            爆发根.gameObject.SetActive(false);
            爆发结束 = true;
        }
    }

    void 隐藏爆发()
    {
        爆发结束 = true;
        if (爆发根 == null) return;
        爆发根.localScale = Vector3.one;
        爆发根.gameObject.SetActive(false);

        for (int i = 0; i < 粒子列表.Count; i++)
            if (粒子列表[i] != null && 粒子列表[i].img != null)
                粒子列表[i].img.color = new Color(1f, 1f, 1f, 0f);
    }

    // ==================== 还原 ====================

    void 还原全部()
    {
        for (int i = 0; i < 轨列表.Count; i++)
            if (!轨列表[i].完成) 完成轨(轨列表[i]);

        // 交换 只转图标；关闭时图标一律还原到设计角度（旋转角度只记在字段里，下次打开接着转），
        // 这样下次建轨不会把"停在哪"当成基准越叠越偏
        if (交换图标 != null) 交换图标.localRotation = 图标基准旋转;

        还原女神();
        隐藏爆发();
        计时 = 0f;
    }

    // ==================== 小工具 ====================

    static Transform 找子(Transform 父, string 名)
    {
        if (父 == null) return null;
        Transform t = 父.Find(名);
        if (t != null) return t;

        // 名字被改过时退而求其次：找包含关键字的子物体
        for (int i = 0; i < 父.childCount; i++)
        {
            Transform c = 父.GetChild(i);
            if (c.name.IndexOf(名, System.StringComparison.OrdinalIgnoreCase) >= 0) return c;
        }
        return null;
    }

    static Sprite 载入精灵(string 路径)
    {
        Sprite s = Resources.Load<Sprite>(路径);
        if (s != null) return s;
        Texture2D t = Resources.Load<Texture2D>(路径);
        return t != null ? Sprite.Create(t, new Rect(0f, 0f, t.width, t.height), new Vector2(0.5f, 0.5f),
                                         100f, 0u, SpriteMeshType.FullRect) : null;
    }

    /// <summary>Back-Out 缓出，过冲约 4%（和 UI落下动画 同一条曲线），f(0)=0，f(1)=1。</summary>
    static float 回弹缓出(float t)
    {
        const float c1 = 1.06f;
        const float c3 = c1 + 1f;
        float u = t - 1f;
        return 1f + c3 * u * u * u + c1 * u * u;
    }
}

/// <summary>
/// 「转换宝」页面（珊瑚UI/交换/交换宝）每次打开时，里面的「转换按钮」旋转着由小变大。
/// 交换宝 自身的开/关位置由 交换宝.cs + UI落下动画 管，这里只碰「转换按钮」的 localScale / localRotation，
/// 两边不抢同一个属性。
/// </summary>
public class 转换按钮入场动效 : MonoBehaviour
{
    public static readonly bool 启用 = true;

    const float 时长 = 0.36f;
    const float 起始缩放 = 0.20f;
    const float 起始角度 = -160f;

    RectTransform 目标;
    Vector3 基准缩放;
    Quaternion 基准旋转;
    HoverTooltip 悬停;
    float 计时;
    bool 播放中;
    bool 待起手;
    bool 已记录;

    void OnEnable()
    {
        if (!启用) return;
        待起手 = true;
        计时 = 0f;
        播放中 = true;
    }

    void OnDisable()
    {
        播放中 = false;
        待起手 = false;
        还原();
    }

    void Update()
    {
        if (!启用 || !播放中) return;

        // 和 珊瑚界面开场动效 一样：第一帧 Update 才采样基准，避开子物体 HoverTooltip.Awake 的先后问题
        if (待起手)
        {
            待起手 = false;
            if (!找目标())
            {
                播放中 = false;
                return;
            }
            基准缩放 = 目标.localScale;
            基准旋转 = 目标.localRotation;
            悬停 = 目标.GetComponent<HoverTooltip>();
            已记录 = true;
            应用(0f);
        }

        if (悬停 != null && 悬停.IsHoveringNow)
        {
            还原();
            播放中 = false;
            return;
        }

        计时 += Time.unscaledDeltaTime;
        float k = Mathf.Clamp01(计时 / 时长);
        应用(k);

        if (k >= 1f)
        {
            还原();
            播放中 = false;
        }
    }

    bool 找目标()
    {
        目标 = null;
        for (int i = 0; i < transform.childCount; i++)
        {
            Transform c = transform.GetChild(i);
            if (c.name.IndexOf("转换", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                目标 = c as RectTransform;
                if (目标 != null) return true;
            }
        }
        return false;
    }

    void 应用(float k)
    {
        if (目标 == null) return;

        const float c1 = 1.06f;
        const float c3 = c1 + 1f;
        float u = k - 1f;
        float e = 1f + c3 * u * u * u + c1 * u * u;   // 同一条回弹缓出

        float s = Mathf.LerpUnclamped(起始缩放, 1f, e);
        目标.localScale = new Vector3(基准缩放.x * s, 基准缩放.y * s, 基准缩放.z);

        float ea = 1f - Mathf.Pow(1f - k, 3f);
        目标.localRotation = 基准旋转 * Quaternion.Euler(0f, 0f, Mathf.LerpUnclamped(起始角度, 0f, ea));
    }

    void 还原()
    {
        if (!已记录 || 目标 == null) return;
        目标.localScale = 基准缩放;
        目标.localRotation = 基准旋转;
    }
}

/// <summary>
/// 运行时安装：不改场景、不改预制体。
///   · 从 CoralGoddessVisibility（就挂在 珊瑚UI 上）拿到「珊瑚UI」和「倒水女神」，
///     给 珊瑚UI 补一个 珊瑚界面开场动效，女神引用直接传进去；
///   · 给 交换宝 补一个 转换按钮入场动效（它默认是隐藏的，挂组件不触发任何表现）。
/// 找不到就只打一条日志，绝不影响游戏。
/// </summary>
static class 珊瑚界面动效安装
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void 安装()
    {
        if (!珊瑚界面开场动效.启用) return;

        try
        {
            CoralGoddessVisibility 显隐 = null;
            CoralGoddessVisibility[] 全部 = Object.FindObjectsOfType<CoralGoddessVisibility>(true);
            for (int i = 0; i < 全部.Length; i++)
            {
                if (全部[i] != null) { 显隐 = 全部[i]; break; }
            }

            GameObject 珊瑚UI = 显隐 != null ? 显隐.gameObject : null;
            if (珊瑚UI == null)
            {
                Debug.LogWarning("[珊瑚界面动效] 没找到挂 CoralGoddessVisibility 的「珊瑚UI」，动效不安装");
                return;
            }

            if (珊瑚UI.GetComponent<珊瑚界面开场动效>() == null)
            {
                珊瑚界面开场动效 组件 = 珊瑚UI.AddComponent<珊瑚界面开场动效>();
                组件.女神 = 显隐.goddess;
            }

            Transform 交换宝 = 珊瑚UI.transform.Find("交换/交换宝");
            if (交换宝 != null && 交换宝.GetComponent<转换按钮入场动效>() == null)
                交换宝.gameObject.AddComponent<转换按钮入场动效>();

            Debug.Log($"[珊瑚界面动效] 已安装：珊瑚UI={珊瑚UI.name} 女神={(显隐.goddess != null ? 显隐.goddess.name : "未指定")} " +
                      $"交换宝={(交换宝 != null ? "已挂转换按钮动效" : "未找到")}（总开关={珊瑚界面开场动效.启用}）");
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[珊瑚界面动效] 安装失败（不影响游戏）：" + e.Message);
        }
    }
}
