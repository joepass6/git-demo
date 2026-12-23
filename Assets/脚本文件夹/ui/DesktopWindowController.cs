using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using Unity.Collections;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

/// <summary>
/// 桌宠窗口控制器 —— 每像素真透明（UpdateLayeredWindow），无插件、无色键
///   1. 无边框 + 置顶
///   2. 窗口自动贴合塔大小（自动找塔主体，排除夜市背景）
///   3. 相机渲到 RT（预乘 alpha）→ GPU 通道重排为 BGRA → ULW 每帧上屏
///   4. 滚轮缩放 = 窗口等比放大缩小（打包版），窗口位置不跳
///   5. 场景任意位置可拖窗口（UI 上按下除外）
///   6. 时钟拱门钉在塔顶，Ctrl+方向键微调 + 自动存档
/// </summary>
public class DesktopWindowController : MonoBehaviour
{
    [Header("窗口透明")]
    public bool enableTransparent = true;

    [Header("拖动窗口")]
    [Tooltip("点住场景任意位置拖动窗口（UI 上按下除外）")]
    public bool dragWindowAnywhere = true;
    [Tooltip("鼠标移动超过该像素数才真正开始拖动窗口，避免普通点击进入 Windows 模态拖动循环造成卡顿")]
    public float dragStartThreshold = 4f;
    Vector2 pendingDragStart;
    bool pendingDragArmed;

    [Header("滚轮缩放")]
    public Camera zoomCamera;
    [Tooltip("打包版：滚轮缩放=整个桌宠窗口放大缩小，这里是倍数范围")]
    public float minWindowScale = 0.1f;
    public float maxWindowScale = 0.9f;
    // 开局档位：取上限（等同以前的“1:1 贴合档”），运行时仍会被 FitWindowToTarget 钳进 [0.1, 0.9]
    float windowScale = 0.9f;

    /// <summary>
    /// 缩放档位范围直接采用 Inspector 上序列化的值（当前 0.1 ~ 0.9）。
    /// 不再把 0.1 / 0.9 当成“旧默认值”替换成 0.7 / 1.25 —— 那套迁移已按用户要求取消。
    /// </summary>
    float EffectiveMinWindowScale => minWindowScale;
    float EffectiveMaxWindowScale => maxWindowScale;

    /// <summary>存档 / PlayerPrefs 里 windowScale 的统一钳制范围（与 Inspector 的 0.1 / 0.9 对齐）。</summary>
    public const float SavedWindowScaleMin = 0.1f;
    public const float SavedWindowScaleMax = 0.9f;

    /// <summary>
    /// 老存档的 windowScale 迁移：以前会把 0.50 当成旧默认档抬到 1.0，
    /// 但 1.0 已经超出现在的上限 0.9，按用户要求取消这次抬升 —— 一律只钳到 [0.1, 0.9]。
    /// </summary>
    public static float MigrateLegacyWindowScale(float saved)
    {
        return Mathf.Clamp(saved, SavedWindowScaleMin, SavedWindowScaleMax);
    }

    /// <summary>
    /// UI 设计基准高度（像素）：取洞穴主体的实际像素高度（1:1 取景时约 996px）。
    /// 用 1080 时 UI 偏小（scaleFactor≈0.92），改成 1000 后又偏大（≈0.996），
    /// 1035 时构建版实测“有一点点小”，现在取 1005：
    /// UI 与 UiDesignHeight 成反比，1035 → 1005 即整体放大约 3.0%（不要一次调太多）。
    /// </summary>
    const float UiDesignHeight = 1005f;

    /// <summary>
    /// UI 基准比例：全局唯一的一处 UI 大小基准（改它 = 整体放大/缩小，不要逐个元素改字号）。
    /// 2026-12-12 用户要求「UI 整体再大一点」，0.94 → 0.987（+5% 一档）。
    /// 2026-12-17 用户要求「盖住拱门左右两块发光装饰，再整体放大一档」：
    ///   实测（ws=0.75、RT=1360、sf=1.0017）面板不透明外沿在装饰高度距面板中心 161.3px，
    ///   两块装饰外沿 169.5px → 当前露出 8.2px，覆盖至少需 ×1.051；
    ///   再叠 4% 余量 → ×1.093，故 0.987 → 1.08（相对上一版 +9.4%）。
    ///   面板锚定世界点不动，放大围绕锚点中心；顶端留白由 25.8px 收窄到约 10px（仍在窗口内）。
    /// 换档经验：若打包后发现面板内文字挤压或贴边裁切，按 −3% 回调一档（1.08 → 约 1.048）。
    ///
    /// 【必须乘 windowScale】否则滚轮缩放时相机 orthoSize 变了、UI 却纹丝不动：
    ///   世界像素/单位 = (texH/2) / orthoSize = (texH/2) / (baseOrtho/windowScale) ∝ windowScale
    ///   UI 像素/设计单位 = scaleFactor = texH/UiDesignHeight × UiBaseScaleRatio × windowScale ∝ windowScale
    /// 两者同比例变化，滚轮时 UI 与场景才会同步放大/缩小。
    /// 注意 texH 是窗口 RT 高度（窗口尺寸固定，不随滚轮变），所以 windowScale 是唯一的联动因子。
    ///
    /// 珊瑚需求文本不做额外字号放大，保持场景原始字号，也不动全局系数。
    /// </summary>
    const float UiBaseScaleRatio = 1.08f;

    /// <summary>窗口缩放真正生效后触发（参数=新的 windowScale）。一次性定位的 UI 靠它重新贴回场景物体。</summary>
    public static event Action<float> OnWindowScaleChanged;

    /// <summary>
    /// 当前滚轮档位（编辑器里恒为 1）。
    /// 世界→屏幕的“像素偏移”必须乘上它：场景在屏幕上的尺寸 ∝ windowScale，
    /// 固定像素偏移会让 UI 在缩小时离珊瑚越来越远、放大时贴得太近。
    /// </summary>
    public static float CurrentWindowScale { get; private set; } = 1f;

    /// <summary>场景里唯一的窗口控制器（设置开关/挂坠交互通过它驱动窗口）。</summary>
    public static DesktopWindowController 实例 { get; private set; }

    [Header("窗口按钮")]
    public Button minimizeButton;

    // 「缩到后台」按钮两段式状态：
    //   0 = 正常档位（下一次点击 = 缩到最小）
    //   1 = 已缩到最小档（下一次点击 = 最小化到任务栏）
    //   2 = 已最小化到任务栏（等 IsIconic 变回 false 时放大到最大档，状态回 0）
    int minimizeStage = 0;
#if !UNITY_EDITOR
    bool minimizeWasIconic = false;
    // 任务栏最小化状态（用于暂停/恢复 BGM）：与按钮两段式状态无关，Win+D / 标题栏最小化也算
    bool 上次任务栏最小化 = false;
    // 进入缩小窗（最小档）前的真实窗口位置：回到正常态时还原。
    // 只在「点缩到后台进入最小档」时写入，外部最小化（Win+D / 任务栏）不经过这里，不会写进 -32000 之类的脏坐标。
    Vector2 缩小前窗口位置;
    float 缩小前窗口档位 = -1f;
    bool 有缩小前窗口位置;
#endif

    [Header("缩小窗（缩小态显示）")]
    [Tooltip("缩小窗显示时把「缩小窗组」整层反向放大；关掉就按当前档位原样显示")]
    public bool 缩小窗最小档放大 = true;
    [Tooltip("缩小窗屏幕宽度 ≈「最高档正常大小」× 本占比（0.35 = 35%，1.0 = 和正常面板一样大）。实际放大 = 占比 × 最高档scaleFactor / 当前档scaleFactor")]
    [Range(0.15f, 1.2f)] public float 缩小窗目标宽度占比 = 0.35f;

    [Header("缩小窗自动切换（滚轮缩到阈值自动进入，放大自动恢复）")]
    [Tooltip("开启后不再需要点按钮：窗口缩放档位缩小到「进入档位」及以下自动进入缩小窗，放大到「退出档位」及以上自动恢复")]
    public bool 自动切换缩小窗 = true;
    [Tooltip("进入阈值（窗口缩放档位：0.9=最大，最小档以 Inspector 的 minWindowScale 为准）。建议略大于最小档")]
    [Range(0.05f, 1f)] public float 自动进入缩小窗档位 = 0.25f;
    [Tooltip("退出阈值（窗口缩放档位）。必须大于进入阈值，形成回差；放大到该档位才恢复普通界面，避免在阈值附近反复切换")]
    [Range(0.05f, 1f)] public float 自动退出缩小窗档位 = 0.32f;
    [Tooltip("进入判定延迟（秒）：档位进入阈值后保持这么久才切换；0 = 滚到阈值立刻切换")]
    [Range(0f, 1f)] public float 自动进入判定延迟 = 0f;
    [Tooltip("退出判定延迟（秒）：档位回到退出阈值后保持这么久才恢复；0 = 放大到阈值立刻恢复")]
    [Range(0f, 1f)] public float 自动退出判定延迟 = 0f;

    bool 自动缩小窗已进入;
    float 自动判定计时;
    RectTransform 缩小窗Rect;   // 缩小窗本体（背景板），鱼的尺寸/游动范围以它为准
    RectTransform 缩小窗组;     // 缩小窗组根（当前场景是「框」）：显示/隐藏、最小档放大都作用在这一层
    Transform 缩小窗框;         // 缩小窗自己那个「框」（挂坠里还有一个同名框，不能拿错）
    缩小窗游动 缩小窗鱼;
    Image 缩小窗玻璃原图;       // 圆形窗体自己的 Image：建覆盖层后临时关掉
    GameObject 缩小窗玻璃覆盖;   // [玻璃](运行时)：同图同色，放到最后一个兄弟 = 画在鱼之上
    // 缩小态要收起的正常内容（只关显示，不销毁）
    // 世界侧不用固定名字：鱼/珊瑚生成后都 SetParent(null) 变成独立根，必须按"根 + 有没有渲染器"来收
    readonly List<GameObject> 正常世界根 = new List<GameObject>();
    readonly List<bool> 正常世界根状态 = new List<bool>();
    static readonly string[] 常显根名单 = { "界面ui", "Main Camera", "透明窗口", "EventSystem", "保存游戏", "语言系统", "声音系统", 转场特效画布名 };
    float 隐藏巡检时间;
    Transform[] 正常面板子级;
    bool[] 正常面板子级状态;
    Image 正常面板底图;
    bool 正常面板底图状态;
    bool 正常内容已隐藏;
    Transform 一键缩放Trans;      // 按钮本体
    Transform 一键缩放顶层;        // 按钮在「面板根」下的直接子级（现在就是按钮自己，随 UI 一起缩放）
    int 一键缩放顶层原层级;
#if !UNITY_EDITOR
    Vector2 缩小窗基准位置;        // 组根的原始 anchoredPosition
    Vector3 缩小窗组基准缩放 = Vector3.one;
#endif

    // ==================== 挂坠模式（路线 B：窗口尺寸不变，挂坠画在光标处） ====================
    // 「缩到后台」第一下：设置里「缩小窗挂件开关」打开时进入挂坠形态，否则维持原缩小窗。
    [Header("挂坠模式（设置里「缩小窗挂件开关」打开后，最小档变成挂坠）")]
    [Tooltip("挂坠在屏幕上的宽度（像素，圆形徽章直径）")]
    public float 挂坠屏幕宽度 = 120f;
    [Tooltip("链条顶端在窗口内的最小边距（像素，从窗口左上角算）")]
    public Vector2 挂坠窗口内偏移 = new Vector2(12f, 12f);
    [Tooltip("挂点相对光标的偏移（屏幕像素，x 右 / y 下）；挂坠挂在鼠标下方一点")]
    public Vector2 挂坠挂点偏移 = new Vector2(0f, 22f);
    [Tooltip("【已停用】拖尾滞后系数：位置已改为刚性跟手，此值不再参与挂点计算（保留字段仅为兼容旧场景/参数文件）")]
    [Range(0f, 0.06f)] public float 挂坠拖尾系数 = 0f;
    [Tooltip("【已停用】拖尾最大偏移（像素）：位置已改为刚性跟手，此值不再参与挂点计算")]
    public float 挂坠拖尾上限 = 0f;
    [Tooltip("开始/结束跟随调试日志：连续打印 光标/挂点/窗口/帧号，用来区分“挂点没跟上”还是“窗口没跟上”")]
    public bool 挂坠跟随调试;
    [Tooltip("【已停用】跟随最大速度（像素/秒）：位置已改为刚性跟手，此值不再参与挂点计算")]
    public float 挂坠最大跟随速度 = 4000f;
    [Tooltip("【已停用】跟随平滑系数：位置已改为刚性跟手，此值不再参与挂点计算")]
    public float 挂坠跟随平滑 = 0f;
    // 摆动参数（重力/切向力/阻尼/角速度上限/节间耦合）都在 挂坠交互 组件上，Inspector 可调。

    const string 挂坠画布名 = "[挂坠画布]";
    Canvas 挂坠画布;
    bool 挂坠模式;
    // 滚轮缩到最小档后只尝试一次进入挂坠（失败保持降级后的缩小窗，不每帧重试）；
    // 按钮路径置真，保证「点缩小窗按钮」这一次不会被自动路径抢成挂坠。
    bool 挂坠自动已尝试;
    float 挂坠进入时刻;
    bool 挂坠可点击;
    Vector2 挂坠挂点;              // 链条顶端屏幕坐标
    Vector2 挂坠实际内偏移 = new Vector2(12f, 12f);   // 链条顶端在窗口内的像素位置（含徽章半径与摆动余量）
    Vector2 挂坠上次光标;
    Vector2 挂坠光标速度;          // 平滑后的光标速度（px/s），只用于驱动摆动
    float 挂坠物理日志截止;        // 进入挂坠后前 3 秒逐帧打点（证明物理/Transform 写入）
    float 挂坠物理日志下次;
    bool 挂坠采样已告警;           // 只告警一次，避免每帧刷屏
    bool 挂坠渲染已打点;
#pragma warning disable 0414
    int 穿透待定 = -1;             // 穿透去抖：待生效的期望状态（1=穿透 0=可点），仅构建路径使用
    float 穿透待定起始;
#pragma warning restore 0414
    Rect 挂坠徽章屏幕;
    Rect 挂坠范围屏幕;
    // 下面这些字段的读写都在构建版（#if !UNITY_EDITOR）的窗口/区域路径里；
    // 编辑器编译时那部分被条件编译掉，Unity 会报 CS0414“赋值未使用”，这里显式关闭。
#pragma warning disable 0414
    int 挂坠上次窗口X = int.MinValue, 挂坠上次窗口Y = int.MinValue;

    // 点击穿透：不裁剪窗口。默认整窗 WS_EX_TRANSPARENT（鼠标穿透），光标进入徽章矩形时临时取消穿透。
    int 挂坠穿透样式 = -1;             // -1 未知 / 1 整窗穿透 / 0 可点
    bool 挂坠上次左键, 挂坠上次右键;
    // （区域坐标字段已移除：不再做窗口裁剪）
#pragma warning restore 0414

    // 进入前的显隐快照：进入失败时回滚，保证「缩小窗」不会跟着挂坠一起消失
    bool 挂坠快照有效;
    bool 快照缩小窗显, 快照挂坠显;
    bool 挂坠本轮已记失败;
    const string 挂坠失败计键 = "PendantFailCountV1";
    const int 挂坠自动关阈值 = 3;

    // 看门狗：进入后 2.5s 内必须确认“挂坠真的被画到了窗口 RT 上”，否则强制退出挂坠
    const float 挂坠看门狗秒 = 2.5f;
    Canvas 挂坠宿主画布;          // 实际挂载的 Canvas（优先界面ui 根画布）
    bool 挂坠确认可见;
    bool 挂坠退出中;
    bool 挂坠采样有效;
    int 挂坠采样X, 挂坠采样Y;
    // 徽章是“圆环+鱼”，正中心常常是镂空；单点采样会误判成没画出来，所以采多点（任一命中即算可见）
    int 挂坠采样点数;
    readonly int[] 挂坠采样点X = new int[9];
    readonly int[] 挂坠采样点Y = new int[9];
    int 挂坠采样命中帧数, 挂坠采样透明帧数;
    int 挂坠最后采样Alpha = -1;
#pragma warning disable 0414
    bool 挂坠上次SetWindowPos成功 = true;   // 只在构建版诊断里读取
#pragma warning restore 0414
    int 挂坠ULW连续失败;

    // ==================== 挂坠转场特效（缩到最小档 → 挂坠的那一瞬间） ====================
    // 复用现成贴图：Resources/Effects/气泡2（气泡）、Resources/Effects/挂坠转场/star_*（白星）。
    // 画在独立 ScreenSpaceCamera 画布上，按屏幕像素播放，不跟相机 orthoSize / CanvasScaler 一起缩放。
    const string 转场特效画布名 = "[挂坠转场特效]";
    [Header("挂坠转场特效")]
    [Tooltip("缩到最小档变成挂坠的瞬间，爆出气泡+星星；退出挂坠时反向收束")]
    public bool 启用挂坠转场特效 = true;
    [Tooltip("一次爆出的气泡数量")]
    [Range(0, 160)] public int 转场气泡数量 = 80;
    [Tooltip("一次爆出的星星数量")]
    [Range(0, 160)] public int 转场星星数量 = 70;

    Canvas 转场特效画布;
    Sprite 转场气泡精灵;
    readonly Sprite[] 转场星星精灵 = new Sprite[3];
    bool 挂坠转场已就绪;       // 成功进入挂坠后才允许播退出反向特效
    bool 挂坠转场已爆发;       // 进入时的爆发是否真的播过（中途取消进入就不播反向）
    bool 待进入转场爆发;       // 进入挂坠后等缩放插值真正落到最小档再播
    float 转场待播日志时间;      // 等待缩放到位时每 0.5s 打一次点，便于确认卡在哪
    bool 应用退出中;           // 退出游戏时不再创建转场特效对象
    readonly List<转场粒子> 转场粒子池 = new List<转场粒子>();
    readonly List<转场粒子> 转场活跃粒子 = new List<转场粒子>();


    [Header("画面居中")]
    public Transform centerTarget;
    public Vector2 centerOffset;

    [Header("窗口贴合场景")]
    public bool fitWindowToTarget = true;
    [Tooltip("窗口正方形边长 = 屏幕高 × 本比例（与缩放档位无关，滚轮只改画面缩放）")]
    [Range(0.3f, 1f)] public float fitHeightRatio = 0.85f;
    public bool useManualFitSize = false;
    public Vector2 manualFitSize = new Vector2(7f, 10f);
    [Tooltip("自动贴合只统计塔主体周围这个半径内的 Sprite，排除远处大图")]
    public float fitRadius = 5f;
    [Tooltip("白名单：这些名字的对象（含其子物体）不受 fitRadius 距离限制，强制并入贴合包围盒")]
    public string[] fitAlwaysIncludeNames = { "神明" };

    [Header("神明显隐")]
    [Tooltip("神明物体；留空则运行时按名字自动查找")]
    public GameObject godRoot;
    public string godRootName = "神明";
    const string GodVisibleKey = "WindowGodVisible";
    bool godVisible = true;
    bool godStateLoaded;

    // 旧场景里序列化的是 0.438（历史默认）。改字段初始值不会影响已保存的场景，
    // 所以这里显式把“旧默认值”迁移为新默认值；用户手动改成其他值时仍然尊重用户值。
    // 0.62 是上一版默认（正方形改版前），也一起迁移到 0.75。
    const float LegacyFitHeightRatio = 0.438f;
    const float LegacyFitHeightRatio2 = 0.62f;
    const float LegacyFitHeightRatio3 = 0.75f; // 上一版正方形默认，迁移到 0.85
    const float DefaultFitHeightRatio = 0.85f;
    float EffectiveFitHeightRatio =>
        (Mathf.Abs(fitHeightRatio - LegacyFitHeightRatio) < 0.001f ||
         Mathf.Abs(fitHeightRatio - LegacyFitHeightRatio2) < 0.001f ||
         Mathf.Abs(fitHeightRatio - LegacyFitHeightRatio3) < 0.001f)
            ? DefaultFitHeightRatio
            : fitHeightRatio;

    [Header("窗口行为")]
    // 默认不置顶：桌面窗口压在其它程序上会让玩家"想挪却挪不动"，置顶改成玩家自己在设置里开。
    // 真正的初值在 Awake 里按 PlayerPrefs 决定（无记录 = false）。
    public bool topMost = false;
    const string TopMostKey = "WindowTopMost";

    // 窗口位置/缩放属于“显示偏好”，放 PlayerPrefs（每次拖动/缩放后 1 秒内落盘），
    // save.json 里的 windowState 继续保留，作为老存档的一次性迁移来源。
    const string WindowPosXKey = "WindowPosX";
    const string WindowPosYKey = "WindowPosY";
    const string WindowScalePrefKey = "WindowScale";

    [Header("点击诊断")]
    [Tooltip("每次鼠标按下打印屏幕坐标/客户区/UI 射线命中，用于定位“按钮点不到”；定位完可关掉")]
    public bool debugClickLog = true;

    [Header("时钟面板锁定塔身")]
    public bool lockClockToTower = true;
    [Tooltip("微调偏移（世界单位），Ctrl+方向键调完自动存档")]
    public Vector2 clockNudgeOffset = Vector2.zero;

    // 贴合状态（固定窗口尺寸，不再因 SetResolution 跳动）
    int fitW, fitH;
    float baseOrthoSize; // 贴合时的 orthographicSize，缩放时做基准

    // 滚轮防抖：累积滚动量，停转 150ms 后才真正改 orthographicSize
    float pendingZoomScroll;
    float zoomDebounceDeadline;
    // 缩放连续插值的目标档位（<0 表示无目标）：滚轮停止累计后把档位收到这里，
    // 再由 ApplyZoomDebounce 每帧逼近，避免 0.05 档硬跳。到达后置 -1 即彻底停写。
    float 目标windowScale = -1f;
    // 插值上一次写入的档位：用于发现「插值期间别人改了档位」（按钮 / 读档 / 贴底缩小都直接调
    // ApplyWindowScale），发现后立刻放弃本次插值，避免两份写入互相拉扯。
    float 插值上次写入 = -1f;
    // Windows 每格滚轮 = 0.1，ZoomStep=0.5 → 每格 0.05 档；
    // 0.1 ~ 0.9 正好 16 档（旧值 0.05 时每格只有 0.005，走完 0.1→0.9 要 160 格，实际不可用）
    const float ZoomStep = 0.5f;

    // Shift+Space 贴底缩小功能
    bool isMiniBottomMode = false;
    float savedWindowScale;
    Vector2 savedWindowPos;

    // 时钟锁定
    UIFollower clockFollower;
    Bounds lastFitBounds;
    bool hasFitBounds;
    // 塔主体（洞口那个最细最高的主 Sprite）的中心 x：世界锚定的水平基准。
    // 总包围盒含两侧钟乳石/装饰，其 center.x 不等于洞口中心，直接用会让拱门与洞口错开。
    float 塔主体中心x;
    bool 有塔主体中心x;
    const string ClockNudgeXKey = "ClockNudgeOffsetX";
    const string ClockNudgeYKey = "ClockNudgeOffsetY";

    // UI 锚定点：场景里的空物体「ui锚定点」，在场景中移动它即可整体平移「显示面板」整组
    const string UiAnchorName = "ui锚定点";
    RectTransform uiAnchorPanel;
    Transform uiAnchorTarget;
    bool uiAnchorResolved;
    float uiAnchorLastLogTime;
    float uiAnchorHeartbeatTime;
    // Canvas 缓存（避免热路径反复 FindObjectsOfType）
    List<Canvas> cachedCanvases = new List<Canvas>();
    const float CanvasCacheRefreshInterval = 5f;  // 每 5 秒刷新一次缓存（运行时新建的 UI 也能被捕获）
    float canvasCacheRefreshTimer;

    // ============ Win32 API ============
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int  GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] static extern int  SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT lprc, uint dwFlags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    const int SW_SHOWNOACTIVATE = 4;
    // 点击穿透：整窗 WS_EX_TRANSPARENT 动态切换 + 光标轮询（不裁剪窗口、不子类化窗口过程）
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    const uint SPI_GETWORKAREA = 0x0030;
    const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    static readonly IntPtr DPI_AWARE_PER_MONITOR_V2 = new IntPtr(-4);

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int  ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")]  static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")]  static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")]  static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
    [DllImport("gdi32.dll")]  static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")]  static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

    const int  GWL_STYLE = -16, GWL_EXSTYLE = -20;
    const uint WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
    const uint WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000, WS_SYSMENU = 0x00080000;
    const uint WS_EX_LAYERED = 0x00080000, WS_EX_TOPMOST = 0x00000008, WS_EX_TRANSPARENT = 0x00000020;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_FRAMECHANGED = 0x0020, SWP_NOACTIVATE = 0x0010;
    const int  SW_MINIMIZE = 6;
    const uint WM_NCLBUTTONDOWN = 0xA1;
    static readonly IntPtr HTCAPTION = new IntPtr(2);
    const uint ULW_ALPHA = 2;

    IntPtr hwnd;
    bool transparentReady;
    RenderTexture rt;
    RenderTexture rtPremul;      // GPU 预乘后的中间 RT（无深度，尺寸与 rt 一致），双缓冲 A
    RenderTexture rtPremul2;     // 双缓冲 B：A 在异步回读时写 B，避免读写同一张 RT
    Material premulMat;          // 预乘 + BGR 重排材质，创建一次后复用
    Texture2D readback;
    IntPtr memDC = IntPtr.Zero, dib = IntPtr.Zero, dibOld = IntPtr.Zero, dibBits = IntPtr.Zero;
    int texW, texH;
    byte[] bgra;                 // 正在上屏的一帧（BGRA）
    byte[] bgraPending;          // GPU 回读落点

    // 异步回读状态：GPU→CPU 的整帧回读是每帧最大的停顿来源（1200×1200×4≈5.8MB），
    // 改成 AsyncGPUReadback 后 CPU 不再等 GPU，代价是上屏比逻辑帧晚 1 帧。
    int premulPending = -1;      // 正在回读的缓冲下标，-1 = 空闲
    int premulWrite;             // 本帧写入的缓冲下标
    bool asyncReadbackEnabled;
    bool frameReady;

    // 性能计数：每 300 帧打一条，用户回传日志即可判断卡顿是否来自上屏
    int presentFrameCount;
    float presentAccumMs;
    //复用同一个 Stopwatch，避免每帧 StartNew 产生一个小对象（上屏链路每帧都会走）
    static readonly System.Diagnostics.Stopwatch s_presentWatch = new System.Diagnostics.Stopwatch();
#pragma warning disable 0414
    float lastRepairTime;   // 只在构建版窗口自愈/任务栏恢复路径使用
#pragma warning restore 0414

    // 公开的 RT 尺寸（供其他脚本做 Screen→RT 坐标转换）
    public static int RTWidth { get; private set; }
    public static int RTHeight { get; private set; }

    /// <summary>
    /// 屏幕坐标（Input.mousePosition 所在空间，即窗口客户区像素）→ RenderTexture 像素。
    ///
    /// 这是全项目唯一的“鼠标 → RT”换算入口：鱼点击、珊瑚拖拽、UI 射线、
    /// 世界坐标悬停判定都必须调它，不要再各写一套（编辑器/打包版各写一份补丁，
    /// 迟早会有一处漏掉或多乘一次）。
    ///
    /// 透明窗口把画面渲进固定尺寸的 RT，而窗口被 SetWindowPos 改成另一个尺寸；
    /// 只有当 Screen 尺寸与 RT 尺寸不同才需要缩放，相同时原样返回（开销为零）。
    /// 编辑器里 RTWidth=0，退回相机像素尺寸，通常与 Screen 相同 → 等价于不换算。
    /// </summary>
    public static Vector2 ScreenToRenderTexturePoint(Vector2 screenPos)
    {
        float sw = Screen.width, sh = Screen.height;
        Camera cam = Camera.main;
        float rw = RTWidth > 0 ? RTWidth : (cam != null ? cam.pixelWidth : 0);
        float rh = RTHeight > 0 ? RTHeight : (cam != null ? cam.pixelHeight : 0);
        if (sw <= 0f || sh <= 0f || rw <= 0f || rh <= 0f) return screenPos;
        if (Mathf.Approximately(sw, rw) && Mathf.Approximately(sh, rh)) return screenPos;
        return new Vector2(screenPos.x * rw / sw, screenPos.y * rh / sh);
    }

    /// <summary>
    /// 屏幕坐标 → 相机世界坐标。2D 正交相机下 z 取近裁剪面即可（x/y 与 z 无关）。
    /// </summary>
    public static Vector3 ScreenToWorldPointCorrect(Camera cam, Vector2 screenPos)
    {
        if (cam == null) cam = Camera.main;
        if (cam == null) return new Vector3(screenPos.x, screenPos.y, 0f);
        Vector2 rtPos = ScreenToRenderTexturePoint(screenPos);
        return cam.ScreenToWorldPoint(new Vector3(rtPos.x, rtPos.y, cam.nearClipPlane));
    }

    /// <summary>
    /// 鼠标是否点在场景里可点击的对象上（鱼/珊瑚）。
    ///
    /// 透明窗口版里“点场景任意位置拖动窗口”会立刻进入 Windows 模态拖动循环，
    /// Unity 这一帧及之后收不到输入 → 表现就是“点鱼没反应、窗口反而动了”。
    /// 编辑器里 HandleWindowDrag 是空操作，所以编辑器没有这个症状。
    /// </summary>
    bool IsPointerOverWorldInteractable()
    {
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null) return false;

        Vector2 world = ScreenToWorldPointCorrect(cam, Input.mousePosition);
        Collider2D[] hits = Physics2D.OverlapPointAll(world);
        for (int i = 0; i < hits.Length; i++)
        {
            Collider2D h = hits[i];
            if (h == null) continue;
            if (h.GetComponentInParent<鱼运动>() != null) return true;
            if (h.CompareTag("coral")) return true;
        }
        return false;
    }

    // ==================== DPI ====================
    void MakeProcessDpiAware()
    {
        if (SetProcessDpiAwarenessContext(DPI_AWARE_PER_MONITOR_V2) != IntPtr.Zero)
            Debug.Log("[桌面窗口] DPI = PerMonitorV2");
        else if (SetProcessDPIAware())
            Debug.Log("[桌面窗口] DPI = System Aware");
    }

    // ==================== Start ====================
    void Awake()
    {
        实例 = this;
        // 窗口侧手感参数允许被 StreamingAssets/挂坠参数.txt 覆盖（构建版同样生效）；
        // 文件缺失/解析失败时保持 Inspector 或代码默认。
        挂坠参数文件.取浮点("挂坠屏幕宽度", ref 挂坠屏幕宽度);
        挂坠参数文件.取向量2("挂坠挂点偏移", ref 挂坠挂点偏移);

        // 置顶偏好：必须在最早期读取（Awake），否则设置面板的 Toggle 可能在 Start 之前
        // 就按 Inspector 里的默认值初始化，显示状态和真实状态对不上。
        // 首次启动（没有记录）一律不置顶：桌面宠物默认压在别人窗口上，玩家连拖都拖不动。
        if (PlayerPrefs.HasKey(TopMostKey))
            topMost = PlayerPrefs.GetInt(TopMostKey) == 1;
        else
            topMost = false;

        // 场景相机序列化下来是不透明背景（#373737, a=1），这是窗口里"场景最底层"的黑底。
        // 必须在第一帧渲染前就改成透明清屏，否则透明窗口会先露出整块黑矩形。
        保持相机背景透明();
    }

    void Start()
    {
        // 神明开关：必须先按存档显隐，再算贴合包围盒（否则关掉后仍会被白名单撑大窗口）
        LoadGodState();

        // 窗口位置/缩放：在第一次摆窗口之前就按 PlayerPrefs 里的显示偏好恢复，
        // 这样启动时不会先闪到默认位置再跳回来。
        LoadWindowPrefs();

        Application.runInBackground = true;


#if !UNITY_EDITOR
        MakeProcessDpiAware();
        // 只接管打包版：编辑器 Play 保留场景里「界面ui」自己的 ScaleWithScreenSize，
        // 点 Play 前后 CanvasScaler 的 uiScaleMode / scaleFactor 不被改写。
        FixCanvasScalers();
#endif
        CenterCameraOnTarget();
        FitWindowToTarget();

#if UNITY_EDITOR
        if (enableTransparent) Debug.Log("[桌面窗口] 编辑器里不执行，打包 Windows exe 后生效");
#else
        if (enableTransparent)
        {
            SetupWindowStylesEarly();
            StartCoroutine(DelayedSetup());
        }
#endif

        StartCoroutine(LockClockWhenReady());
        ValidateEventSystem();
        StartCoroutine(预热挂坠转场特效());   // 空闲时慢慢建好粒子池，避免第一次转场卡一下

#if !UNITY_EDITOR
        // 窗口位置/缩放不是每次都能等到 OnApplicationQuit（任务管理器/崩溃/强关都收不到），
        // 这里每秒比对一次，玩家拖完/缩放完 1 秒内就落盘到 PlayerPrefs。
        StartCoroutine(AutoPersistWindowState());
        if (!enableTransparent) StartCoroutine(RestoreWindowPositionWhenReady());
#endif

        // 「缩到后台」按钮：优先按名字在场景里找（不依赖手拖引用），找不到再用场景里的旧引用
        Button minimizeBtn = ResolveMinimizeButton();
        if (minimizeBtn != null)
        {
            minimizeBtn.onClick = new Button.ButtonClickedEvent();
            minimizeBtn.onClick.AddListener(MinimizeStageClick);
            // 「一键缩放」跟随场景/窗口缩放：不再套反向放大容器，尺寸和位置都随 UI 一起缩
            Debug.Log($"[桌面窗口] 缩到后台按钮已绑定: {minimizeBtn.gameObject.name}（两段式：先缩小，再进任务栏）");
        }
        else
        {
            Debug.LogWarning("[桌面窗口] 没找到「一键缩放 / 缩到后台」按钮，按钮两段式行为未绑定");
        }

        // 「缩小窗」：第一段缩小态时显示（里面两条鱼随机换图游动），正常档隐藏
        SetupShrinkWindow();
    }

    /// <summary>
    /// 找「缩到后台」按钮：先按名字找场景里的「一键缩放」，
    /// 找不到再退回 Inspector 上拖的 minimizeButton（兼容旧场景）。
    /// </summary>
    Button ResolveMinimizeButton()
    {
        GameObject go = GameObject.Find("一键缩放");
        if (go != null)
        {
            Button b = go.GetComponent<Button>();
            if (b != null) return b;
        }
        return minimizeButton;
    }

    /// <summary>
    /// 找「缩小窗 / 鱼1 / 鱼2」（含未激活子节点），挂上游动脚本，并先隐藏。
    /// 不改场景 YAML：节点不存在就只打日志，不影响其它功能。
    /// </summary>
    void SetupShrinkWindow()
    {
        GameObject ui = GameObject.Find("界面ui");
        if (ui == null) return;

        Transform panel = FindDeep(ui.transform, "缩小窗");
        if (panel == null)
        {
            Debug.LogWarning("[桌面窗口] 没找到「缩小窗」，缩小态的鱼窗不会显示");
            return;
        }

        // 先确定「一键缩放」按钮，以及它在「面板根」下的直接子级（现在就是按钮本身，不再套补偿容器）。
        if (minimizeButton != null)
        {
            一键缩放Trans = minimizeButton.transform;
            一键缩放顶层 = 一键缩放Trans;
            一键缩放顶层原层级 = 一键缩放顶层.GetSiblingIndex();
        }

        // 主面板根 = 「缩小窗」的父级；「缩小窗组」就是「缩小窗」本身（当前层级：缩小窗 → 挂坠/框）。
        // 不能用「一键缩放」反推面板根：按钮可能挂在别的分支，会把组根算到上层，
        // 结果 SetNormalSceneVisible(false) 连缩小窗一起收掉（编辑器里表现为“点缩小后什么都没有”）。
        Transform 面板根 = panel.parent;
        if (面板根 == null && 一键缩放顶层 != null) 面板根 = 一键缩放顶层.parent;
        if (面板根 == null)
        {
            Debug.LogWarning("[桌面窗口] 找不到「缩小窗」的父级，缩小态不会显示");
            return;
        }

        // 往上爬到「面板根」的直接子级：组根被 SetActive(false) 时，缩小窗自己再 active 也渲染不出来。
        Transform group = panel;
        while (group.parent != null && group.parent != 面板根) group = group.parent;
        if (group.parent != 面板根) group = panel;

        缩小窗组 = group as RectTransform;
        if (缩小窗组 == null)
        {
            Debug.LogWarning("[桌面窗口] 「缩小窗」缺少 RectTransform，缩小态的鱼窗不会显示");
            return;
        }

        // 场景层级：缩小窗 → {挂坠, 框(496×514)}，真正的圆形窗体是「框」里的嵌套「缩小窗」(350×341)。
        // 外层「缩小窗」只是 100×100 的定位节点，不能当窗体和鱼的坐标系。
        缩小窗框 = FindDeepExcept挂坠(group, "框");
        RectTransform 窗体 = 缩小窗框 != null ? FindDeep(缩小窗框, "缩小窗") as RectTransform : null;
        缩小窗Rect = 窗体 != null ? 窗体 : panel as RectTransform;
        if (缩小窗Rect == null)
        {
            Debug.LogWarning("[桌面窗口] 「缩小窗」缺少 RectTransform，缩小态的鱼窗不会显示");
            return;
        }

        // 挂坠现在也挂在「缩小窗」下，里面同样有「框 / 鱼1 / 鱼2」；这里必须跳过挂坠子树，
        // 否则会拿到隐藏的挂坠框和挂坠鱼，缩小窗自己的窗体反而一直不显示。
        Transform fish1 = FindDeepExcept挂坠(group, "鱼1");
        Transform fish2 = FindDeepExcept挂坠(group, "鱼2");

        // 鱼的坐标和绘制顺序都以圆形窗体为准：挂到窗体下（子节点绘制在父图之上），
        // 否则鱼会被水面圆盘盖住，anchoredPosition 也会按外层的 100×100 坐标系跑到窗外。
        if (缩小窗Rect != null && 缩小窗Rect != (panel as RectTransform))
        {
            if (fish1 != null && fish1.parent != 缩小窗Rect) fish1.SetParent(缩小窗Rect, false);
            if (fish2 != null && fish2.parent != 缩小窗Rect) fish2.SetParent(缩小窗Rect, false);
        }

        // 鱼挂到圆形窗体下之后，子节点会画在窗体图之上（鱼压在气泡玻璃上）。
        // 建立同图玻璃覆盖层，把气泡玻璃放回鱼的上层。
        建立缩小窗玻璃覆盖层(缩小窗Rect);

        // 运行时关掉整组的射线：装饰/鱼/背景板都可能盖在「一键缩放」上面
        foreach (Graphic g in group.GetComponentsInChildren<Graphic>(true))
            g.raycastTarget = false;

        // 缩小窗里的操作按钮（缩至任务栏 / 回到游戏场景 / 声音关闭 / 关闭游戏）：按名字找、运行时绑事件
        绑定缩小窗按钮(group);

        缩小窗鱼 = 缩小窗组.GetComponent<缩小窗游动>();
        if (缩小窗鱼 == null) 缩小窗鱼 = 缩小窗组.gameObject.AddComponent<缩小窗游动>();

        Sprite[] 图库 = CollectFishSprites(ui.transform);
        // 鱼的尺寸与游动范围都以「缩小窗」本体的矩形为准（组根可能比可视圈更大）
        缩小窗鱼.初始化(缩小窗Rect, 缩小窗Rect, fish1 as RectTransform, fish2 as RectTransform, 图库);

        // 场景里「缩小窗」背景板自身被摆成了 localScale.x = -1（组根「框」是 +1），
        // 这个孤立的负号只会把窗里的图和文字镜像；运行时归正（保留 |scale|）。
        // 「缩小窗」是叶子节点（pivot 居中），归正只镜像它自己的圆底图，不动兄弟节点坐标。
        // 鱼2 的 -1 也不再参与朝向计算：翻面只按「原画朝向 × 速度方向」算（见 缩小窗游动）。
        Vector3 本体缩放 = 缩小窗Rect.localScale;
        if (本体缩放.x < 0f)
        {
            本体缩放.x = -本体缩放.x;
            缩小窗Rect.localScale = 本体缩放;
        }
        Vector3 组缩放 = 缩小窗组.localScale;
        if (组缩放.x < 0f)
        {
            组缩放.x = -组缩放.x;
            缩小窗组.localScale = 组缩放;
        }

        // 缩小态要隐藏的正常内容（只 SetActive，不销毁，不影响存档/对象池）
        // 世界根不写死名字：进缩小态时按“根 + 有渲染器”实时收集（见 隐藏新增世界根）

        if (面板根 != null)
        {
            var others = new List<Transform>();
            foreach (Transform c in 面板根)
            {
                if (c == group) continue;                               // 缩小窗整组保留
                if (一键缩放顶层 != null && c == 一键缩放顶层) continue; // 「一键缩放」保留
                others.Add(c);
            }
            正常面板子级 = others.ToArray();
            正常面板子级状态 = new bool[正常面板子级.Length];

            Image bg = 面板根.GetComponent<Image>();
            if (bg != null) { 正常面板底图 = bg; 正常面板底图状态 = bg.enabled; }
        }

#if !UNITY_EDITOR
        缩小窗基准位置 = 缩小窗组.anchoredPosition;
        缩小窗组基准缩放 = 缩小窗组.localScale;
#endif
        缩小窗组.gameObject.SetActive(false);
        UpdateShrinkWindowCompensation();
        Debug.Log($"[桌面窗口] 缩小窗已接管：组根={group.name}，本体={panel.name}，可随机鱼图 {图库.Length} 种，启动时隐藏");
        Debug.Log($"[缩小] 解析：面板根={面板根.name} 组根={group.name}(父={group.parent.name}) 本体={panel.name} " +
                  $"一键缩放={(一键缩放顶层 != null ? 一键缩放顶层.name : "null")}" +
                  $"(父={(一键缩放顶层 != null && 一键缩放顶层.parent != null ? 一键缩放顶层.parent.name : "null")}) " +
                  $"正常面板子级={正常面板子级.Length}");
    }

    /// <summary>
    /// 圆形窗体的图挂在父节点上，鱼（子节点）永远画在它上面 → 鱼会压在气泡玻璃/高光上。
    /// 照「挂坠」里球框面的做法：把窗体原图换成同图同色的镜像子节点并放到最后一个兄弟，
    /// 渲染顺序变成 装饰/鱼 → 气泡玻璃（玻璃在最上层）。鱼的坐标、尺寸、游动逻辑都不动。
    /// </summary>
    void 建立缩小窗玻璃覆盖层(RectTransform 窗体)
    {
        if (窗体 == null || 缩小窗玻璃覆盖 != null) return;

        Image 原图 = 窗体.GetComponent<Image>();
        if (原图 == null || 原图.sprite == null)
        {
            Debug.LogWarning("[缩小窗] 圆形窗体上没有 Image/sprite，跳过玻璃覆盖层（鱼仍会画在气泡玻璃之上）");
            return;
        }

        var go = new GameObject("[玻璃](运行时)", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(窗体, false);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.localRotation = Quaternion.identity;
        rt.localScale = Vector3.one;

        var 图 = go.GetComponent<Image>();
        图.sprite = 原图.sprite;
        图.color = 原图.color;
        图.material = 原图.material;
        图.type = 原图.type;
        图.preserveAspect = 原图.preserveAspect;
        图.raycastTarget = false;

        缩小窗玻璃原图 = 原图;
        缩小窗玻璃覆盖 = go;
        原图.enabled = false;
        rt.SetAsLastSibling();
        Debug.Log($"[缩小窗] 玻璃覆盖层已建立：sprite={原图.sprite.name}，鱼改为画在气泡玻璃之后");
    }

    // ==================== 缩小窗里的操作按钮（按名字运行时绑定） ====================
    // 场景里给「框」加了 4 个按钮：缩至任务栏 / 回到游戏场景 / 声音关闭 / 关闭游戏。
    // 不改 YAML，只按名字找；节点不存在就跳过（例如场景还没保存时）。
    bool 静音中;
    float 静音前BGM = -1f;
    float 静音前SE = -1f;

    void 绑定缩小窗按钮(Transform 组根)
    {
        if (组根 == null) return;
        int 绑定数 = 0;

        Button 缩至任务栏 = 取缩小窗按钮(组根, "缩至任务栏");
        if (缩至任务栏 != null) { 缩至任务栏.onClick.AddListener(缩至任务栏点击); 绑定数++; }

        Button 回到游戏场景 = 取缩小窗按钮(组根, "回到游戏场景");
        if (回到游戏场景 != null) { 回到游戏场景.onClick.AddListener(回到游戏场景点击); 绑定数++; }

        Button 声音关闭 = 取缩小窗按钮(组根, "声音关闭");
        if (声音关闭 != null) { 声音关闭.onClick.AddListener(声音关闭点击); 绑定数++; }

        Button 关闭游戏 = 取缩小窗按钮(组根, "关闭游戏");
        if (关闭游戏 != null) { 关闭游戏.onClick.AddListener(关闭游戏点击); 绑定数++; }

        Debug.Log($"[缩小窗] 操作按钮绑定 {绑定数}/4 个（缩至任务栏 / 回到游戏场景 / 声音关闭 / 关闭游戏）");
    }

    /// <summary>按名字找按钮；找到后单独打开射线（整组在 SetupShrinkWindow 里被统一关过）。</summary>
    static Button 取缩小窗按钮(Transform 组根, string 名字)
    {
        foreach (Transform t in 组根.GetComponentsInChildren<Transform>(true))
        {
            if (t.name != 名字) continue;
            Button btn = t.GetComponent<Button>();
            if (btn == null) continue;
            Image img = t.GetComponent<Image>();
            if (img != null) img.raycastTarget = true;
            btn.interactable = true;
            让按钮文字跟随缩放(btn);
            绑定缩小窗按钮标签(btn);
            return btn;
        }
        return null;
    }

    /// <summary>
    /// 这几个按钮的「自定义效果脚本」是 HoverTooltip（hoverScale = 1.5）：
    /// 它默认只放大圆形背板，并把 TMP 文字按【世界坐标】钉在原地；
    /// 缩小态整组又被反向放大，世界坐标一失效，文字就会被写到离按钮很远的地方。
    /// 这里把文字改成缩放目标：跟背板一起放大、永远居中，HoverTooltip 不再碰它的位置。
    /// </summary>
    static void 让按钮文字跟随缩放(Button btn)
    {
        if (btn == null) return;
        TMPro.TMP_Text 文字 = btn.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (文字 != null) 规整按钮文字(文字);

        HoverTooltip 效果 = btn.GetComponent<HoverTooltip>();
        if (效果 != null && 文字 != null) 效果.让子级跟随缩放(文字.transform);
    }

    /// <summary>
    /// 缩小窗 4 个按钮的文字标签（气泡 + TMP）：默认隐藏，鼠标移进按钮显示、移出隐藏。
    /// 只给标签节点挂一个运行时组件（CanvasGroup.alpha 控制显隐），
    /// 不改场景、不改文字节点的位置/尺寸/字号/字体/对齐。
    /// </summary>
    static void 绑定缩小窗按钮标签(Button btn)
    {
        if (btn == null) return;
        Transform 标签 = 取按钮标签(btn);
        HoverTooltip 效果 = btn.GetComponent<HoverTooltip>();
        if (标签 == null || 效果 == null)
        {
            Debug.LogWarning($"[缩小窗] 「{btn.name}」的悬浮标签未绑定：标签={标签 != null} HoverTooltip={效果 != null}");
            return;
        }
        var 悬停 = 标签.GetComponent<缩小窗标签悬停>();
        if (悬停 == null) 悬停 = 标签.gameObject.AddComponent<缩小窗标签悬停>();
        悬停.初始化(效果);
        Debug.Log($"[缩小窗] 「{btn.name}」悬浮标签已绑定：标签节点={标签.name}（默认隐藏，悬停显示）");
    }

    /// <summary>
    /// 找按钮下的「显示」标签根。场景结构：按钮 → Image(圆形图标) + Image(气泡) → TMP 文字；
    /// 标签 = 直接子级里含 TMP 文字的那一层，不写死节点名（「显示」/「Image」都能找到）。
    /// </summary>
    static Transform 取按钮标签(Button btn)
    {
        if (btn == null) return null;

        TMPro.TMP_Text 文字 = btn.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (文字 != null)
        {
            Transform t = 文字.transform;
            while (t.parent != null && t.parent != btn.transform) t = t.parent;
            if (t.parent == btn.transform) return t;
        }

        // 兜底：直接子级里就叫「显示」的节点
        for (int i = 0; i < btn.transform.childCount; i++)
        {
            Transform c = btn.transform.GetChild(i);
            if (c.name == "显示") return c;
        }
        return null;
    }

    /// <summary>缩小窗里的 4 个操作按钮（按名字判定，和绑定/刷新用的是同一份名单）。</summary>
    static bool 是缩小窗按钮(Button btn)
    {
        if (btn == null) return false;
        string n = btn.name;
        return n == "缩至任务栏" || n == "回到游戏场景" || n == "声音关闭" || n == "关闭游戏";
    }

    /// <summary>
    /// 缩小窗打开/关闭、切挂坠、回游戏场景时统一复位：
    /// 标签全部隐藏，并清掉 HoverTooltip 里「上一次还在悬停」的残留状态，
    /// 否则重新打开时鼠标停在原处收不到新的 Enter，标签会一直不出现。
    /// </summary>
    void 复位缩小窗标签()
    {
        缩小窗标签悬停.全部复位();
        if (缩小窗组 == null) return;
        foreach (Button btn in 缩小窗组.GetComponentsInChildren<Button>(true))
        {
            if (!是缩小窗按钮(btn)) continue;
            HoverTooltip 效果 = btn.GetComponent<HoverTooltip>();
            if (效果 != null) 效果.清除悬停状态();
        }
    }

    /// <summary>
    /// 缩小窗按钮文字统一排版（只改运行时组件，不动场景/prefab）：
    /// 场景里文字矩形 74~115×50~78、字号 30.6~36，而按钮只有 107.26×104.55；
    /// 本地化后的 4~5 字标签（缩至任务栏 / 回到游戏场景 …）按原矩形会折行，
    /// 再叠加 (9,-10.2) 之类的偏移，视觉上就是“字跑了、偏下偏右”。
    /// 这里：丢掉原有多余换行 → 按字数对半断行（4 字 2+2，5 字 2+3）→ 矩形 96×96 居中、字号封顶 30。
    /// </summary>
    static void 规整按钮文字(TMPro.TMP_Text 文字)
    {
        if (文字 == null) return;

        string 原 = (文字.text ?? "").Replace("\r", "").Trim();
        int 字数 = 0;
        foreach (char c in 原) if (c != '\n') 字数++;
        int 断点 = 字数 >= 4 ? 字数 / 2 : 0;

        var sb = new System.Text.StringBuilder(原.Length + 1);
        int 已写 = 0;
        foreach (char c in 原)
        {
            if (c == '\n') continue;              // 原串里的换行（含末尾空行）全部丢掉，重新按字数断
            if (断点 > 0 && 已写 == 断点) sb.Append('\n');
            sb.Append(c);
            已写++;
        }
        string 目标 = sb.ToString();
        if (文字.text != 目标) 文字.text = 目标;

        RectTransform rt = 文字.rectTransform;
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = new Vector2(96f, 96f);

        文字.enableWordWrapping = false;          // 断行完全由上面的“对半断”控制，避免宽度不足再折一次
        文字.enableAutoSizing = true;             // 万一某语言更长，自动缩到 96 以内
        文字.fontSizeMin = 12f;
        文字.fontSizeMax = 30f;
        文字.horizontalAlignment = TMPro.HorizontalAlignmentOptions.Center;
        文字.verticalAlignment = TMPro.VerticalAlignmentOptions.Middle;
    }

    /// <summary>本地化可能在启动后才写入文字：显示缩小窗时再规整一次（幂等，不会重复改）。</summary>
    void 刷新缩小窗按钮文字()
    {
        if (缩小窗组 == null) return;
        foreach (Button btn in 缩小窗组.GetComponentsInChildren<Button>(true))
        {
            if (!是缩小窗按钮(btn)) continue;
            让按钮文字跟随缩放(btn);
        }
    }

    /// <summary>缩至任务栏：等价于「一键缩放」在最小档时的第二次点击，直接复用现有状态机。</summary>
    void 缩至任务栏点击()
    {
        Debug.Log("[缩小窗] 缩至任务栏");
        if (minimizeStage != 1)
        {
            Debug.Log("[缩小窗] 缩至任务栏：当前不是最小档，跳过");
            return;
        }
        MinimizeStageClick();   // stage1 → 2（含窗口句柄检查和 minimizeWasIconic 标记）
    }

    /// <summary>回到游戏场景：放大到最大档、隐藏缩小窗、状态复位成正常档。</summary>
    void 回到游戏场景点击()
    {
        Debug.Log("[缩小窗] 回到游戏场景");
        minimizeStage = 0;
        ApplyWindowScale(EffectiveMaxWindowScale);
        SetShrinkWindowVisible(false);
    }

    /// <summary>声音关闭：点一次全部静音，再点恢复（沿用 AudioManager 的 BGM/SE 音量，PlayerPrefs 会一起保存）。</summary>
    void 声音关闭点击()
    {
        AudioManager am = AudioManager.Instance;
        if (am == null)
        {
            Debug.LogWarning("[缩小窗] 声音关闭：没找到 AudioManager");
            return;
        }

        if (!静音中)
        {
            静音前BGM = am.获取BGM音量();
            静音前SE = am.获取SE音量();
            am.设置BGM音量(0f);
            am.设置SE音量(0f);
            静音中 = true;
            Debug.Log("[缩小窗] 声音关闭：已静音");
        }
        else
        {
            am.设置BGM音量(静音前BGM < 0f ? 0.5f : 静音前BGM);
            am.设置SE音量(静音前SE < 0f ? 0.7f : 静音前SE);
            静音中 = false;
            Debug.Log("[缩小窗] 声音关闭：已恢复声音");
        }
    }

    /// <summary>关闭游戏：和设置面板「退出游戏」一致。</summary>
    void 关闭游戏点击()
    {
        Debug.Log("[缩小窗] 关闭游戏");
        Application.Quit();
    }

    static Transform FindDeep(Transform root, string name)
    {
        if (root == null) return null;
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform hit = FindDeep(root.GetChild(i), name);
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>深度找名字，但跳过「挂坠」子树：挂坠挂在「缩小窗」下，里面也有同名鱼节点。</summary>
    static Transform FindDeepExcept挂坠(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == root || t.name != name) continue;
            bool 在挂坠下 = false;
            for (Transform p = t; p != null && p != root; p = p.parent)
                if (p.name == "挂坠") { 在挂坠下 = true; break; }
            if (!在挂坠下) return t;
        }
        return null;
    }

    /// <summary>锚定点在「场景」根下，可能未激活，
    /// 所以用 Resources.FindObjectsOfTypeAll 全量找一次（排除预制体资产）。
    /// 找不到只打一条日志并退回场景初始位置，不每帧刷屏。
    /// </summary>
    void ResolveUiAnchor()
    {
        uiAnchorResolved = true;

        GameObject ui = GameObject.Find("界面ui");
        if (ui != null)
        {
            // 从「珊瑚界面」往上找最外层的「显示面板」，且必须是带 Canvas 的整组根，
            // 避免 FindDeep 命中内层同名容器（358×333）导致只移动局部。
            Transform coral = FindDeep(ui.transform, "珊瑚界面");
            Transform t = coral;
            while (t != null && t != ui.transform)
            {
                if (t.name == "显示面板" && t.GetComponent<Canvas>() != null)
                    uiAnchorPanel = t as RectTransform;
                t = t.parent;
            }

            // 兜底：界面ui 直接子级里带 Canvas 的「显示面板」
            if (uiAnchorPanel == null)
            {
                for (int i = 0; i < ui.transform.childCount; i++)
                {
                    Transform c = ui.transform.GetChild(i);
                    if (c.name == "显示面板" && c.GetComponent<Canvas>() != null)
                    {
                        uiAnchorPanel = c as RectTransform;
                        break;
                    }
                }
            }
        }

        Transform[] all = Resources.FindObjectsOfTypeAll<Transform>();
        for (int i = 0; i < all.Length; i++)
        {
            Transform t = all[i];
            if (t == null || t.name != UiAnchorName) continue;
            if (!t.gameObject.scene.IsValid()) continue; // 排除预制体资产
            uiAnchorTarget = t;
            break;
        }

        if (uiAnchorTarget == null || uiAnchorPanel == null)
        {
            Debug.Log("[桌面窗口] 未找到「ui锚定点」或「显示面板」，显示面板沿用场景初始位置");
            return;
        }

        Debug.Log($"[桌面窗口] UI 锚定: {PathOf(uiAnchorTarget)} → {PathOf(uiAnchorPanel)}（InstanceID={uiAnchorPanel.GetInstanceID()}, size={uiAnchorPanel.rect.size}, anchored={uiAnchorPanel.anchoredPosition}, canvas={uiAnchorPanel.GetComponent<Canvas>() != null}）");
    }

    static string PathOf(Transform t)
    {
        if (t == null) return "(null)";
        string p = t.name;
        Transform cur = t.parent;
        while (cur != null) { p = cur.name + "/" + p; cur = cur.parent; }
        return p;
    }

    /// <summary>
    /// 「显示面板」跟随「拱门世界锚点」：锚点 = 塔主体中心 x + 取景包围盒顶边 y，再叠加
    /// 「面板世界微调」（用户手调余量的世界等价量），投影成画布坐标后写入 anchoredPosition。
    /// 本方法仍是「显示面板 anchoredPosition」的唯一写入者。
    ///
    /// 为什么改成世界投影（2026-12-12 用户拍板「钉在拱门上」，不采用固定窗口百分比）：
    ///   画布单位 ↔ 世界单位的换算比例 = scaleFactor ÷ 每世界单位像素，两者都 ∝ windowScale，
    ///   比值恒定 —— 所以「世界锁定」在画布单位下天然是常量；反过来，常量只在当前取景成立，
    ///   一旦包围盒/相机/基准变化就失效。世界投影每帧用当前相机重算，任何档位都钉在同一世界点。
    /// 为什么不抖动：只差分写入（> 0.05 画布单位）；稳态下投影结果恒定 → 一帧都不写。
    /// </summary>
    void UpdateUiAnchorFollow()
    {
        if (!uiAnchorResolved) ResolveUiAnchor();
        if (!uiAnchorResolved) return;
        if (uiAnchorTarget == null || uiAnchorPanel == null) return;
        if (!hasFitBounds) return;
        if (RTWidth <= 0 || RTHeight <= 0) return;   // RT 还没建好，像素基准不存在（编辑器分支永远走这里）

        RectTransform parent = uiAnchorPanel.parent as RectTransform;
        if (parent == null) return;

        Canvas rootCanvas = parent.GetComponentInParent<Canvas>();
        if (rootCanvas == null) rootCanvas = parent.GetComponent<Canvas>();
        float sf = rootCanvas != null ? rootCanvas.scaleFactor : 1f;
        if (sf <= 0.0001f) return;

        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null) return;

        // 拱门世界锚点：横向取塔主体（洞口）中心，纵向取取景包围盒顶边，再叠加手调余量。
        float 锚x = 有塔主体中心x ? 塔主体中心x : lastFitBounds.center.x;
        Vector3 世界 = new Vector3(
            锚x + 面板世界微调.x,
            lastFitBounds.center.y + lastFitBounds.extents.y + 面板世界微调.y,
            0f);

        // 相机渲到 RT，WorldToScreenPoint 的返回值就是 RT 像素；画布根矩形中心 = RT 中心。
        Vector3 sp = cam.WorldToScreenPoint(世界);
        Vector2 anchored = new Vector2(
            (sp.x - RTWidth * 0.5f) / sf,
            (sp.y - RTHeight * 0.5f) / sf);

        Vector2 实际 = uiAnchorPanel.anchoredPosition;
        if ((实际 - anchored).sqrMagnitude > 0.0025f)   // 0.05 画布单位
            uiAnchorPanel.anchoredPosition = anchored;

        // 启动后前 30 秒每秒一条心跳（沿用原诊断格式，便于和旧日志逐行对比）
        if (Time.realtimeSinceStartup < 30f && Time.unscaledTime - uiAnchorHeartbeatTime > 1f)
        {
            uiAnchorHeartbeatTime = Time.unscaledTime;
            Debug.Log($"[桌面窗口][锚定][心跳] 帧={Time.frameCount} Screen={Screen.width}x{Screen.height} tex={RTWidth}x{RTHeight} " +
                      $"sf={sf:F3} ortho={cam.orthographicSize:F2} 锚点世界=({世界.x:F3},{世界.y:F3}) sp=({sp.x:F1},{sp.y:F1}) " +
                      $"父rect={parent.rect.size} 面板anchored={实际} 期望={anchored} 差Y={Mathf.Abs(实际.y - anchored.y):F2}");
        }
    }

    void LateUpdate()
    {
        UpdateUiAnchorFollow();
    }

    /// <summary>
    /// 从「鱼图鉴」的 8 页 × 4 格里收集去重后的鱼图（只取名为 鱼1~鱼4 的格子，
    /// 避开页面背景、边框、按钮图标等非鱼图片）。
    /// 这些 sprite 已经序列化进场景，构建版一定能加载到，不依赖 Resources。
    /// </summary>
    /// <summary>供挂坠等其它模块复用同一份鱼图库（鱼图鉴页面里的独立 sprite）。</summary>
    public static Sprite[] 收集鱼图库(Transform uiRoot) => CollectFishSprites(uiRoot);

    static Sprite[] CollectFishSprites(Transform uiRoot)
    {
        Transform atlas = FindDeep(uiRoot, "鱼图鉴");
        if (atlas == null) return Array.Empty<Sprite>();

        var list = new List<Sprite>();
        var seen = new HashSet<int>();
        foreach (Transform t in atlas.GetComponentsInChildren<Transform>(true))
        {
            if (!IsFishSlotName(t.name)) continue;
            Image img = t.GetComponent<Image>();
            if (img == null) continue;
            Sprite s = img.sprite;
            if (s == null) continue;
            if (seen.Add(s.GetInstanceID())) list.Add(s);
        }
        return list.ToArray();
    }

    static bool IsFishSlotName(string n)
    {
        return n == "鱼1" || n == "鱼2" || n == "鱼3" || n == "鱼4";
    }

    /// <summary>显示/隐藏缩小窗；显示时重新抽两条鱼，并把正常场景/主界面收起来。</summary>
    void SetShrinkWindowVisible(bool visible)
    {
        if (缩小窗组 == null) return;
        // 4 个按钮的文字标签一律复位成隐藏（含清掉悬停残留），打开/关闭都从这里走
        复位缩小窗标签();
        bool changed = 缩小窗组.gameObject.activeSelf != visible;
        if (changed) 缩小窗组.gameObject.SetActive(visible);

        if (visible)
        {
            // 「缩小窗」自己的框在场景里默认 inactive，必须先激活整条视觉链，否则窗体和鱼都是空的。
            激活缩小窗视觉链();
            SetNormalSceneVisible(false);
            // 缩小态里已经有操作按钮（缩至任务栏 / 回到游戏场景 / 声音关闭 / 关闭游戏），
            // 「一键缩放」整层直接隐藏，不再需要置顶保证第二下能点到。
            设置一键缩放可见(false);
            if (缩小窗鱼 != null) 缩小窗鱼.刷新();
            刷新缩小窗按钮文字();
        }
        else
        {
            SetNormalSceneVisible(true);
            // 任何回到正常态的路径都从这里恢复「一键缩放」：显示 + 原层级
            设置一键缩放可见(true);
            // 缩小态里可能拖过窗口：回到场景时放回进入缩小窗前的位置
            还原缩小前窗口位置();
        }
        UpdateShrinkWindowCompensation();
    }

    /// <summary>
    /// 显示/隐藏「一键缩放」整层。隐藏时用 SetActive(false)，层级不动；
    /// 恢复时兜底校正回启动时记录的 sibling index。
    /// </summary>
    void 设置一键缩放可见(bool visible)
    {
        if (一键缩放顶层 == null) return;

        GameObject go = 一键缩放顶层.gameObject;
        if (visible)
        {
            if (!go.activeSelf) go.SetActive(true);
            if (一键缩放顶层.parent != null && 一键缩放顶层.GetSiblingIndex() != 一键缩放顶层原层级)
                一键缩放顶层.SetSiblingIndex(Mathf.Clamp(一键缩放顶层原层级, 0, 一键缩放顶层.parent.childCount - 1));
        }
        else
        {
            if (go.activeSelf) go.SetActive(false);
        }
    }

    /// <summary>
    /// 缩小态时收起正常内容：3D 场景/珊瑚/鱼（含运行时 SetParent(null) 出来的独立根）、
    /// 珊瑚页面根、主界面面板底图，以及主面板里除「缩小窗组」「一键缩放」之外的所有子级。
    /// 只做 SetActive / enabled 开关，不销毁对象，存档、鱼对象池、计时逻辑都不受影响。
    /// </summary>
    /// <summary>打印当前正常面板直接子级的激活状态，用于核对退出后“多开了谁”。</summary>
    void 记录面板状态(string 阶段)
    {
        string 详情 = "";
        if (uiAnchorPanel != null)
        {
            Transform 设置 = FindDeep(uiAnchorPanel, "设置");
            string 设置信息 = "(未找到)";
            if (设置 != null)
            {
                var srt = 设置 as RectTransform;
                设置信息 = $"设置.anchored={(srt != null ? srt.anchoredPosition.ToString() : "null")} " +
                           $"设置.localScale={设置.localScale}";
            }
            Canvas 根画布 = uiAnchorPanel.GetComponentInParent<Canvas>();
            详情 = $"显示面板.anchored={uiAnchorPanel.anchoredPosition} localScale={uiAnchorPanel.localScale} " +
                   $"parent={(uiAnchorPanel.parent != null ? uiAnchorPanel.parent.name : "null")} " +
                   $"sf={(根画布 != null ? 根画布.scaleFactor : -1f):F3} " +
                   $"锚定点世界={(uiAnchorTarget != null ? uiAnchorTarget.position.ToString() : "null")} {设置信息}";
        }
        if (正常面板子级 == null) { Debug.Log($"[挂坠][面板] {阶段}：无面板快照 {详情}"); return; }
        string s = "";
        for (int i = 0; i < 正常面板子级.Length; i++)
        {
            Transform t = 正常面板子级[i];
            if (t == null) continue;
            s += $"{t.name}={(t.gameObject.activeInHierarchy ? "开" : "关")} ";
        }
        Debug.Log($"[挂坠][面板] {阶段}：{s}| {详情}");
    }

    /// <summary>隐藏/恢复正常内容（只按进入前的快照还原，不额外打开任何面板）。</summary>
    void SetNormalSceneVisible(bool visible)
    {
        if (visible)
        {
            if (!正常内容已隐藏) return;
            // 先结算隐藏时长，再恢复激活：鱼的 OnEnable 会据此补回掉落计时
            鱼运动.记录隐藏结束();
            for (int i = 0; i < 正常世界根.Count; i++)
                if (正常世界根[i] != null) 正常世界根[i].SetActive(正常世界根状态[i]);
            正常世界根.Clear();
            正常世界根状态.Clear();
            if (正常面板子级 != null)
                for (int i = 0; i < 正常面板子级.Length; i++)
                    if (正常面板子级[i] != null) 正常面板子级[i].gameObject.SetActive(正常面板子级状态[i]);
            if (正常面板底图 != null) 正常面板底图.enabled = 正常面板底图状态;
            正常内容已隐藏 = false;
        }
        else
        {
            if (正常内容已隐藏) return;
            // 记录隐藏开始：最小档/任务栏期间鱼被失活，Update 停摆，恢复时按这段时长补偿产出
            鱼运动.记录隐藏开始();
            if (正常面板子级 != null)
                for (int i = 0; i < 正常面板子级.Length; i++)
                    if (正常面板子级[i] != null)
                    {
                        正常面板子级状态[i] = 正常面板子级[i].gameObject.activeSelf;
                        正常面板子级[i].gameObject.SetActive(false);
                    }
            if (正常面板底图 != null)
            {
                正常面板底图状态 = 正常面板底图.enabled;
                正常面板底图.enabled = false;
            }
            正常内容已隐藏 = true;
            隐藏新增世界根();
        }
    }

    /// <summary>
    /// 判断一个场景根在缩小态要不要收起：
    /// 白名单里的系统根（界面 / 相机 / 窗口控制器 / EventSystem / 存档 / 语言 / 声音）一律保留；
    /// 其余根只要有渲染器（珊瑚、鱼、场景特效），或就是场景/珊瑚页面根，就收起。
    /// </summary>
    static bool 该隐藏世界根(GameObject root)
    {
        if (root == null) return false;
        string n = root.name;
        for (int i = 0; i < 常显根名单.Length; i++)
            if (n == 常显根名单[i]) return false;
        if (root.GetComponentInChildren<Camera>(true) != null) return false;
        if (root.GetComponentInChildren<DesktopWindowController>(true) != null) return false;
        if (n == "场景" || n == "场景内珊瑚页面UI") return true;
        return root.GetComponentInChildren<Renderer>(true) != null;
    }

    /// <summary>把当前场景里新增/漏掉的世界根收进隐藏清单（缩小态可重复调用）。</summary>
    void 隐藏新增世界根()
    {
        foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
        {
            if (!该隐藏世界根(root)) continue;
            if (!root.activeSelf) continue;
            if (正常世界根.Contains(root)) continue;
            正常世界根.Add(root);
            // 记录真实状态：玩家手动隐藏的根（如「神明」开关关掉）恢复时保持隐藏，
            // 不能再无条件记为 true，否则缩小窗回来会把神明强行显示出来。
            正常世界根状态.Add(root.activeSelf);
            root.SetActive(false);
        }
    }

    /// <summary>
    /// 最小档时把整个「缩小窗组」（组根：当前场景是「框」）反向放大，
    /// 放大倍数 = 缩小窗目标宽度占比 × 最高档UI系数 / 当前档UI系数
    /// （窗口固定时后者就是 0.9/当前档：0.2 档 ≈ 0.35×4.5 = 1.58 倍，0.1 档 ≈ 0.35×9 = 3.15 倍），
    /// 再把整组夹进窗口（根 Canvas）可视范围；其它档位恢复组根原始缩放和位置。
    /// </summary>
    /// <summary>
    /// 显示缩小窗前，把「缩小窗」自己那个「框」和它的祖先链一起激活。
    /// 场景里这个框默认是 inactive 的（挂坠里还有一个同名框），
    /// 只激活组根时窗体和鱼都不会渲染，表现为“点了缩小小窗是空的”。
    /// </summary>
    void 激活缩小窗视觉链()
    {
        if (缩小窗组 == null) return;
        if (缩小窗框 == null) 缩小窗框 = FindDeepExcept挂坠(缩小窗组, "框");
        if (缩小窗框 != null)
        {
            if (!缩小窗框.gameObject.activeSelf) 缩小窗框.gameObject.SetActive(true);
            for (Transform t = 缩小窗框.parent; t != null; t = t.parent)
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        }
        if (缩小窗Rect != null && !缩小窗Rect.gameObject.activeSelf)
            缩小窗Rect.gameObject.SetActive(true);
    }

    /// <summary>
    /// 编辑器 Play 专用：编辑器没有 ULW，收起正常场景只会让 Game 视图全空；
    /// 这里只保证「缩小窗」这一条链逐层激活，并把每层真实显隐打出来方便定位。
    /// 不做 reparent、不碰挂坠、不隐藏场景。
    /// </summary>
    void 编辑器显示缩小窗()
    {
        if (缩小窗组 != null) 缩小窗组.gameObject.SetActive(true);
        激活缩小窗视觉链();

        Transform 框 = 缩小窗框 != null ? 缩小窗框 : (缩小窗组 != null ? FindDeepExcept挂坠(缩小窗组, "框") : null);
        Transform 鱼1 = 缩小窗组 != null ? FindDeepExcept挂坠(缩小窗组, "鱼1") : null;
        Transform 鱼2 = 缩小窗组 != null ? FindDeepExcept挂坠(缩小窗组, "鱼2") : null;
        if (框 != null)
        {
            框.gameObject.SetActive(true);
            for (Transform t = 框.parent; t != null; t = t.parent)
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        }
        if (鱼1 != null) 鱼1.gameObject.SetActive(true);
        if (鱼2 != null) 鱼2.gameObject.SetActive(true);
        if (缩小窗鱼 != null) 缩小窗鱼.刷新();
        // 编辑器分支不走 SetShrinkWindowVisible，标签复位单独一次
        复位缩小窗标签();

        Debug.Log($"[缩小] 编辑器分支：档位={windowScale:F2} " +
                  $"缩小窗组={(缩小窗组 != null ? 缩小窗组.name : "null")}(active={缩小窗组 != null && 缩小窗组.gameObject.activeSelf}) " +
                  $"缩小窗={(缩小窗Rect != null ? 缩小窗Rect.name : "null")}(active={缩小窗Rect != null && 缩小窗Rect.gameObject.activeSelf}) " +
                  $"框={(框 != null ? $"{框.gameObject.activeSelf}/{框.gameObject.activeInHierarchy}" : "null")} " +
                  $"鱼1={(鱼1 != null ? $"{鱼1.gameObject.activeSelf}/{鱼1.gameObject.activeInHierarchy}" : "null")} " +
                  $"鱼2={(鱼2 != null ? $"{鱼2.gameObject.activeSelf}/{鱼2.gameObject.activeInHierarchy}" : "null")} " +
                  "正常场景保留显示（编辑器不隐藏）");
    }

    void UpdateShrinkWindowCompensation()
    {
#if !UNITY_EDITOR
        if (缩小窗组 == null) return;

        float cur = Mathf.Max(0.01f, windowScale);
        bool atMin = cur <= EffectiveMinWindowScale + 0.0001f;
        float factor = 1f;
        // 手动最小档和自动缩小窗都按同一套反向放大，保证缩到阈值后小窗仍然看得清、点得到
        if (缩小窗最小档放大 && (atMin || 自动缩小窗已进入))
        {
            // 屏幕像素 = 本地尺寸 × scaleFactor × 缩放倍数，
            // 所以 倍数 = 占比 × (最高档 scaleFactor / 当前档 scaleFactor)
            float sfNow = Mathf.Max(0.0001f, TargetScaleFactor());
            float sfMax = CanvasBaseScaleFactor(new Vector2(1920f, UiDesignHeight)) * UiBaseScaleRatio * EffectiveMaxWindowScale;
            factor = Mathf.Clamp(缩小窗目标宽度占比 * (sfMax / sfNow), 0.2f, 20f);
        }

        Vector3 target = new Vector3(缩小窗组基准缩放.x * factor, 缩小窗组基准缩放.y * factor, 缩小窗组基准缩放.z);
        if (缩小窗组.localScale != target)
            缩小窗组.localScale = target;

        Vector2 pos = 缩小窗基准位置;
        if (factor > 1.0001f)
        {
            Canvas ownCanvas = 缩小窗组.GetComponentInParent<Canvas>(true);
            RectTransform canvasRect = ownCanvas != null ? ownCanvas.rootCanvas.transform as RectTransform : null;
            if (canvasRect != null)
            {
                Vector3[] corners = new Vector3[4];
                缩小窗组.GetWorldCorners(corners);
                Vector2 cMin = canvasRect.InverseTransformPoint(corners[0]);
                Vector2 cMax = canvasRect.InverseTransformPoint(corners[2]);
                Rect cr = canvasRect.rect;
                float margin = Mathf.Min(cr.width, cr.height) * 0.02f;

                float dx = 0f, dy = 0f;
                if (cMin.x < cr.xMin + margin) dx = cr.xMin + margin - cMin.x;
                else if (cMax.x > cr.xMax - margin) dx = cr.xMax - margin - cMax.x;
                if (cMin.y < cr.yMin + margin) dy = cr.yMin + margin - cMin.y;
                else if (cMax.y > cr.yMax - margin) dy = cr.yMax - margin - cMax.y;

                if (Mathf.Abs(dx) > 0.01f || Mathf.Abs(dy) > 0.01f)
                {
                    Vector3 world = canvasRect.TransformVector(new Vector3(dx, dy, 0f));
                    Vector3 parentLocal = 缩小窗组.parent.InverseTransformVector(world);
                    pos += new Vector2(parentLocal.x, parentLocal.y);
                }
            }
        }
        if (缩小窗组.anchoredPosition != pos)
            缩小窗组.anchoredPosition = pos;
#endif
    }

    void FixCanvasScalers()
    {
        // 必须包含未激活的 Canvas（设置页等默认隐藏），否则它们的参考分辨率停留在 800x600，
        // 下次打开时会按 600 的设计高度算，UI 反而被放大。
        foreach (CanvasScaler s in FindObjectsOfType<CanvasScaler>(true))
        {
            // 只处理根 Canvas：嵌套 Canvas（设置页面、显示面板等）本身不参与 CanvasScaler 计算
            // （UGUI 的 CanvasScaler 对非根 Canvas 直接跳过），它们靠父 Canvas 的缩放继承，
            // 这里若强行改配置只会让 Inspector 看起来“被驱动了”而运行时毫无作用。
            var ownCanvas = s.GetComponent<Canvas>();
            if (ownCanvas != null && !ownCanvas.isRootCanvas) continue;

            // 必须和运行时驱动（EnsureCanvasesOnTop）用同一种模式：
            // ScaleWithScreenSize 会由 UGUI 自己在 Handle() 里算 scaleFactor，
            // 我们手写的值会被覆盖 → 滚轮缩放时 UI 看起来“被锁死”。
            // 这里先切成 ConstantPixelSize 并写入同一公式的初值，
            // 之后 EnsureCanvasesOnTop / ApplyWindowScale 只管更新这个值即可。
            s.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            float initSF = TargetScaleFactor();
            if (!Mathf.Approximately(s.scaleFactor, initSF)) s.scaleFactor = initSF;
        }
    }

    /// <summary>
    /// UI 的基准缩放系数：固定按高度匹配（等价于 CanvasScaler 的 MatchWidthOrHeight=1）。
    ///
    /// 不能用 min(宽比, 高比)：桌宠窗口又高又窄（如 453x730），按宽度算只有 0.24，
    /// 而场景是按高度装满窗口的（约 0.68），UI 会被额外压小 2~3 倍，缩在塔顶。
    /// 滚轮缩放时再额外乘 windowScale，保证 UI 与场景同步放大/缩小。
    /// </summary>
    float CanvasBaseScaleFactor(Vector2 referenceResolution)
    {
        // 统一按洞穴像素高度换算（不再看各 Canvas 自己序列化的参考分辨率，
        // 否则未激活的旧 Canvas 会停留在 800x600，算出来偏小）
        float designHeight = Mathf.Max(1f, UiDesignHeight);
        float pixelHeight = texH > 0 ? texH : Screen.height;
        return pixelHeight / designHeight;
    }

    /// <summary>
    /// 所有根 Canvas 唯一使用的 scaleFactor：按高度基准 × UiBaseScaleRatio × 当前滚轮档位。
    /// 缩放写入口分散在 EnsureCanvasesOnTop / ApplyWindowScale 两处，公式必须收在这里，
    /// 否则改一处漏一处就会再次出现“UI 不跟着滚”或“场景/UI 不同步”。
    /// </summary>
    float TargetScaleFactor()
    {
        return CanvasBaseScaleFactor(new Vector2(1920f, UiDesignHeight)) * UiBaseScaleRatio * windowScale;
    }

    void CenterCameraOnTarget()
    {
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null || centerTarget == null) return;
        Vector3 p = cam.transform.position;
        cam.transform.position = new Vector3(
            centerTarget.position.x + centerOffset.x,
            centerTarget.position.y + centerOffset.y,
            p.z);
    }

    // ==================== 时钟锁定 ====================
    System.Collections.IEnumerator LockClockWhenReady()
    {
#if UNITY_EDITOR
        for (int i = 0; i < 70; i++) yield return null;
#else
        yield return new WaitForSeconds(1f); // 等分辨率管理器应用存档分辨率
#endif
        LockClockToTower();
    }

    /// <summary>世界锚定 UI（拱门面板/时钟）顶端距客户区上沿的留白比例。</summary>
    const float 顶部留白比例 = 0.05f;

    // ==================== 显示面板：世界锚定（2026-12-12 用户拍板「钉在拱门上」） ====================
    // 锚点 = (塔主体 bounds.center.x, 取景包围盒顶边 y) + 本微调量；纯世界单位，与档位/分辨率无关。
    // 微调量由「用户确认的 anchored=(13.17, 495.0)」反解（构建版日志观测态：ws=0.75、
    // ortho=5.9733、baseOrtho=4.48、相机=(-0.171,-0.260)、塔主体 center.x=0.043、
    // 包围盒顶边 y=-0.260+4.48=4.220、sf=0.954、每世界单位像素=1360/(2×5.9733)=113.84）：
    //   面板世界点 = 相机 + anchored×sf÷113.84 = (-0.0606, 3.8881)
    //   微调量     = 面板世界点 − 锚点 (0.043, 4.220) = (-0.1036, -0.3320)
    // 校验：ws=0.75 投回画布 = (13.17, 495.0) 零位移；ws=0.90 → (13.17, 494.9)；
    //       ws=0.20 仍是同一个世界点（窗口里看着更靠下，因为塔本身也缩到 20%）。
    // 2026-12-12 追加手调：用户要求「面板再往上」，y 再上移 15px（ws=0.75 时 1 世界单位=113.84px）：
    //   -0.3320 + 15÷113.84 = -0.2002 → 距顶由 207.8px 变为 192.8px（15.28% → 14.18%）。
    //   注意 UiBaseScaleRatio 改为 1.08（2026-12-17）后 ws=0.75 时 sf=1.096，画布值随之变小
    //   （≈444.6），但像素位置由世界投影决定、不受 sf 影响，所以放大 UI 与上移面板互不干扰。
    // 2026-12-12 追加手调：x 再左移 6px（ws=0.75 时 1 世界单位=113.84px）：-0.1036 - 6÷113.84 = -0.1563。
    // 2026-12-19 追加手调：用户要求「打包版整块再往上」，y 再上移 25px（ws=0.75 时 1 世界单位=113.84px）：
    //   -0.2002 + 25÷113.84 = 0.0194（x 不变）。
    static readonly Vector2 面板世界微调 = new Vector2(-0.1563f, 0.0194f);

    /// <summary>
    /// 时钟想钉到的世界点：塔主体中心 x + 取景包围盒顶边 y − 顶部留白，返回值相对 centerTarget。
    /// 注意这里的留白取客户区高的 5% 换算成世界单位（= 0.1×orthoSize），所以是「距窗口上沿固定
    /// 5%」的口径，与上面「面板世界微调」的世界固定口径不同 —— 面板不再用这个函数。
    /// </summary>
    Vector2 ClockTargetWorldOffset()
    {
        if (!hasFitBounds || centerTarget == null) return Vector2.zero;

        // 取景包围盒顶边在数学上等于窗口最上一行（ortho = 包围盒半高，中心 = 包围盒中心），
        // 所以直接锚到 center.y + extents.y 必然贴窗口上沿 —— 观感就是「UI 整体上移」。
        // 这里把「客户区高度的 5%」换算成世界单位再从锚点 y 里减掉：
        //   每世界单位像素 = RTHeight / (2 × orthoSize)
        //   边距(世界) = 客户区高 × 5% ÷ 每世界单位像素
        // 像素基准取 RT（实际渲染像素），不用 Screen（150% DPI 下两者会差 22×56）。
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        float 边距 = 0f;
        if (cam != null && cam.orthographic && cam.orthographicSize > 0.0001f)
        {
            float 高 = RTHeight > 0 ? RTHeight : (cam.pixelHeight > 0 ? cam.pixelHeight : Screen.height);
            float 每单位像素 = 高 / (2f * cam.orthographicSize);
            if (每单位像素 > 0.0001f) 边距 = (高 * 顶部留白比例) / 每单位像素;
        }

        // 水平基准：优先用塔主体（洞口）的 center.x；总包围盒含两侧钟乳石/装饰，
        // 它的 center.x 偏一侧，会让拱门与洞口错开一条竖线（实测偏左约 12% 画面宽）。
        float 锚x = 有塔主体中心x ? 塔主体中心x : lastFitBounds.center.x;
        return new Vector2(锚x, lastFitBounds.center.y + lastFitBounds.extents.y - 边距)
             - (Vector2)centerTarget.position;
    }

    void LockClockToTower()
    {
        if (!lockClockToTower) return;
        if (centerTarget == null) return;

        LocalTimeManager mgr = FindObjectOfType<LocalTimeManager>();
        if (mgr == null) return;
        if (clockFollower != null) return;

        if (PlayerPrefs.HasKey(ClockNudgeXKey))
            clockNudgeOffset = new Vector2(
                PlayerPrefs.GetFloat(ClockNudgeXKey),
                PlayerPrefs.GetFloat(ClockNudgeYKey));

        // 父子关系（场景实测）：LocalTimeManager 就挂在「显示面板」这个对象自己身上
        // （路径 界面ui/显示面板/显示面板，与 uiAnchorPanel 是同一个对象），
        // 小时/分钟/日期三个 TMP 都是它的子节点 → 时钟本来就在面板子树内。
        // 面板已改为「客户区像素 × 比例」写死定位，所以时钟只要跟着面板子树走即可；
        // 再单独做世界锚定（钉塔顶）就会在缩放/换分辨率时与面板分离。
        // 处理：不新增、并把之前挂上的 UIFollower 停用（位置不再由世界点写入，只随面板）。
        UIFollower 旧的 = mgr.GetComponent<UIFollower>();
        if (旧的 != null)
        {
            旧的.worldOffset = Vector2.zero;
            旧的.enabled = false;
        }
        clockFollower = 旧的;
        Debug.Log($"[桌面窗口] 时钟跟随面板: 已停用世界锚定（时钟对象={mgr.name}，在面板子树内，位置只随面板 anchored）");
    }

    // ==================== 窗口贴合场景 ====================
    void FitWindowToTarget()
    {
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null || !cam.orthographic || !fitWindowToTarget) return;

        Bounds b;
        if (useManualFitSize && manualFitSize.x > 0f && manualFitSize.y > 0f)
        {
            Vector3 c = centerTarget != null ? centerTarget.position : Vector3.zero;
            b = new Bounds(c, new Vector3(manualFitSize.x, manualFitSize.y, 1f));
        }
        else
        {
            // 只统计 SpriteRenderer（排除粒子/网格辅助物/隐形物体）
            Renderer[] sources = centerTarget != null
                ? centerTarget.GetComponentsInChildren<Renderer>()
                : FindObjectsOfType<Renderer>();

            List<Renderer> sprites = new List<Renderer>();
            foreach (Renderer r in sources)
            {
                if (r is ParticleSystemRenderer) continue;
                if (!(r is SpriteRenderer)) continue;
                if (r.bounds.size.x < 0.01f && r.bounds.size.y < 0.01f) continue;
                sprites.Add(r);
            }
            if (sprites.Count == 0) { Debug.LogWarning("[桌面窗口] 贴合跳过：没找到 SpriteRenderer"); return; }

            // 塔主体 = 最细最高的 Sprite（高度/宽度比值最大），且有最小尺寸排除装饰条
            Renderer towerBody = null;
            float thinnestTall = 0f;
            foreach (Renderer r in sprites)
            {
                if (r.bounds.size.x < 1.5f || r.bounds.size.y < 4.0f) continue;
                float aspect = r.bounds.size.x > 0.01f ? r.bounds.size.y / r.bounds.size.x : 0f;
                if (aspect > thinnestTall) { thinnestTall = aspect; towerBody = r; }
            }
            if (towerBody == null)
            {
                foreach (Renderer r in sprites)
                {
                    if (r.bounds.size.y < 3.0f) continue;
                    float aspect = r.bounds.size.x > 0.01f ? r.bounds.size.y / r.bounds.size.x : 0f;
                    if (aspect > thinnestTall) { thinnestTall = aspect; towerBody = r; }
                }
            }

            // 以塔主体为中心收集 fitRadius 内的 Sprite
            Vector3 towerC = towerBody.bounds.center;
            b = towerBody.bounds;
            int count = 1;
            int forced = 0;
            List<string> excluded = new List<string>();
            foreach (Renderer r in sprites)
            {
                if (r == towerBody) continue;
                if (IsForceIncluded(r))
                {
                    b.Encapsulate(r.bounds);
                    count++;
                    forced++;
                    continue;
                }
                if (fitRadius > 0f && Vector3.Distance(r.bounds.center, towerC) > fitRadius)
                {
                    if (excluded.Count < 12) excluded.Add($"{r.name}({Vector3.Distance(r.bounds.center, towerC):F1}m)");
                    continue;
                }
                b.Encapsulate(r.bounds);
                count++;
            }

            // 诊断：列出被 fitRadius 排除的远处 Sprite，便于确认某些背景/装饰是否被裁出窗口
            if (excluded.Count > 0)
                Debug.Log($"[桌面窗口] 贴合排除 {excluded.Count} 个远处 Sprite（>{fitRadius}m）: {string.Join(", ", excluded)}");

            // 兜底：塔身边没内容 → 退回全场景
            if (b.size.y < 0.5f)
            {
                Debug.LogWarning("[桌面窗口] 塔身边内容过少，退回全场景包围盒");
                b = sprites[0].bounds;
                foreach (Renderer r in sprites) b.Encapsulate(r.bounds);
            }

            Debug.Log($"[桌面窗口] 贴合: 塔主体={towerBody.name} ({towerBody.bounds.size.x:F1}x{towerBody.bounds.size.y:F1}), {count} 个 Sprite（其中强制纳入 {forced} 个）, 总包围盒 {b.size.x:F1}x{b.size.y:F1}");
            塔主体中心x = towerBody.bounds.center.x;
            有塔主体中心x = true;
            Debug.Log($"[桌面窗口] 贴合: 水平基准用塔主体 center.x={塔主体中心x:F3}（总包围盒 center.x={b.center.x:F3}，差 {塔主体中心x - b.center.x:F3} 世界单位）");
        }

        lastFitBounds = b;
        hasFitBounds = true;

        // 1:1 取景：正交尺寸取包围盒宽/高的较大值，正方形视野两个方向都能完整容纳，
        // 塔身不会被上下裁掉；水平多出来的部分是透明留白。
        float halfExtent = Mathf.Max(b.extents.x, b.extents.y);
        cam.transform.position = new Vector3(
            b.center.x + centerOffset.x,
            b.center.y + centerOffset.y,
            cam.transform.position.z);
        cam.orthographicSize = halfExtent;
        baseOrthoSize = halfExtent; // 记住基准值，缩放时用

        // 窗口固定 1:1（高度占比 → 边长），不再跟随包围盒宽高比
#if !UNITY_EDITOR
        int h = Mathf.Max(200, Mathf.RoundToInt((float)Display.main.systemHeight * EffectiveFitHeightRatio));
        int w = h;
        ClampToWorkArea(ref w, ref h); // 等比缩放，正方形不会变形
        fitW = w; fitH = h;
        windowScale = Mathf.Clamp(windowScale, EffectiveMinWindowScale, EffectiveMaxWindowScale);
        CurrentWindowScale = windowScale;

        // 窗口物理尺寸固定不变，用 orthographicSize 做缩放
        Debug.Log($"[桌面窗口] 窗口贴合(1:1): 基础orthoSize={baseOrthoSize:F2}, 窗口={fitW}x{fitH}, 当前缩放=x{windowScale:F2}");
#endif
    }

    /// <summary>
    /// 白名单判定：对象自身或任一祖先（到 centerTarget 为止）名字命中 fitAlwaysIncludeNames 时，
    /// 跳过 fitRadius 距离过滤，强制并入贴合包围盒。
    /// </summary>
    bool IsForceIncluded(Renderer r)
    {
        // 神明被开关关掉时，白名单不再强制纳入，窗口才能正确收缩
        if (!godVisible && godRoot != null && r.transform.IsChildOf(godRoot.transform)) return false;
        if (fitAlwaysIncludeNames == null || fitAlwaysIncludeNames.Length == 0) return false;
        for (Transform t = r.transform; t != null; t = t.parent)
        {
            foreach (string n in fitAlwaysIncludeNames)
            {
                if (!string.IsNullOrEmpty(n) && t.name == n) return true;
            }
            if (centerTarget != null && t == centerTarget) break;
        }
        return false;
    }

    // ==================== 延迟初始化 ====================
    System.Collections.IEnumerator DelayedSetup()
    {
        for (int i = 0; i < 2; i++) yield return null;
        InitTransparentRendering();
    }

    void SetupWindowStylesEarly()
    {
        hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) { Debug.LogError("[桌面窗口] 获取窗口句柄失败"); return; }
        Debug.Log($"[桌面窗口] hwnd=0x{hwnd.ToInt64():X}");

        // 固定窗口物理尺寸（用 SetWindowPos，不走 SetResolution）
#if !UNITY_EDITOR
        if (fitW > 0 && fitH > 0)
        {
            // 有记住的位置就一次到位；没有就只改尺寸、保持 Windows 给的位置
            // （以前这里写死 0,0 且没带 SWP_NOMOVE，每次启动都先把窗口甩到左上角）
            Vector2 saved;
            if (TryGetSavedWindowPosition(out saved))
            {
                Vector2 p = ClampWindowPosToWorkArea(saved.x, saved.y);
                SetWindowPos(hwnd, IntPtr.Zero, (int)p.x, (int)p.y, fitW, fitH, SWP_NOZORDER | SWP_NOACTIVATE);
                Debug.Log($"[桌面窗口] 启动即恢复窗口位置 ({p.x:F0}, {p.y:F0})");
            }
            else
            {
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, fitW, fitH, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOMOVE);
            }
            Debug.Log($"[桌面窗口] 固定窗口尺寸 {fitW}x{fitH}");
        }
#endif

        EnsureBorderless();

        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | (int)WS_EX_LAYERED);

        // 置顶放到所有样式写入之后：SetWindowLong(GWL_EXSTYLE)/SWP_FRAMECHANGED 都会让窗口
        // 重新走一遍非客户区计算，置顶位在它之前设，容易被这一步覆盖掉。
        ApplyTopMost();
    }

    void EnsureBorderless()
    {
        if (hwnd == IntPtr.Zero) return;
        int style = GetWindowLong(hwnd, GWL_STYLE);
        style &= ~(int)WS_CAPTION & ~(int)WS_THICKFRAME & ~(int)WS_MINIMIZEBOX & ~(int)WS_MAXIMIZEBOX & ~(int)WS_SYSMENU;
        SetWindowLong(hwnd, GWL_STYLE, style);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_FRAMECHANGED);
    }

    public void ApplyTopMost()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero)
        {
            Debug.LogWarning("[桌面窗口] 置顶失败：拿不到窗口句柄 hwnd");
            return;
        }
        int before = GetWindowLong(hwnd, GWL_EXSTYLE);
        bool ok = SetWindowPos(hwnd, (IntPtr)(topMost ? -1 : -2), 0, 0, 0, 0,
                               SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        int after = GetWindowLong(hwnd, GWL_EXSTYLE);
        Debug.Log($"[桌面窗口] 置顶={((after & (int)WS_EX_TOPMOST) != 0 ? 1 : 0)} 期望={topMost} " +
                  $"hwnd=0x{hwnd.ToInt64():X} TOPMOST前={((before & (int)WS_EX_TOPMOST) != 0 ? 1 : 0)} " +
                  $"SetWindowPos={ok}");
#else
        // 编辑器下不能真的调用 SetWindowPos：hwnd 会拿到 Unity 编辑器窗口，
        // 把编辑器设成置顶。这里只留日志，置顶效果只能打包验证。
        Debug.Log($"[桌面窗口] SetTopMost({topMost}) 在编辑器内是空操作（需打包验证）");
#endif
    }

    /// <summary>
    /// 设置面板调用：切换窗口置顶状态并持久化
    /// </summary>
    public void SetTopMost(bool value)
    {
        topMost = value;
        PlayerPrefs.SetInt(TopMostKey, topMost ? 1 : 0);
        PlayerPrefs.Save();
        ApplyTopMost();
    }

    /// <summary>
    /// 设置面板查询：当前是否置顶（供 Toggle 初始化用）
    /// </summary>
    public bool IsTopMost() => topMost;

    /// <summary>
    /// 窗口是否已经开始真正呈现画面。
    /// 打包版要等 ULW 起来（启动后第 3 帧左右）才有第一帧上屏；编辑器没有这一步，恒为 true。
    /// 开场画面必须等它为 true 才开始计时，否则淡入/停留会全在窗口上屏之前跑完，玩家什么都看不到。
    /// </summary>
    public bool 已开始呈现
    {
        get
        {
#if UNITY_EDITOR
            return true;
#else
            return transparentReady;
#endif
        }
    }

    // ==================== 神明显隐 ====================
    /// <summary>
    /// 设置面板查询：神明当前是否显示（供 Toggle 初始化用）
    /// </summary>
    public bool IsGodVisible()
    {
        if (!godStateLoaded) LoadGodState();
        return godVisible;
    }

    void LoadGodState()
    {
        godStateLoaded = true;
        // 进游戏必须默认关闭：首次运行、读档后、以及以前把开关打开过的机器都一律关闭。
        // 神明是纯装饰画面，不是玩法状态，启动时不采用 PlayerPrefs 里历史的“开”值。
        godVisible = false;
        FindGodRoot();
        if (godRoot != null)
        {
            确保神明无交互();
            godRoot.SetActive(false);
        }
        Debug.Log($"[桌面窗口] 神明状态: 隐藏（启动强制关闭；PB存档{(PlayerPrefs.HasKey(GodVisibleKey) ? "有" : "无")}，不采用）, godRoot={(godRoot != null ? godRoot.name : "未找到")}");
    }

    /// <summary>
    /// 按名字找神明根节点。注意 GameObject.Find 查不到未激活对象，
    /// 而场景里神明默认是未激活的（m_IsActive: 0），所以这里必须用包含未激活对象的遍历。
    /// </summary>
    GameObject FindGodRoot()
    {
        if (godRoot != null) return godRoot;
        if (string.IsNullOrEmpty(godRootName)) return null;
        // 先精确同名（避免命中「神明显示开关」这类 UI 物体），再退化为包含匹配
        Transform[] all = FindObjectsOfType<Transform>(true);
        foreach (Transform t in all)
            if (t != null && t.name == godRootName) { godRoot = t.gameObject; return godRoot; }
        foreach (Transform t in all)
            if (t != null && t.name.Contains(godRootName)) { godRoot = t.gameObject; return godRoot; }
        Debug.LogWarning($"[桌面窗口] 找不到神明根节点（名字含“{godRootName}”），显隐开关不会生效");
        return null;
    }

    /// <summary>
    /// 设置面板调用：切换神明显隐并持久化。
    /// 只做显隐，不重算取景/窗口尺寸：
    /// 运行时改 fitW/fitH 会重建 RT 并重设相机正交尺寸，ScreenSpaceCamera 画布与世界坐标的
    /// 内层画布（显示面板）会一起错位，导致整个 UI 布局崩掉。
    /// 神明是几乎全在画面内的远景淡影，显隐不需要重新取景。
    /// </summary>
    public void SetGodVisible(bool value)
    {
        godVisible = value;
        godStateLoaded = true;
        PlayerPrefs.SetInt(GodVisibleKey, godVisible ? 1 : 0);
        PlayerPrefs.Save();

        if (godRoot == null) FindGodRoot();
        if (godRoot != null)
        {
            确保神明无交互();
            godRoot.SetActive(godVisible);
        }

        Debug.Log($"[桌面窗口] 神明开关: {(godVisible ? "显示" : "隐藏")}（godRoot={(godRoot != null ? godRoot.name : "未找到")}，保持窗口 {fitW}x{fitH} 与 UI 缩放不变）");
    }

    /// <summary>
    /// 神明只是背景画面：运行时把任何可能接收点击/拖拽的组件全部关掉，
    /// 不碰 SpriteRenderer 的颜色/材质，保证视觉原样、不会消失或变暗。
    /// 场景里目前只有 Transform + SpriteRenderer，这里是兜底，防止以后误挂交互组件。
    /// </summary>
    void 确保神明无交互()
    {
        if (godRoot == null) return;

        // 物理射线：任何 2D/3D 碰撞体都不参与点击检测
        foreach (Collider2D c in godRoot.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
        foreach (Collider c in godRoot.GetComponentsInChildren<Collider>(true)) c.enabled = false;

        // UGUI 射线：Image/RawImage/Text 等都不接收点击
        foreach (Graphic g in godRoot.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;

        // CanvasGroup 不拦截射线、不可交互
        foreach (CanvasGroup cg in godRoot.GetComponentsInChildren<CanvasGroup>(true))
        {
            cg.blocksRaycasts = false;
            cg.interactable = false;
        }

        // EventTrigger 与任何指针/拖拽处理器一律禁用
        foreach (EventTrigger et in godRoot.GetComponentsInChildren<EventTrigger>(true)) et.enabled = false;
        foreach (MonoBehaviour mb in godRoot.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb == null) continue;
            if (mb is IPointerDownHandler || mb is IPointerUpHandler || mb is IPointerClickHandler ||
                mb is IPointerEnterHandler || mb is IPointerExitHandler ||
                mb is IBeginDragHandler || mb is IDragHandler || mb is IEndDragHandler ||
                mb is IDropHandler || mb is IScrollHandler)
                mb.enabled = false;
        }
    }

    /// <summary>
    /// 鼠标是否落在神明画面（7 张 Sprite）的矩形内。
    /// 神明是纯装饰，按在它上面不应触发“点场景拖动窗口”，否则会被误认为“神明能被拖”。
    /// </summary>
    bool IsPointerOverGod()
    {
        if (godRoot == null || !godRoot.activeInHierarchy) return false;
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null) return false;

        Vector3 world = ScreenToWorldPointCorrect(cam, Input.mousePosition);
        SpriteRenderer[] sprites = godRoot.GetComponentsInChildren<SpriteRenderer>(true);
        for (int i = 0; i < sprites.Length; i++)
        {
            SpriteRenderer sr = sprites[i];
            if (sr == null || !sr.enabled || sr.sprite == null) continue;
            Bounds b = sr.bounds;
            if (world.x >= b.min.x && world.x <= b.max.x && world.y >= b.min.y && world.y <= b.max.y)
                return true;
        }
        return false;
    }

    // ==================== UI 永远置顶 ====================
    // Canvas 保持 ScreenSpaceCamera 模式（不变形），CanvasScaler.scaleFactor 同步缩放
    void EnsureCanvasesOnTop(Camera cam)
    {
        if (cam == null) cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null) { Debug.LogWarning("[桌面窗口] EnsureCanvasesOnTop: 找不到相机"); return; }

        // 远裁剪面 ≥ 放 Canvas 的距离
        if (cam.farClipPlane < 500f) cam.farClipPlane = 1000f;

        // 项目最顶层 Sorting Layer（列表最后一个）
        var layers = SortingLayer.layers;
        int topLayerId = layers != null && layers.Length > 0 ? layers[layers.Length - 1].id : 0;

        // 使用缓存而非每次 FindObjectsOfType
        int rootCount = 0;
        foreach (Canvas c in cachedCanvases)
        {
            if (c == null) continue;
            if (c.isRootCanvas) rootCount++;
        }

        // 收集所有 Canvas 所在的 layerIndex，确保相机 cullingMask 包含它们
        int canvasLayers = 0;
        foreach (Canvas c in cachedCanvases)
        {
            if (c == null || !c.isRootCanvas) continue;
            canvasLayers |= (1 << c.gameObject.layer);
        }
        int newMask = cam.cullingMask | canvasLayers;
        if (newMask != cam.cullingMask)
        {
            cam.cullingMask = newMask;
        }

        // scaleFactor 每个根 Canvas 统一 = 按高度算的基准 × UiBaseScaleRatio × 当前滚轮档位，
        // 相机 orthoSize 同时按 1/windowScale 变化，两者同比例，UI 与场景同步缩放。

        foreach (Canvas c in cachedCanvases)
        {
            if (c == null || !c.isRootCanvas) continue;
            // 挂坠画布必须保持 scaleFactor=1（1 画布单位=1 屏幕像素），不能被这里改成 UI 系数
            if (c.gameObject.name == 挂坠画布名 || c.gameObject.name == 转场特效画布名) continue;

            // ScreenSpaceCamera：不变形，GraphicRaycaster 正常工作
            // 全部带“值变了才写”的判定：这个函数每 5 秒被调用一次，
            // 无条件重设 renderMode / worldCamera / scaleFactor 会让 Canvas 周期性重建，表现为 UI 闪一下。
            if (c.renderMode != RenderMode.ScreenSpaceCamera)
            {
                c.renderMode = RenderMode.ScreenSpaceCamera;
            }
            if (c.worldCamera != cam) c.worldCamera = cam;
            float targetPlane = cam.farClipPlane * 0.9f;
            if (!Mathf.Approximately(c.planeDistance, targetPlane)) c.planeDistance = targetPlane;

            // CanvasScaler 切 ConstantPixelSize 模式，不会自动覆盖我们设的 scaleFactor
            var scaler = c.GetComponent<CanvasScaler>();
            if (scaler != null)
            {
                scaler.enabled = true;
                if (scaler.uiScaleMode != CanvasScaler.ScaleMode.ConstantPixelSize)
                    scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;

                float targetSF = TargetScaleFactor();
                if (!Mathf.Approximately(scaler.scaleFactor, targetSF))
                    scaler.scaleFactor = targetSF;
            }

            // 确保有 CustomGraphicRaycaster（Screen 坐标 ≠ RT 坐标）
            var origRaycaster = c.GetComponent<GraphicRaycaster>();
            var customRaycaster = c.GetComponent<CustomGraphicRaycaster>();
            if (customRaycaster == null)
            {
                if (origRaycaster != null) Destroy(origRaycaster);
                customRaycaster = c.gameObject.AddComponent<CustomGraphicRaycaster>();
            }
            // 挪到最顶层 Sorting Layer + sortingOrder ≥30000
            if (c.sortingLayerID != topLayerId) c.sortingLayerID = topLayerId;
            if (c.sortingOrder < 30000) c.sortingOrder = Mathf.Min(32767, 30000 + c.sortingOrder);
        }

        // 嵌套 Canvas 也有自己的 GraphicRaycaster，而上面的循环只处理根画布。
        // 只换根画布的话，嵌套面板里的按钮仍然用原始 Screen 坐标做射线，
        // 一旦 Screen 与 RT 尺寸不同就会整体偏移（表现为“按钮要点偏一点才中”）。
        int replaced = 0;
        foreach (Canvas c in cachedCanvases)
        {
            if (c == null) continue;
            if (c.gameObject.name == 挂坠画布名 || c.gameObject.name == 转场特效画布名) continue;   // 这两块画布不需要 UI 射线
            if (c.GetComponent<CustomGraphicRaycaster>() != null) continue;
            var orig = c.GetComponent<GraphicRaycaster>();
            if (orig != null) Destroy(orig);
            c.gameObject.AddComponent<CustomGraphicRaycaster>();
            replaced++;
        }
        if (replaced > 0)
            Debug.Log($"[桌面窗口] 已为 {replaced} 个嵌套 Canvas 统一射线换算");

        Debug.Log($"[桌面窗口] Canvas 扫描: {rootCount} 个根 Canvas, 相机={cam.name}, texW/H={texW}x{texH}, windowScale={windowScale:F2}");
    }

    // 刷新 Canvas 缓存（FindObjectsOfType 较慢，只在必要时调用）
    void RefreshCanvasCache()
    {
        cachedCanvases.Clear();
        cachedCanvases.AddRange(FindObjectsOfType<Canvas>(true));
    }

    /// <summary>
    /// 场景里 Main Camera 序列化的是 clearFlags=SolidColor + 背景色 alpha=1（不透明 #373737）。
    /// 这台相机就是"场景最底层"的那一层：它的清屏一旦不透明，透明窗口就会露出整块窗口矩形（黑底/黑框）。
    /// 原来只在第 2 帧的 InitTransparentRendering 里改一次，启动前几帧、以及任何场景重载/换相机
    /// 都会把不透明底带回来，所以改成：Awake 先改一次 + 每 0.5 秒自愈一次，全部相机都强制 alpha=0。
    /// </summary>
    void 保持相机背景透明()
    {
        Camera[] 相机 = Camera.allCameras;
        if (相机 == null || 相机.Length == 0)
        {
            Camera 单 = zoomCamera != null ? zoomCamera : Camera.main;
            if (单 == null) return;
            相机 = new Camera[] { 单 };
        }

        for (int i = 0; i < 相机.Length; i++)
        {
            Camera c = 相机[i];
            if (c == null) continue;
            Color bg = c.backgroundColor;
            bool 不透明 = c.clearFlags != CameraClearFlags.SolidColor
                          || bg.a > 0.001f || bg.r > 0.001f || bg.g > 0.001f || bg.b > 0.001f;
            if (!不透明) continue;

            c.clearFlags = CameraClearFlags.SolidColor;
            c.backgroundColor = new Color(0f, 0f, 0f, 0f);
            Debug.Log($"[桌面窗口] 相机背景改为全透明：{c.name}（原 clearFlags={c.clearFlags} 背景不透明 a={(int)(bg.a * 255)}）" +
                      "，否则整块窗口矩形会显形");
        }
    }

    // ==================== 初始化透明渲染管线 ====================
    void InitTransparentRendering()
    {
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null) { Debug.LogError("[桌面窗口] 找不到相机"); return; }

        // 用固定的窗口尺寸（SetWindowPos 设的物理像素）
        texW = fitW > 0 ? fitW : Display.main.systemWidth;
        texH = fitH > 0 ? fitH : Display.main.systemHeight;
        RTWidth = texW;
        RTHeight = texH;

        // 坐标自检：鱼/珊瑚/UI 三处点击都依赖这组数字。若 Screen 与 RT 不一致，
        // 说明换算确实在生效；若一致则换算系数恒为 1，点击应当与编辑器等价。
        float kx = Screen.width > 0 ? (float)texW / Screen.width : 1f;
        float ky = Screen.height > 0 ? (float)texH / Screen.height : 1f;
        Debug.Log($"[桌面窗口] 坐标基准: Screen={Screen.width}x{Screen.height}, RT={texW}x{texH}, " +
                  $"窗口={fitW}x{fitH}, 换算系数=({kx:F3},{ky:F3})");
        if (Screen.width != texW || Screen.height != texH)
        {
            Debug.LogWarning($"[桌面窗口] Screen 与 RT 尺寸不一致（{Screen.width}x{Screen.height} vs {texW}x{texH}）：" +
                             "所有鼠标换算已自动补偿；若点击仍偏移，请把这一行日志发回。");
        }

        保持相机背景透明();   // 场景序列化的是 clearFlags=SolidColor + 不透明 #373737，这里是"场景最底层"的黑底来源
        if (rt != null) rt.Release();
        rt = new RenderTexture(texW, texH, 24, RenderTextureFormat.ARGB32);
        cam.targetTexture = rt;

        RefreshCanvasCache();
        EnsureCanvasesOnTop(cam);

        if (readback != null) Destroy(readback);
        readback = new Texture2D(texW, texH, TextureFormat.RGBA32, false);
        bgra = new byte[texW * texH * 4];
        bgraPending = new byte[texW * texH * 4];

        // 预乘中间 RT：双缓冲，尺寸/格式与 rt 保持一致，只建一次，之后每帧复用。
        // 双缓冲的作用：一块正在做异步回读时，下一帧写另一块，不会读写冲突。
        if (rtPremul != null) { rtPremul.Release(); Destroy(rtPremul); }
        rtPremul = CreatePremulRT("桌面窗口_预乘A");
        if (rtPremul2 != null) { rtPremul2.Release(); Destroy(rtPremul2); }
        rtPremul2 = CreatePremulRT("桌面窗口_预乘B");

        premulPending = -1;
        premulWrite = 0;
        frameReady = false;
        asyncReadbackEnabled = SystemInfo.supportsAsyncGPUReadback;
        presentFrameCount = 0;
        presentAccumMs = 0f;

        EnsurePremulMaterial();

        CreateDib();
#if !UNITY_EDITOR
        transparentReady = true;
#endif

        // 初始缩放
        cam.orthographicSize = baseOrthoSize / Mathf.Max(0.01f, windowScale);
        OnWindowScaleChanged?.Invoke(windowScale);

        Debug.Log($"[桌面窗口] ULW 已启动 ({texW}x{texH}), orthoSize={cam.orthographicSize:F2} (base={baseOrthoSize:F2}/scale={windowScale:F2}), UI系数={TargetScaleFactor():F3}（基准 {CanvasBaseScaleFactor(new Vector2(1920f, UiDesignHeight)):F3}×{UiBaseScaleRatio:F3}×{windowScale:F2}）");
    }

    RenderTexture CreatePremulRT(string rtName)
    {
        RenderTexture t = new RenderTexture(texW, texH, 0, RenderTextureFormat.ARGB32);
        t.name = rtName;
        t.filterMode = FilterMode.Point;
        t.wrapMode = TextureWrapMode.Clamp;
        t.Create();
        return t;
    }

    RenderTexture PremulAt(int index) => index == 0 ? rtPremul : rtPremul2;

    /// <summary>
    /// GPU 异步回读完成回调（Unity 在主线程调用）。
    /// request 的 NativeArray 只在回调内有效，必须当场拷贝；拿到的字节序与 ReadPixels 相同，
    /// 已经是「预乘 + BGRA」，可以直接进 DIB。
    /// </summary>
    void OnAsyncReadback(AsyncGPUReadbackRequest request)
    {
        premulPending = -1;
        if (request.hasError)
        {
            asyncReadbackEnabled = false;
            Debug.LogWarning("[桌面窗口] GPU 异步回读失败，回退到同步 ReadPixels");
            return;
        }
        request.GetData<byte>().CopyTo(bgraPending);
        byte[] tmp = bgra;
        bgra = bgraPending;
        bgraPending = tmp;
        frameReady = true;
    }

    /// <summary>同步兜底路径（不支持 AsyncGPUReadback 或异步失败时使用）。</summary>
    void SyncReadback(int index)
    {
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = PremulAt(index);
        readback.ReadPixels(new Rect(0, 0, texW, texH), 0, 0);
        RenderTexture.active = prev;

        readback.GetRawTextureData<byte>().CopyTo(bgra);
        frameReady = true;
    }

    /// <summary>
    /// 懒创建预乘材质。Shader 放在 Resources 下（PremultiplyBGRA.shader），
    /// 因为 Shader.Find 对"没有任何材质引用"的 shader 在发布版里会返回 null（被剥离），
    /// Resources.Load 能保证它被打进包里，同时不用去改 ProjectSettings 的 Always Included Shaders。
    /// </summary>
    void EnsurePremulMaterial()
    {
        if (premulMat != null) return;

        Shader sh = Resources.Load<Shader>("PremultiplyBGRA");
        if (sh == null) sh = Shader.Find("Hidden/Haodong/PremultiplyBGRA");
        if (sh == null)
        {
            Debug.LogError("[桌面窗口] 找不到预乘 Shader，本次运行回退到 CPU 逐像素预乘");
            return;
        }

        premulMat = new Material(sh);
        premulMat.hideFlags = HideFlags.DontSave;
    }

    void CreateDib()
    {
        DestroyDib();
        IntPtr desktopDC = GetDC(IntPtr.Zero);
        memDC = CreateCompatibleDC(desktopDC);
        ReleaseDC(IntPtr.Zero, desktopDC);

        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
        bmi.bmiHeader.biWidth = texW;
        bmi.bmiHeader.biHeight = texH;
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0;

        dib = CreateDIBSection(memDC, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
        dibOld = SelectObject(memDC, dib);
    }

    void DestroyDib()
    {
        if (dibOld != IntPtr.Zero && memDC != IntPtr.Zero) { SelectObject(memDC, dibOld); dibOld = IntPtr.Zero; }
        if (dib != IntPtr.Zero) { DeleteObject(dib); dib = IntPtr.Zero; }
        if (memDC != IntPtr.Zero) { DeleteDC(memDC); memDC = IntPtr.Zero; }
        dibBits = IntPtr.Zero;
    }

    void OnDestroy()
    {
        Debug.Log("[桌面窗口] OnDestroy 开始");
        还原挂坠点击穿透();      // 兜底：销毁时绝不能把 WS_EX_TRANSPARENT 留在窗口上
#if !UNITY_EDITOR
        transparentReady = false;
#endif
        DestroyDib();
        if (rt != null) { rt.Release(); rt = null; }
        if (rtPremul != null) { rtPremul.Release(); Destroy(rtPremul); rtPremul = null; }
        if (rtPremul2 != null) { rtPremul2.Release(); Destroy(rtPremul2); rtPremul2 = null; }
        premulPending = -1;
        frameReady = false;
        if (premulMat != null) { Destroy(premulMat); premulMat = null; }
        if (readback != null) { Destroy(readback); readback = null; }
        Debug.Log("[桌面窗口] OnDestroy 完成");
    }

    // ==================== Update ====================
    void Update()
    {
        // 挂坠模式：跟随光标、弹簧摆动、命中矩形、点击结果都在这里处理
        挂坠Update();

#if !UNITY_EDITOR
        // 独立于挂坠逻辑的兜底：不在挂坠模式却还残留“整窗穿透” → 无条件还原，避免任务栏点回来时窗口点不中。
        // 注意：不再用“若干秒没确认可见就整体回退”，那种兜底会把只是采样没打中的情况也拽回缩小窗。
        if (!挂坠模式 && 挂坠穿透样式 == 1) 还原挂坠点击穿透();
#endif

#if !UNITY_EDITOR
        // 固定窗口尺寸 → RT 永不变，永远只 PresentFrame
        if (transparentReady)
        {
            // 窗口样式自愈低频执行即可（函数内已无帧数节流，0.5 秒一次足够，
            // 也避免高帧率下反复 SetWindowPos）
            if (Time.unscaledTime - lastRepairTime >= 0.5f)
            {
                lastRepairTime = Time.unscaledTime;
                保持相机背景透明();
                RepairWindowStyle();
            }
            PresentFrame();
        }
#endif

        // 从任务栏恢复：保持最小档并把相机/Canvas 同步回来
        CheckMinimizeRestore();

        // 任务栏最小化时暂停 BGM，恢复窗口时继续（最小档 0.1 窗口仍可见，不暂停）
        同步任务栏音乐();

        // 缩小态兜底：鱼/珊瑚运行中还会生成或从池里激活，每 0.5 秒把新出现的世界根补收一次
        if (正常内容已隐藏 && Time.unscaledTime - 隐藏巡检时间 >= 0.5f)
        {
            隐藏巡检时间 = Time.unscaledTime;
            隐藏新增世界根();
        }

        // 点击诊断：按下时一次性打印“坐标是否偏 / 是否被别的 Graphic 挡住 / 输入有没有到”
        if (debugClickLog && Input.GetMouseButtonDown(0)) LogClickDiagnostics();

        HandleWindowDrag();
        HandleWheelZoom();
        ApplyZoomDebounce();
        UpdateAutoShrinkWindow();

        // 挂坠转场：进入挂坠后必须等缩放插值真正落到最小档才爆，绝不在缩放中途开始
        if (待进入转场爆发)
        {
            if (!挂坠模式)
                待进入转场爆发 = false;
            else if (windowScale <= EffectiveMinWindowScale + 0.0001f)
            {
                待进入转场爆发 = false;
                挂坠转场已爆发 = true;
                播放挂坠转场特效(true, 当前挂坠徽章中心屏幕());
            }
            else if (Time.unscaledTime - 转场待播日志时间 >= 0.5f)
            {
                转场待播日志时间 = Time.unscaledTime;
                Debug.Log($"[挂坠转场] 等待缩放到位再爆：windowScale={windowScale:F2} " +
                          $"min={EffectiveMinWindowScale:F2} 目标={目标windowScale:F2}");
            }
        }
        转场特效Update();

        // Shift+Space 贴底缩小切换
        if (Input.GetKeyDown(KeyCode.Space) && Input.GetKey(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.Space) && Input.GetKey(KeyCode.RightShift))
        {
            ToggleMiniBottom();
        }

        // 时钟微调：Ctrl+方向键
        if (clockFollower != null && Input.GetKey(KeyCode.LeftControl))
        {
            const float step = 0.05f;
            Vector2 n = clockNudgeOffset;
            if (Input.GetKeyDown(KeyCode.LeftArrow)) n.x -= step;
            if (Input.GetKeyDown(KeyCode.RightArrow)) n.x += step;
            if (Input.GetKeyDown(KeyCode.UpArrow)) n.y += step;
            if (Input.GetKeyDown(KeyCode.DownArrow)) n.y -= step;
            if (Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.Keypad0))
            {
                n = Vector2.zero;
                PlayerPrefs.DeleteKey(ClockNudgeXKey);
                PlayerPrefs.DeleteKey(ClockNudgeYKey);
                PlayerPrefs.Save();
            }
            if (n != clockNudgeOffset)
            {
                clockNudgeOffset = n;
                PlayerPrefs.SetFloat(ClockNudgeXKey, n.x);
                PlayerPrefs.SetFloat(ClockNudgeYKey, n.y);
                PlayerPrefs.Save();
            }
        }
        if (clockFollower != null)
            clockFollower.worldOffset = ClockTargetWorldOffset() + clockNudgeOffset;

        // 定期刷新 Canvas 缓存（运行时新建的 UI 也能被捕获），然后强制置顶
        // 只有透明桌面窗口版需要，编辑器里让 Unity 自己管
#if !UNITY_EDITOR
        canvasCacheRefreshTimer += Time.deltaTime;
        if (canvasCacheRefreshTimer >= CanvasCacheRefreshInterval)
        {
            canvasCacheRefreshTimer = 0f;
            RefreshCanvasCache();
            EnsureCanvasesOnTop(null);
        }
#endif
    }

    // ==================== 每帧上屏 ====================
    void PresentFrame()
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

        s_presentWatch.Restart();

        if (premulMat != null && rtPremul != null && rtPremul2 != null && rt != null)
        {
            // ===== GPU 通道重排 + 异步回读 =====
            // 以前每帧 readback.ReadPixels 会强制 CPU 等 GPU 画完（1200×1200×4≈5.8MB），
            // 这是构建版卡顿的主因。改成 AsyncGPUReadback 后 CPU 不再被阻塞，
            // 上屏比逻辑帧晚 1 帧（肉眼不可见）。
            // 双缓冲：正在回读的那一块不能再写，写另一块。
            int write = premulPending == 0 ? 1 : (premulPending == 1 ? 0 : premulWrite);
            Graphics.Blit(rt, PremulAt(write), premulMat);

            if (asyncReadbackEnabled)
            {
                if (premulPending < 0)
                {
                    premulPending = write;
                    AsyncGPUReadback.Request(PremulAt(write), 0, TextureFormat.RGBA32, OnAsyncReadback);
                }
            }
            else
            {
                SyncReadback(write);
            }
            premulWrite = write == 0 ? 1 : 0;
        }
        else
        {
            // ===== 兜底：找不到预乘 Shader 时完全保持原来的 CPU 路径 =====
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            readback.ReadPixels(new Rect(0, 0, texW, texH), 0, 0);
            RenderTexture.active = prevActive;

            // RGBA → BGRA（RT 里已经是预乘 alpha，这里不再乘一次，否则半透明会变暗/发黑）
            NativeArray<Color32> px = readback.GetRawTextureData<Color32>();
            int n = texW * texH;
            for (int i = 0; i < n; i++)
            {
                Color32 c = px[i];
                int o = i << 2;
                bgra[o]     = c.b;
                bgra[o + 1] = c.g;
                bgra[o + 2] = c.r;
                bgra[o + 3] = c.a;
            }
            frameReady = true;
        }

        // 首帧 / 回读还没回来：本帧不上屏，窗口保持上一帧内容
        if (!frameReady) return;
        frameReady = false;

        Marshal.Copy(bgra, 0, dibBits, bgra.Length);

        // 看门狗：采样徽章中心这一像素的 alpha，确认挂坠真的进了 RT
        挂坠采样一帧();

#if UNITY_EDITOR
        DiagnosePixels();
#endif

        RECT r;
        GetWindowRect(hwnd, out r);
        var pptDst = new POINT { X = r.Left, Y = r.Top };
        var psize = new SIZE { CX = texW, CY = texH };
        var pprSrc = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };

        IntPtr screenDC = GetDC(IntPtr.Zero);
        bool ok = UpdateLayeredWindow(hwnd, screenDC, ref pptDst, ref psize, memDC, ref pprSrc, 0, ref blend, ULW_ALPHA);
        ReleaseDC(IntPtr.Zero, screenDC);

        if (!ok)
        {
            if (挂坠模式) 挂坠ULW连续失败++;
            if (Time.frameCount % 300 == 0) Debug.LogWarning("[桌面窗口] UpdateLayeredWindow 失败");
        }
        else
        {
            挂坠ULW连续失败 = 0;
        }

        // 上屏耗时自测：每 300 帧一条，用户回传日志即可判断卡顿是否来自这条管线
        s_presentWatch.Stop();
        presentAccumMs += (float)s_presentWatch.Elapsed.TotalMilliseconds;
        presentFrameCount++;
        if (presentFrameCount >= 300)
        {
            Debug.Log($"[性能] 上屏平均 {presentAccumMs / presentFrameCount:F2} ms/帧（{presentFrameCount} 帧，异步回读={asyncReadbackEnabled}）");
            presentAccumMs = 0f;
            presentFrameCount = 0;
        }
    }

#if UNITY_EDITOR
    // 编辑器调试用：诊断像素颜色（打包版不编译，避免不必要的 GC 和磁盘 I/O）
    void DiagnosePixels()
    {
        if (Time.frameCount % 300 != 0 || texW <= 0 || texH <= 0) return;
        Color cc = readback.GetPixel(texW / 2, texH / 2);
        Color tl = readback.GetPixel(0, 0);
        Color tr = readback.GetPixel(texW - 1, 0);
        Color bl = readback.GetPixel(0, texH - 1);
        Color br = readback.GetPixel(texW - 1, texH - 1);
        static string Pf(Color c) => $"({(byte)(c.r*255)},{(byte)(c.g*255)},{(byte)(c.b*255)},{(byte)(c.a*255)})";
        Debug.Log($"[桌面窗口] RT 像素: center={Pf(cc)} TL={Pf(tl)} TR={Pf(tr)} BL={Pf(bl)} BR={Pf(br)}, tex={texW}x{texH}");
    }
#endif

    // ==================== 窗口样式自愈 ====================
    void RepairWindowStyle()
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            hwnd = GetActiveWindow();
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
            EnsureBorderless();
            int ex0 = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex0 | (int)WS_EX_LAYERED);
            return;
        }
        // 节流交给调用方（Update 里 0.5 秒一次）。这里以前还有一道 `frameCount % 30 == 0`
        // 的判定，和调用方的 0.5 秒门控互相错位：帧率不是 60 时两者几乎永远对不上，
        // 自愈长期不执行，窗口一旦被别人改回 TOPMOST 就再也摘不掉。
        int style = GetWindowLong(hwnd, GWL_STYLE);
        if ((style & (int)WS_CAPTION) != 0) EnsureBorderless();
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((ex & (int)WS_EX_LAYERED) == 0)
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | (int)WS_EX_LAYERED);

        // 置顶自愈：分辨率切换/窗口重建/Unity 自身的窗口设置都可能改写 WS_EX_TOPMOST，
        // 这里按“期望状态”双向校正：该置顶就补 -1，该取消就补 -2，
        // 否则关掉置顶后只要有人把位置回 TOPMOST，就再也没人把它摘掉了。
        if (topMost && (ex & (int)WS_EX_TOPMOST) == 0)
        {
            SetWindowPos(hwnd, (IntPtr)(-1), 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }
        else if (!topMost && (ex & (int)WS_EX_TOPMOST) != 0)
        {
            SetWindowPos(hwnd, (IntPtr)(-2), 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }

        // 保持窗口尺寸不弹回（Unity/Windows 可能周期性重置窗口大小）
#if !UNITY_EDITOR
        if (fitW > 0 && fitH > 0)
        {
            RECT r;
            GetWindowRect(hwnd, out r);
            int curW = r.Right - r.Left;
            int curH = r.Bottom - r.Top;
            if (Mathf.Abs(curW - fitW) > 2 || Mathf.Abs(curH - fitH) > 2)
            {
                SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, fitW, fitH, SWP_NOZORDER | SWP_NOACTIVATE);
            }
        }
#endif
    }

    // ==================== 最小化 ====================
    /// <summary>
    /// 「缩到后台」按钮两段式：
    ///   第 1 下：缩到最小档；
    ///   第 2 下：最小化到任务栏（SW_MINIMIZE，任务栏保留按钮）；
    ///   从任务栏恢复后直接放大到最大档（0.9），状态复位成「正常」，下一次点击又是先缩小。
    /// 编辑器里没有真实窗口：两段都只打日志，不改 windowScale（避免污染 save.json），也不调 Win32。
    /// </summary>
    public void MinimizeStageClick()
    {
        if (minimizeStage == 0)
        {
            // 按钮这一次必须进「缩小窗框」，不能被自动路径抢成挂坠：
            // 置位后自动判定在本次最小档期间不会再尝试进入挂坠。
            挂坠自动已尝试 = true;
            if (挂坠交互.挂坠开启)
                Debug.Log("[挂坠] 本次由按钮进入最小档缩小窗（自动路径不参与）");
#if UNITY_EDITOR
            Debug.Log($"[桌面窗口] 缩到后台(1/2)：编辑器内没有真实窗口，跳过缩到最小档（{EffectiveMinWindowScale:F2}）");
            minimizeStage = 1;
#else
            记录缩小前窗口位置();
            ApplyWindowScale(EffectiveMinWindowScale);
            minimizeStage = 1;
            Debug.Log($"[桌面窗口] 缩到后台(1/2)：已缩到最小档 {EffectiveMinWindowScale:F2}");
#endif
            // 缩小态的表现：显示「缩小窗」并重新抽两条鱼
#if UNITY_EDITOR
            编辑器显示缩小窗();
#else
            SetShrinkWindowVisible(true);
#endif
            return;
        }

        if (minimizeStage == 1)
        {
#if UNITY_EDITOR
            Debug.Log("[桌面窗口] 缩到后台(2/2)：编辑器内没有真实窗口，跳过最小化到任务栏");
#else
            if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                Debug.LogWarning("[桌面窗口] 缩到后台(2/2)：拿不到窗口句柄，跳过最小化");
                return;
            }
            MinimizeWindow();
            // 先自己标记，避免 ShowWindow 生效前的一帧被当成“从任务栏恢复”
            minimizeWasIconic = true;
            minimizeStage = 2;
            Debug.Log("[桌面窗口] 缩到后台(2/2)：已最小化到任务栏");
#endif
        }
    }

    /// <summary>
    /// 从任务栏恢复检测：只有“自己点按钮进的任务栏”才处理。
    /// 恢复后直接放大到最大档（EffectiveMaxWindowScale，即 0.9），
    /// 重新走一次 ApplyWindowScale 让相机/Canvas/RT 保持一致，状态复位成「正常（第一段）」。
    /// 外部最小化（Win+D / 标题栏最小化）不接管，保持原档位。
    /// </summary>
    void CheckMinimizeRestore()
    {
#if !UNITY_EDITOR
        if (minimizeStage != 2) return;
        // 极端情况下挂坠状态卡在 stage 2：先退出挂坠，保证这条恢复路径一定能走完
        if (挂坠模式) 退出挂坠();
        // 任务栏恢复前必须清掉窗口裁剪区域：区域为空/越界时窗口看起来“什么都不显示”
        还原挂坠点击穿透();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

        bool iconic = IsIconic(hwnd);
        if (iconic)
        {
            minimizeWasIconic = true;
            return;
        }
        if (!minimizeWasIconic) return;
        minimizeWasIconic = false;

        // 统一放大到最大档（0.9），不再还原缩小前的档位
        ApplyWindowScale(EffectiveMaxWindowScale);
        // 回到正常界面，「缩小窗」隐藏
        SetShrinkWindowVisible(false);
        // 明确复位到第一段
        minimizeStage = 0;
        lastRepairTime = 0f; // 让下一次 Update 立刻跑一次窗口样式自愈
        Debug.Log($"[桌面窗口] 从任务栏恢复：放大到最大档 {EffectiveMaxWindowScale:F2}，状态复位为正常（下次点击先缩小）");
#endif
    }

    // ==================== 挂坠模式（路线 B） ====================
    /// <summary>当前是否处于挂坠形态（供外部查询）。</summary>
    public bool 挂坠激活中 => 挂坠模式;

    /// <summary>设置开关变化时由 挂坠交互 调用：开=正在最小档则切到挂坠；关=退出挂坠。</summary>
    public void 挂坠开关变化(bool 开)
    {
        if (开)
        {
#if UNITY_EDITOR
            // 编辑器不支持挂坠（无 ULW）：开关只持久化状态，不改变缩小行为
            Debug.Log("[挂坠] 编辑器不支持挂坠（需要 ULW 分层窗口），开关只保存状态，仍使用普通缩小窗");
#else
            if (!挂坠模式 && minimizeStage == 1) 进入挂坠();
#endif
        }
        else if (挂坠模式)
        {
            退出挂坠();
        }
    }

    /// <summary>
    /// 进入挂坠形态。任何一步异常都必须回到“正常 0.9 档”，所以这里统一 try/catch，
    /// 失败时调用方会继续走普通缩小窗路径（至少窗口一定可见）。
    /// </summary>
    bool 进入挂坠()
    {
        if (挂坠模式) return true;
        挂坠本轮已记失败 = false;
        bool ok;
        try
        {
            ok = 进入挂坠内部();
        }
        catch (Exception e)
        {
            Debug.LogError("[挂坠] 进入挂坠异常：" + e);
            if (挂坠模式) 退出挂坠();
            ok = false;
        }
        if (!ok)
        {
            if (!挂坠本轮已记失败) 记录挂坠失败("进入挂坠未成功");
            // 降级链第一级：回到原来的最小档缩小窗（内部失败时可能已经降级过，避免重复）
            if (!挂坠模式 && minimizeStage != 1) 回退到缩小窗("进入挂坠失败");
        }
        return ok;
    }

    bool 进入挂坠内部()
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null)
        {
            Debug.LogWarning("[挂坠] 场景节点不完整（挂坠/框/鱼1/鱼2），回退普通缩小窗");
            return false;
        }
        交互.确保装配();   // 先装配再判断可用，避免 Start 晚一帧导致这里误判“节点不完整”
        if (!交互.可用)

#if !UNITY_EDITOR
        if (!enableTransparent)
        {
            Debug.LogWarning("[挂坠] 透明窗口未启用，回退普通缩小窗");
            return false;
        }
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            Debug.LogWarning("[挂坠] 拿不到窗口句柄，回退普通缩小窗");
            return false;
        }
        if (!有缩小前窗口位置) 记录缩小前窗口位置();
#endif

        // 进入前先快照「缩小窗/挂坠」显隐，任何一步失败都能原样回滚
        保存挂坠显隐快照();

        挂坠模式 = true;
        minimizeStage = 1;
        挂坠确认可见 = false;
        挂坠退出中 = false;
        挂坠采样有效 = false;
        挂坠采样命中帧数 = 挂坠采样透明帧数 = 0;
        挂坠最后采样Alpha = -1;
        挂坠上次SetWindowPos成功 = true;

#if !UNITY_EDITOR
        // 连续缩小到最小档（与滚轮共用同一条插值通道），不再瞬时跳档。
        // 缩小期间 windowScale 会短暂 > 最小档，UpdateAutoShrinkWindow 的挂坠分支已专门挡住，
        // 不会被误判成「用户上滚离开最小档」。
        平滑到档位(EffectiveMinWindowScale);
#endif

        // 先把挂坠挂到“已在渲染”的画布并显示出来，再收起正常内容：
        // 顺序反了的话，一旦挂载失败就会留下一帧全透明的窗口（之前窗口消失的根因之一）。
        计算挂坠窗口内布局();
        交互.强制复位到原始态();   // 保证挂坠从确定原始状态开始，不受上一次残留影响
        交互.确保装配();   // 必须在 设置显示(true) 之前完成装配，不能让 Start 晚一帧把节点关掉
        if (!Ensure挂坠画布())
        {
            挂坠模式 = false;
            回退到缩小窗("挂坠画布挂载失败");
            return false;
        }

        交互.设置显示(true);
        交互.刷新鱼();
        交互.应用摆角(0f);
        交互.重置链条姿态();

        // reparent 必须真的生效：挂坠还在「缩小窗」容器下的话，后面对容器的 SetActive(false) 会把它一起关掉
        if (交互.挂坠Rect == null || 挂坠宿主画布 == null || 交互.挂坠Rect.parent != 挂坠宿主画布.transform)
        {
            挂坠模式 = false;
            回退到缩小窗("挂坠未挂到宿主画布（reparent 失败）");
            return false;
        }

        if (!取光标屏幕坐标(out Vector2 光标))
            光标 = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);

        挂坠挂点 = 夹取挂坠目标(光标 + 挂坠挂点偏移);
        挂坠上次光标 = 光标;
        挂坠光标速度 = Vector2.zero;
        挂坠上次窗口X = int.MinValue;
        挂坠上次窗口Y = int.MinValue;
        挂坠物理日志截止 = Time.unscaledTime + 3f;   // 前 3 秒逐帧打点：证明物理积分与 Transform 写入
        挂坠物理日志下次 = 0f;
        挂坠采样已告警 = false;
        挂坠渲染已打点 = false;
        Debug.Log($"[挂坠][层级] 组件检查 挂坠=[{组件清单(交互.挂坠Rect)}] 框=[{组件清单(交互.框Rect)}] 首节=[{组件清单(交互.调试首节)}]");
        if (!应用挂坠位置(true))
        {
            挂坠失败("首次 SetWindowPos 失败");
            return false;
        }
        更新挂坠命中矩形();

        // 挂坠已经在目标位置显示后，再收起正常场景/缩小窗
        记录面板状态("进入挂坠前");
        SetNormalSceneVisible(false);
        设置一键缩放可见(false);
        if (!收起缩小窗容器())
        {
            挂坠失败("挂坠仍挂在缩小窗容器下，拒绝停用容器");
            return false;
        }
        // 收起正常内容时可能连带把同级节点关掉（取决于面板根层级），这里再兜一次
        交互.设置显示(true);

        挂坠进入时刻 = Time.unscaledTime;
        挂坠可点击 = false;
        挂坠上次左键 = 挂坠上次右键 = false;

        if (!安装挂坠点击穿透())
        {
            挂坠失败("点击穿透安装失败");
            return false;
        }

        // 转场特效：进入成功后标记待播，等 Update 里确认 windowScale 真正到最小档再爆
        挂坠转场已就绪 = true;
        挂坠转场已爆发 = false;
        待进入转场爆发 = true;
        Debug.Log($"[挂坠转场] 进入挂坠就绪：待播={待进入转场爆发} windowScale={windowScale:F2} " +
                  $"min={EffectiveMinWindowScale:F2} 画布={(转场特效画布 != null ? 转场特效画布.name : "未创建")}");
#if UNITY_EDITOR
        // 编辑器没有缩放插值推进段（平滑到档位在构建分支里），进入成功就直接播，便于 Game 视图验证
        待进入转场爆发 = false;
        挂坠转场已爆发 = true;
        播放挂坠转场特效(true, 当前挂坠徽章中心屏幕());
#endif
        Debug.Log($"[挂坠] 进入挂坠：挂点=({挂坠挂点.x:F0},{挂坠挂点.y:F0})，屏幕宽={挂坠屏幕宽度:F0}px，" +
                  $"链节={交互.链节数量}，徽章屏幕矩形={挂坠徽章屏幕}，宿主画布={挂坠宿主画布?.gameObject.name}，" +
                  $"采样点=({挂坠采样X},{挂坠采样Y})（600ms 内忽略点击，2.5s 看门狗）");
        Debug.Log($"[挂坠][状态] 进入后 {交互.状态摘要()}");
        return true;
    }

    /// <summary>退出挂坠：还原点击区域/节点父级/显隐，按现有恢复路径回最大档（0.9）并还原窗口位置。</summary>
    public void 退出挂坠()
    {
        if (!挂坠模式 || 挂坠退出中) return;
        if (挂坠确认可见) 清零挂坠失败计数();
        // 退出反向特效用最后一帧的徽章屏幕位置（挂坠节点马上会被藏起来）
        Vector2 转场中心 = 当前挂坠徽章中心屏幕();
        bool 播转场 = 挂坠转场已就绪 && 挂坠转场已爆发;
        Debug.Log($"[挂坠转场] 退出挂坠：就绪={挂坠转场已就绪} 已爆发={挂坠转场已爆发} 播反向={播转场} 中心屏幕={转场中心}");
        挂坠转场已就绪 = false;
        挂坠转场已爆发 = false;
        待进入转场爆发 = false;
        挂坠退出中 = true;
        try
        {
            挂坠模式 = false;
            挂坠确认可见 = false;
            挂坠快照有效 = false;

            还原挂坠点击穿透();

            var 交互 = 挂坠交互.实例;
            if (交互 != null)
            {
                交互.应用摆角(0f);
                交互.挂回原处();
                Debug.Log($"[挂坠][状态] 退出后 {交互.状态摘要()}");
            }
            // 只关我们自己建的兜底画布；游戏根画布绝不能关
            if (挂坠画布 != null && 挂坠画布 != 挂坠宿主画布)
                挂坠画布.gameObject.SetActive(false);
            挂坠宿主画布 = null;

            minimizeStage = 0;
            // 顺序（用户口径）：先把窗口可交互形态 / 正常界面恢复出来，再让档位连续升回去。
            // 以前是「先一次跳到 0.9、再恢复界面」，所以放大是瞬时的。
            SetShrinkWindowVisible(false);
            // 双保险：缩小窗组缺失时 SetShrinkWindowVisible 会直接 return，这里保证正常界面一定回来
            SetNormalSceneVisible(true);
            设置一键缩放可见(true);
            if (交互 != null) 交互.设置显示(false);   // 正常界面恢复后最后再藏一次，避免被“恢复显隐”带出来
            还原缩小前窗口位置();
            // 最后接管档位：共用滚轮那条插值通道，会把滚轮上滚留下的目标改写成最大档，
            // 全程只有一套写入 → 从最小档连续放大，不会跳变、也不会和滚轮抢。
            平滑到档位(EffectiveMaxWindowScale);
            lastRepairTime = 0f;
            if (播转场) 播放挂坠转场特效(false, 转场中心);
            记录面板状态("退出挂坠后");
            Debug.Log("[挂坠] 已退出挂坠：界面已恢复，档位连续放大回最大档");
        }
        finally
        {
            挂坠退出中 = false;
        }
    }

    /// <summary>挂坠每帧：跟随、摆动、命中矩形，并处理窗口过程排队的点击结果。</summary>
    void 挂坠Update()
    {
        if (!挂坠模式) return;
        try
        {
            挂坠Update内部();
        }
        catch (Exception e)
        {
            Debug.LogError("[挂坠] 每帧逻辑异常：" + e);
            挂坠失败("挂坠每帧逻辑异常");
        }
        finally
        {
            // 放 finally：内部任何 return 都不能绕过看门狗
            挂坠看门狗();
        }
    }

    void 挂坠Update内部()
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null || !交互.可用)
        {
            挂坠失败("运行中节点丢失");
            return;
        }

        // 画布 scaleFactor 可能在挂载后变化（窗口缩放/CanvasScaler 延迟一帧），每帧校准，防止挂坠被缩小/移出采样区
        交互.每帧校准画布缩放();

#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            挂坠失败("窗口句柄失效");
            return;
        }
        if (IsIconic(hwnd))
        {
            // 挂坠期间被最小化：退出挂坠并把状态交给任务栏恢复路径，保证任务栏点回来一定能恢复 0.9
            Debug.LogWarning("[挂坠] 挂坠中窗口被最小化：退出挂坠并转入任务栏恢复路径");
            退出挂坠();
            minimizeStage = 2;
            minimizeWasIconic = true;
            return;
        }
        if (!IsWindowVisible(hwnd))
        {
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            if (!IsWindowVisible(hwnd))
            {
                挂坠失败("窗口不可见（IsWindowVisible=false）");
                return;
            }
        }
#endif
        if (挂坠ULW连续失败 >= 3)
        {
            挂坠失败("UpdateLayeredWindow 连续失败");
            return;
        }

        if (!挂坠可点击 && Time.unscaledTime - 挂坠进入时刻 >= 0.6f) 挂坠可点击 = true;

        if (!取光标屏幕坐标(out Vector2 光标)) return;

        // 点击判定：不再子类化窗口过程，改用全局按键轮询（编辑期用 Input），只认徽章矩形内的按下沿
        bool 左按下, 右按下;
#if UNITY_EDITOR
        左按下 = Input.GetMouseButtonDown(0);
        右按下 = Input.GetMouseButtonDown(1);
#else
        左按下 = (GetAsyncKeyState(0x01) & 0x8000) != 0;
        右按下 = (GetAsyncKeyState(0x02) & 0x8000) != 0;
#endif
        bool 在徽章 = 挂坠徽章屏幕.Contains(光标);
        if (挂坠可点击 && 在徽章 && 左按下 && !挂坠上次左键)
        {
            Debug.Log("[挂坠] 左键：恢复最大档");
            退出挂坠();
            return;
        }
        if (挂坠可点击 && 在徽章 && 右按下 && !挂坠上次右键)
        {
            退出挂坠();
            进任务栏();
            return;
        }
        挂坠上次左键 = 左按下;
        挂坠上次右键 = 右按下;

        // 兜底：玩家任何时候（窗口获得焦点后）都能用 Esc 退出挂坠，再点任务栏图标即可找回窗口
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            Debug.Log("[挂坠] Esc：退出挂坠");
            退出挂坠();
            return;
        }

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        if (dt <= 0.0001f) dt = 1f / 60f;

        // 光标速度只用于驱动摆动，不再参与位置计算（位置一旦掺入速度就会滞后）
        Vector2 即时速度向量 = (光标 - 挂坠上次光标) / dt;
        挂坠上次光标 = 光标;
        挂坠光标速度 = Vector2.Lerp(挂坠光标速度, 即时速度向量, 1f - Mathf.Exp(-16f * dt));

        // 刚性跟手：当帧直接贴住「光标 + 挂点偏移」。
        // 这里刻意不再做「速度拖尾 / 指数平滑 / 最大跟随速度」三层滞后——
        // 它们会让挂坠落后光标半拍以上（场景里 挂坠跟随平滑=12、拖尾系数=0.015、最大跟随速度=1600 就是滞后来源）。
        // 只保留屏幕工作区夹取（不贴边），夹取不参与速度计算。
        Vector2 目标挂点 = 夹取挂坠目标(光标 + 挂坠挂点偏移);
        挂坠挂点 = 目标挂点;

        // 摆动：始终用「光标真实速度」驱动角加速度，和夹取/窗口位置完全无关
        交互.更新链条(即时速度向量.x, dt);

        // 逐帧打点（前 3 秒，每 0.1s 一条）：区分「没积分 / 没写 Transform / 被覆盖」三种情况
        if (Time.unscaledTime < 挂坠物理日志截止 && Time.unscaledTime - 挂坠进入时刻 >= 0.5f && !挂坠渲染已打点)
        {
            挂坠渲染已打点 = true;
            var 框RT = 交互.框Rect;
            var cr = 框RT != null ? 框RT.GetComponent<CanvasRenderer>() : null;
            var img = 框RT != null ? 框RT.GetComponent<UnityEngine.UI.Image>() : null;
            string 链 = "";
            Transform p = 框RT;
            while (p != null) { 链 = p.name + (p.gameObject.activeSelf ? "" : "(off)") + " < " + 链; p = p.parent; }
            Debug.Log($"[挂坠][渲染] 框activeInHierarchy={(框RT != null && 框RT.gameObject.activeInHierarchy)} " +
                      $"img={(img != null && img.enabled)} colorA={(img != null ? img.color.a : -1f):F2} " +
                      $"cull={(cr != null && cr.cull)} crAlpha={(cr != null ? cr.GetAlpha() : -1f):F2} " +
                      $"canvas={交互.画布缩放系数:F3} 路径={链}");

            // 几何测量：首节顶端的世界角点换算到屏幕（左上原点），用来核对“链节顶端是否落在挂点”
            var 首节 = 交互.调试首节 as RectTransform;
            string 角点 = "null";
            if (首节 != null)
            {
                var ws = new Vector3[4];
                首节.GetWorldCorners(ws);
                Canvas 画布 = 交互.挂坠画布Canvas;
                Camera cam = 画布 != null ? 画布.worldCamera : null;
                Vector2[] 屏幕角 = new Vector2[4];
                for (int i = 0; i < 4; i++)
                {
                    Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, ws[i]);
                    屏幕角[i] = new Vector2(sp.x, Screen.height - sp.y);   // 转成左上原点，方便和挂点比较
                }
                角点 = $"左上({屏幕角[0].x:F0},{屏幕角[0].y:F0}) 右上({屏幕角[1].x:F0},{屏幕角[1].y:F0}) " +
                       $"右下({屏幕角[2].x:F0},{屏幕角[2].y:F0}) 左下({屏幕角[3].x:F0},{屏幕角[3].y:F0})";
            }
            Debug.Log($"[挂坠][几何] 光标=({光标.x:F0},{光标.y:F0}) 挂点=({挂坠挂点.x:F0},{挂坠挂点.y:F0}) " +
                      $"首节角(左上原点)={角点} " +
                      $"首节pivot={(首节 != null ? 首节.pivot.ToString() : "null")} " +
                      $"首节rotZ={(首节 != null ? 首节.localRotation.eulerAngles.z : 0f):F1}° " +
                      $"挂坠pivot={(交互.挂坠Rect != null ? 交互.挂坠Rect.pivot.ToString() : "null")} " +
                      $"挂坠rect={(交互.挂坠Rect != null ? 交互.挂坠Rect.rect.ToString() : "null")} " +
                      $"挂坠anchored={(交互.挂坠Rect != null ? 交互.挂坠Rect.anchoredPosition.ToString() : "null")} " +
                      $"挂坠scale={(交互.挂坠Rect != null ? 交互.挂坠Rect.localScale.ToString() : "null")} " +
                      $"内偏移=({挂坠实际内偏移.x:F1},{挂坠实际内偏移.y:F1})");
        }
        if (Time.unscaledTime < 挂坠物理日志截止 && Time.unscaledTime >= 挂坠物理日志下次)
        {
            挂坠物理日志下次 = Time.unscaledTime + 0.1f;
            Debug.Log($"[挂坠][物理] t={Time.unscaledTime - 挂坠进入时刻:F2}s 光标=({光标.x:F0},{光标.y:F0}) " +
                      $"速度X={即时速度向量.x:F0}px/s 角0={交互.调试首节角:F3}rad ω0={交互.调试首节角速度:F2}rad/s " +
                      $"节0.rotZ={交互.调试首节旋转Z:F1}° 框.rotZ={交互.调试框旋转Z:F1}° 节数={交互.调试链节数} " +
                      $"节L={交互.调试局部角列表()} 节W={交互.调试绝对角列表()} " +
                      $"挂点=({挂坠挂点.x:F0},{挂坠挂点.y:F0}) sf={交互.画布缩放系数:F3} 挂坠scale={交互.挂坠Rect.localScale.x:F3} " +
                      $"锚点像素=({挂坠实际内偏移.x:F1},{挂坠实际内偏移.y:F1}) 徽章矩形={挂坠徽章屏幕} " +
                      $"命中/透明={挂坠采样命中帧数}/{挂坠采样透明帧数} alpha={挂坠最后采样Alpha}");
        }

        if (!应用挂坠位置(false)) return;
        if (挂坠跟随调试)
            Debug.Log($"[挂坠][跟随] 光标=({光标.x:F0},{光标.y:F0}) 挂点=({挂坠挂点.x:F0},{挂坠挂点.y:F0}) " +
                      $"窗口=({挂坠上次窗口X},{挂坠上次窗口Y}) 帧号={Time.frameCount}");
        更新挂坠命中矩形();
        更新挂坠点击穿透(光标);
    }

    /// <summary>
    /// 把 挂坠 挂到“已经在渲染”的 Canvas 上：优先界面ui 根画布（其余 UI 都靠它渲染进 RT），
    /// 绝不新造 ScreenSpaceOverlay；仅当找不到任何可用画布时才建 ScreenSpaceCamera 兜底画布。
    /// </summary>
    bool Ensure挂坠画布()
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null || 交互.挂坠Rect == null || 交互.框Rect == null) return false;

        Canvas 宿主 = 找已渲染画布();
        if (宿主 == null) 宿主 = 建兜底画布();
        if (宿主 == null)
        {
            Debug.LogError("[挂坠] 找不到可渲染的 Canvas，无法显示挂坠");
            return false;
        }
        if (宿主.renderMode == RenderMode.ScreenSpaceOverlay)
        {
#if UNITY_EDITOR
            // 编辑器调试入口：没有 ULW，Overlay 画布在 Game 视图里也能看到，放行以便验证 UI/物理
            Debug.LogWarning("[挂坠] 编辑器调试：宿主画布是 ScreenSpaceOverlay（构建版会拒绝），本次放行");
#else
            // Overlay 不经过相机 RT（本项目是 相机→RT→ULW），挂着等于看不见
            Debug.LogError("[挂坠] 宿主画布是 ScreenSpaceOverlay，挂坠不会出现在窗口里");
            return false;
#endif
        }
        if (!宿主.isActiveAndEnabled)
        {
            Debug.LogError("[挂坠] 宿主画布未激活：" + 宿主.gameObject.name);
            return false;
        }

        挂坠宿主画布 = 宿主;
        bool ok = 交互.挂到画布(宿主, 挂坠屏幕宽度);
        Debug.Log($"[挂坠] 挂坠挂到画布：{宿主.gameObject.name}（{宿主.renderMode}，scaleFactor={宿主.scaleFactor:F3}，" +
                  $"sortingOrder={宿主.sortingOrder}，layer={宿主.gameObject.layer}），ok={ok}");
        return ok;
    }

    Canvas 找已渲染画布()
    {
        GameObject ui = GameObject.Find("界面ui");
        if (ui != null)
        {
            Canvas c = ui.GetComponent<Canvas>();
            if (c == null) c = ui.GetComponentInChildren<Canvas>(true);
            if (c != null) return c.rootCanvas;
        }

        var 所有 = FindObjectsOfType<Canvas>();
        for (int i = 0; i < 所有.Length; i++)
        {
            Canvas c = 所有[i];
            if (c != null && c.isActiveAndEnabled && c.isRootCanvas && c.renderMode != RenderMode.ScreenSpaceOverlay)
                return c;
        }

        var 原画布 = 挂坠交互.实例 != null && 挂坠交互.实例.挂坠Rect != null
            ? 挂坠交互.实例.挂坠Rect.GetComponentInParent<Canvas>(true)
            : null;
        if (原画布 != null) return 原画布.rootCanvas;
        return null;
    }

    /// <summary>兜底画布：必须显式带 RectTransform，否则 UI 不会被布局/渲染。</summary>
    Canvas 建兜底画布()
    {
        if (挂坠画布 != null) { 挂坠画布.gameObject.SetActive(true); return 挂坠画布; }

        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        GameObject ui = GameObject.Find("界面ui");
        int layer = ui != null ? ui.layer : 5;

        GameObject go = new GameObject(挂坠画布名, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        go.layer = layer;

        挂坠画布 = go.GetComponent<Canvas>();
        挂坠画布.renderMode = RenderMode.ScreenSpaceCamera;
        挂坠画布.worldCamera = cam;
        挂坠画布.planeDistance = cam != null ? Mathf.Max(1f, cam.farClipPlane * 0.9f) : 100f;
        挂坠画布.sortingOrder = 32760;
        var layers = SortingLayer.layers;
        if (layers != null && layers.Length > 0) 挂坠画布.sortingLayerID = layers[layers.Length - 1].id;

        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;
        scaler.referencePixelsPerUnit = 100f;

        if (cam != null) cam.cullingMask |= (1 << layer);
        Debug.LogWarning("[挂坠] 没有找到现成画布，已创建 ScreenSpaceCamera 兜底画布");
        return 挂坠画布;
    }

    /// <summary>
    /// 按徽章半径、链条摆动幅度和窗口尺寸，算出链条顶端在窗口内的实际像素位置（含边距），
    /// 保证「整段链条 + 徽章」无论怎么摆都不会被窗口边缘裁掉；窗口放不下时按比例缩小挂坠。
    /// </summary>
    void 计算挂坠窗口内布局()
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null || 交互.挂坠Rect == null) return;

        float 设计宽 = Mathf.Max(1f, 交互.挂坠Rect.rect.width);
        float 屏缩 = 挂坠屏幕宽度 / 设计宽;

        // 现在链条可以整圈旋转：徽章圆心离挂点的最远距离 = 链节总长 + 徽章半径，
        // 窗口内必须四个方向都留出这个半径，否则转到上方/左右会被窗口裁掉。
        float 摆动半径 = (交互.链节间距 * Mathf.Max(0, 交互.链节数量) + 交互.徽章半径设计) * 屏缩;

        if (fitW > 0 && fitH > 0)
        {
            float 允许半宽 = Mathf.Max(1f, fitW * 0.5f - 挂坠窗口内偏移.x);
            float 允许半高 = Mathf.Max(1f, fitH * 0.5f - 挂坠窗口内偏移.y);
            float 需要半径 = Mathf.Max(1f, 摆动半径);
            float 缩比 = Mathf.Min(1f, Mathf.Min(允许半宽 / 需要半径, 允许半高 / 需要半径));
            if (缩比 < 0.999f)
            {
                挂坠屏幕宽度 = Mathf.Max(50f, 挂坠屏幕宽度 * 缩比);
                屏缩 = 挂坠屏幕宽度 / 设计宽;
                摆动半径 = (交互.链节间距 * Mathf.Max(0, 交互.链节数量) + 交互.徽章半径设计) * 屏缩;
            }
        }

        挂坠实际内偏移 = new Vector2(挂坠窗口内偏移.x + 摆动半径, 挂坠窗口内偏移.y + 摆动半径);
        Debug.Log($"[挂坠] 窗口内布局：屏宽={挂坠屏幕宽度:F0}px 屏缩={屏缩:F3} 摆动半径={摆动半径:F1} " +
                  $"锚点像素=({挂坠实际内偏移.x:F1},{挂坠实际内偏移.y:F1}) 窗口={fitW}x{fitH}（支持整圈旋转）");
    }

    /// <summary>把平滑后的挂点应用到真实窗口（尺寸不变，只改位置），并同步画布里的锚点像素。</summary>
    bool 应用挂坠位置(bool 立即)
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null) return false;

        Vector2 窗口目标 = 挂坠挂点 - 挂坠实际内偏移;
        int wx = Mathf.RoundToInt(窗口目标.x);
        int wy = Mathf.RoundToInt(窗口目标.y);

#if !UNITY_EDITOR
        bool 被工作区夹取 = false;
        RECT 工作区 = default(RECT);
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;

        // 窗口放得下时，把整个窗口夹进当前显示器的工作区（任务栏也排除），
        // 贴边时窗口随之上移/左移而不是被钉死；挂坠内容仍在窗口内，不会裁切。
        // 显示器按「挂点」取（和 夹取挂坠目标 同一套判定）：多显示器时窗口中心可能已经落到隔壁屏，
        // 按窗口中心取会把窗口夹到隔壁屏，反而让徽章被窗口边缘裁掉。
        if (fitW > 0 && fitH > 0)
        {
            POINT wp = new POINT { X = Mathf.RoundToInt(挂坠挂点.x), Y = Mathf.RoundToInt(挂坠挂点.y) };
            RECT wa;
            if (取工作区(wp, out wa) && wa.Right - wa.Left >= fitW && wa.Bottom - wa.Top >= fitH)
            {
                工作区 = wa;
                int 夹后X = Mathf.Clamp(wx, wa.Left, wa.Right - fitW);
                int 夹后Y = Mathf.Clamp(wy, wa.Top, wa.Bottom - fitH);
                被工作区夹取 = 夹后X != wx || 夹后Y != wy;
                wx = 夹后X;
                wy = 夹后Y;
            }
        }

        // 刚性跟手：每帧都调用 SetWindowPos（不再用“位置变化才调用”的节流），
        // 保证窗口位置和挂点同一帧更新；坐标未变时系统调用本身很便宜。
        {
            bool ok = SetWindowPos(hwnd, IntPtr.Zero, wx, wy, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            挂坠上次SetWindowPos成功 = ok;
            if (!ok)
            {
                Debug.LogError($"[挂坠] SetWindowPos({wx},{wy}) 失败，GetLastError={Marshal.GetLastWin32Error()}");
                return false;
            }
            bool 位置变了 = wx != 挂坠上次窗口X || wy != 挂坠上次窗口Y;
            挂坠上次窗口X = wx;
            挂坠上次窗口Y = wy;
            if (位置变了 && 挂坠跟随调试)
                Debug.Log($"[挂坠][位置] 窗口目标=({wx},{wy}) 帧号={Time.frameCount}");
        }
        // 锚点像素以「本帧刚下发的 wx/wy」为准，不再依赖 SetWindowPos 之后立刻 GetWindowRect：
        // 分层窗口（UpdateLayeredWindow）下这一步偶尔会读回上一帧的矩形，用旧值算锚点会让挂坠
        // 在窗口内多偏一次，表现为“内容比窗口慢半拍”。只有命令失败时才退回实测值。
        RECT r;
        bool 读到实测 = GetWindowRect(hwnd, out r);
        int 窗口左 = wx, 窗口上 = wy;
        if (读到实测 && (Mathf.Abs(r.Left - wx) > 1 || Mathf.Abs(r.Top - wy) > 1))
        {
            // 与命令值偏差超过 1px：说明窗口被系统挪动了（DPI/工作区等），此时以实测为准更准
            窗口左 = r.Left;
            窗口上 = r.Top;
        }
        交互.设置锚点像素(new Vector2(挂坠挂点.x - 窗口左, 挂坠挂点.y - 窗口上));
        if (立即 || (读到实测 && (Mathf.Abs(r.Left - wx) > 1 || Mathf.Abs(r.Top - wy) > 1)))
            Debug.Log($"[挂坠][位置] 挂点=({挂坠挂点.x:F0},{挂坠挂点.y:F0}) 内偏移=({挂坠实际内偏移.x:F1},{挂坠实际内偏移.y:F1}) " +
                      $"期望窗口=({wx},{wy}) 实测窗口={(读到实测 ? $"({r.Left},{r.Top})" : "读取失败")} 工作区夹取={被工作区夹取} " +
                      $"工作区=({工作区.Left},{工作区.Top},{工作区.Right},{工作区.Bottom})");
        return true;
#else
        交互.设置锚点像素(挂坠实际内偏移);
        return true;
#endif
    }

    /// <summary>每帧重算徽章（屏幕矩形）与整个挂坠的范围，供点击判定与“抓取冻结”使用。</summary>
    void 更新挂坠命中矩形()
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null || 交互.挂坠Rect == null || 交互.框Rect == null) return;

        float 缩放 = 挂坠屏幕宽度 / Mathf.Max(1f, 交互.挂坠Rect.rect.width);
        float 半径 = 交互.徽章半径设计 * 缩放;
        Vector2 钩点 = 实际挂点();

        // 徽章中心用「挂坠交互」按逐节摆动算出的本地坐标换算：
        // 本地以矩形中心为原点、y 向上；链条顶端在中心上方「链节顶部Y」，换算到屏幕时 y 取反。
        Vector2 本地 = 交互.徽章中心本地;
        Vector2 中心 = 钩点 + new Vector2(本地.x, 交互.链节顶部Y - 本地.y) * 缩放;
        挂坠徽章屏幕 = new Rect(中心.x - 半径, 中心.y - 半径, 半径 * 2f, 半径 * 2f);
        挂坠范围屏幕 = Rect.MinMaxRect(
            Mathf.Min(钩点.x, 中心.x - 半径), 钩点.y,
            Mathf.Max(钩点.x, 中心.x + 半径), 中心.y + 半径);

        // 回读采样点：徽章中心 + 半径 0/0.85 的 8 个方向（RT 原点左下）；看门狗用它确认“真的画出来了”
#if !UNITY_EDITOR
        挂坠采样有效 = false;
        挂坠采样点数 = 0;
        if (hwnd != IntPtr.Zero && IsWindow(hwnd) && texW > 0 && texH > 0)
        {
            // 采样坐标也用绘制基准（挂点 − 内偏移），不再用 GetWindowRect；
            // 之前两者不一致会把采样点算到徽章外，导致 alpha 永远 0。
            Vector2 窗口左上 = 挂坠挂点 - 挂坠实际内偏移;
            float 采样半径 = Mathf.Max(4f, 半径 * 0.85f);
            for (int i = 0; i < 9; i++)
            {
                float ang = i == 0 ? 0f : (i - 1) * 45f * Mathf.Deg2Rad;
                float rr = i == 0 ? 0f : 采样半径;
                Vector2 p = 中心 + new Vector2(Mathf.Cos(ang) * rr, Mathf.Sin(ang) * rr);
                int sx = Mathf.RoundToInt(p.x - 窗口左上.x);
                int sy = texH - 1 - Mathf.RoundToInt(p.y - 窗口左上.y);
                if (sx < 0 || sx >= texW || sy < 0 || sy >= texH) continue;
                挂坠采样点X[挂坠采样点数] = sx;
                挂坠采样点Y[挂坠采样点数] = sy;
                挂坠采样点数++;
            }
            if (挂坠采样点数 > 0)
            {
                挂坠采样X = 挂坠采样点X[0];
                挂坠采样Y = 挂坠采样点Y[0];
                挂坠采样有效 = true;
            }
        }
#endif
    }

    /// <summary>把上一次 ULW 帧的 alpha 采样结果接入看门狗（PresentFrame 每帧调用）。</summary>
    void 挂坠采样一帧()
    {
        if (!挂坠模式 || !挂坠采样有效 || 挂坠采样点数 <= 0) return;
        int 最大 = 0;
        for (int i = 0; i < 挂坠采样点数; i++)
        {
            int x = 挂坠采样点X[i], y = 挂坠采样点Y[i];
            if (x < 0 || y < 0 || x >= texW || y >= texH) continue;
            int o = (y * texW + x) * 4;
            if (o + 3 >= bgra.Length) continue;
            int a = bgra[o + 3];
            if (a > 最大) 最大 = a;
        }
        挂坠最后采样Alpha = 最大;
        if (最大 > 8) 挂坠采样命中帧数++;
        else 挂坠采样透明帧数++;
    }

    void 挂坠看门狗()
    {
        if (!挂坠模式 || 挂坠确认可见) return;
        float 存活 = Time.unscaledTime - 挂坠进入时刻;
        if (存活 < 挂坠看门狗秒) return;

        bool 可见;
#if UNITY_EDITOR
        可见 = 挂坠层级自检();
#else
        // 判据：挂坠区域（多点采样）任意点不透明 + 徽章屏幕矩形与窗口有交集 + 窗口本身可见
        bool 已画 = 挂坠采样命中帧数 >= 2;
        bool 相交 = 徽章与窗口相交();
        可见 = 已画 && 相交 && 窗口可见();
#endif
        if (可见)
        {
            挂坠确认可见 = true;
            清零挂坠失败计数();
            Debug.Log($"[挂坠][看门狗] {存活:F1}s 已确认挂坠可见：命中帧={挂坠采样命中帧数} 透明帧={挂坠采样透明帧数} 最后alpha={挂坠最后采样Alpha}");
            return;
        }

        // 只是“采样没看到”不再整体回退：真正不可恢复的情况（句柄失效/窗口不可见/ULW 连续失败/节点丢失）
        // 已在每帧逻辑里单独回退。这里只把诊断打清楚，并继续保留挂坠模式。
        if (!挂坠采样已告警)
        {
            挂坠采样已告警 = true;
            Debug.LogWarning($"[挂坠][看门狗] {存活:F1}s 还没采到不透明像素，保持挂坠模式继续采样（不回退）。" +
                             $"诊断：命中={挂坠采样命中帧数} 透明={挂坠采样透明帧数} alpha={挂坠最后采样Alpha} " +
                             $"相交={徽章与窗口相交()} 徽章矩形={挂坠徽章屏幕} 画布sf={挂坠交互.实例?.画布缩放系数:F3} " +
                             $"挂坠scale={挂坠交互.实例?.挂坠Rect.localScale.x:F3} 锚点像素={挂坠实际内偏移}");
        }
    }

    string 组件清单(Transform t)
    {
        if (t == null) return "null";
        var cs = t.GetComponents<Component>();
        var sb = new System.Text.StringBuilder();
        foreach (var c in cs)
        {
            if (c == null) continue;
            if (sb.Length > 0) sb.Append(',');
            sb.Append(c.GetType().Name);
        }
        return sb.ToString();
    }

    bool 挂坠层级自检()
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null || 交互.挂坠Rect == null) return false;
        Canvas c = 交互.挂坠Rect.GetComponentInParent<Canvas>();
        return 交互.挂坠Rect.gameObject.activeInHierarchy
               && 交互.挂坠Rect.parent is RectTransform
               && c != null && c.isActiveAndEnabled && c.renderMode != RenderMode.ScreenSpaceOverlay;
    }

    /// <summary>徽章屏幕矩形是否与窗口屏幕矩形有交集（用于看门狗与诊断）。</summary>
    bool 徽章与窗口相交()
    {
#if UNITY_EDITOR
        return true;
#else
        if (挂坠徽章屏幕.width <= 0f || 挂坠徽章屏幕.height <= 0f) return false;
        if (hwnd == IntPtr.Zero && (hwnd = GetActiveWindow()) == IntPtr.Zero) return false;
        RECT wr;
        if (!GetWindowRect(hwnd, out wr)) return false;
        return new Rect(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top).Overlaps(挂坠徽章屏幕);
#endif
    }

    bool 窗口可见()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        return hwnd != IntPtr.Zero && IsWindow(hwnd) && IsWindowVisible(hwnd) && !IsIconic(hwnd);
#else
        return true;
#endif
    }

    /// <summary>看门狗失败时输出的一行 Win32 + UI 状态，方便实机定位。</summary>
    string 挂坠诊断()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("挂坠模式=").Append(挂坠模式);
        sb.Append(" 挂坠=").Append(挂坠交互.实例 != null && 挂坠交互.实例.挂坠Rect != null);
        sb.Append(" 宿主画布=").Append(挂坠宿主画布 != null ? 挂坠宿主画布.gameObject.name : "null");
        if (挂坠宿主画布 != null)
            sb.Append("（").Append(挂坠宿主画布.renderMode).Append("，sf=").Append(挂坠宿主画布.scaleFactor.ToString("F3"))
              .Append("，active=").Append(挂坠宿主画布.isActiveAndEnabled).Append("）");
        sb.Append(" 采样有效=").Append(挂坠采样有效).Append($"({挂坠采样X},{挂坠采样Y})");
        sb.Append(" 命中/透明=").Append(挂坠采样命中帧数).Append("/").Append(挂坠采样透明帧数);
        sb.Append(" alpha=").Append(挂坠最后采样Alpha);
        sb.Append(" 穿透=").Append(挂坠穿透样式 == 1 ? "整窗穿透" : (挂坠穿透样式 == 0 ? "徽章可点" : "未知"));
        sb.Append(" 徽章与窗口相交=").Append(徽章与窗口相交());
        sb.Append(" windowScale=").Append(windowScale.ToString("F2"));
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        sb.Append(" hwnd=0x").Append(hwnd.ToInt64().ToString("X"));
        sb.Append(" IsWindow=").Append(IsWindow(hwnd));
        sb.Append(" Visible=").Append(IsWindowVisible(hwnd));
        sb.Append(" Iconic=").Append(IsIconic(hwnd));
        RECT r;
        if (GetWindowRect(hwnd, out r))
            sb.Append(" Rect=").Append(r.Left).Append(",").Append(r.Top).Append(",").Append(r.Right).Append(",").Append(r.Bottom);
        sb.Append(" style=0x").Append(((long)GetWindowLong(hwnd, GWL_STYLE)).ToString("X"));
        sb.Append(" exstyle=0x").Append(((long)GetWindowLong(hwnd, GWL_EXSTYLE)).ToString("X"));
        sb.Append(" 最后SetWindowPos=").Append(挂坠上次SetWindowPos成功);
#endif
        return sb.ToString();
    }

    void 挂坠失败(string 原因)
    {
        if (!挂坠模式 || 挂坠退出中) return;
        Debug.LogError("[挂坠][看门狗] " + 原因 + "，按降级链退出挂坠。诊断：" + 挂坠诊断());
        记录挂坠失败(原因);
        回退到缩小窗("看门狗：" + 原因);
    }

    Vector2 实际挂点()
    {
        // 以 ULW 的绘制基准为准：画面位置由 pptDst（挂点 − 窗口内偏移）决定，
        // GetWindowRect 在分层窗口上可能与实际绘制位置不一致，不能再拿它反推。
        return 挂坠挂点;
    }

    /// <summary>
    /// 把徽章夹在光标所在显示器的工作区内（整块徽章完整可见）。
    /// 边距按「当前徽章相对挂点的偏移 + 徽章半径」算，而不是按整圈摆动的最大半径：
    /// 后者会让徽章正常下垂时也不管方向一律留出 177.6px，导致左右永远差 ~123px、顶部差 ~241px 贴不到边。
    /// </summary>
    Vector2 夹取挂坠目标(Vector2 链条顶端)
    {
        var 交互 = 挂坠交互.实例;
        if (交互 == null || 交互.挂坠Rect == null || 交互.框Rect == null) return 链条顶端;

        POINT pt = new POINT { X = Mathf.RoundToInt(链条顶端.x), Y = Mathf.RoundToInt(链条顶端.y) };
        RECT wa;
        if (!取工作区(pt, out wa)) return 链条顶端;

        float 缩放 = 挂坠屏幕宽度 / Mathf.Max(1f, 交互.挂坠Rect.rect.width);
        // 徽章圆心相对挂点的屏幕偏移：本地 y 向上，屏幕 y 向下，所以要取反
        Vector2 本地 = 交互.徽章中心本地;
        Vector2 徽章偏移 = new Vector2(本地.x, 交互.链节顶部Y - 本地.y) * 缩放;
        float 半径 = 交互.徽章半径设计 * 缩放;
        // 只留 2px：防像素取整和“夹取用的是上一帧摆角”把圆边裁掉 1 像素（不再留摆动余量）
        const float 边缘余量 = 2f;

        float minX = wa.Left + 半径 + 边缘余量 - 徽章偏移.x;
        float maxX = wa.Right - 半径 - 边缘余量 - 徽章偏移.x;
        if (maxX < minX) maxX = minX;
        float minY = wa.Top + 半径 + 边缘余量 - 徽章偏移.y;
        float maxY = wa.Bottom - 半径 - 边缘余量 - 徽章偏移.y;
        if (maxY < minY) maxY = minY;

        链条顶端.x = Mathf.Clamp(链条顶端.x, minX, maxX);
        链条顶端.y = Mathf.Clamp(链条顶端.y, minY, maxY);
        return 链条顶端;
    }

    /// <summary>取光标所在显示器的工作区（多显示器按光标取，不退回主屏）。</summary>
    bool 取工作区(POINT pt, out RECT wa)
    {
        wa = default;
        IntPtr mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if (mon != IntPtr.Zero)
        {
            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(mon, ref mi))
            {
                wa = mi.rcWork;
                return true;
            }
        }
        return SystemParametersInfo(SPI_GETWORKAREA, 0, ref wa, 0);
    }

    bool 取光标屏幕坐标(out Vector2 p)
    {
#if UNITY_EDITOR
        Vector3 m = Input.mousePosition;
        p = new Vector2(m.x, Screen.height - m.y);   // 编辑器：Game 视图左下 → 左上
        return true;
#else
        POINT pt;
        if (GetCursorPos(out pt))
        {
            p = new Vector2(pt.X, pt.Y);
            return true;
        }
        p = Vector2.zero;
        return false;
#endif
    }

    void 进任务栏()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        MinimizeWindow();
        minimizeWasIconic = true;
        minimizeStage = 2;
        Debug.Log("[挂坠] 右键：已缩到任务栏（BGM 暂停由任务栏状态同步）");
#endif
    }

    // ---------- 点击穿透：WS_EX_TRANSPARENT 动态切换（不裁剪窗口、不子类化窗口过程） ----------

    /// <summary>进入挂坠时先打开整窗穿透（默认不可点）；徽章内的点击由 GetAsyncKeyState 轮询处理。</summary>
    bool 安装挂坠点击穿透()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            Debug.LogError("[挂坠] 拿不到窗口句柄，穿透样式安装失败");
            return false;
        }
        挂坠穿透样式 = -1;
        穿透待定 = -1;
        设置挂坠穿透(true);
        Debug.Log("[挂坠] 默认整窗穿透已开启（光标进入徽章矩形时自动取消，离开立刻恢复）");
#endif
        return true;
    }

    /// <summary>每帧根据光标是否在徽章屏幕矩形内切换穿透；状态变化持续 80ms 才生效，避免窗口/矩形抖动时每帧翻转。</summary>
    void 更新挂坠点击穿透(Vector2 光标屏幕)
    {
#if !UNITY_EDITOR
        bool 在徽章 = 挂坠徽章屏幕.width > 0f && 挂坠徽章屏幕.height > 0f
                   && 挂坠徽章屏幕.Contains(光标屏幕);
        int 期望 = 在徽章 ? 0 : 1;
        if (挂坠穿透样式 == 期望) { 穿透待定 = -1; return; }
        if (穿透待定 != 期望)
        {
            穿透待定 = 期望;
            穿透待定起始 = Time.unscaledTime;
        }
        if (Time.unscaledTime - 穿透待定起始 >= 0.08f)
        {
            设置挂坠穿透(期望 == 1);
            穿透待定 = -1;
        }
#endif
    }

    /// <summary>
    /// 穿透状态机：1=整窗穿透（默认，鼠标落到桌面），0=可点（光标在徽章上）。
    /// 只在 0/1 变化时改 WS_EX_TRANSPARENT，避免每帧刷窗口样式。
    /// </summary>
    void 设置挂坠穿透(bool 穿透)
    {
#if !UNITY_EDITOR
        int 期望 = 穿透 ? 1 : 0;
        if (挂坠穿透样式 == 期望) return;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        int 新 = 穿透 ? (ex | (int)WS_EX_TRANSPARENT) : (ex & ~(int)WS_EX_TRANSPARENT);
        if (新 != ex) SetWindowLong(hwnd, GWL_EXSTYLE, 新);
        挂坠穿透样式 = 期望;
        Debug.Log(穿透 ? "[挂坠] 穿透：开（整窗鼠标穿透）" : "[挂坠] 穿透：关（徽章可点）");
#endif
    }

    /// <summary>退出/降级/任务栏/OnDestroy/退出程序都必须调用：清除 WS_EX_TRANSPARENT，整窗恢复可点。</summary>
    void 还原挂坠点击穿透()
    {
#if !UNITY_EDITOR
        try
        {
            if (hwnd != IntPtr.Zero && IsWindow(hwnd))
            {
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((ex & (int)WS_EX_TRANSPARENT) != 0)
                    SetWindowLong(hwnd, GWL_EXSTYLE, ex & ~(int)WS_EX_TRANSPARENT);
            }
            Debug.Log("[挂坠] 穿透样式已还原（整窗恢复可点）");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[挂坠] 还原穿透样式异常：" + e.Message);
        }
#endif
        挂坠穿透样式 = 0;   // 0 = 可点，后续非挂坠帧不会再误清样式
    }

    // ---------- 降级链 / 显隐快照 / 失败计数 ----------

    /// <summary>
    /// 进入挂坠时收起缩小窗容器。若挂坠仍在容器下（reparent 未生效）就拒绝停用：
    /// 否则「缩小窗」整体失活会带着挂坠一起消失，这正是“点缩小后什么都没有”的直接原因。
    /// </summary>
    bool 收起缩小窗容器()
    {
        if (缩小窗组 == null) return true;
        var 交互 = 挂坠交互.实例;
        if (交互 != null && 交互.挂坠Rect != null && 交互.挂坠Rect.IsChildOf(缩小窗组))
        {
            Debug.LogError("[挂坠] 挂坠仍是「缩小窗」容器的子物体（reparent 未生效），拒绝停用容器");
            return false;
        }
        缩小窗组.gameObject.SetActive(false);
        return true;
    }

    void 保存挂坠显隐快照()
    {
        var 交互 = 挂坠交互.实例;
        快照缩小窗显 = 缩小窗组 != null && 缩小窗组.gameObject.activeSelf;
        快照挂坠显 = 交互 != null && 交互.挂坠Rect != null && 交互.挂坠Rect.gameObject.activeSelf;
        挂坠快照有效 = true;
        Debug.Log($"[挂坠] 显隐快照：缩小窗={快照缩小窗显} 挂坠={快照挂坠显}");
    }

    void 还原挂坠显隐快照()
    {
        if (!挂坠快照有效) return;
        挂坠快照有效 = false;
        if (缩小窗组 != null) 缩小窗组.gameObject.SetActive(快照缩小窗显);
        var 交互 = 挂坠交互.实例;
        if (交互 != null && 交互.挂坠Rect != null) 交互.挂坠Rect.gameObject.SetActive(快照挂坠显);
        // 这条路径直接改 SetActive，不经过 SetShrinkWindowVisible：标签也按快照复位成隐藏
        if (快照缩小窗显) 复位缩小窗标签();
        Debug.Log($"[挂坠] 已按进入前快照还原显隐：缩小窗={快照缩小窗显} 挂坠={快照挂坠显}");
    }

    /// <summary>
    /// 降级链：挂坠失败 → 原来的最小档缩小窗；缩小窗组也缺失 → 回 0.9 档。
    /// 每一级都打日志，保证玩家至少还能看到一个小窗。
    /// </summary>
    void 回退到缩小窗(string 原因)
    {
        Debug.LogWarning($"[挂坠][降级] {原因}：开始完整回退（区域 → 显隐/世界根 → 最小档）");

        // ① 先还原窗口裁剪区域与穿透样式：区域还在时，后面恢复什么内容都可能被裁掉
        if (!挂坠模式) 还原挂坠点击穿透();
        if (挂坠模式) 退出挂坠();          // 退出挂坠内部第一步同样是还原区域
        else 还原挂坠显隐快照();
        Debug.Log($"[挂坠][回退] ① 穿透样式已还原={挂坠穿透样式 == 0}");

        var 交互 = 挂坠交互.实例;
        if (交互 != null)
        {
            交互.应用摆角(0f);
            交互.挂回原处();
            交互.设置显示(false);
        }

        // ② 恢复正常场景根/面板
        SetNormalSceneVisible(true);
        设置一键缩放可见(true);
        Debug.Log($"[挂坠][回退] ② 正常场景/面板已恢复={!正常内容已隐藏} 缩小窗容器={缩小窗组 != null}");

        if (缩小窗组 == null)
        {
            Debug.LogError("[挂坠][降级] 缩小窗组缺失，无法显示最小档缩小窗，回到 0.9 档");
            minimizeStage = 0;
            ApplyWindowScale(EffectiveMaxWindowScale);
            SetShrinkWindowVisible(false);
            Debug.Log($"[挂坠][回退] ③ 已回 0.9 档 windowScale={windowScale:F2} 窗口可见={窗口可见()}");
            return;
        }

        // ③ 最后应用最小档并显示缩小窗（框）
#if UNITY_EDITOR
        minimizeStage = 1;
#else
        ApplyWindowScale(EffectiveMinWindowScale);
        minimizeStage = 1;
#endif
        SetShrinkWindowVisible(true);
        if (交互 != null) 交互.设置显示(false);   // 容器恢复后把挂坠节点再藏一次
        Debug.Log($"[挂坠][回退] ③ 已应用最小档 windowScale={windowScale:F2} 缩小窗组显示={缩小窗组.gameObject.activeSelf} " +
                  $"窗口可见={窗口可见()} → 玩家至少能看到缩小窗");
    }

    /// <summary>连续失败计数：满 3 次自动把开关回填为关并同步 Toggle，避免下次一进来又失败。</summary>
    void 记录挂坠失败(string 原因)
    {
        挂坠本轮已记失败 = true;
        int n = PlayerPrefs.GetInt(挂坠失败计键, 0) + 1;
        PlayerPrefs.SetInt(挂坠失败计键, n);
        PlayerPrefs.Save();
        Debug.LogWarning($"[挂坠] 失败已记录（连续第 {n} 次）：{原因}");
        if (n < 挂坠自动关阈值) return;
        if (!挂坠交互.挂坠开启)
        {
            PlayerPrefs.SetInt(挂坠失败计键, 0);
            PlayerPrefs.Save();
            return;
        }
        var 交互 = 挂坠交互.实例;
        if (交互 != null) 交互.强制关闭开关($"连续 {n} 次失败");
        else
        {
            PlayerPrefs.SetInt(挂坠交互.开关键, 0);
            PlayerPrefs.Save();
        }
        PlayerPrefs.SetInt(挂坠失败计键, 0);
        PlayerPrefs.Save();
        Debug.LogWarning($"[挂坠] 已自动关闭「挂坠开关」（连续 {n} 次失败），下次点缩小仍是最小档缩小窗");
    }

    void 清零挂坠失败计数()
    {
        if (PlayerPrefs.GetInt(挂坠失败计键, 0) == 0) return;
        PlayerPrefs.SetInt(挂坠失败计键, 0);
        PlayerPrefs.Save();
        Debug.Log("[挂坠] 挂坠已确认可见，连续失败计数清零");
    }

    /// <summary>
    /// 按真实窗口状态（IsIconic）同步 BGM：
    /// 进任务栏 → 暂停；回到桌面 → 继续。
    /// 只认操作系统的最小化状态，0.1 最小档（窗口仍可见）不算，因此不会误停。
    /// </summary>
    /// <summary>当前是否最小化到了任务栏（供 BGM 延迟启动判断）。</summary>
    public static bool 任务栏最小化中 { get; private set; }

    void 同步任务栏音乐()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

        bool iconic = IsIconic(hwnd);
        任务栏最小化中 = iconic;
        if (iconic == 上次任务栏最小化) return;
        上次任务栏最小化 = iconic;

        AudioManager am = AudioManager.Instance;
        if (am == null) return;
        if (iconic) am.暂停BGM_任务栏();
        else am.恢复BGM_任务栏();
#endif
    }

    public void MinimizeWindow()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero) return;
        ShowWindow(hwnd, SW_MINIMIZE);
#endif
    }

    // ==================== 点击诊断 ====================
    /// <summary>
    /// 一次点击就能区分三种故障：
    ///   1) 偏了：screen 与 rt 明显不同、命中对象与鼠标位置对不上；
    ///   2) 被挡了：最上层命中的不是目标按钮（看打印的前 5 个命中）；
    ///   3) 输入没到：EventSystem 缺失/无 InputModule，或根本没有命中。
    /// </summary>
    void LogClickDiagnostics()
    {
        Vector2 screenPos = Input.mousePosition;
        Vector2 rtPos = ScreenToRenderTexturePoint(screenPos);

        string client = "?";
        if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out RECT cr))
            client = $"{cr.Right - cr.Left}x{cr.Bottom - cr.Top}";

        var es = UnityEngine.EventSystems.EventSystem.current;
        if (es == null)
        {
            Debug.LogWarning($"[点击诊断] screen={screenPos} rt={rtPos} Screen={Screen.width}x{Screen.height} " +
                             $"客户区={client} 焦点={Application.isFocused} → EventSystem 不存在，UI 没有接收者");
            return;
        }

        var results = new List<UnityEngine.EventSystems.RaycastResult>();
        var data = new UnityEngine.EventSystems.PointerEventData(es) { position = screenPos };
        es.RaycastAll(data, results);

        string top = results.Count > 0
            ? $"{results[0].gameObject.name}[{results[0].module?.GetType().Name}]"
            : "无";

        Debug.Log($"[点击诊断] screen={screenPos} rt={rtPos} Screen={Screen.width}x{Screen.height} " +
                  $"客户区={client} 命中={results.Count} 最上层={top} 焦点={Application.isFocused} " +
                  $"世界交互物={IsPointerOverWorldInteractable()}");

        for (int i = 0; i < results.Count && i < 5; i++)
        {
            var r = results[i];
            var g = r.gameObject.GetComponent<UnityEngine.UI.Graphic>();
            Debug.Log($"    命中[{i}] {r.gameObject.name} depth={r.depth} sorting={r.sortingOrder} " +
                      $"graphic={(g != null ? g.GetType().Name : "无")} " +
                      $"raycast={(g != null ? g.raycastTarget : false)} " +
                      $"alpha={(g != null ? g.color.a : 0f):F2} module={r.module?.GetType().Name}");
        }
    }

    /// <summary>启动自检：没有 EventSystem / 没有 InputModule，所有 UGUI 点击都不会响应。</summary>
    void ValidateEventSystem()
    {
        var es = UnityEngine.EventSystems.EventSystem.current;
        if (es == null)
        {
            Debug.LogError("[桌面窗口] 场景里没有启用的 EventSystem：所有 UGUI 按钮都不会响应");
            return;
        }
        var module = es.GetComponent<UnityEngine.EventSystems.BaseInputModule>();
        if (module == null || !module.isActiveAndEnabled)
        {
            Debug.LogError($"[桌面窗口] EventSystem({es.name}) 没有可用的 InputModule：" +
                           "UGUI 点击不会响应（检查 StandaloneInputModule / InputSystemUIInputModule）");
            return;
        }
        Debug.Log($"[桌面窗口] EventSystem 就绪: {es.name}, 输入模块={module.GetType().Name}");
    }

    // ==================== 拖动窗口 ====================
    void HandleWindowDrag()
    {
        if (挂坠模式) return;       // 挂坠模式的窗口位置由跟随代码驱动，且只让徽章接收点击
        if (!dragWindowAnywhere) return;
        if (Input.GetMouseButtonDown(0))
        {
            // 开场画面播放期间世界点击本来就被屏蔽（开场画面.播放中），这里也不再按鱼/珊瑚/UI 拦，
            // 整窗都能拖着走：玩家反馈"开局窗口挪不动"，就是因为遮罩层算作 UI + 底下压着珊瑚。
            if (!开场画面.播放中)
            {
                if (IsPointerOverUI()) return;
                // 点鱼/珊瑚时不能抢：进入模态拖动后 Unity 收不到这一帧的点击，
                // 鱼的 HandleClickInput 和珊瑚的放置判定都跑不到（编辑器里拖动是空操作，所以只在打包版出现）。
                if (IsPointerOverWorldInteractable()) return;
                // 神明只是画面：按在神明上不拖动窗口（否则会被误认为“神明能被拖”）
                if (IsPointerOverGod()) return;
            }
            // 只记录起点，等真正拖动超过阈值再进入 Windows 模态拖动循环：
            // 直接 SendMessage(WM_NCLBUTTONDOWN) 会在每次普通点击水区时卡顿约 50ms。
            pendingDragStart = Input.mousePosition;
            pendingDragArmed = true;
            return;
        }

        if (!pendingDragArmed) return;
        if (!Input.GetMouseButton(0)) { pendingDragArmed = false; return; }
        Vector2 delta = (Vector2)Input.mousePosition - pendingDragStart;
        if (delta.sqrMagnitude < dragStartThreshold * dragStartThreshold) return;
        pendingDragArmed = false;

#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
#endif
    }

    bool IsPointerOverUI()
    {
        // 珊瑚拖拽图标：自己的矩形检测
        if (DragAndPlaceSystem.IsPointerOverAnyIcon(Input.mousePosition)) return true;

        var es = UnityEngine.EventSystems.EventSystem.current;
        if (es == null) return false;

        var results = new List<UnityEngine.EventSystems.RaycastResult>();
        var data = new UnityEngine.EventSystems.PointerEventData(es);
        data.position = Input.mousePosition;
        es.RaycastAll(data, results);

        foreach (var r in results)
        {
            if (r.gameObject.GetComponent<UnityEngine.UI.Selectable>() != null) return true;
            if (r.gameObject.GetComponent<DragAndPlaceSystem>() != null) return true;
            var g = r.gameObject.GetComponent<UnityEngine.UI.Graphic>();
            if (g != null && g.raycastTarget && g.color.a > 0.05f) return true;
        }
        return false;
    }

    // ==================== 滚轮缩放 ====================
    void HandleWheelZoom()
    {
        // 贴底缩小模式禁用滚轮；挂坠模式只允许「上滚」（用于离开最小档、退出挂坠）
        if (isMiniBottomMode) return;

        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) < 0.001f) return;
        if (挂坠模式 && scroll <= 0f) return;

#if !UNITY_EDITOR
        // 只累计滚动量，等停下 0.15s 后再一次性应用。
        // 以前这里每格直接改 windowScale，但相机要等去抖结束才变，
        // 中间 EnsureCanvasesOnTop 会拿新的 windowScale 重设 UI 缩放 ——
        // UI 先跳、相机后跟，看起来就是缩放时 UI 一闪一闪。
        pendingZoomScroll += scroll;
        zoomDebounceDeadline = Time.time + 0.15f;
#endif
    }

    void ApplyZoomDebounce()
    {
#if !UNITY_EDITOR
        // ① 滚轮停 0.15s 后，把累计滚动量收成一个「目标档位」（只收一次，多格滚动仍合成一次缩放）
        if (挂坠模式 && pendingZoomScroll <= 0f) { pendingZoomScroll = 0f; zoomDebounceDeadline = 0f; }
        if (zoomDebounceDeadline > 0f && Time.time >= zoomDebounceDeadline)
        {
            zoomDebounceDeadline = 0f;
            if (Mathf.Abs(pendingZoomScroll) >= 0.0001f)
            {
                float 目标 = Mathf.Clamp(windowScale + pendingZoomScroll * ZoomStep, EffectiveMinWindowScale, EffectiveMaxWindowScale);
                pendingZoomScroll = 0f;
                if (!Mathf.Approximately(目标, windowScale))
                {
                    目标windowScale = 目标;
                    插值上次写入 = windowScale;
                    Debug.Log($"[桌面窗口] 缩放开始（连续插值）: {windowScale:F2} → {目标windowScale:F2}");
                }
            }
        }

        // ② 每帧朝目标做指数收敛：帧率无关、不过冲。相机 orthoSize 与所有 CanvasScaler 仍由
        //    ApplyWindowScale 在同一帧一起改 → 场景与 UI（含拱门面板的世界投影）永远同步，不会跳变。
        if (目标windowScale > 0f)
        {
            if (Mathf.Abs(windowScale - 插值上次写入) > 0.0001f)
            {
                // 插值期间有别人改了档位（按钮 / 读档 / 贴底缩小）→ 放弃本次插值，不再回拉
                目标windowScale = -1f;
                Debug.Log($"[桌面窗口] 缩放插值放弃：档位已被外部改为 {windowScale:F2}");
            }
            else
            {
                float k = 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime);
                float 新 = Mathf.Lerp(windowScale, 目标windowScale, k);
                if (Mathf.Abs(目标windowScale - 新) < 0.001f) 新 = 目标windowScale;   // 0.001 档 ≈ 0.1%，肉眼不可见
                if (Mathf.Abs(新 - windowScale) > 0.00001f) ApplyWindowScale(新);
                插值上次写入 = windowScale;
                if (Mathf.Abs(目标windowScale - windowScale) < 0.00001f)
                {
                    目标windowScale = -1f;   // 到位即停写，恢复「无缩放时不碰相机/Canvas」
                    Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
                    Debug.Log($"[桌面窗口] 缩放到位: windowScale={windowScale:F2}, orthoSize={(cam != null ? cam.orthographicSize : 0f):F2}, baseOrtho={baseOrthoSize:F2}");
                }
            }
        }
#endif
    }

    /// <summary>
    /// 自动缩小窗：窗口物理尺寸固定，这里按滚轮缩放档位（=画面缩小后的可见大小）判定。
    /// 档位缩到「进入阈值」及以下 → 自动进入缩小窗；放大到「退出阈值」及以上 → 自动恢复普通界面。
    /// 两个阈值形成回差，避免在阈值附近来回抖动；判定延迟可调，0 表示立刻切换。
    /// 手动「一键缩放」按钮逻辑保持不变，自动逻辑只复用 minimizeStage / SetShrinkWindowVisible。
    /// </summary>
    void UpdateAutoShrinkWindow()
    {
        if (!自动切换缩小窗)
        {
            if (自动缩小窗已进入) 退出自动缩小窗(false);
            自动判定计时 = 0f;
            return;
        }
        // 挂坠模式：只在「离开最小档」时退出（滚轮上滚一格即可），不再参与缩小窗判定
        if (挂坠模式)
        {
            // 进入挂坠的缩小插值还没走完（仍在往下缩）：此时 windowScale 仍大于最小档，
            // 不能误判成「用户上滚离开最小档」，否则刚进挂坠就立刻退出。
            if (目标windowScale > 0f && 目标windowScale < windowScale - 0.0001f)
            {
                自动判定计时 = 0f;
                return;
            }
            if (windowScale > EffectiveMinWindowScale + 0.0001f)
            {
                Debug.Log($"[挂坠] 档位已离开最小档（{windowScale:F2} > {EffectiveMinWindowScale:F2}）→ 退出挂坠");
                退出挂坠();
            }
            自动判定计时 = 0f;
            return;
        }
        // 正在连续放大（例如刚退出挂坠、档位从最小档往上爬）：这几帧档位仍 ≤ 阈值，
        // 不能让自动缩小窗把刚恢复的界面又收回去；等插值到位后再按最终档位判定。
        if (目标windowScale > windowScale + 0.0001f)
        {
            自动判定计时 = 0f;
            return;
        }
        // 任务栏最小化有自己的窗口状态，不参与自动判定
        if (minimizeStage == 2 || 缩小窗组 == null)
        {
            自动判定计时 = 0f;
            return;
        }

        // 判定基准 = 最小档（不再用 自动进入缩小窗档位/自动退出缩小窗档位）
        bool 到最小档 = windowScale <= EffectiveMinWindowScale + 0.0001f;
        if (!到最小档)
        {
            自动判定计时 = 0f;
            挂坠自动已尝试 = false;   // 离开最小档后复位，下次再滚到最小仍会进挂坠
            return;
        }

        自动判定计时 += Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        if (自动判定计时 < 自动进入判定延迟) return;
        自动判定计时 = 0f;

        // 缩小窗已经显示（按钮路径或上一轮降级）→ 不抢，保持框
        if (自动缩小窗已进入 || 缩小窗组.gameObject.activeInHierarchy)
        {
            Debug.Log($"[挂坠] 已在最小档缩小窗形态，本次不切换挂坠（windowScale={windowScale:F2}, minimizeStage={minimizeStage}）");
            return;
        }
        if (挂坠自动已尝试) return;
        挂坠自动已尝试 = true;

        Debug.Log($"[挂坠] 滚轮缩到最小档：档位={windowScale:F2} <= {EffectiveMinWindowScale:F2} → 进入挂坠模式");
        if (!进入挂坠())
            Debug.LogWarning("[挂坠] 最小档进入挂坠失败，保持降级后的最小档缩小窗（不回弹最大档）");
    }

    void 退出自动缩小窗(bool 恢复普通界面)
    {
        if (!自动缩小窗已进入) return;
        自动缩小窗已进入 = false;
        自动判定计时 = 0f;
        if (minimizeStage == 1) minimizeStage = 0;
        if (恢复普通界面) SetShrinkWindowVisible(false);
        Debug.Log($"[缩小窗] 自动退出：档位={windowScale:F2} >= 阈值 {Mathf.Max(自动进入缩小窗档位 + 0.0001f, 自动退出缩小窗档位):F2}");
    }

    /// <summary>
    /// 把「目标档位」交给唯一的缩放插值通道（滚轮 / 挂坠进入 / 挂坠退出共用同一目标）。
    /// 推进在 ApplyZoomDebounce ②：每帧指数收敛，到位后把目标清 -1。
    /// 同一时刻只允许存在一个目标，所以滚轮上滚退出挂坠、按钮改档都不会出现两套写入互相拉扯。
    /// </summary>
    void 平滑到档位(float 目标)
    {
#if UNITY_EDITOR
        // 编辑器没有插值推进段（在 #if !UNITY_EDITOR 内），保持原样立即生效
        ApplyWindowScale(目标);
#else
        目标windowScale = Mathf.Clamp(目标, EffectiveMinWindowScale, EffectiveMaxWindowScale);
        插值上次写入 = windowScale;   // 以当前档位为起点，避免被「外部改档」守卫误判
        Debug.Log($"[桌面窗口] 缩放开始（连续插值）: {windowScale:F2} → {目标windowScale:F2}");
#endif
    }

    /// <summary>
    /// 缩放的唯一写入口：相机正交尺寸和所有 CanvasScaler 在同一个函数、同一帧里一起改。
    /// 之前 SetWindowScale / ApplyZoomDebounce / EnsureCanvasesOnTop 三处各写一遍，
    /// 时序错开一帧就会出现「场景没变、UI 先变大」的闪动。
    /// </summary>
    bool ApplyWindowScale(float scale)
    {
        windowScale = Mathf.Clamp(scale, EffectiveMinWindowScale, EffectiveMaxWindowScale);
        CurrentWindowScale = windowScale; // 供世界→屏幕的像素偏移换算（UI 贴合场景物体）

        // 只要比最小档大（滚轮放大 / 贴底缩小恢复），「缩到后台」按钮就回到第一段：
        // 下一次点击重新是“先缩到最小”，而不是直接跳任务栏。
        // 自动缩小窗激活时档位可能高于最小档，此时不能复位，否则缩小窗里的「缩至任务栏」会失效。
        // 挂坠模式下同理不能复位：进入挂坠是从高档连续缩到最小档，插值途中档位仍 > 最小档，
        // 若在这里复位，挂坠里的两段式状态机（minimizeStage=1）会被打回 0。
        if (!挂坠模式 && !自动缩小窗已进入 && windowScale > EffectiveMinWindowScale + 0.0001f) minimizeStage = 0;
#if !UNITY_EDITOR
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null || baseOrthoSize <= 0f) return false;

        cam.orthographicSize = baseOrthoSize / Mathf.Max(0.01f, windowScale);

        foreach (Canvas c in cachedCanvases)
        {
            if (c == null || !c.isRootCanvas) continue;
            if (c.gameObject.name == 挂坠画布名 || c.gameObject.name == 转场特效画布名) continue;   // 这两块画布固定 1:1 像素，不跟 windowScale
            var scaler = c.GetComponent<CanvasScaler>();
            if (scaler == null) continue;
            float targetSF = TargetScaleFactor();
            if (!Mathf.Approximately(scaler.scaleFactor, targetSF))
                scaler.scaleFactor = targetSF;
        }
#endif
        // 「缩小窗」显示条件：最小档 / 自动缩小窗已激活 / 自动判定延迟期间仍处在进入阈值内。
        // 自动激活时档位可能高于最小档，不能按“>最小档就隐藏”处理。
        bool 自动区间内 = 自动切换缩小窗 && windowScale <= Mathf.Max(自动进入缩小窗档位, EffectiveMinWindowScale) + 0.0001f;
        bool 应显示缩小窗 = 自动缩小窗已进入 || windowScale <= EffectiveMinWindowScale + 0.0001f || 自动区间内;
        if (应显示缩小窗) UpdateShrinkWindowCompensation();
        else if (缩小窗组 != null && 缩小窗组.gameObject.activeSelf) SetShrinkWindowVisible(false);

        // 一次性定位的 UI（珊瑚详情面板等）在 scaleFactor 变化后不会自己回到场景物体上方，
        // 这里通知它们重新贴一次。放在最后：此时相机/scaleFactor 都已是新值。
        OnWindowScaleChanged?.Invoke(windowScale);
        return true;
    }

    // ==================== 挂坠转场特效（复用现成气泡/星星贴图） ====================
    // 进入挂坠 = 在徽章位置向外爆发；退出挂坠 = 从四周向徽章位置收束（反向播放）。
    // 全部是屏幕空间 UI 图元：只做位移 / 缩放 / 透明度 / 闪烁，任何时刻都不改旋转。

    /// <summary>
    /// 徽章中心的屏幕坐标。关键：必须用 UI 实际渲染位置（框Rect的世界中心）换算，
    /// 不能用 挂坠徽章屏幕 —— 那是「桌面全局坐标」，而窗口被吸附/夹取后与 RT 原点不是一个坐标系。
    /// </summary>
    Vector2 当前挂坠徽章中心屏幕()
    {
        var 交互 = 挂坠交互.实例;
        if (交互 != null && 交互.框Rect != null)
        {
            Canvas srcCanvas = 交互.框Rect.GetComponentInParent<Canvas>();
            Camera srcCam = null;
            if (srcCanvas != null && srcCanvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            {
                srcCam = srcCanvas.rootCanvas.worldCamera != null ? srcCanvas.rootCanvas.worldCamera : Camera.main;
                if (srcCam == null) srcCam = FindObjectOfType<Camera>();
            }

            Vector3 world = 交互.框Rect.TransformPoint(交互.框Rect.rect.center);
            Vector2 screen = RectTransformUtility.WorldToScreenPoint(srcCam, world);
            Debug.Log($"[挂坠转场] 徽章位置 world=({world.x:F1},{world.y:F1}) screen=({screen.x:F1},{screen.y:F1}) " +
                      $"srcCanvas={(srcCanvas != null ? srcCanvas.name : "null")} mode={(srcCanvas != null ? srcCanvas.rootCanvas.renderMode.ToString() : "?")} " +
                      $"Screen={Screen.width}x{Screen.height} RT={RTWidth}x{RTHeight}");
            return screen;
        }

        // 兜底：旧逻辑（桌面全局坐标），仅在拿不到框 Rect 时使用
        if (挂坠徽章屏幕.width > 0.5f && 挂坠徽章屏幕.height > 0.5f)
            return 挂坠徽章屏幕.center;
        if (取光标屏幕坐标(out Vector2 光标))
            return 光标 + 挂坠挂点偏移;
        return new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
    }

    /// <summary>屏幕坐标 → 转场画布坐标（画布 scaleFactor=1，中心为原点）。</summary>
    Vector2 屏幕到转场画布(Vector2 屏幕坐标)
    {
        if (转场特效画布 != null)
        {
            RectTransform rect = 转场特效画布.GetComponent<RectTransform>();
            Camera cam = 转场特效画布.renderMode == RenderMode.ScreenSpaceOverlay ? null : 转场特效画布.worldCamera;
            if (rect != null && rect.rect.width > 1f && rect.rect.height > 1f &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, 屏幕坐标, cam, out Vector2 local))
            {
                Debug.Log($"[挂坠转场] 画布坐标=({local.x:F1},{local.y:F1}) 画布rect={rect.rect} " +
                          $"mode={转场特效画布.renderMode} order={转场特效画布.sortingOrder} layer={转场特效画布.gameObject.layer}");
                return local;
            }
        }

        // 兜底：画布 Rect 还没初始化时，用 RT 尺寸做手工换算
        Vector2 rt = ScreenToRenderTexturePoint(屏幕坐标);
        float w = RTWidth > 0 ? RTWidth : Screen.width;
        float h = RTHeight > 0 ? RTHeight : Screen.height;
        Vector2 兜底 = rt - new Vector2(w * 0.5f, h * 0.5f);
        Debug.LogWarning($"[挂坠转场] 画布 Rect 未就绪，使用兜底换算 screen={屏幕坐标} → {兜底}");
        return 兜底;
    }

    void Ensure转场特效画布()
    {
        if (转场特效画布 != null) return;   // 不再永久锁死：拿不到相机时下次播放会再试
        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (cam == null) cam = FindObjectOfType<Camera>();   // 相机的 tag 不是 MainCamera 时兜底

        GameObject go = new GameObject(转场特效画布名, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        go.layer = 5; // Unity UI；构建版下面把 layer 补进相机 cullingMask
        go.transform.SetParent(null, false);

        Canvas c = go.GetComponent<Canvas>();
#if UNITY_EDITOR
        // 编辑器里场景 UI 是 ScreenSpaceOverlay：特效画布必须也是 Overlay，
        // 否则会被 Overlay 的界面（黑底/面板）整块盖住，看起来就是“没特效”。
        c.renderMode = RenderMode.ScreenSpaceOverlay;
#else
        if (cam == null) { Destroy(go); Debug.LogWarning("[挂坠转场] 找不到相机，画布创建跳过"); return; }
        c.renderMode = RenderMode.ScreenSpaceCamera;
        c.worldCamera = cam;
        c.planeDistance = Mathf.Max(1f, cam.farClipPlane * 0.9f);
#endif
        c.sortingOrder = 32767; // 最顶层：盖在现有界面 UI 与挂坠画布（32760）之上
        var layers = SortingLayer.layers;
        if (layers != null && layers.Length > 0) c.sortingLayerID = layers[layers.Length - 1].id;

        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;   // 1 画布单位 = 1 屏幕/RT 像素
        scaler.referencePixelsPerUnit = 100f;

#if !UNITY_EDITOR
        cam.cullingMask |= (1 << go.layer);
#endif
        转场特效画布 = c;
        Canvas.ForceUpdateCanvases();   // 立即把根画布 Rect 初始化好，避免第一帧坐标换算拿不到尺寸
        Debug.Log($"[挂坠转场] 画布已创建: mode={c.renderMode} order={c.sortingOrder} layer={go.layer} " +
                  $"camera={(cam != null ? cam.name : "null")} plane={c.planeDistance:F1} Screen={Screen.width}x{Screen.height} RT={RTWidth}x{RTHeight}");
    }

    void Ensure转场资源()
    {
        if (转场气泡精灵 == null) 转场气泡精灵 = 载入转场精灵("bubble");
        if (转场气泡精灵 == null)
        {
            转场气泡精灵 = Resources.Load<Sprite>("Effects/气泡2");
            if (转场气泡精灵 == null)
            {
                Texture2D tex = Resources.Load<Texture2D>("Effects/气泡2");
                if (tex != null) 转场气泡精灵 = 从贴图建精灵(tex);
            }
        }
        if (转场星星精灵[0] == null) 转场星星精灵[0] = 载入转场精灵("star_big");
        if (转场星星精灵[1] == null) 转场星星精灵[1] = 载入转场精灵("star_mid");
        if (转场星星精灵[2] == null) 转场星星精灵[2] = 载入转场精灵("star_small");
    }

    static Sprite 载入转场精灵(string 名)
    {
        string path = "Effects/挂坠转场/" + 名;
        Sprite s = Resources.Load<Sprite>(path);
        if (s != null) return s;
        Texture2D t = Resources.Load<Texture2D>(path);
        return t != null ? 从贴图建精灵(t) : null;
    }

    static Sprite 从贴图建精灵(Texture2D tex)
    {
        // FullRect：不需要读像素，贴图未开 Read/Write 也能建精灵
        return Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f),
                             100f, 0u, SpriteMeshType.FullRect);
    }

    void 播放挂坠转场特效(bool 进入, Vector2 屏幕中心)
    {
        if (!启用挂坠转场特效 || 应用退出中) return;
        Ensure转场特效画布();
        if (转场特效画布 == null) return;

        Camera cam = zoomCamera != null ? zoomCamera : Camera.main;
        if (转场特效画布.renderMode == RenderMode.ScreenSpaceCamera && cam != null)
        {
            if (转场特效画布.worldCamera != cam) 转场特效画布.worldCamera = cam;
            float targetPlane = Mathf.Max(1f, cam.farClipPlane * 0.9f);
            if (!Mathf.Approximately(转场特效画布.planeDistance, targetPlane))
                转场特效画布.planeDistance = targetPlane;
        }

        Ensure转场资源();
        if (转场气泡精灵 == null && 转场星星精灵[0] == null)
        {
            Debug.LogWarning($"[挂坠转场] 贴图加载失败，跳过播放（bubble={转场气泡精灵 != null}, star0={转场星星精灵[0] != null}）");
            return;
        }

        Vector2 中心 = 屏幕到转场画布(屏幕中心);

        // 保险：万一坐标仍落在画布外（窗口被吸附/夹取），夹到边缘内，至少能看见
        RectTransform 画布Rect = 转场特效画布.GetComponent<RectTransform>();
        if (画布Rect != null && 画布Rect.rect.width > 1f && 画布Rect.rect.height > 1f)
        {
            Vector2 half = 画布Rect.rect.size * 0.5f;
            Vector2 clamped = new Vector2(Mathf.Clamp(中心.x, -half.x + 8f, half.x - 8f),
                                          Mathf.Clamp(中心.y, -half.y + 8f, half.y - 8f));
            if ((clamped - 中心).sqrMagnitude > 0.01f)
                Debug.LogWarning($"[挂坠转场] 中心在画布外，已夹取 {中心} → {clamped}（画布 {画布Rect.rect.size}）");
            中心 = clamped;
        }

        float w = RTWidth > 0 ? RTWidth : Screen.width;
        float h = RTHeight > 0 ? RTHeight : Screen.height;
        float 基准 = Mathf.Clamp(Mathf.Min(w, h), 220f, 1200f);

        if (进入) 发射转场爆发(中心, 基准);
        else 发射转场收束(中心, 基准);

        Debug.Log($"[挂坠转场] 已播放 {(进入 ? "进入爆发" : "退出收束")}：屏幕中心={屏幕中心} 画布中心={中心} 基准={基准:F0} " +
                  $"画布={转场特效画布.renderMode}/order={转场特效画布.sortingOrder}/rect={画布Rect?.rect.size} " +
                  $"气泡={(转场气泡精灵 != null)} 星星=({转场星星精灵[0] != null},{转场星星精灵[1] != null},{转场星星精灵[2] != null}) " +
                  $"池={转场粒子池.Count} 活跃={转场活跃粒子.Count}");
        if (转场活跃粒子.Count > 0)
        {
            转场粒子 first = 转场活跃粒子[0];
            Debug.Log($"[挂坠转场] 首粒子 anchored={first.rect.anchoredPosition} size={first.rect.sizeDelta} " +
                      $"color={first.image.color} active={first.rect.gameObject.activeInHierarchy} sprite={(first.image.sprite != null)}");
        }
    }

    void 发射转场爆发(Vector2 中心, float 基准)
    {
        Color[] 星星色 =
        {
            new Color(1f, 0.93f, 0.68f, 1f),   // 暖金
            new Color(0.78f, 0.97f, 1f, 1f),   // 冰蓝
            new Color(1f, 0.78f, 0.96f, 1f),   // 粉
            Color.white
        };
        Color[] 气泡色 =
        {
            new Color(0.72f, 0.95f, 1f, 0.85f),
            new Color(0.86f, 1f, 0.98f, 0.8f),
            new Color(1f, 1f, 1f, 0.75f)
        };

        // 中心闪光：一次爆发的“魔法核心”
        for (int i = 0; i < 3; i++)
        {
            转场粒子 p = 取转场粒子();
            p.image.sprite = 转场气泡精灵 != null ? 转场气泡精灵 : 转场星星精灵[0];
            p.中心 = 中心;
            p.起点 = 中心;
            p.速度 = Vector2.zero;
            p.重力 = 0f;
            p.阻尼 = 0f;
            p.寿命 = 0.16f + i * 0.04f;
            p.初始尺寸 = 基准 * (0.04f + i * 0.025f);
            p.起始倍率 = 0.5f;
            p.末倍率 = 2.2f + i * 0.5f;
            p.颜色 = i == 0 ? Color.white : 气泡色[i % 气泡色.Length];
            p.闪烁频率 = 0f;
            p.闪烁幅度 = 0f;
            p.闪烁相位 = 0f;
            p.反向 = false;
            启用转场粒子(p);
        }

        for (int i = 0; i < 转场气泡数量; i++)
        {
            转场粒子 p = 取转场粒子();
            p.image.sprite = 转场气泡精灵 != null ? 转场气泡精灵 : 转场星星精灵[0];
            float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            Vector2 dir = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
            dir.y = Mathf.Abs(dir.y) * 0.65f + 0.35f;   // 气泡整体偏上（UI 坐标 y 向上）
            dir.Normalize();
            p.起点 = 中心 + UnityEngine.Random.insideUnitCircle * (基准 * 0.012f);
            p.速度 = dir * (基准 * UnityEngine.Random.Range(0.10f, 0.36f));
            p.重力 = 基准 * UnityEngine.Random.Range(0.10f, 0.26f);
            p.阻尼 = UnityEngine.Random.Range(2.3f, 3.6f);
            p.寿命 = UnityEngine.Random.Range(0.7f, 1.35f);
            p.初始尺寸 = 基准 * UnityEngine.Random.Range(0.012f, 0.034f);
            p.起始倍率 = 0.5f;
            p.末倍率 = UnityEngine.Random.Range(1.0f, 1.6f);
            p.颜色 = 气泡色[UnityEngine.Random.Range(0, 气泡色.Length)];
            p.闪烁频率 = 0f;
            p.闪烁幅度 = 0f;
            p.闪烁相位 = 0f;
            p.反向 = false;
            启用转场粒子(p);
        }

        for (int i = 0; i < 转场星星数量; i++)
        {
            转场粒子 p = 取转场粒子();
            Sprite sp = 转场星星精灵[UnityEngine.Random.Range(0, 3)];
            p.image.sprite = sp != null ? sp : 转场气泡精灵;
            float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            Vector2 dir = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
            p.起点 = 中心 + UnityEngine.Random.insideUnitCircle * (基准 * 0.018f);
            p.速度 = dir * (基准 * UnityEngine.Random.Range(0.34f, 0.82f));
            p.重力 = 基准 * UnityEngine.Random.Range(-0.03f, 0.06f);
            p.阻尼 = UnityEngine.Random.Range(4.0f, 5.6f);
            p.寿命 = UnityEngine.Random.Range(0.45f, 0.9f);
            p.初始尺寸 = 基准 * UnityEngine.Random.Range(0.010f, 0.030f);
            p.起始倍率 = 1f;
            p.末倍率 = UnityEngine.Random.Range(0.15f, 0.4f);
            p.颜色 = 星星色[UnityEngine.Random.Range(0, 星星色.Length)];
            p.闪烁频率 = UnityEngine.Random.Range(2.5f, 6f);
            p.闪烁幅度 = UnityEngine.Random.Range(0.25f, 0.6f);
            p.闪烁相位 = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            p.反向 = false;
            启用转场粒子(p);
        }
    }

    void 发射转场收束(Vector2 中心, float 基准)
    {
        Color[] 星星色 =
        {
            new Color(1f, 0.93f, 0.68f, 1f),
            new Color(0.78f, 0.97f, 1f, 1f),
            new Color(1f, 0.78f, 0.96f, 1f),
            Color.white
        };
        Color[] 气泡色 =
        {
            new Color(0.72f, 0.95f, 1f, 0.85f),
            new Color(0.86f, 1f, 0.98f, 0.8f),
            new Color(1f, 1f, 1f, 0.75f)
        };

        int 气泡数 = Mathf.Max(0, 转场气泡数量 * 3 / 4);
        int 星星数 = Mathf.Max(0, 转场星星数量 * 3 / 4);

        for (int i = 0; i < 气泡数; i++)
        {
            转场粒子 p = 取转场粒子();
            p.image.sprite = 转场气泡精灵 != null ? 转场气泡精灵 : 转场星星精灵[0];
            float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            float r = 基准 * UnityEngine.Random.Range(0.14f, 0.5f);
            p.起点 = 中心 + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * r;
            p.中心 = 中心;
            p.速度 = Vector2.zero;
            p.重力 = 0f;
            p.阻尼 = 0f;
            p.寿命 = UnityEngine.Random.Range(0.35f, 0.75f);
            p.初始尺寸 = 基准 * UnityEngine.Random.Range(0.012f, 0.032f);
            p.起始倍率 = 1f;
            p.末倍率 = 0.15f;
            p.颜色 = 气泡色[UnityEngine.Random.Range(0, 气泡色.Length)];
            p.闪烁频率 = 0f;
            p.闪烁幅度 = 0f;
            p.闪烁相位 = 0f;
            p.反向 = true;
            启用转场粒子(p);
        }

        for (int i = 0; i < 星星数; i++)
        {
            转场粒子 p = 取转场粒子();
            Sprite sp = 转场星星精灵[UnityEngine.Random.Range(0, 3)];
            p.image.sprite = sp != null ? sp : 转场气泡精灵;
            float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            float r = 基准 * UnityEngine.Random.Range(0.12f, 0.62f);
            p.起点 = 中心 + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * r;
            p.中心 = 中心;
            p.速度 = Vector2.zero;
            p.重力 = 0f;
            p.阻尼 = 0f;
            p.寿命 = UnityEngine.Random.Range(0.3f, 0.62f);
            p.初始尺寸 = 基准 * UnityEngine.Random.Range(0.010f, 0.028f);
            p.起始倍率 = 1f;
            p.末倍率 = 0.1f;
            p.颜色 = 星星色[UnityEngine.Random.Range(0, 星星色.Length)];
            p.闪烁频率 = UnityEngine.Random.Range(3f, 7f);
            p.闪烁幅度 = UnityEngine.Random.Range(0.2f, 0.55f);
            p.闪烁相位 = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            p.反向 = true;
            启用转场粒子(p);
        }
    }

    转场粒子 取转场粒子()
    {
        if (转场粒子池.Count > 0)
        {
            int last = 转场粒子池.Count - 1;
            转场粒子 pooled = 转场粒子池[last];
            转场粒子池.RemoveAt(last);
            return pooled;
        }
        return 创建转场粒子();
    }

    转场粒子 创建转场粒子()
    {
        GameObject go = new GameObject("转场粒子", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.layer = 转场特效画布.gameObject.layer;
        RectTransform rect = go.GetComponent<RectTransform>();
        rect.SetParent(转场特效画布.transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.localRotation = Quaternion.identity;
        rect.localScale = Vector3.one;
        Image image = go.GetComponent<Image>();
        image.raycastTarget = false;
        image.maskable = false;
        go.SetActive(false);
        return new 转场粒子 { rect = rect, image = image };
    }

    /// <summary>空闲时逐帧预建粒子池，避免第一次转场那一下临时 Instantiate 造成卡顿。</summary>
    System.Collections.IEnumerator 预热挂坠转场特效()
    {
        // 相机/ULW 初始化可能晚于 2s；这里持续重试，避免像旧版那样一次拿不到相机就永久放弃
        for (int i = 0; i < 20 && 转场特效画布 == null; i++)
        {
            yield return new WaitForSecondsRealtime(i == 0 ? 1f : 0.5f);
            if (!启用挂坠转场特效) yield break;
            Ensure转场特效画布();
        }
        if (转场特效画布 == null) yield break;
        Ensure转场资源();

        int 目标 = Mathf.Clamp(转场气泡数量 + 转场星星数量 + 8, 0, 280);
        int 本帧 = 0;
        while (转场粒子池.Count + 转场活跃粒子.Count < 目标)
        {
            转场粒子池.Add(创建转场粒子());
            if (++本帧 >= 6)
            {
                本帧 = 0;
                yield return null;
            }
        }
    }

    void 启用转场粒子(转场粒子 p)
    {
        p.已过 = 0f;
        p.宽高比 = 1f;
        if (p.image.sprite != null)
        {
            Vector2 sz = p.image.sprite.rect.size;
            if (sz.y > 1f) p.宽高比 = Mathf.Clamp(sz.x / sz.y, 0.35f, 2.2f);
        }
        p.rect.localRotation = Quaternion.identity;   // 明确：粒子不旋转
        p.rect.anchoredPosition = p.起点;
        float 起始尺寸 = Mathf.Max(0.5f, p.初始尺寸 * p.起始倍率);
        p.rect.sizeDelta = new Vector2(起始尺寸 * p.宽高比, 起始尺寸);
        p.image.color = p.颜色;
        p.rect.gameObject.SetActive(true);
        转场活跃粒子.Add(p);
    }

    void 转场特效Update()
    {
        if (转场活跃粒子.Count == 0) return;
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

        for (int i = 转场活跃粒子.Count - 1; i >= 0; i--)
        {
            转场粒子 p = 转场活跃粒子[i];
            p.已过 += dt;
            float t = p.寿命 > 0.0001f ? Mathf.Clamp01(p.已过 / p.寿命) : 1f;

            Vector2 pos;
            if (p.反向)
            {
                // 反向收束：先慢后快被吸回中心
                float e = t * t;
                pos = Vector2.Lerp(p.起点, p.中心, e);
            }
            else
            {
                float k = Mathf.Max(0.0001f, p.阻尼);
                float travel = (1f - Mathf.Exp(-k * p.已过)) / k;
                pos = p.起点 + p.速度 * travel;
                if (Mathf.Abs(p.重力) > 0.0001f)
                    pos.y += 0.5f * p.重力 * p.已过 * p.已过;
            }
            p.rect.anchoredPosition = pos;

            float 透明 = p.反向 ? Mathf.Pow(1f - t, 1.25f) : Mathf.Pow(1f - t, 1.55f);
            if (!p.反向 && p.已过 < 0.06f) 透明 *= p.已过 / 0.06f;
            if (p.闪烁频率 > 0f)
                透明 *= 1f - p.闪烁幅度 * (0.5f + 0.5f * Mathf.Sin(p.已过 * p.闪烁频率 * Mathf.PI * 2f + p.闪烁相位));
            Color c = p.颜色;
            c.a *= Mathf.Clamp01(透明);
            p.image.color = c;

            float 倍率 = p.反向
                ? Mathf.Lerp(p.起始倍率, p.末倍率, t)
                : Mathf.Lerp(p.起始倍率, p.末倍率, 1f - Mathf.Pow(1f - t, 2f));
            float 尺寸 = Mathf.Max(0.5f, p.初始尺寸 * 倍率);
            p.rect.sizeDelta = new Vector2(尺寸 * p.宽高比, 尺寸);

            if (t >= 1f)
            {
                p.rect.gameObject.SetActive(false);
                转场粒子池.Add(p);
                转场活跃粒子.RemoveAt(i);
            }
        }
    }

    sealed class 转场粒子
    {
        public RectTransform rect;
        public Image image;
        public Vector2 起点;
        public Vector2 速度;
        public Vector2 中心;
        public float 寿命;
        public float 已过;
        public float 初始尺寸;
        public float 起始倍率;
        public float 末倍率;
        public float 阻尼;
        public float 重力;
        public float 宽高比;
        public Color 颜色;
        public float 闪烁频率;
        public float 闪烁幅度;
        public float 闪烁相位;
        public bool 反向;
    }

    void ClampToWorkArea(ref int w, ref int h)
    {
        RECT wa = default;
        if (!SystemParametersInfo(SPI_GETWORKAREA, 0, ref wa, 0)) return;
        float waW = wa.Right - wa.Left, waH = wa.Bottom - wa.Top;
        float s = Mathf.Min(1f, Mathf.Min(waW / Mathf.Max(1, w), waH / Mathf.Max(1, h)));
        if (s < 1f)
        {
            w = Mathf.Max(200, Mathf.RoundToInt(w * s));
            h = Mathf.Max(200, Mathf.RoundToInt(h * s));
        }
    }

    public void ResetZoom()
    {
        // 走统一入口：相机 orthoSize 与所有根 Canvas 的 scaleFactor 必须同帧一起回到 1 倍
        ApplyWindowScale(1f);
    }

    // ==================== Shift+Space 贴底缩小 ====================
    void ToggleMiniBottom()
    {
        if (挂坠模式) return;
#if !UNITY_EDITOR
        if (!isMiniBottomMode)
        {
            // 保存当前状态
            savedWindowScale = windowScale;
            savedWindowPos = GetWindowPosition();

            // 缩到最小
            SetWindowScale(EffectiveMinWindowScale);

            // 移动到屏幕底部居中
            MoveWindowToBottomCenter();

            isMiniBottomMode = true;
            Debug.Log("[桌面窗口] Shift+Space: 贴底缩小");
        }
        else
        {
            // 恢复状态
            SetWindowScale(savedWindowScale);
            SetWindowPosition(savedWindowPos.x, savedWindowPos.y);

            isMiniBottomMode = false;
            Debug.Log("[桌面窗口] Shift+Space: 恢复原状态");
        }
#endif
    }

    void MoveWindowToBottomCenter()
    {
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero) return;

        // 获取工作区（排除任务栏）
        RECT wa = default;
        if (!SystemParametersInfo(SPI_GETWORKAREA, 0, ref wa, 0)) return;

        int waW = wa.Right - wa.Left;
        int waH = wa.Bottom - wa.Top;

        // 计算底部居中位置
        int newX = wa.Left + (waW - fitW) / 2;
        int newY = wa.Bottom - fitH;

        SetWindowPos(hwnd, IntPtr.Zero, newX, newY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // ==================== 窗口位置/缩放持久化（PlayerPrefs） ====================
    // 结论：窗口位置/缩放以前只在 OnApplicationQuit 写进 save.json，
    // 强关/崩溃/切包都会丢；现在改成显示偏好走 PlayerPrefs，拖动/缩放后 1 秒内落盘，
    // save.json 的 windowState 保留为老存档的一次性迁移来源。

    /// <summary>PlayerPrefs 里是否已经有记住的窗口位置。</summary>
    public bool HasSavedWindowState()
    {
#if UNITY_EDITOR
        return false;
#else
        return PlayerPrefs.HasKey(WindowPosXKey) && PlayerPrefs.HasKey(WindowPosYKey);
#endif
    }

    /// <summary>PlayerPrefs 里是否已经有记住的窗口缩放档位。</summary>
    public bool HasSavedWindowScale()
    {
#if UNITY_EDITOR
        return false;
#else
        return PlayerPrefs.HasKey(WindowScalePrefKey);
#endif
    }

    /// <summary>读取记住的窗口位置（左上角，物理像素）。没有记录返回 false。</summary>
    public bool TryGetSavedWindowPosition(out Vector2 pos)
    {
        pos = Vector2.zero;
#if UNITY_EDITOR
        return false;
#else
        if (!HasSavedWindowState()) return false;
        pos = new Vector2(PlayerPrefs.GetFloat(WindowPosXKey), PlayerPrefs.GetFloat(WindowPosYKey));
        return true;
#endif
    }

    /// <summary>启动时把缩放档位先抬回来（在 FitWindowToTarget / 透明管线初始化之前调用）。</summary>
    void LoadWindowPrefs()
    {
#if !UNITY_EDITOR
        if (!PlayerPrefs.HasKey(WindowScalePrefKey)) return;
        float raw = PlayerPrefs.GetFloat(WindowScalePrefKey);
        float migrated = MigrateLegacyWindowScale(raw);
        windowScale = Mathf.Clamp(migrated, EffectiveMinWindowScale, EffectiveMaxWindowScale);
        CurrentWindowScale = windowScale;
        // 迁移只发生这一次：把迁移后的值写回，下次启动就是“用户当前档位”
        if (!Mathf.Approximately(migrated, raw))
        {
            PlayerPrefs.SetFloat(WindowScalePrefKey, windowScale);
            PlayerPrefs.Save();
            Debug.Log($"[桌面窗口] windowScale 旧值 {raw:F2} 已迁移为 {windowScale:F2}");
        }
#endif
    }

    /// <summary>立即把当前窗口位置/缩放写进 PlayerPrefs（拖动/缩放结束、退出时调用）。</summary>
    public void SaveWindowStateToPrefs()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) return;                     // 最小化时 GetWindowRect 是 -32000，别写进存档
        Vector2 p = GetWindowPosition();
        if (p.x <= -30000f || p.y <= -30000f) return;
        PlayerPrefs.SetFloat(WindowPosXKey, p.x);
        PlayerPrefs.SetFloat(WindowPosYKey, p.y);
        PlayerPrefs.SetFloat(WindowScalePrefKey, windowScale);
        PlayerPrefs.Save();
#endif
    }

    /// <summary>
    /// 把窗口左上角夹回「窗口所在那块显示器」的工作区，保证窗口整体可见。
    /// 🔑 多显示器时 SPI_GETWORKAREA 只返回主屏工作区，会把副屏上的坐标强行夹回主屏，
    ///    表现就是“记住的位置每次启动都被挪走”；这里按窗口矩形找最近的那块显示器再夹。
    /// </summary>
    Vector2 ClampWindowPosToWorkArea(float x, float y)
    {
        int w = fitW > 0 ? fitW : 200;
        int h = fitH > 0 ? fitH : 200;

        RECT target = new RECT { Left = (int)x, Top = (int)y, Right = (int)x + w, Bottom = (int)y + h };
        IntPtr mon = MonitorFromRect(ref target, MONITOR_DEFAULTTONEAREST);

        RECT wa = default;
        bool hasWorkArea = false;
        if (mon != IntPtr.Zero)
        {
            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(mon, ref mi))
            {
                wa = mi.rcWork;
                hasWorkArea = true;
            }
        }
        if (!hasWorkArea && !SystemParametersInfo(SPI_GETWORKAREA, 0, ref wa, 0)) return new Vector2(x, y);

        x = Mathf.Clamp(x, wa.Left, Mathf.Max(wa.Left, wa.Right - w));
        y = Mathf.Clamp(y, wa.Top, Mathf.Max(wa.Top, wa.Bottom - h));
        return new Vector2(x, y);
    }

    /// <summary>
    /// 每秒比对一次真实窗口矩形和缩放档位，有变化就写 PlayerPrefs。
    /// 拖动窗口走的是 Windows 模态循环，Unity 收不到鼠标松开事件，没法在“拖完”精确落盘，
    /// 用轮询兜底最稳：最坏只丢最后 1 秒内的移动。
    /// </summary>
    System.Collections.IEnumerator AutoPersistWindowState()
    {
#if !UNITY_EDITOR
        Vector2 lastPos = GetWindowPosition();
        float lastScale = windowScale;
        while (true)
        {
            yield return new WaitForSecondsRealtime(1f);

            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                hwnd = GetActiveWindow();
                if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) continue;
            }

            Vector2 p = GetWindowPosition();
            // 最小化（Win+D / 缩到任务栏）时 GetWindowRect 返回 -32000 之类的哨兵坐标，不能写进存档
            if (IsIconic(hwnd) || p.x <= -30000f || p.y <= -30000f) continue;
            // 挂坠模式下窗口位置跟着光标跑：不能把挂坠坐标写成“正常窗口位置”，否则下次启动窗口在诡异的地方
            if (挂坠模式) continue;
            bool moved = Mathf.Abs(p.x - lastPos.x) > 1f || Mathf.Abs(p.y - lastPos.y) > 1f;
            bool zoomed = Mathf.Abs(windowScale - lastScale) > 0.0001f;
            if (!moved && !zoomed) continue;

            lastPos = p;
            lastScale = windowScale;
            PlayerPrefs.SetFloat(WindowPosXKey, p.x);
            PlayerPrefs.SetFloat(WindowPosYKey, p.y);
            PlayerPrefs.SetFloat(WindowScalePrefKey, windowScale);
            PlayerPrefs.Save();
            Debug.Log($"[桌面窗口] 已记住窗口状态: pos=({p.x:F0},{p.y:F0}) scale={windowScale:F2}");
        }
#else
        yield break;
#endif
    }

    /// <summary>
    /// 非透明窗口路径（enableTransparent=false，没走 SetupWindowStylesEarly）的兜底：
    /// 等窗口句柄可用后，把记住的位置贴回去。
    /// </summary>
    System.Collections.IEnumerator RestoreWindowPositionWhenReady()
    {
#if !UNITY_EDITOR
        for (int i = 0; i < 30; i++)
        {
            if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
            if (hwnd != IntPtr.Zero && IsWindow(hwnd)) break;
            yield return null;
        }
        Vector2 saved;
        if (TryGetSavedWindowPosition(out saved))
            SetWindowPosition(saved.x, saved.y);
#endif
        yield break;
    }

    void OnApplicationQuit()
    {
        应用退出中 = true;
        // 挂坠态退出：先复位窗口（位置/显隐/缩放/窗口过程），再把“正常窗口位置”写进存档
        退出挂坠();
        还原挂坠点击穿透();
        SaveWindowStateToPrefs();
    }

    // ==================== 供 SaveSystem 调用的接口 ====================
    public float GetWindowScale() { return windowScale; }
    public void SetWindowScale(float scale)
    {
        // 外部（读档 / 设置面板）直接改档位时，取消进行中的滚轮插值，避免两边互相拉扯
        目标windowScale = -1f;
        // 统一走 ApplyWindowScale：相机和 UI 同一帧一起变，避免出现一帧错位
        ApplyWindowScale(scale);
    }

    public Vector2 GetWindowPosition()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) return Vector2.zero;
        RECT r;
        GetWindowRect(hwnd, out r);
        return new Vector2(r.Left, r.Top);
#else
        return Vector2.zero;
#endif
    }

    public void SetWindowPosition(float x, float y)
    {
#if !UNITY_EDITOR
        if (hwnd != IntPtr.Zero)
        {
            // 窗口变大后，旧存档里的坐标可能把窗口推到屏幕外，统一夹回工作区
            Vector2 p = ClampWindowPosToWorkArea(x, y);
            SetWindowPos(hwnd, IntPtr.Zero, (int)p.x, (int)p.y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
#endif
    }

    /// <summary>
    /// 进入缩小窗（最小档）时记下真实窗口位置和档位。
    /// 缩小态里窗口仍可拖动（HandleWindowDrag 走 WM_NCLBUTTONDOWN），所以返回正常态时要能放回去。
    /// 只在这里记录：外部最小化 / Win+D / 任务栏恢复都不经过本函数，不会把 -32000 之类的坐标写进来。
    /// </summary>
    void 记录缩小前窗口位置()
    {
#if !UNITY_EDITOR
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) return;                     // 窗口本来就最小化时拿到的是脏坐标，宁可不记

        Vector2 p = GetWindowPosition();
        if (p.x <= -30000f || p.y <= -30000f) return;    // 最小化窗口的哨兵坐标

        缩小前窗口位置 = p;
        缩小前窗口档位 = windowScale;
        有缩小前窗口位置 = true;
        Debug.Log($"[桌面窗口] 记下缩小前窗口位置 ({p.x:F0},{p.y:F0}) 档位={缩小前窗口档位:F2}");
#endif
    }

    /// <summary>
    /// 回到正常态（回到游戏场景 / 任务栏恢复 / 滚轮放大退出缩小态）时，把窗口放回进入缩小窗前的位置。
    /// 走 SetWindowPosition → ClampWindowPosToWorkArea：按【目标矩形最近的显示器】取工作区，
    /// 副屏坐标不会被 SPI_GETWORKAREA（只返回主屏）夹回主屏；只有该屏工作区变小才会夹到屏内。
    /// </summary>
    void 还原缩小前窗口位置()
    {
#if !UNITY_EDITOR
        if (!有缩小前窗口位置) return;
        有缩小前窗口位置 = false;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

        Vector2 now = GetWindowPosition();
        SetWindowPosition(缩小前窗口位置.x, 缩小前窗口位置.y);
        Debug.Log($"[桌面窗口] 还原缩小前窗口位置: ({now.x:F0},{now.y:F0}) → ({缩小前窗口位置.x:F0},{缩小前窗口位置.y:F0})");
#endif
    }
}
