using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 转动按钮翻页：点一次转盘 → 按钮顺着同一方向转一个步进角 + 同时翻到下一页；连点就连续转、连续翻。
/// 点击范围：中间按钮 + 「气泡」圆环的空白/背景；点在珊瑚格子、珊瑚简介气泡上时不抢（仍归珊瑚自己）。
/// 页面容器自动绑定：父级下名为「PageContainer」→「气泡」→ 第一个非按钮子物体，
/// 容器里名字带数字的子物体（如 "1页"…"8页"）按数字排序当页面，其它子物体跳过。
/// 到头按老规矩循环（最后一页的下一页回到第 1 页）。
/// 只写按钮自己的 localRotation 和页面的 SetActive，不碰任何文字节点。
///
/// ⚠ 转盘UI 是一层嵌套 Canvas：它下面的 Graphic 只注册到它自己，根 Canvas 的 GraphicRaycaster 扫不到，
/// 所以整块转盘（按钮 / 气泡 / 珊瑚格子）原本收不到任何 EventSystem 点击。本脚本会在运行时给它补一个
/// GraphicRaycaster（不改场景），再挂一个「气泡空白点击」转发器，日志里能看到命中链。
/// </summary>
public class PageTurner : MonoBehaviour
{
    /// <summary>每次点击转过的角度（度）。转向固定为逆时针（z 轴正方向），和原版一致。</summary>
    [Header("旋转设置")]
    public float rotationAngle = 90f;

    /// <summary>场景里手动拖好的页面。留空/有空位/数量对不上时，运行时按键名数字自动补齐。</summary>
    [Header("页面设置")]
    public GameObject[] pages;

    /// <summary>翻页后页码显示多久（秒），到点恢复成原来的提示文案。</summary>
    [Header("页面提示")]
    public float 页码停留时长 = 2f;

    /// <summary>转一格用多久（秒）。连点按同一速度连续转过去，不会一格一格弹。</summary>
    const float 单格时长 = 0.18f;

    static readonly Regex 名字里的数字 = new Regex(@"\d+", RegexOptions.Compiled);

    int currentPageIndex;      // 当前显示的页面索引
    float 基准角度;            // 场景里设计好的按钮角度（Start 采样一次）
    float 当前角度;            // 相对基准的累计角（旋转动画用）
    float 目标角度;            // 累计目标角：连点时持续叠加，保证同方向连转
    Transform 页面容器;        // 「气泡」
    RectTransform 页面提示;    // 按钮/提示/页面提示（跟着按钮转，靠反向补偿保持正立）
    TMP_Text 提示文字;         // 「点击翻页」那行字，切成页码后置空
    Transform[] 数字节点;      // 页面提示/1…8，按页码轮显
    float 提示基准角度;        // 页面提示自己的设计角度
    string 原始提示文案;       // 首次读到的「点击\n翻页」，恢复时原样写回
    bool 显示页码中;           // 数字还亮着，到点要恢复文案
    float 页码恢复时刻;        // 显示页码的截止时间（unscaledTime）
    bool 旋转未完成;           // 本次点击的转动还没转到位（日志用）
    int 上次空点日志帧 = -9999;

    void OnEnable()
    {
        安装();
    }

    void Start()
    {
        // 1. 记录按钮的设计角度，并绑定点击（气泡挡住中间时由「气泡空白点击」转发进来）
        基准角度 = transform.localEulerAngles.z;

        Button button = GetComponent<Button>();
        if (button != null)
        {
            // 只摘掉/重挂自己这一条，保留按钮音效等其它回调
            button.onClick.RemoveListener(按钮被点);
            button.onClick.AddListener(按钮被点);
        }

        // 2. 页面 + 点击链路（Inspector 没填全就自动找）
        安装();

        // 3. 初始化显示
        ShowCurrentPage();

        Debug.Log($"[珊瑚翻页] 按钮「{name}」已就绪：页数={(pages != null ? pages.Length : 0)}" +
                  $" 步进={rotationAngle}° 循环=是 容器={(页面容器 != null ? 页面容器.name : "未找到")}");
    }

    void Update()
    {
        诊断空点();
        检查恢复提示();       // 页码停留到点 → 恢复原提示（不转的时候也要跑）

        if (Mathf.Approximately(当前角度, 目标角度)) return;

        // 用不受 timeScale 影响的时间：面板暂停时也照常转动
        float 每格角 = Mathf.Max(1f, Mathf.Abs(rotationAngle));
        当前角度 = Mathf.MoveTowards(当前角度, 目标角度,
            每格角 / 单格时长 * Time.unscaledDeltaTime);

        // 只叠 z 轴，保留场景里的设计角度
        transform.localRotation = Quaternion.Euler(0f, 0f, 基准角度 + 当前角度);

        // 「提示/页面提示」反向补偿：按钮转多少，字就反着转多少，始终正立
        if (页面提示 != null)
            页面提示.localEulerAngles = new Vector3(0f, 0f, 提示基准角度 - 当前角度);

        if (Mathf.Approximately(当前角度, 目标角度))
        {
            // 长时间连点不让角度无限累加（不影响视觉，每圈归一）
            当前角度 %= 360f;
            目标角度 = 当前角度;

            if (旋转未完成)
            {
                旋转未完成 = false;
                Debug.Log($"[珊瑚翻页] 旋转到位：localEulerAngles={transform.localEulerAngles}");
            }
        }
    }

    /// <summary>按钮本体被点：转一格 + 翻一页。</summary>
    public void 按钮被点()
    {
        记录点击诊断("按钮 onClick", null);
        TurnPage("按钮");
    }

    /// <summary>气泡圆环空白处被点（由 气泡空白点击 转发）。</summary>
    public void 点中气泡(string 命中)
    {
        记录点击诊断("气泡空白", null);
        TurnPage(string.IsNullOrEmpty(命中) ? "气泡" : 命中);
    }

    /// <summary>转一格 + 翻一页，同一帧发生。</summary>
    public void TurnPage(string 命中 = "按钮")
    {
        if (pages == null || pages.Length == 0) 收集页面();
        if (pages == null || pages.Length == 0) return;   // 没有页面就不转，避免「只转不翻」

        目标角度 += rotationAngle;                        // 连点同方向连续转，不会弹回
        旋转未完成 = true;

        int 旧页 = currentPageIndex;
        string 切换前 = 页状态();
        currentPageIndex++;
        if (currentPageIndex >= pages.Length) currentPageIndex = 0;   // 循环（和原来的翻页规则一致）

        ShowCurrentPage();
        刷新页码提示();

        Debug.Log($"[珊瑚翻页] 点击命中 {命中} → 翻到第 {currentPageIndex + 1} 页（共 {pages.Length} 页）" +
                  $" 页码 {旧页}→{currentPageIndex}");
        Debug.Log($"[珊瑚翻页] 页状态 前[{切换前}] 后[{页状态()}]");
        Debug.Log($"[珊瑚翻页] 旋转目标 {当前角度:F1}°→{目标角度:F1}° 当前 {transform.localEulerAngles}");
    }

    /// <summary>
    /// 「空白点击」目标：气泡本身，或某一页的页根（1页…8页 这层整块透明底，命中名就是页名）。
    /// 页根下面的珊瑚格子 / 简介气泡 / 文字一律不算，交回给它们自己。
    /// </summary>
    public bool 是空白点击目标(GameObject 命中)
    {
        if (命中 == null || 页面容器 == null) return false;
        if (命中 == 页面容器.gameObject) return true;
        return 命中.transform.parent == 页面容器;   // 容器的直接子级 = 页根
    }

    /// <summary>日志用：每页的 activeSelf，如 "1页=1,2页=0,…"</summary>
    string 页状态()
    {
        if (pages == null) return "无";
        var sb = new StringBuilder();
        for (int i = 0; i < pages.Length; i++)
        {
            if (sb.Length > 0) sb.Append(',');
            sb.Append(pages[i] != null ? pages[i].name : "null");
            sb.Append('=');
            sb.Append(pages[i] != null && pages[i].activeSelf ? '1' : '0');
        }
        return sb.ToString();
    }

    // ==================== 运行时接线 ====================

    void 安装()
    {
        页面容器 = 找页面容器();
        if (页面容器 == null) return;

        // 1. 嵌套 Canvas（转盘UI）没有 GraphicRaycaster → 整块转盘收不到点击，这里补上
        Canvas 画布 = 页面容器.GetComponentInParent<Canvas>();
        if (画布 != null && 画布.GetComponent<GraphicRaycaster>() == null)
        {
            画布.gameObject.AddComponent<GraphicRaycaster>();
            Debug.Log($"[珊瑚翻页] Canvas「{画布.name}」原来没有 GraphicRaycaster（整块转盘收不到点击），已补上");
        }

        // 2. 气泡底图必须能被射线打到，点击才转得进来
        foreach (Graphic g in 页面容器.GetComponents<Graphic>())
            if (g != null && !g.raycastTarget)
            {
                g.raycastTarget = true;
                Debug.Log($"[珊瑚翻页] 「{页面容器.name}/{g.name}」的 raycastTarget 原本是关的，已打开");
            }

        // 3. 气泡空白点击 → 翻页（珊瑚格子/简介气泡上的点击由转发器自己让开）
        气泡空白点击 接收 = 页面容器.GetComponent<气泡空白点击>();
        if (接收 == null) 接收 = 页面容器.gameObject.AddComponent<气泡空白点击>();
        接收.翻页 = this;

        // 4. 页面
        收集页面();

        // 5. 页面提示（按钮/提示/页面提示）：反向补偿保持正立 + 数字轮显
        接页面提示();
    }

    /// <summary>
    /// 页根（1页…8页）是铺满整块的透明底：开着射线会排在按钮前面，
    /// 按钮的 HoverTooltip 命中链被它挡掉 → 悬停不弹提示。
    /// 只关页根自己身上的 Graphic，页里的珊瑚、文字、简介气泡一律不动。
    /// </summary>
    void 关闭页根射线()
    {
        if (pages == null) return;

        int 关掉 = 0;
        for (int i = 0; i < pages.Length; i++)
        {
            if (pages[i] == null) continue;
            foreach (Graphic g in pages[i].GetComponents<Graphic>())
                if (g != null && g.raycastTarget) { g.raycastTarget = false; 关掉++; }
        }
        Debug.Log($"[珊瑚翻页] 页根 raycastTarget 已关闭 {关掉} 个（避免挡住按钮的悬停/点击）");
    }

    void 接页面提示()
    {
        if (页面提示 != null) return;

        页面提示 = transform.Find("提示/页面提示") as RectTransform;
        if (页面提示 == null) 页面提示 = transform.Find("页面提示") as RectTransform;
        if (页面提示 == null)
        {
            Debug.LogWarning("[珊瑚翻页] 没找到「提示/页面提示」，正立补偿与页码显示跳过");
            return;
        }

        提示文字 = 页面提示.GetComponent<TMP_Text>();
        原始提示文案 = 提示文字 != null ? 提示文字.text : null;   // 原样留一份，之后写回
        提示基准角度 = 页面提示.localEulerAngles.z;

        var 数字 = new List<Transform>();
        for (int i = 1; i <= 8; i++)
        {
            Transform t = 页面提示.Find(i.ToString());
            if (t != null) 数字.Add(t);
        }
        数字节点 = 数字.ToArray();

        Debug.Log($"[珊瑚翻页] 页面提示已接上：文字={(提示文字 != null ? "有" : "无")}" +
                  $" 数字节点={数字节点.Length} 个({string.Join("/", 数字.ConvertAll(t => t.name))})");
    }

    /// <summary>把提示切成当前页码：隐藏「点击翻页」，只亮当前页对应的数字子物体，并开始计时。</summary>
    void 刷新页码提示()
    {
        if (页面提示 == null) return;

        int 页码 = currentPageIndex + 1;

        if (!显示页码中)
        {
            显示页码中 = true;
            if (提示文字 != null) 提示文字.text = string.Empty;   // 只改显示内容，字体/字号不动
        }

        if (数字节点 != null && 数字节点.Length > 0)
        {
            for (int i = 0; i < 数字节点.Length; i++)
                if (数字节点[i] != null) 数字节点[i].gameObject.SetActive(i == currentPageIndex);
        }
        else if (提示文字 != null)
        {
            提示文字.text = 页码.ToString();   // 没有数字子物体时退回直接写页码
        }

        页码恢复时刻 = Time.unscaledTime + Mathf.Max(0.1f, 页码停留时长);   // 又翻页就重新计时

        Debug.Log($"[珊瑚翻页] 页码提示 → 「{页码}」（第 {页码} 页），{页码停留时长} 秒后恢复原提示");
    }

    /// <summary>停留时间到了：同一帧收掉所有数字、把原文案写回，不闪。</summary>
    void 检查恢复提示()
    {
        if (!显示页码中 || Time.unscaledTime < 页码恢复时刻) return;

        显示页码中 = false;

        if (数字节点 != null)
            for (int i = 0; i < 数字节点.Length; i++)
                if (数字节点[i] != null && 数字节点[i].gameObject.activeSelf)
                    数字节点[i].gameObject.SetActive(false);

        if (提示文字 != null && 原始提示文案 != null)
        {
            提示文字.text = 原始提示文案;
            Debug.Log($"[珊瑚翻页] 页码提示已恢复原文案「{原始提示文案.Replace("\n", "\\n")}」");
        }
    }

    void 收集页面()
    {
        if (页面容器 == null) return;

        var 找到 = new List<KeyValuePair<int, GameObject>>();
        foreach (Transform c in 页面容器)
        {
            Match m = 名字里的数字.Match(c.name);
            if (!m.Success) continue;
            int 序号;
            if (!int.TryParse(m.Value, out 序号)) continue;
            找到.Add(new KeyValuePair<int, GameObject>(序号, c.gameObject));
        }
        if (找到.Count == 0) return;

        // 场景里已经拖满、数量也对得上：尊重 Inspector 的顺序，不重排
        if (pages != null && pages.Length == 找到.Count)
        {
            bool 全有效 = true;
            for (int i = 0; i < pages.Length; i++)
                if (pages[i] == null) { 全有效 = false; break; }
            if (全有效) { 关闭页根射线(); return; }
        }

        找到.Sort((a, b) => a.Key.CompareTo(b.Key));
        pages = new GameObject[找到.Count];
        for (int i = 0; i < 找到.Count; i++) pages[i] = 找到[i].Value;

        关闭页根射线();
    }

    Transform 找页面容器()
    {
        Transform 父 = transform.parent;
        if (父 == null) return null;

        Transform 容器 = 父.Find("PageContainer");
        if (容器 == null) 容器 = 父.Find("气泡");
        if (容器 == null)
        {
            // 老布局兜底：父级下第一个不是按钮自己的子物体
            for (int i = 0; i < 父.childCount; i++)
            {
                Transform c = 父.GetChild(i);
                if (c == transform) continue;
                容器 = c;
                break;
            }
        }
        return 容器;
    }

    void ShowCurrentPage()
    {
        if (pages == null || pages.Length == 0) return;
        if (currentPageIndex < 0 || currentPageIndex >= pages.Length) currentPageIndex = 0;

        for (int i = 0; i < pages.Length; i++)
            if (pages[i] != null) pages[i].SetActive(i == currentPageIndex);
    }

    // ==================== 点击诊断 ====================

    /// <summary>
    /// 点在气泡范围内却一个都没命中 → 说明射线链路仍然断着（没 Raycaster / 被 CanvasGroup 挡住 / 输入没到）。
    /// 只在“确实点在气泡矩形内且转盘一个都没命中”时打一条，避免刷屏。
    /// </summary>
    void 诊断空点()
    {
        if (页面容器 == null) return;
        if (!Input.GetMouseButtonDown(0)) return;
        if (Time.frameCount - 上次空点日志帧 < 30) return;

        var rt = 页面容器 as RectTransform;
        if (rt == null) return;

        Vector2 pos = DesktopWindowController.ScreenToRenderTexturePoint(Input.mousePosition);
        if (!RectTransformUtility.RectangleContainsScreenPoint(rt, pos, null)) return;

        var 命中 = 取命中(Input.mousePosition);
        for (int i = 0; i < 命中.Count; i++)
        {
            var go = 命中[i].gameObject;
            if (go != null && go.transform.IsChildOf(页面容器)) return;   // 命中了转盘里的东西，正常
        }

        上次空点日志帧 = Time.frameCount;
        Debug.LogWarning($"[珊瑚翻页] 点在气泡范围内但射线一个都没命中（rpos={pos}）→ {链路(命中)}");
    }

    void 记录点击诊断(string 来源, PointerEventData e)
    {
        var 命中 = 取命中(e != null ? e.position : (Vector2)Input.mousePosition);
        Debug.Log($"[珊瑚翻页] 点击诊断({来源}) 命中 {命中.Count} 个 → {链路(命中)}");
    }

    static List<RaycastResult> 取命中(Vector2 屏幕点)
    {
        var list = new List<RaycastResult>();
        var es = EventSystem.current;
        if (es == null) return list;
        var data = new PointerEventData(es) { position = 屏幕点 };
        es.RaycastAll(data, list);
        return list;
    }

    /// <summary>命中的完整对象链（最多 6 个），带 Graphic.raycastTarget / Button.interactable / CanvasGroup.blocksRaycasts。</summary>
    static string 链路(List<RaycastResult> list)
    {
        if (list == null || list.Count == 0) return "无";

        var sb = new StringBuilder();
        for (int i = 0; i < list.Count && i < 6; i++)
        {
            var go = list[i].gameObject;
            if (go == null) continue;
            if (sb.Length > 0) sb.Append(" | ");

            var g = go.GetComponent<Graphic>();
            var btn = go.GetComponent<Button>();
            var cg = go.GetComponent<CanvasGroup>();

            sb.Append(路径(go.transform));
            sb.Append("{raycast=");
            sb.Append(g != null ? (g.raycastTarget ? "1" : "0") : "-");
            sb.Append(" button=");
            sb.Append(btn != null ? (btn.interactable ? "1" : "0") : "-");
            if (cg != null)
            {
                sb.Append(" blocksRaycasts=");
                sb.Append(cg.blocksRaycasts ? "1" : "0");
            }
            sb.Append(" module=");
            sb.Append(list[i].module != null ? list[i].module.GetType().Name : "-");
            sb.Append('}');
        }
        return sb.ToString();
    }

    static string 路径(Transform t)
    {
        var sb = new StringBuilder();
        int depth = 0;
        for (Transform p = t; p != null && depth < 5; p = p.parent, depth++)
        {
            if (sb.Length > 0) sb.Insert(0, '/');
            sb.Insert(0, p.name);
        }
        return sb.ToString();
    }
}

/// <summary>
/// 挂在「气泡」（转盘圆环底图）上：点在圆环空白/背景 → 翻页。
/// 「空白」= 最上层命中的是气泡本身、或某一页的页根（1页…8页 这一层整块透明底）；
/// 点在珊瑚格子、珊瑚简介气泡、页根下面的其它子物体上时直接放行，不抢它们的点击与悬停。
/// </summary>
public class 气泡空白点击 : MonoBehaviour, IPointerClickHandler
{
    public PageTurner 翻页;

    public void OnPointerClick(PointerEventData eventData)
    {
        if (翻页 == null) return;

        GameObject 命中 = eventData.pointerCurrentRaycast.gameObject;
        if (!翻页.是空白点击目标(命中)) return;   // 点在珊瑚/简介/按钮上：让给它们自己

        翻页.点中气泡(命中 != null ? 命中.name : "气泡");
    }
}
