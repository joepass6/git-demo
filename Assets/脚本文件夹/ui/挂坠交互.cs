using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 挂坠（缩小窗的第二形态）运行时装配：
///   1) 把「缩小窗游动」复用挂到 缩小窗/挂坠 上，让 鱼1/鱼2 在「框」的圆形范围内游动并播放预制体动画；
///   2) 按 Inspector 参数「链节数量」在运行时复制/显隐链节（不改场景 YAML）；
///   3) 绑定设置页里已有的「缩小窗挂件开关」Toggle，双向同步并持久化到 PlayerPrefs。
/// 全部按对象名查找（含 inactive），找不到只打日志，不抛异常。
/// </summary>
public class 挂坠交互 : MonoBehaviour
{
    public const string 开关键 = "PendantModeV1";

    [Header("链节（运行时生成，不改场景）")]
    [Tooltip("链条显示的链节数量（含场景里作为模板的那一节）")]
    [Range(1, 20)] public int 链节数量 = 6;
    [Tooltip("相邻链节中心间距 = 链节贴图「不透明部分」高度 × 该比例\n" +
             "（自动跳过贴图上下透明留白，换贴图不用重调；1 = 圆圈刚好相切，<1 = 轻微重叠）")]
    [Range(0.3f, 1.5f)] public float 链节间距比例 = 0.92f;

    [Header("逐节摆动（真物理：角速度积分，可甩整圈）")]
    [Tooltip("链节软硬 0~10：数值越大越软、波浪越明显（节间相位差大）；越小越硬，整条像一根棍子一起摆。\n" +
             "原理：刚度↑/衰减↑=波传得快、幅度几乎不变；耦合阻尼↑=相位被锁在一起、像棍子。\n" +
             "软硬主要调耦合阻尼（硬→锁相位；软→放相位），刚度/衰减保持中等让波传到底。\n" +
             "默认 8（≈ 刚度40 / 耦合阻尼2.4 / 衰减0.938），末端摆幅约顶端 72%，波浪明显。")]
    [Range(0f, 10f)] public float 链节软硬 = 8f;
    float 上次软硬 = -1f;
    [Tooltip("链节灵活度 0~10：数值越大响应越快、跟手越灵敏（甩一下起摆更快、更甩得动）。\n" +
             "只管「高频/响应速度」：切向力系数↑、角速度上限↑，不动软硬。")]
    [Range(0f, 10f)] public float 链节灵活度 = 5f;
    float 上次灵活度 = -1f;
    [Tooltip("重力强度（rad/s²）：提供 sin 回正力矩，支持大角度摆动")]
    [Range(0f, 80f)] public float 重力强度 = 12f;
    [Tooltip("切向力系数：光标速度 → 角加速度的换算（α = -速度 × 系数 ÷ 链节间距）；由「链节灵活度」驱动")]
    [Range(0f, 1.5f)] public float 切向力系数 = 0.45f;
    [Tooltip("整体角速度阻尼（1/s）：越大越稳、越快停下，越小越容易连续整圈")]
    [Range(0f, 10f)] public float 阻尼系数 = 2.2f;
    [Tooltip("角速度上限（rad/s）：快速甩动的硬上限，防止数值爆掉；由「链节灵活度」驱动")]
    [Range(5f, 40f)] public float 角速度上限 = 14f;
    [Tooltip("相邻链节的耦合刚度：越大波传得越快、末端追得越及时；越小末端永远追不上。默认 40。")]

    [Range(5f, 300f)] public float 摆动跟随刚度 = 40f;
    [Tooltip("相邻链节的耦合阻尼（软硬主因子）：越大节间相位被锁死（像棍子一起摆）；越小相位差大、波浪明显。\n" +
             "默认 2.4（软硬 8，软波浪）。")]
    [Range(0f, 40f)] public float 摆动跟随阻尼 = 2.4f;
    [Tooltip("逐节传递衰减：下一节目标角 = 上一节 × 该系数。越接近 1 末端摆幅越大；越小就算传到了也看不见在动。\n" +
             "默认 0.938（软硬 8），6 节后末端摆幅 ≈ 顶端的 72%，足够明显。")]
    [Range(0.8f, 1f)] public float 节间传递衰减 = 0.938f;

    [Header("圆框里的鱼")]
    [Tooltip("游动速度（挂坠本地坐标/秒；挂坠约 120x160）")]
    public float 游动速度 = 20f;
    [Tooltip("鱼高 = 圆框内径 × 该比例（下限），明显小于圆框")]
    [Range(0.05f, 0.6f)] public float 鱼高占框比例最小 = 0.20f;
    [Tooltip("鱼高 = 圆框内径 × 该比例（上限）")]
    [Range(0.05f, 0.9f)] public float 鱼高占框比例最大 = 0.30f;
    [Tooltip("鱼宽最多占圆框内径的比例")]
    [Range(0.1f, 1f)] public float 鱼宽占框比例最大 = 0.42f;

    RectTransform 挂坠;
    RectTransform 框;
    RectTransform 鱼1;
    RectTransform 鱼2;
    RectTransform 链节模板;
    缩小窗游动 游动;
    Toggle 开关;

    readonly List<GameObject> 链节实例 = new List<GameObject>();
    readonly List<RectTransform> 链节RT = new List<RectTransform>();
    float[] 节角 = new float[0];
    float[] 节角速度 = new float[0];
    float 链节间距设计;
    bool 已装配;
    // 可见高只量一次：GPU 读回不便宜，缓存「sprite → 不透明占高比例」，换贴图才重量
    Sprite 链节可见缓存精灵;
    float 链节可见缓存比例 = -1f;

    // 链条/徽章的原始布局（退出时完整还原）
    bool 链条原状已保存;
    Vector2 框原枢轴, 框原锚点;
    Quaternion 框原旋转;
    Vector2 模板原枢轴, 模板原锚点;
    Quaternion 模板原旋转;

    // 「装饰」运行时挂到框下；固定锚点表在第一次装配前录一次，之后每次都写同一组局部值
    bool 装饰已接管;
    // 装饰在「框」本地空间里的固定锚点（相对框 rect 中心），第一次装配前录一次，之后每次进入都写同一组值
    class 装饰锚 { public Transform t; public Vector2 偏移; public Quaternion 旋转; public Vector3 缩放; }
    readonly List<装饰锚> 装饰锚点 = new List<装饰锚>();
    Image 框原图;              // 框上的玻璃球图；装配时临时关闭，改由 [球框面] 子节点盖在内容上方
    GameObject 球框面;
    bool 框原图启用;

    // 鱼的原始位置（退出时还原，避免二次进入时鱼还挂在框下、尺寸错乱）
    bool 鱼原状已保存;
    Transform 鱼1原父, 鱼2原父;
    int 鱼1原索引, 鱼2原索引;
    Vector2 鱼1原位置, 鱼2原位置;
    Quaternion 鱼1原旋转, 鱼2原旋转;
    Vector3 鱼1原缩放, 鱼2原缩放;

    /// <summary>徽章中心在「挂坠」矩形本地坐标里的位置（以矩形中心为原点，y 向上）。</summary>
    public Vector2 徽章中心本地 { get; private set; }
    /// <summary>徽章（圆框）半径，设计单位。</summary>
    public float 徽章半径设计 => 框 != null ? Mathf.Min(框.rect.width, 框.rect.height) * 0.5f : 0f;
    /// <summary>链节间距（设计单位），供窗口边距计算用。</summary>
    public float 链节间距 => 链节间距设计;
    /// <summary>链条总高（链条顶端到徽章下沿），设计单位。</summary>
    public float 链条总高设计 => Mathf.Max(0f, 链节间距设计 * Mathf.Max(0, 链节数量)) + 徽章半径设计 * 2f;
    /// <summary>最后一节的角度（弧度），徽章跟随这个角度。</summary>
    public float 末端角 { get; private set; }

    // —— 调试用只读快照（用于逐帧证明物理是否积分、是否写进 Transform） ——
    public int 调试链节数 => 链节RT.Count;
    public Transform 调试首节 => 链节RT.Count > 0 ? 链节RT[0] : null;
    public float 调试首节角 => 节角.Length > 0 ? 节角[0] : 0f;
    public float 调试首节角速度 => 节角速度.Length > 0 ? 节角速度[0] : 0f;
    public float 调试首节旋转Z => 调试首节 != null ? 调试首节.localRotation.eulerAngles.z : 0f;
    public float 调试框旋转Z => 框 != null ? 框.localRotation.eulerAngles.z : 0f;

    /// <summary>前 3 节 + 最后一节的 localRotation.z（差值），用于核对没有逐节累积。</summary>
    public string 调试局部角列表()
    {
        int n = 链节RT.Count;
        if (n == 0) return "无";
        System.Func<int, float> 取 = i =>
        {
            RectTransform rt = 链节RT[Mathf.Clamp(i, 0, n - 1)];
            return rt != null ? Mathf.DeltaAngle(0f, rt.localRotation.eulerAngles.z) : 0f;
        };
        int 末 = n - 1;
        return $"L0={取(0):F1} L1={(n > 1 ? 取(1) : 0f):F1} L2={(n > 2 ? 取(2) : 0f):F1} L末={取(末):F1}";
    }

    /// <summary>前 3 节 + 最后一节的绝对角（物理角度），用于核对“越往下越大”是否消失。</summary>
    public string 调试绝对角列表()
    {
        int n = 节角.Length;
        if (n == 0) return "无";
        System.Func<int, float> 取 = i => 节角[Mathf.Clamp(i, 0, n - 1)] * Mathf.Rad2Deg;
        int 末 = n - 1;
        return $"W0={取(0):F1} W1={(n > 1 ? 取(1) : 0f):F1} W2={(n > 2 ? 取(2) : 0f):F1} W末={取(末):F1}";
    }

    // 链节参数变化检测（Inspector 里运行时改数量/间距要跟着重算锚点）
    int 上次链节数量 = -1;
    float 上次链节间距 = -1f;

    // 挂到运行时画布前的原始状态（退出时完整还原，防止窗口过程/布局残留）
    bool 原状已保存;
    bool 已挂在画布;
    Transform 原父;
    int 原层级;
    Vector2 原锚Min, 原锚Max, 原枢轴, 原锚点, 原尺寸;
    Vector3 原缩放;
    Quaternion 原旋转;
    Vector2 当前锚点像素 = new Vector2(12f, 12f);
    float 上次画布缩放 = -1f;
    Canvas 挂坠画布;
    float 目标屏幕宽度 = 120f;

    public static 挂坠交互 实例 { get; private set; }
    public static bool 挂坠开启 => PlayerPrefs.GetInt(开关键, 0) == 1;

    /// <summary>场景节点是否齐全（缺任何一个就让窗口控制器回退普通缩小窗）。</summary>
    public bool 可用 => 已装配 && 挂坠 != null && 框 != null && 鱼1 != null && 鱼2 != null;

    public RectTransform 挂坠Rect => 挂坠;
    public RectTransform 框Rect => 框;
    public Canvas 挂坠画布Canvas => 挂坠画布;

    /// <summary>链条最上面那一节的上沿，在 挂坠 本地坐标里相对矩形中心的 y（单位=设计单位）。</summary>
    public float 链节顶部Y { get; private set; }

    void Awake()
    {
        // 单例：场景对象和 [挂坠交互] 引导对象各有一个组件时，只保留最先初始化的一个。
        // 两个实例各自装配会重复生成链节（表现为“6 节显示 7 节”）。
        if (实例 != null && 实例 != this)
        {
            Debug.LogWarning($"[挂坠] 发现重复的挂坠交互实例（{name}），已禁用，避免重复装配");
            enabled = false;
            return;
        }
        实例 = this;

        // ===== 从 StreamingAssets/挂坠参数.txt 覆盖代码默认值 =====
        // 这个组件是运行时 AddComponent 创建的（场景/预制体没有序列化引用），
        // 编辑器 Play 里调好的数值原本带不进构建版；这份明文文件就是那条通道。
        // 文件缺失或某项解析失败 → 保持代码默认，不报错、不中断。
        bool 文件给软硬 = 挂坠参数文件.取浮点("链节软硬", ref 链节软硬);
        bool 文件给灵活度 = 挂坠参数文件.取浮点("链节灵活度", ref 链节灵活度);
        if (文件给软硬) 同步软硬();          // 先按滑杆映射一次，只给一个滑杆也能生效
        if (文件给灵活度) 同步灵活度();
        挂坠参数文件.取浮点("重力强度", ref 重力强度);
        挂坠参数文件.取浮点("切向力系数", ref 切向力系数);
        挂坠参数文件.取浮点("阻尼系数", ref 阻尼系数);
        挂坠参数文件.取浮点("角速度上限", ref 角速度上限);
        挂坠参数文件.取浮点("节间传递衰减", ref 节间传递衰减);
        bool 文件给刚度 = 挂坠参数文件.取浮点("摆动跟随刚度", ref 摆动跟随刚度);
        bool 文件给耦合阻尼 = 挂坠参数文件.取浮点("摆动跟随阻尼", ref 摆动跟随阻尼);
        bool 文件给分项 = 文件给刚度 || 文件给耦合阻尼;   // 显式分项最后写，覆盖滑杆映射值（尊重手调）

        // 旧默认迁移：只在“文件没提供摆动参数”且当前值确实是旧版默认组合时执行一次，
        // 绝不覆盖从文件读到的值。
        bool 是旧默认 = Mathf.Approximately(切向力系数, 0.45f) && Mathf.Approximately(阻尼系数, 1.8f)
                     && Mathf.Approximately(摆动跟随刚度, 35f) && Mathf.Approximately(角速度上限, 15f);
        bool 是上一版默认 = Mathf.Approximately(摆动跟随刚度, 42f) && Mathf.Approximately(摆动跟随阻尼, 6f)
                         && Mathf.Approximately(节间传递衰减, 0.925f);
        bool 需迁移 = (是旧默认 || 是上一版默认) && !文件给软硬 && !文件给分项;
        上次灵活度 = 需迁移 ? -1f : 链节灵活度;
        上次软硬 = 需迁移 ? -1f : 链节软硬;
        if (需迁移) Debug.Log("[挂坠][软硬] 检测到上一版默认参数，首帧按 软硬/灵活度 各迁移一次");
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void 启动()
    {
        var go = new GameObject("[挂坠交互]");
        DontDestroyOnLoad(go);
        go.AddComponent<挂坠交互>();
    }

    void Start()
    {
        绑定开关();
        装配();
    }

    void Update()
    {
        if (!已装配 || 链节模板 == null) return;
        if (链节数量 != 上次链节数量 || !Mathf.Approximately(链节间距比例, 上次链节间距))
        {
            链节数量 = Mathf.Clamp(链节数量, 1, 20);
            链节间距比例 = Mathf.Clamp(链节间距比例, 0.3f, 1.5f);
            生成链节();
            if (已挂在画布) 刷新枢轴();
        }
    }

    // ===================== 开关 =====================
    void 绑定开关()
    {
        // 设置页里用户自建的开关：名字含「挂件」或「挂坠」，含 inactive 也要扫
        foreach (Toggle t in Resources.FindObjectsOfTypeAll<Toggle>())
        {
            if (t == null || t.gameObject == null) continue;
            if (!t.gameObject.scene.IsValid()) continue;      // 排除 prefab 资源
            string n = t.gameObject.name;
            if (n.Contains("挂件") || n.Contains("挂坠"))
            {
                开关 = t;
                break;
            }
        }

        if (开关 == null)
        {
            Debug.LogWarning("[挂坠] 没找到名字含「挂件/挂坠」的 Toggle，开关不会绑定（挂坠模式仍按上次保存值 " + 挂坠开启 + "）");
            return;
        }

        开关.onValueChanged.RemoveListener(On开关变化);
        开关.SetIsOnWithoutNotify(挂坠开启);
        开关.onValueChanged.AddListener(On开关变化);
        Debug.Log($"[挂坠] 已绑定开关「{开关.gameObject.name}」，当前={(挂坠开启 ? "开" : "关")}");
    }

    void On开关变化(bool 开)
    {
        PlayerPrefs.SetInt(开关键, 开 ? 1 : 0);
        PlayerPrefs.Save();
        Debug.Log($"[挂坠] 开关切换：{(开 ? "开" : "关")}（已保存到 PlayerPrefs {开关键}）");

        // 通知窗口控制器做状态转移：开=正在最小档则切挂坠；关=退出挂坠回 0.9
        if (DesktopWindowController.实例 != null)
            DesktopWindowController.实例.挂坠开关变化(开);
        else if (!开)
            隐藏挂坠节点();
    }

    /// <summary>连续失败达到阈值时由窗口控制器调用：把开关回填为关并同步 Toggle（不再触发进入逻辑）。</summary>
    public void 强制关闭开关(string 原因)
    {
        PlayerPrefs.SetInt(开关键, 0);
        PlayerPrefs.Save();
        if (开关 != null) 开关.SetIsOnWithoutNotify(false);   // 只同步 UI，不再触发进入/退出逻辑
        Debug.LogWarning($"[挂坠] 已自动关闭「挂坠开关」（{原因}），下次点缩小仍显示最小档缩小窗");
    }

    void 隐藏挂坠节点()
    {
        if (挂坠 != null) 挂坠.gameObject.SetActive(false);
    }

    // ===================== 装配 =====================
    void 装配()
    {
        if (已装配) return;   // 幂等：Start 与控制器都可能在首帧调用
        Transform 缩小窗 = 深找("缩小窗");
        if (缩小窗 == null)
        {
            Debug.LogWarning("[挂坠] 场景里没找到「缩小窗」节点，挂坠装配跳过");
            return;
        }

        挂坠 = 深找("挂坠") as RectTransform;
        if (挂坠 == null)
        {
            Debug.LogWarning("[挂坠] 没找到「缩小窗/挂坠」节点（场景可能还没保存），装配跳过");
            return;
        }

        // 必须在「挂坠」子树里找：场景里还有缩小窗自己的「框/鱼1/鱼2」，全局按名字找会拿错节点
        框 = 子找(挂坠, "框") as RectTransform;
        鱼1 = 子找(挂坠, "鱼1") as RectTransform;
        鱼2 = 子找(挂坠, "鱼2") as RectTransform;
        链节模板 = 子找(挂坠, "链节") as RectTransform;

        Debug.Log($"[挂坠] 节点核对：挂坠={(挂坠 != null)} 框={(框 != null)} 鱼1={(鱼1 != null)} 鱼2={(鱼2 != null)} 链节={(链节模板 != null)}");

        接管装饰();
        生成链节();
        接鱼();
        建立球框面覆盖层();
        排序框内内容();
        已装配 = true;
        // 显隐只由 DesktopWindowController 通过 设置显示() 决定；
        // 装配过程绝不改挂坠的 activeSelf，否则会在“刚显示后”把它关掉（之前窗口消失的根因）。
    }

    /// <summary>链节：以场景里的「链节」为模板，按参数向上复制；少于参数时把多余实例关掉。</summary>
    void 生成链节()
    {
        foreach (GameObject g in 链节实例) if (g != null) DestroyImmediate(g);
        链节实例.Clear();
        链节RT.Clear();
        // 兜底：清掉任何残留的运行时链节（上一轮 Destroy 延迟、或异常中断留下的），
        // 保证“挂坠下链节节点数”每次进入都完全一致。
        for (int i = 挂坠 != null ? 挂坠.childCount - 1 : -1; i >= 0; i--)
        {
            Transform c = 挂坠.GetChild(i);
            if (c != null && c.name.StartsWith("链节_")) DestroyImmediate(c.gameObject);
        }

        上次链节数量 = 链节数量;
        上次链节间距 = 链节间距比例;

        if (链节模板 == null)
        {
            链节间距设计 = 0f;
            计算链节顶部Y(0f, 0f);
            return;
        }

        float 高 = 链节模板.rect.height;
        float 可见比例;
        bool 量到;
        float 可见高 = 取链节可见高(链节模板, 高, out 可见比例, out 量到);
        float 间距 = Mathf.Max(2f, 可见高 * 链节间距比例);
        链节间距设计 = 间距;
        Vector2 基准 = 链节模板.anchoredPosition;

        for (int i = 1; i < 链节数量; i++)
        {
            GameObject go = Instantiate(链节模板.gameObject, 链节模板.parent);
            go.name = $"链节_{i + 1}(运行时)";
            var rt = go.transform as RectTransform;
            if (rt != null) rt.anchoredPosition = 基准 + new Vector2(0f, 间距 * i);
            go.SetActive(true);
            链节实例.Add(go);
        }

        // 链节顺序：0 = 最上面（链条顶端），最后 = 最下面（接徽章）
        链节RT.Add(链节模板);
        foreach (GameObject g in 链节实例)
        {
            var rt = g.transform as RectTransform;
            if (rt != null) 链节RT.Add(rt);
        }

        保存链条原状();
        计算链节顶部Y(高, 间距);
        刷新枢轴();   // 链节数量/间距变了，枢轴必须跟着重算，否则链条顶端会偏离挂点
        节角 = new float[链节RT.Count];
        节角速度 = new float[链节RT.Count];
        布局链条();
        Debug.Log($"[挂坠] 链节：模板高={高:F1} 可见高={可见高:F1}" +
                  (量到 ? $"（读回：不透明占 {可见比例:P1}）" : "（兜底=整块贴图，没量到不透明范围）") +
                  $"，间距={间距:F1}（比例 {链节间距比例:F2}），显示 {链节数量} 节（运行时生成 {链节实例.Count} 节），链条顶部Y={链节顶部Y:F1}");
    }

    /// <summary>
    /// 链节贴图的「实际可见高度」（设计单位）。现在这张图是一枚不带底色的圆圈，
    /// 上下各留了一圈透明像素；按 RectTransform 整高算间距会把留白也算进去，
    /// 链节之间就空出一截、看起来断开。这里量出贴图不透明部分占的比例再乘 rect 高。
    /// 只量一次并缓存（按 sprite），换贴图才会重量；不在任何每帧路径里调用。
    /// </summary>
    float 取链节可见高(RectTransform rt, float 贴图高, out float 比例, out bool 量到)
    {
        比例 = 1f;
        量到 = false;
        Image 图 = rt != null ? rt.GetComponent<Image>() : null;
        Sprite 精灵 = 图 != null ? 图.sprite : null;
        Texture 贴图 = 精灵 != null ? 精灵.texture : null;
        if (贴图 == null) return 贴图高;

        if (精灵 == 链节可见缓存精灵 && 链节可见缓存比例 > 0f)
        {
            比例 = 链节可见缓存比例;
            量到 = true;
            return 贴图高 * 比例;
        }

        float 测到;
        if (!读回可见比例(精灵, 贴图, out 测到)) return 贴图高;

        比例 = 测到;
        量到 = true;
        链节可见缓存精灵 = 精灵;
        链节可见缓存比例 = 比例;
        return 贴图高 * 比例;
    }

    /// <summary>
    /// 贴图没开 Read/Write，只能 Blit 到临时 RT 再 ReadPixels 把 alpha 读回来，
    /// 扫出 sprite 区域里不透明像素的上下边界，返回它占 sprite.rect 高度的比例。
    /// 只在装配（或换链节贴图）时调用一次；读不到返回 false，由调用方退回整块高度。
    /// </summary>
    bool 读回可见比例(Sprite 精灵, Texture 贴图, out float 比例)
    {
        比例 = 1f;
        int 贴宽 = 贴图.width, 贴高 = 贴图.height;
        if (贴宽 <= 0 || 贴高 <= 0) return false;

        // 只为量比例：超过 256 的贴图先缩下来读回，避免一次拉几 MB 像素
        float 缩 = Mathf.Min(1f, 256f / Mathf.Max(贴宽, 贴高));
        int 读宽 = Mathf.Max(1, Mathf.RoundToInt(贴宽 * 缩));
        int 读高 = Mathf.Max(1, Mathf.RoundToInt(贴高 * 缩));

        RenderTexture 原激活 = RenderTexture.active;
        RenderTexture 临时RT = null;
        Texture2D 样本 = null;
        try
        {
            临时RT = RenderTexture.GetTemporary(读宽, 读高, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Graphics.Blit(贴图, 临时RT);
            RenderTexture.active = 临时RT;
            样本 = new Texture2D(读宽, 读高, TextureFormat.RGBA32, false, true);
            样本.ReadPixels(new Rect(0f, 0f, 读宽, 读高), 0, 0, false);
            样本.Apply(false, false);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[挂坠][链节] 读回贴图 alpha 失败（{e.GetType().Name}: {e.Message}），可见高退回整块");
        }
        finally
        {
            RenderTexture.active = 原激活;
            if (临时RT != null) RenderTexture.ReleaseTemporary(临时RT);
        }
        if (样本 == null) return false;

        Color32[] 像素 = 样本.GetPixels32();
        Destroy(样本);

        Rect 区域 = 精灵.textureRect;      // 像素，左下原点；整图 sprite 就是整张贴图
        int x0 = Mathf.Clamp(Mathf.FloorToInt(区域.x * 缩), 0, 读宽 - 1);
        int y0 = Mathf.Clamp(Mathf.FloorToInt(区域.y * 缩), 0, 读高 - 1);
        int x1 = Mathf.Clamp(Mathf.CeilToInt((区域.x + 区域.width) * 缩), x0 + 1, 读宽);
        int y1 = Mathf.Clamp(Mathf.CeilToInt((区域.y + 区域.height) * 缩), y0 + 1, 读高);

        int 上沿 = -1, 下沿 = -1;
        for (int y = y0; y < y1; y++)
        {
            int 行首 = y * 读宽;
            bool 有内容 = false;
            for (int x = x0; x < x1; x++)
            {
                if (像素[行首 + x].a > 8) { 有内容 = true; break; }
            }
            if (!有内容) continue;
            if (下沿 < 0) 下沿 = y;
            上沿 = y;
        }
        if (上沿 < 0) return false;        // 整片全透明：没有可量的内容

        float 可见行 = 上沿 - 下沿 + 1;
        float 整幅行 = Mathf.Max(1f, 精灵.rect.height * 缩);
        比例 = Mathf.Clamp(可见行 / 整幅行, 0.05f, 1f);
        return true;
    }

    /// <summary>链条顶端（最上一节的上沿）在 挂坠 本地坐标里的 y（相对矩形中心）。</summary>
    void 计算链节顶部Y(float 高, float 间距)
    {
        if (挂坠 == null) return;
        if (链节模板 == null)
        {
            链节顶部Y = 挂坠.rect.height * 0.5f;   // 没有链条时按徽章上沿当挂点
            return;
        }
        链节顶部Y = 链节模板.anchoredPosition.y + 间距 * Mathf.Max(0, 链节数量 - 1) + 高 * 0.5f;
    }

    /// <summary>记下链条/徽章第一次被接管的布局，退出时原样还原。</summary>
    void 保存链条原状()
    {
        if (链条原状已保存) return;
        if (链节模板 != null)
        {
            模板原枢轴 = 链节模板.pivot;
            模板原锚点 = 链节模板.anchoredPosition;
            模板原旋转 = 链节模板.localRotation;
        }
        if (框 != null)
        {
            框原枢轴 = 框.pivot;
            框原锚点 = 框.anchoredPosition;
            框原旋转 = 框.localRotation;
        }
        链条原状已保存 = true;
    }

    /// <summary>进入/退出挂坠时把逐节角度清零，避免上次残留的波形带进来。</summary>
    public void 重置链条姿态()
    {
        for (int i = 0; i < 节角.Length; i++) { 节角[i] = 0f; 节角速度[i] = 0f; }
        末端角 = 0f;
        if (挂坠 != null) 挂坠.localRotation = Quaternion.identity;
        布局链条();
    }

    /// <summary>
    /// 链节软硬 → 节间传递分项。只在“软硬数值变化”的那一帧同步一次，
    /// 之后不再写这些字段，所以 Inspector 里对分项的微调不会被每帧覆盖。
    /// </summary>
    void 同步软硬()
    {
        if (Mathf.Approximately(链节软硬, 上次软硬)) return;
        float t = Mathf.Clamp01(链节软硬 / 10f);
        // 软硬映射（t=0 硬 / t=1 软）：
        //   刚度：硬=60（超快传递、末端立刻跟上），软=35（够快传递、但不会把相位锁死）。
        //        刚度必须 ≥25 末端才追得上，否则再软也看不见波浪（根因就在这里）。
        //   耦合阻尼：硬=8（锁相位，整条像棍子），软=1（放相位，节间有明显相位差=波浪）。
        //        这是真正的"软硬"决定因子。
        //   衰减：维持 0.93~0.97 范围，让末端稳态幅度保持顶端的 70~86%。
        //        衰减太小（比如 0.85）就算传递速度够，末端幅度也只有 45% 看不见动。
        摆动跟随刚度 = Mathf.Lerp(60f, 35f, t);
        摆动跟随阻尼 = Mathf.Lerp(8f, 1f, t);
        节间传递衰减 = Mathf.Lerp(0.97f, 0.93f, t);
        上次软硬 = 链节软硬;
        Debug.Log($"[挂坠][软硬] 软硬={链节软硬:F1}(硬0-软10) → 刚度={摆动跟随刚度:F0} 耦合阻尼={摆动跟随阻尼:F1} 衰减={节间传递衰减:F3} 末端稳态比={Mathf.Pow(节间传递衰减, 5f):F2}");
    }

    /// <summary>
    /// 链节灵活度 → 响应速度分项（只动切向力与角速度上限，不改软硬）。
    /// 同样只在“灵活度数值变化”的那一帧同步一次。
    /// </summary>
    void 同步灵活度()
    {
        if (Mathf.Approximately(链节灵活度, 上次灵活度)) return;
        float t = Mathf.Clamp01(链节灵活度 / 10f);
        切向力系数 = Mathf.Lerp(0.15f, 0.75f, t);
        角速度上限 = Mathf.Lerp(8f, 20f, t);
        上次灵活度 = 链节灵活度;
        Debug.Log($"[挂坠][灵活度] 灵活度={链节灵活度:F1} → 切向={切向力系数:F2} ω上限={角速度上限:F0}");
    }

    /// <summary>
    /// 真物理摆动：角度用角速度积分，不设角度钳制，可以累积超过 ±360° 转整圈。
    /// 第 0 节受光标切向力 + 重力回正 + 阻尼；之后每节再与上一节弹簧耦合（带相位滞后），
    /// 形成波浪/螺旋。最后把每节绕自身顶端枢轴摆开、徽章接在最后一节下方。
    /// </summary>
    /// <param name="挂点速度X">光标（挂点）水平速度，px/s；不做低通，直接用原始速度做驱动力</param>
    public void 更新链条(float 挂点速度X, float dt)
    {
        同步软硬();      // 每帧检查，Inspector 改完下一帧生效
        同步灵活度();    // 每帧检查，Inspector 改完下一帧生效
        if (链节RT.Count == 0 || 挂坠 == null) return;
        if (节角.Length != 链节RT.Count)
        {
            节角 = new float[链节RT.Count];
            节角速度 = new float[链节RT.Count];
        }
        if (dt <= 0.0001f) dt = 1f / 60f;
        dt = Mathf.Min(dt, 0.05f);                    // 帧率抖动保护

        float g = Mathf.Max(0f, 重力强度);
        float 切向 = 切向力系数;
        float 阻尼 = Mathf.Max(0f, 阻尼系数);
        float ω上限 = Mathf.Clamp(角速度上限, 5f, 60f);
        float 耦合 = Mathf.Max(0f, 摆动跟随刚度);
        float 耦合阻尼 = Mathf.Max(0f, 摆动跟随阻尼);
        float 链长 = Mathf.Max(4f, 链节间距设计);
        int 节数 = 节角.Length;

        // ===== 单向耦合弹簧链（波浪 + 独立重力回正）=====
        // 上一节拉下一节，但下一节不拉上一节 → 不锁相位，允许大波浪。
        // 每节独立重力 sin(θ) 力矩 → 自然稳态是所有节角 = 0，晃完必回正。
        // 耦合目标 = θ[i-1]（1:1，不带衰减）→ 没有固有稳态偏角。
        //
        // α[0] = -挂点速度X*切向/链长 - g*sin(θ0) - 阻尼*ω0
        // α[i>0] = k*(θ[i-1]-θ[i]) + c*(ω[i-1]-ω[i]) - g*sin(θ[i]) - 阻尼*ω[i]

        float[] α = new float[节数];
        for (int i = 0; i < 节数; i++)
        {
            if (i == 0)
                α[i] = -挂点速度X * 切向 / 链长 - g * Mathf.Sin(节角[0]) - 阻尼 * 节角速度[0];
            else
            {
                α[i] = 耦合 * (节角[i - 1] - 节角[i])
                      + 耦合阻尼 * (节角速度[i - 1] - 节角速度[i])
                      - g * Mathf.Sin(节角[i])
                      - 阻尼 * 节角速度[i];
            }
        }

        for (int i = 0; i < 节数; i++)
        {
            节角速度[i] += α[i] * dt;
            节角速度[i] = Mathf.Clamp(节角速度[i], -ω上限, ω上限);
            if (Mathf.Abs(节角[i]) > 1000f) 节角[i] -= Mathf.Sign(节角[i]) * 1000f * Mathf.PI * 2f;
            节角[i] += 节角速度[i] * dt;
        }

        末端角 = 节角[节数 - 1];
        布局链条();
    }

    /// <summary>
    /// 按当前逐节角度摆放链节与徽章：每节枢轴在上端，下一节接上一节的下端。
    /// 注意：节角是物理积分出来的「弧度」，这里直接用于 sin/cos；只有 Quaternion.Euler 需要转成角度。
    /// </summary>
    void 布局链条()
    {
        if (挂坠 == null) return;

        float L = 链节间距设计;
        float r = 徽章半径设计;
        float h = Mathf.Max(1f, 挂坠.rect.height);
        // 以“枢轴”作为链条顶端：首节上沿正好落在挂点上，节数不会被视觉多出一节
        float 顶部 = (挂坠.pivot.y - 0.5f) * h;

        Vector2 关节点 = new Vector2(0f, 顶部);
        float 上一角 = 0f;   // 弧度
        for (int i = 0; i < 链节RT.Count; i++)
        {
            RectTransform rt = 链节RT[i];
            if (rt == null) continue;
            float 角 = i < 节角.Length ? 节角[i] : 0f;   // 弧度，绝对角
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = 关节点;
            // 链节是「挂坠」下的扁平兄弟节点（不是父子嵌套），父级恒为单位旋转，
            // 所以这里写绝对角就是世界角，不会逐节累加；真正要压的是逐节传递的幅度放大。
            rt.localRotation = Quaternion.Euler(0f, 0f, 角 * Mathf.Rad2Deg);
            关节点 += new Vector2(Mathf.Sin(角) * L, -Mathf.Cos(角) * L);
            上一角 = 角;
        }

        // 徽章挂在最后一节下端，跟随最后一节的角度
        徽章中心本地 = 关节点 + new Vector2(Mathf.Sin(上一角) * r, -Mathf.Cos(上一角) * r);
        if (框 != null)
        {
            框.pivot = new Vector2(0.5f, 1f);
            框.anchorMin = new Vector2(0.5f, 0.5f);
            框.anchorMax = new Vector2(0.5f, 0.5f);
            框.anchoredPosition = 关节点;
            框.localRotation = Quaternion.Euler(0f, 0f, 上一角 * Mathf.Rad2Deg);
        }
    }

    /// <summary>把 挂坠 的枢轴放到链条顶端，这样旋转 = 绕链条顶端摆动。</summary>
    void 刷新枢轴()
    {
        if (挂坠 == null) return;
        float h = Mathf.Max(1f, 挂坠.rect.height);
        挂坠.pivot = new Vector2(0.5f, (链节顶部Y + h * 0.5f) / h);
    }

    /// <summary>复用「缩小窗游动」：窗口=挂坠，边界=框，尺寸按圆框直径换算。</summary>
    void 接鱼()
    {
        if (挂坠 == null || 框 == null || 鱼1 == null || 鱼2 == null)
        {
            Debug.LogWarning("[挂坠] 框/鱼 节点不全，圆框游动未接入");
            return;
        }

        // 关键：鱼必须真正成为「框」的子节点。
        // 这样框摆动/旋转时鱼跟着一起转，坐标也以框内圆为基准，不会甩出圆外；
        // 若让鱼保持直立（世界朝向），框一转鱼就必然飞出，还要额外做反向旋转+圆形裁剪，复杂且容易露边。
        if (!鱼原状已保存)
        {
            鱼1原父 = 鱼1.parent; 鱼1原索引 = 鱼1.GetSiblingIndex();
            鱼1原位置 = 鱼1.anchoredPosition; 鱼1原旋转 = 鱼1.localRotation; 鱼1原缩放 = 鱼1.localScale;
            鱼2原父 = 鱼2.parent; 鱼2原索引 = 鱼2.GetSiblingIndex();
            鱼2原位置 = 鱼2.anchoredPosition; 鱼2原旋转 = 鱼2.localRotation; 鱼2原缩放 = 鱼2.localScale;
            鱼原状已保存 = true;
        }
        if (鱼1.parent != 框) { 鱼1.SetParent(框, false); }
        if (鱼2.parent != 框) { 鱼2.SetParent(框, false); }
        鱼1.localScale = Vector3.one;
        鱼2.localScale = Vector3.one;
        鱼1.localRotation = Quaternion.identity;
        鱼2.localRotation = Quaternion.identity;

        // 游动组件挂到「框」上：窗口=框，边界=框，鱼的 anchoredPosition 全部在框的本地空间里
        游动 = 框.GetComponent<缩小窗游动>();
        if (游动 == null) 游动 = 框.gameObject.AddComponent<缩小窗游动>();

        游动.启用 = true;
        游动.速度 = 游动速度;

        // 尺寸按「圆框内径」算：内径 = 框直径 × 内圈比例，鱼高只占内径 20%~30%
        float 框径 = Mathf.Min(框.rect.width, 框.rect.height);
        float 内圈比例 = 0.84f;
        float 内径 = 框径 * 内圈比例;
        float 窗高 = Mathf.Max(1f, 框.rect.height);
        float k = 内径 / 窗高;
        游动.鱼高最小比例 = Mathf.Max(0.02f, k * 鱼高占框比例最小);
        游动.鱼高最大比例 = Mathf.Max(游动.鱼高最小比例 + 0.01f, k * 鱼高占框比例最大);
        游动.鱼宽最大比例 = Mathf.Clamp(k * 鱼宽占框比例最大, 0.05f, 0.98f);
        游动.框内圈比例 = 内圈比例;

        // 朝向沿用缩小窗那份实例的设置（同一种鱼，原画朝向一致）
        foreach (缩小窗游动 other in Resources.FindObjectsOfTypeAll<缩小窗游动>())
        {
            if (other != null && other != 游动 && other.gameObject.scene.IsValid())
            {
                游动.鱼1原画朝右 = other.鱼1原画朝右;
                游动.鱼2原画朝右 = other.鱼2原画朝右;
                break;
            }
        }

        // 图库来自鱼图鉴页面，和缩小窗同一份
        Sprite[] 图库 = DesktopWindowController.收集鱼图库(挂坠.root);

        游动.初始化(框, 框, 鱼1, 鱼2, 图库);
        游动.刷新();

        Debug.Log($"[挂坠] 圆框游动已接入：框直径={框径:F1} 内径={内径:F1} " +
                  $"鱼高范围=框高的 {游动.鱼高最小比例:F3}~{游动.鱼高最大比例:F3}（=内径 {鱼高占框比例最小:P0}~{鱼高占框比例最大:P0}），鱼已挂到框下", this);
    }

    // ===================== 供窗口控制器驱动挂坠形态 =====================

    /// <summary>保证装配已完成（幂等）。进入挂坠时必须在“显示”之前调用，避免 Start 里的装配晚一帧执行。</summary>
    public void 确保装配()
    {
        if (!已装配) 装配();
    }

    public void 设置显示(bool 显示)
    {
        // 只负责显隐：绝不在这里触发装配，否则退出时“隐藏”会顺手重新装配一遍，
        // 把装饰/覆盖层/框原图在恢复后的正常界面里再改一遍（退出后残留的根因）。
        if (挂坠 != null) 挂坠.gameObject.SetActive(显示);
    }

    /// <summary>每次进入挂坠重新抽“最近出现的两条鱼”，并随机位置/速度/动画相位。</summary>
    public void 刷新鱼()
    {
        if (游动 != null) 游动.刷新();
    }

    /// <summary>绕链条顶端旋转（度）。正负只是方向，弹簧由窗口控制器算。</summary>
    public void 应用摆角(float 度)
    {
        if (挂坠 != null) 挂坠.localRotation = Quaternion.Euler(0f, 0f, 度);
    }

    /// <summary>
    /// 把 挂坠 挂到“已经在渲染”的 Canvas（界面ui 根画布）：点锚点(左上) + 枢轴落在链条顶端 + 按屏幕像素缩放。
    /// 不再自建 ScreenSpaceCamera 画布，避免新画布没进相机 RT 时整帧全透明。
    /// 第一次调用会记下原始父级/布局，退出时 挂回原处() 完整还原（不改场景 YAML）。
    /// </summary>
    public bool 挂到画布(Canvas 画布, float 屏幕宽度像素)
    {
        if (挂坠 == null || 画布 == null) return false;

        if (!原状已保存)
        {
            原父 = 挂坠.parent;
            原层级 = 挂坠.GetSiblingIndex();
            原锚Min = 挂坠.anchorMin;
            原锚Max = 挂坠.anchorMax;
            原枢轴 = 挂坠.pivot;
            原锚点 = 挂坠.anchoredPosition;
            原尺寸 = 挂坠.sizeDelta;
            原缩放 = 挂坠.localScale;
            原旋转 = 挂坠.localRotation;
            原状已保存 = true;
        }

        目标屏幕宽度 = Mathf.Max(1f, 屏幕宽度像素);
        挂坠画布 = 画布;
        if (挂坠.parent != 画布.transform)
        {
            挂坠.SetParent(画布.transform, false);
            挂坠.SetAsLastSibling();       // 画在同画布的其它 UI 之上
        }
        挂坠.anchorMin = new Vector2(0f, 1f);
        挂坠.anchorMax = new Vector2(0f, 1f);
        挂坠.sizeDelta = 原尺寸;                 // 点锚点下 sizeDelta 就是完整尺寸
        挂坠.localRotation = Quaternion.identity;
        已挂在画布 = true;
        刷新枢轴();
        应用画布缩放与锚点(当前锚点像素);
        return 挂坠.parent == 画布.transform;
    }

    /// <summary>挂点（链条顶端）在窗口内的像素位置（从窗口左上角算，y 向下）。</summary>
    public void 设置锚点像素(Vector2 从窗口左上角)
    {
        当前锚点像素 = 从窗口左上角;
        if (挂坠 != null && 已挂在画布)
        {
            应用画布缩放与锚点(从窗口左上角);
            上次画布缩放 = 画布缩放系数;
        }
    }

    /// <summary>
    /// 画布 scaleFactor 会在窗口缩放/CanvasScaler 更新后变化（挂载时可能还是旧值），
    /// 一旦变化就重算挂坠的 localScale 与锚点，否则挂坠会被缩小/移位，看起来“没画出来”。
    /// </summary>
    public void 每帧校准画布缩放()
    {
        if (!已挂在画布 || 挂坠 == null) return;
        float sf = 画布缩放系数;
        if (Mathf.Abs(sf - 上次画布缩放) > 0.001f)
        {
            float 旧 = 上次画布缩放;
            应用画布缩放与锚点(当前锚点像素);
            上次画布缩放 = sf;
            Debug.Log($"[挂坠] 画布缩放变化：sf {旧:F3} → {sf:F3}，已重算挂坠缩放与锚点（防止整块缩到看不见）");
        }
    }

    /// <summary>UI 单位的像素换算：1 画布单位 = canvas.scaleFactor 像素（ScreenSpaceCamera/Overlay 都一样）。</summary>
    public float 画布缩放系数 => 挂坠画布 != null ? Mathf.Max(0.01f, 挂坠画布.scaleFactor) : 1f;

    void 应用画布缩放与锚点(Vector2 从窗口左上角)
    {
        if (挂坠 == null) return;
        float sf = 画布缩放系数;
        float 设计宽 = Mathf.Max(1f, 原尺寸.x);
        float k = 目标屏幕宽度 / 设计宽 / sf;
        挂坠.localScale = new Vector3(k, k, 1f);
        挂坠.anchoredPosition = new Vector2(从窗口左上角.x / sf, -从窗口左上角.y / sf);
    }

    /// <summary>完整还原到挂坠画布挂载前的位置（父级/层级/锚点/尺寸/缩放/旋转）。</summary>
    public void 挂回原处()
    {
        if (挂坠 == null || !原状已保存) return;

        还原链条原状();

        if (原父 != null) 挂坠.SetParent(原父, false);
        挂坠.anchorMin = 原锚Min;
        挂坠.anchorMax = 原锚Max;
        挂坠.pivot = 原枢轴;
        挂坠.sizeDelta = 原尺寸;
        挂坠.anchoredPosition = 原锚点;
        挂坠.localScale = 原缩放;
        挂坠.localRotation = 原旋转;
        if (原父 != null)
            挂坠.SetSiblingIndex(Mathf.Clamp(原层级, 0, Mathf.Max(0, 原父.childCount - 1)));

        还原装饰();
        拆除球框面覆盖层();
        还原鱼();

        // 拆掉本次生成的链节，下次进入由 装配() 从模板重新生成，避免残留旧实例
        foreach (GameObject g in 链节实例) if (g != null) DestroyImmediate(g);
        链节实例.Clear();
        链节RT.Clear();
        节角 = new float[0];
        节角速度 = new float[0];
        上次链节数量 = -1;
        上次链节间距 = -1f;

        // 原状快照保留（只录一次），但重建标志必须复位，保证下次进入是“从原始状态重新装配”
        已装配 = false;
        装饰已接管 = false;
        已挂在画布 = false;
        挂坠画布 = null;
        球框面 = null;
        框原图 = null;
        当前锚点像素 = new Vector2(12f, 12f);
    }

    /// <summary>当前是否处于“未装配的原始态”（用结构判断，不靠布尔标志猜）。</summary>
    public bool 处于原始态
    {
        get
        {
            return 挂坠 != null && 原状已保存 && 挂坠.parent == 原父
                && 挂坠.localScale == 原缩放
                && 链节实例.Count == 0 && 球框面 == null;
        }
    }

    /// <summary>每次进入前强制复位：不在原始态就严格按快照写回，保证装配从确定状态开始。</summary>
    public void 强制复位到原始态()
    {
        if (!处于原始态) 挂回原处();
    }

    /// <summary>进入/退出各打一次，用来核对二次进入的状态是否对称。</summary>
    public string 状态摘要()
    {
        int 链节数 = 0;
        if (挂坠 != null)
            for (int i = 0; i < 挂坠.childCount; i++)
                if (挂坠.GetChild(i).name.StartsWith("链节")) 链节数++;
        string 装饰归属 = "";
        foreach (var a in 装饰锚点) if (a.t != null) 装饰归属 += $"{a.t.name}->{a.t.parent?.name} ";
        return $"挂坠.parent={(挂坠 != null && 挂坠.parent != null ? 挂坠.parent.name : "null")} " +
               $"localScale={(挂坠 != null ? 挂坠.localScale.ToString() : "null")} " +
               $"lossyScale={(挂坠 != null ? 挂坠.lossyScale.ToString() : "null")} " +
               $"框.localScale={(框 != null ? 框.localScale.ToString() : "null")} " +
               $"框.lossyScale={(框 != null ? 框.lossyScale.ToString() : "null")} " +
               $"链节实例={链节实例.Count} 挂坠下链节节点={链节数} " +
               $"装饰=[{装饰归属}] 覆盖层={(球框面 != null)} 已装配={已装配} 已接管={装饰已接管}";
    }

    /// <summary>
    /// 装饰：第一次装配前把「相对框 rect 中心的偏移/旋转/缩放」录成固定锚点；
    /// 之后每次进入都用 SetParent(框,false) + 写死这组局部值，不再用 worldPositionStays 做世界补偿。
    /// 这样结果与上一次退出时的状态完全无关，连续进出 3 次也一致。
    /// </summary>
    void 接管装饰()
    {
        if (装饰已接管 || 挂坠 == null || 框 == null) return;

        // 只在第一次（锚点表为空）时录入锚点；之后绝不覆盖
        if (装饰锚点.Count == 0)
        {
            Vector2 框中心 = 框.anchoredPosition + new Vector2(
                (0.5f - 框.pivot.x) * 框.rect.width,
                (0.5f - 框.pivot.y) * 框.rect.height);
            string 名单 = "";
            string 跳过 = "";
            for (int i = 0; i < 挂坠.childCount; i++)
            {
                Transform c = 挂坠.GetChild(i);
                if (c == null) continue;
                if (c == 框 || c == 鱼1 || c == 鱼2 || c == 链节模板) { 跳过 += c.name + " "; continue; }
                if (c.name.StartsWith("链节")) { 跳过 += c.name + " "; continue; }
                if (!c.gameObject.activeSelf) { 跳过 += c.name + "(inactive) "; continue; }
                var rt = c as RectTransform;
                if (rt == null) { 跳过 += c.name + "(非Rect) "; continue; }
                装饰锚点.Add(new 装饰锚 {
                    t = c,
                    偏移 = rt.anchoredPosition - 框中心,
                    旋转 = c.localRotation,
                    缩放 = c.localScale,
                });
                名单 += c.name + " ";
            }
            Debug.Log($"[挂坠][装饰] 首次录入锚点 {装饰锚点.Count} 个：{名单}| 未接管：{跳过}");
        }

        foreach (var a in 装饰锚点)
        {
            if (a.t == null) continue;
            a.t.SetParent(框, false);        // 不使用世界补偿
            var rt = a.t as RectTransform;
            if (rt != null) rt.anchoredPosition = a.偏移;
            a.t.localRotation = a.旋转;
            a.t.localScale = a.缩放;
        }
        装饰已接管 = true;
        Debug.Log($"[挂坠][装饰] 已接管 {装饰锚点.Count} 个（写死局部值）：{装饰锚点.Count} 个");
    }

    /// <summary>把「装饰」放回原来的父级/位置/缩放/层级。</summary>
    /// <summary>
    /// 球框面覆盖层：框上的 Image 是父节点，子节点（装饰/鱼）永远画在它上面。
    /// 为了让内容默认落在球框之下，这里把框原图临时关掉，在框下建一个同图同色的镜像子节点并放到最后一个兄弟，
    /// 渲染顺序变成：装饰/鱼 → 球框面（玻璃球在最上层）。退出时拆除并恢复原图。
    /// </summary>
    void 建立球框面覆盖层()
    {
        if (球框面 != null || 框 == null) return;
        框原图 = 框.GetComponent<Image>();
        if (框原图 == null)
        {
            Debug.Log("[挂坠][装饰] 框上没有 Image，跳过球框面覆盖层");
            return;
        }
        框原图启用 = 框原图.enabled;
        var go = new GameObject("[球框面](运行时)", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = go.GetComponent<RectTransform>();
        rt.SetParent(框, false);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.localRotation = Quaternion.identity;
        rt.localScale = Vector3.one;
        var oi = go.GetComponent<Image>();
        oi.sprite = 框原图.sprite;
        oi.color = 框原图.color;
        oi.material = 框原图.material;
        oi.type = 框原图.type;
        oi.preserveAspect = 框原图.preserveAspect;
        oi.raycastTarget = false;
        球框面 = go;
        框原图.enabled = false;
        rt.SetAsLastSibling();
        Debug.Log($"[挂坠][装饰] 已建立球框面覆盖层：sprite={(oi.sprite != null ? oi.sprite.name : "null")} colorA={oi.color.a:F2}，框原图已临时关闭");
    }

    /// <summary>显式指定框内内容的绘制顺序：装饰 → 鱼1 → 鱼2 → 球框面（最后=最上层）。</summary>
    void 排序框内内容()
    {
        if (框 == null) return;
        int idx = 0;
        foreach (var a in 装饰锚点)
            if (a.t != null && a.t.parent == 框) a.t.SetSiblingIndex(idx++);
        if (鱼1 != null && 鱼1.parent == 框) 鱼1.SetSiblingIndex(idx++);
        if (鱼2 != null && 鱼2.parent == 框) 鱼2.SetSiblingIndex(idx++);
        if (球框面 != null) 球框面.transform.SetSiblingIndex(idx);
        Debug.Log($"[挂坠][装饰] 框内顺序（从后到前）：装饰 {装饰锚点.Count} 个 → 鱼1 → 鱼2 → 球框面");
    }

    void 拆除球框面覆盖层()
    {
        if (球框面 != null) { DestroyImmediate(球框面); 球框面 = null; }
        if (框原图 != null) { 框原图.enabled = 框原图启用; 框原图 = null; }
    }

    /// <summary>退出时把鱼放回装配前的父级/层级/本地变换，保证二次进入重新接管。</summary>
    void 还原鱼()
    {
        if (!鱼原状已保存) return;
        if (鱼1 != null && 鱼1原父 != null)
        {
            鱼1.SetParent(鱼1原父, false);
            鱼1.anchoredPosition = 鱼1原位置;
            鱼1.localRotation = 鱼1原旋转;
            鱼1.localScale = 鱼1原缩放;
            鱼1.SetSiblingIndex(Mathf.Clamp(鱼1原索引, 0, Mathf.Max(0, 鱼1原父.childCount - 1)));
        }
        if (鱼2 != null && 鱼2原父 != null)
        {
            鱼2.SetParent(鱼2原父, false);
            鱼2.anchoredPosition = 鱼2原位置;
            鱼2.localRotation = 鱼2原旋转;
            鱼2.localScale = 鱼2原缩放;
            鱼2.SetSiblingIndex(Mathf.Clamp(鱼2原索引, 0, Mathf.Max(0, 鱼2原父.childCount - 1)));
        }
        鱼原状已保存 = false;
    }

    void 还原装饰()
    {
        if (挂坠 == null || 框 == null) return;
        Vector2 框中心 = 框.anchoredPosition + new Vector2(
            (0.5f - 框.pivot.x) * 框.rect.width,
            (0.5f - 框.pivot.y) * 框.rect.height);
        foreach (var a in 装饰锚点)
        {
            if (a.t == null) continue;
            a.t.SetParent(挂坠, false);
            var rt = a.t as RectTransform;
            if (rt != null) rt.anchoredPosition = a.偏移 + 框中心;
            a.t.localRotation = a.旋转;
            a.t.localScale = a.缩放;
        }
        装饰已接管 = false;
    }

    /// <summary>还原链节模板与徽章的枢轴/锚点/旋转（运行时接管过，退出必须复位）。</summary>
    void 还原链条原状()
    {
        if (!链条原状已保存) return;
        if (链节模板 != null)
        {
            链节模板.pivot = 模板原枢轴;
            链节模板.anchoredPosition = 模板原锚点;
            链节模板.localRotation = 模板原旋转;
        }
        if (框 != null)
        {
            框.pivot = 框原枢轴;
            框.anchoredPosition = 框原锚点;
            框.localRotation = 框原旋转;
        }
        链条原状已保存 = false;
        末端角 = 0f;
        for (int i = 0; i < 节角.Length; i++) { 节角[i] = 0f; 节角速度[i] = 0f; }
    }

    /// <summary>在指定根节点下按名字深查（含 inactive 子节点）。</summary>
    static Transform 子找(Transform 根, string 名)
    {
        if (根 == null) return null;
        if (string.Equals(根.name, 名, System.StringComparison.Ordinal)) return 根;
        for (int i = 0; i < 根.childCount; i++)
        {
            Transform hit = 子找(根.GetChild(i), 名);
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>按名字深查（含 inactive），排除 prefab 资源。</summary>
    static Transform 深找(string 名)
    {
        foreach (Transform t in Resources.FindObjectsOfTypeAll<Transform>())
        {
            if (t == null || t.gameObject == null) continue;
            if (!t.gameObject.scene.IsValid()) continue;
            if (string.Equals(t.name, 名, System.StringComparison.Ordinal)) return t;
        }
        return null;
    }

    /// <summary>
    /// 把当前 Inspector 里的实际值写回 StreamingAssets/挂坠参数.txt。
    /// 用法：Play 里调顺手 → 组件右上角齿轮菜单「导出当前参数到 StreamingAssets/挂坠参数.txt」→ 重新构建即生效。
    /// </summary>
    [ContextMenu("导出当前参数到 StreamingAssets/挂坠参数.txt")]
    public void 导出参数到文件()
    {
        var 窗口 = FindObjectOfType<DesktopWindowController>(true);
        var sb = new StringBuilder();
        sb.AppendLine("# 挂坠手感参数（构建版启动时读取，覆盖代码默认值）");
        sb.AppendLine("# 格式：键=值    # 后面是注释；文件缺失或某项解析失败 → 该项用代码默认值，不报错也不中断");
        sb.AppendLine("# 导出：Play 里调顺手后，在「挂坠交互」组件右上角齿轮菜单点「导出当前参数到 StreamingAssets/挂坠参数.txt」");
        sb.AppendLine();
        sb.AppendLine("# —— 软硬（低频：节间传递）——");
        sb.AppendLine("# 链节软硬 0~10：越大越软、波浪越明显；越小越硬，整条像一根棍子");
        sb.AppendLine($"链节软硬={数(链节软硬)}");
        sb.AppendLine("# 以下三项由「链节软硬」映射；这里写当前实际值，手动微调过也一起带进构建版");
        sb.AppendLine($"摆动跟随刚度={数(摆动跟随刚度)}");
        sb.AppendLine($"摆动跟随阻尼={数(摆动跟随阻尼)}");
        sb.AppendLine($"节间传递衰减={数(节间传递衰减)}");
        sb.AppendLine();
        sb.AppendLine("# —— 灵活度（高频：响应速度）——");
        sb.AppendLine("# 链节灵活度 0~10：越大越跟手、甩得越快（不改软硬）");
        sb.AppendLine($"链节灵活度={数(链节灵活度)}");
        sb.AppendLine($"切向力系数={数(切向力系数)}");
        sb.AppendLine($"角速度上限={数(角速度上限)}");
        sb.AppendLine();
        sb.AppendLine("# —— 其余物理 ——");
        sb.AppendLine($"重力强度={数(重力强度)}");
        sb.AppendLine($"阻尼系数={数(阻尼系数)}");
        sb.AppendLine();
        sb.AppendLine("# —— 窗口侧（挂坠在屏幕上的大小/挂点位置）——");
        if (窗口 != null)
        {
            sb.AppendLine($"挂坠屏幕宽度={数(窗口.挂坠屏幕宽度)}");
            sb.AppendLine($"挂坠挂点偏移={数(窗口.挂坠挂点偏移.x)},{数(窗口.挂坠挂点偏移.y)}");
        }
        else
        {
            sb.AppendLine("# 没找到 DesktopWindowController：这两项未导出，构建版沿用代码默认");
        }

        try
        {
            string 目录 = Application.streamingAssetsPath;
            if (!Directory.Exists(目录)) Directory.CreateDirectory(目录);
            string 文件 = Path.Combine(目录, 挂坠参数文件.文件名);
            File.WriteAllText(文件, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[挂坠][参数] 已导出当前参数 → {文件}");
        }
        catch (System.Exception e)
        {
            Debug.LogError("[挂坠][参数] 导出失败（构建版 StreamingAssets 只读，请在编辑器里导出）：" + e.Message);
        }
    }

    static string 数(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// 挂坠手感参数的明文持久化：StreamingAssets/挂坠参数.txt（键=值，# 注释）。
/// 懒加载一次并缓存；文件缺失 / 解析失败 → 该项用代码默认值，不报错中断。
/// 「挂坠交互」与「DesktopWindowController」启动时各自从这里覆盖自己的字段。
/// </summary>
public static class 挂坠参数文件
{
    public const string 文件名 = "挂坠参数.txt";

    // 只认这些键（其余行忽略，并在日志里列为“未知键”）
    static readonly string[] 浮点键 =
    {
        "链节软硬", "链节灵活度", "重力强度", "切向力系数", "阻尼系数",
        "角速度上限", "节间传递衰减", "摆动跟随刚度", "摆动跟随阻尼", "挂坠屏幕宽度"
    };
    static readonly string[] 向量键 = { "挂坠挂点偏移" };

    static bool 已加载;
    static readonly Dictionary<string, float> 浮点值 = new Dictionary<string, float>();
    static readonly Dictionary<string, Vector2> 向量值 = new Dictionary<string, Vector2>();

    public static string 路径 => Path.Combine(Application.streamingAssetsPath, 文件名);

    /// <summary>启动日志：读到了哪些值、哪些没提供而用代码默认、哪些解析失败。</summary>
    static void 确保加载()
    {
        if (已加载) return;
        已加载 = true;

        var 读取 = new List<string>();
        var 失败 = new List<string>();
        var 未知 = new List<string>();
        string[] 行 = null;
        bool 文件存在 = File.Exists(路径);
        if (文件存在)
        {
            try { 行 = File.ReadAllLines(路径, Encoding.UTF8); }
            catch (System.Exception e)
            {
                Debug.LogWarning("[挂坠][参数] 读取失败，全部用代码默认：" + e.Message);
            }
        }

        if (行 != null)
        {
            foreach (string 原始行 in 行)
            {
                if (原始行 == null) continue;
                string 行文 = 原始行.Trim().TrimStart('\uFEFF');
                if (行文.Length == 0 || 行文.StartsWith("#") || 行文.StartsWith("//")) continue;
                int 注释位 = 行文.IndexOf('#');
                if (注释位 >= 0) 行文 = 行文.Substring(0, 注释位).Trim();
                int 等号 = 行文.IndexOf('=');
                if (等号 < 0) 等号 = 行文.IndexOf('＝');
                if (等号 <= 0) continue;
                string 键 = 行文.Substring(0, 等号).Trim();
                string 值 = 行文.Substring(等号 + 1).Trim();
                if (键.Length == 0 || 值.Length == 0) continue;

                if (System.Array.IndexOf(浮点键, 键) >= 0)
                {
                    float f;
                    if (float.TryParse(值, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    { 浮点值[键] = f; 读取.Add($"{键}={数(f)}"); }
                    else 失败.Add($"{键}={值}");
                }
                else if (System.Array.IndexOf(向量键, 键) >= 0)
                {
                    Vector2 v;
                    if (解析向量(值, out v))
                    { 向量值[键] = v; 读取.Add($"{键}={数(v.x)},{数(v.y)}"); }
                    else 失败.Add($"{键}={值}");
                }
                else 未知.Add(键);
            }
        }

        var 未提供 = new List<string>();
        foreach (string 键 in 浮点键) if (!浮点值.ContainsKey(键)) 未提供.Add(键);
        foreach (string 键 in 向量键) if (!向量值.ContainsKey(键)) 未提供.Add(键);

        Debug.Log($"[挂坠][参数] 文件={(行 != null ? 路径 : (文件存在 ? "读取失败" : "未找到（全部用代码默认）"))} " +
                  $"读取({读取.Count})={(读取.Count > 0 ? string.Join(" ", 读取) : "无")} " +
                  $"用默认({未提供.Count})={(未提供.Count > 0 ? string.Join(" ", 未提供) : "无")} " +
                  $"解析失败({失败.Count})={(失败.Count > 0 ? string.Join(" ", 失败) : "无")}" +
                  (未知.Count > 0 ? $" 未知键({未知.Count})={string.Join(" ", 未知)}" : ""));
    }

    public static bool 取浮点(string 键, ref float 目标)
    {
        确保加载();
        float v;
        if (!浮点值.TryGetValue(键, out v)) return false;
        目标 = v;
        return true;
    }

    public static bool 取向量2(string 键, ref Vector2 目标)
    {
        确保加载();
        Vector2 v;
        if (!向量值.TryGetValue(键, out v)) return false;
        目标 = v;
        return true;
    }

    /// <summary>支持 "0,22" / "0 22" / "0;22" / 全角逗号分号。</summary>
    static bool 解析向量(string 文本, out Vector2 v)
    {
        v = Vector2.zero;
        string s = 文本.Replace('，', ',').Replace('；', ',').Replace(';', ',').Replace(' ', ',').Replace('\t', ',');
        string[] 段 = s.Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries);
        if (段.Length < 2) return false;
        float x, y;
        if (!float.TryParse(段[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) return false;
        if (!float.TryParse(段[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return false;
        v = new Vector2(x, y);
        return true;
    }

    static string 数(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

