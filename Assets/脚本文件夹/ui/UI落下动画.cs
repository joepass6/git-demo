using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 共用的 UI 进出场动效，两套：
///
/// A. 整体上下滑（鱼图鉴、交换宝）
///    打开：UI落下动画.Play(rt)                  从原位置上方（自身高度 × 0.6）落到原位置，alpha 0→1，0.30s，末端微回弹
///    关闭：UI落下动画.收起(rt, () => 隐藏)       往上滑出同样高度，alpha 1→0，0.24s，结束先精确还原再回调
///
/// B. 顶部向下展开（设置页）
///    打开：UI落下动画.展开(rt)                   pivot 临时移到顶边（补偿位置，视觉不跳），localScale.y 0→1，0.28s
///    关闭：UI落下动画.折叠(rt, () => 隐藏)       localScale.y 1→0 收回顶部，0.24s，结束还原 scale/pivot/位置再回调
///
/// 与 HoverTooltip 的关系：这三处的父级按钮都挂了 HoverTooltip，它会改直接子级的
/// localPosition / localScale（= 之前交换宝被甩偏的原因）。所以开播时把目标登记进
/// HoverTooltip.动画接管子级，结束时移除；登记期间 HoverTooltip 跳过这一个子级，其余不变。
///
/// 共同约定：
/// 1. 基准值只在第一次播时记录，动画期间绝不重新采样；重复触发只是回到同一起点，不叠加。
/// 2. 结束时精确还原位置 / 缩放 / pivot / 透明度，之后不再写任何属性，不影响后续交互。
/// 3. 只用 Time.unscaledDeltaTime 驱动，暂停（timeScale=0）时也照常播。
/// 4. 透明度用运行时补挂的 CanvasGroup（alpha 1 时无副作用），全程不碰 interactable / blocksRaycasts，动画期间点击照常。
/// 5. 开关：<see cref="启用"/> 总管两套；<see cref="启用展开动效"/> 只关设置页那套展开。
/// </summary>
public class UI落下动画 : MonoBehaviour
{
    // ==================== 总开关与参数 ====================

    /// <summary>总开关。改成 false 就完全关闭整套动效（不改位置/缩放/透明度，关闭立即生效）。</summary>
    public const bool 启用 = true;

    /// <summary>只关「设置页展开/折叠」这一套（下落/收起仍然生效）。</summary>
    public const bool 启用展开动效 = true;

    /// <summary>落下的默认时长（秒）。区间 0.25~0.35。</summary>
    public const float 默认时长 = 0.30f;

    /// <summary>翻页/换宝物时的落下时长。</summary>
    public const float 翻页时长 = 0.26f;

    /// <summary>收起的默认时长（秒）。区间 0.22~0.28。</summary>
    public const float 收起时长 = 0.24f;

    /// <summary>设置页从顶部向下展开的时长（秒）。</summary>
    public const float 展开时长 = 0.28f;

    /// <summary>设置页向上折叠收起的时长（秒）。</summary>
    public const float 折叠时长 = 0.24f;

    /// <summary>位移系数：落下/收起高度 = 目标高度 × 这个系数（0.5~0.7）。</summary>
    public const float 位移系数 = 0.6f;

    public const float 位移下限 = 40f;
    public const float 位移上限 = 600f;

    // ==================== 内部状态 ====================

    enum 类型 { 下落, 收起, 展开, 折叠 }

    class 播放项
    {
        public RectTransform 目标;
        public CanvasGroup 组;
        public bool 动画透明度;    // 原本 alpha>=1 才动透明度，避免抢别人设计的淡入淡出
        public float 基准透明度;
        public 类型 类型;

        // 下落 / 收起
        public Vector2 基准位置;   // 静止位置（下落=设计值），只在首次采样
        public float 位移;
        public float 时长;
        public float 已播;
        public Vector2 起点位置;   // 收起用
        public float 起点透明度;

        // 展开 / 折叠
        public Vector2 原位置;
        public Vector3 原缩放;
        public Vector2 原pivot;
        public Vector2 顶部位置;   // pivot 挪到顶边后的补偿位置
        public float 起点比例;     // 打断时从当前缩放比例接着播

        public System.Action 回调;  // 收起/折叠结束时执行一次；被打断就丢弃
    }

    static readonly List<播放项> 播放中 = new List<播放项>();
    static UI落下动画 驱动器;

    /// <summary>被临时停用的父级悬停组件（动画期间单写手，结束后原样恢复）</summary>
    class 暂停的悬停
    {
        public HoverTooltip 组件;
        public bool 原启用;
        public bool 原悬停;
    }

    static readonly Dictionary<RectTransform, 暂停的悬停> 父级悬停 = new Dictionary<RectTransform, 暂停的悬停>();

    // ==================== 对外接口 ====================

    /// <summary>打开：从上方落到原位。正在收起/折叠的目标会被打断，按固定基准重新落。</summary>
    public static void Play(RectTransform 目标, float 时长 = 默认时长, float 位移 = -1f)
    {
        if (!启用 || 目标 == null) return;
        if (!目标.gameObject.activeInHierarchy) return;

        播放项 项 = 查找(目标);
        if (项 == null) 项 = 新建项(目标);
        else if (项.类型 == 类型.展开 || 项.类型 == 类型.折叠)
        {
            // 展开/折叠进行中又要下落：先还原 scale/pivot，再按静止基准落
            项.回调 = null;
            恢复原状(项);
            项.基准位置 = 目标.anchoredPosition;
        }

        项.类型 = 类型.下落;
        项.回调 = null;
        项.时长 = Mathf.Max(0.01f, 时长);
        项.位移 = 位移 > 0f ? 位移 : 求落下高度(目标);
        项.已播 = 0f;

        确保驱动器();
        应用下落(项, 0f);
    }

    /// <summary>
    /// 关闭：往上滑出收起。结束先精确还原基准位置/透明度，再执行一次回调。
    /// 返回 false 表示没播（动效关闭 / 目标为空 / 未激活），调用方应立刻按老方式隐藏。
    /// </summary>
    public static bool 收起(RectTransform 目标, System.Action 回调 = null, float 时长 = 收起时长)
    {
        if (!启用 || 目标 == null) return false;
        if (!目标.gameObject.activeInHierarchy) return false;

        播放项 项 = 查找(目标);
        if (项 != null && (项.类型 == 类型.展开 || 项.类型 == 类型.折叠))
        {
            项.回调 = null;
            恢复原状(项);
            播放中.Remove(项);
            项 = null;
        }
        if (项 == null)
        {
            确保打断器(目标);
            项 = 新建项(目标);
        }

        项.类型 = 类型.收起;
        项.回调 = 回调;                       // 只保留最新一次收起的回调
        项.起点位置 = 目标.anchoredPosition;   // 从“现在的位置”往上走（可能是下落播到一半）
        项.起点透明度 = 项.组 != null ? 项.组.alpha : 1f;
        项.时长 = Mathf.Max(0.01f, 时长);
        if (项.位移 <= 0f) 项.位移 = 求落下高度(目标);
        项.已播 = 0f;

        确保驱动器();
        应用收起(项, 0f);
        return true;
    }

    /// <summary>
    /// 打开：从顶部向下展开（pivot 临时挪到顶边并补偿位置，视觉上的顶边不动）。
    /// 返回 false 表示没播，调用方不必额外处理。
    /// </summary>
    public static bool 展开(RectTransform 目标)
    {
        if (!启用 || !启用展开动效 || 目标 == null) return false;
        if (!目标.gameObject.activeInHierarchy) return false;

        播放项 项 = 查找(目标);

        if (项 != null && (项.类型 == 类型.展开 || 项.类型 == 类型.折叠))
        {
            // 展开/折叠中途被打断：沿用第一次记下的 pivot/缩放，从当前比例接着展开
            项.类型 = 类型.展开;
            项.回调 = null;
            项.起点比例 = 当前缩放比例(项);
            项.起点透明度 = 项.组 != null ? 项.组.alpha : 1f;
            项.时长 = Mathf.Max(0.01f, 展开时长 * Mathf.Clamp01(1f - 项.起点比例));
            项.已播 = 0f;

            确保驱动器();
            应用展开(项, 0f);
            return true;
        }

        // 首次展开，或正在下落/收起：先把旧动效归位，再按静止态重新记基准
        if (项 != null)
        {
            项.回调 = null;
            恢复原状(项);
            播放中.Remove(项);
        }

        确保打断器(目标);
        var 新 = 新建项(目标);
        新.类型 = 类型.展开;
        新.原pivot = 目标.pivot;
        新.原位置 = 目标.anchoredPosition;
        新.原缩放 = 目标.localScale;
        新.顶部位置 = 新.原位置 + new Vector2(0f, (1f - 新.原pivot.y) * 目标.rect.height);
        新.起点比例 = 0f;
        新.起点透明度 = 0f;
        新.时长 = Mathf.Max(0.01f, 展开时长);
        新.已播 = 0f;

        // 顶部对齐：pivot 挪到顶边并补偿位置（矩形视觉位置不变），从这里往下长出来
        if (新.原pivot.y < 0.999f)
        {
            目标.pivot = new Vector2(新.原pivot.x, 1f);
            目标.anchoredPosition = 新.顶部位置;
        }

        确保驱动器();
        应用展开(新, 0f);
        return true;
    }

    /// <summary>
    /// 关闭：把展开的页面朝顶部折叠收回。结束先还原 scale/pivot/位置/透明度，再执行一次回调。
    /// 返回 false 表示没播，调用方应立刻按老方式隐藏。
    /// </summary>
    public static bool 折叠(RectTransform 目标, System.Action 回调 = null)
    {
        if (!启用 || !启用展开动效 || 目标 == null) return false;
        if (!目标.gameObject.activeInHierarchy) return false;

        播放项 项 = 查找(目标);

        if (项 == null || (项.类型 != 类型.展开 && 项.类型 != 类型.折叠))
        {
            if (项 != null)
            {
                // 正在下落/收起：先归位，再按静止态折叠
                项.回调 = null;
                恢复原状(项);
                播放中.Remove(项);
            }
            确保打断器(目标);
            项 = 新建项(目标);
            项.原pivot = 目标.pivot;
            项.原位置 = 目标.anchoredPosition;
            项.原缩放 = 目标.localScale;
            项.顶部位置 = 项.原位置 + new Vector2(0f, (1f - 项.原pivot.y) * 目标.rect.height);
        }

        项.类型 = 类型.折叠;
        项.回调 = 回调;
        项.起点透明度 = 项.组 != null ? 项.组.alpha : 1f;
        项.起点比例 = 当前缩放比例(项);
        项.时长 = Mathf.Max(0.01f, 折叠时长 * Mathf.Clamp01(项.起点比例));
        项.已播 = 0f;

        if (项.原pivot.y < 0.999f)
        {
            目标.pivot = new Vector2(项.原pivot.x, 1f);
            目标.anchoredPosition = 项.顶部位置;
        }

        确保驱动器();
        应用折叠(项, 0f);
        return true;
    }

    /// <summary>
    /// 立刻结束「打开类」动效（下落/展开）并精确归位。给需要在同一物体上播其它位移动效的地方用。
    /// 收起/折叠不在这里结束，免得把“关闭”吞掉。
    /// </summary>
    public static void 停止(RectTransform 目标)
    {
        if (目标 == null) return;
        for (int i = 播放中.Count - 1; i >= 0; i--)
        {
            var 项 = 播放中[i];
            if (项.目标 != 目标) continue;
            if (项.类型 == 类型.收起 || 项.类型 == 类型.折叠) continue;
            收尾(项);
            播放中.RemoveAt(i);
        }
    }

    /// <summary>取消还没结束的关闭动效（收起/折叠），丢弃回调并精确归位。目标被重新激活时由打断器调用。</summary>
    public static void 取消收起(RectTransform 目标)
    {
        if (目标 == null) return;
        for (int i = 播放中.Count - 1; i >= 0; i--)
        {
            var 项 = 播放中[i];
            if (项.目标 != 目标) continue;
            if (项.类型 != 类型.收起 && 项.类型 != 类型.折叠) continue;
            项.回调 = null;   // 已经重新打开了：绝不能再执行“隐藏”
            恢复原状(项);
            HoverTooltip.动画接管子级.Remove(项.目标);
            父级悬停交还(项.目标);
            播放中.RemoveAt(i);
        }
    }

    /// <summary>当前是否正在给这个物体播动效（给外部脚本判断要不要让路）。</summary>
    public static bool 正在播放(RectTransform 目标)
    {
        return 目标 != null && 查找(目标) != null;
    }

    // ==================== 内部实现 ====================

    static 播放项 查找(RectTransform 目标)
    {
        for (int i = 0; i < 播放中.Count; i++)
            if (播放中[i].目标 == 目标) return 播放中[i];
        return null;
    }

    static 播放项 新建项(RectTransform 目标)
    {
        // 先让父级 HoverTooltip 停手并把缩放的子级还原成设计值，再读基准 —— 否则读到的是被 1.1 倍缩放污染的值
        父级悬停让路(目标);

        var 项 = new 播放项();
        项.目标 = 目标;
        项.基准位置 = 目标.anchoredPosition;   // 只读场景里的原始锚点位置，只在首次采样
        项.组 = 目标.GetComponent<CanvasGroup>();
        if (项.组 == null) 项.组 = 目标.gameObject.AddComponent<CanvasGroup>();   // 运行时补挂，不动预制体
        项.基准透明度 = 项.组.alpha;
        项.动画透明度 = 项.基准透明度 >= 0.999f;
        播放中.Add(项);

        // 兜底：父级没有 HoverTooltip 或别的悬停实例时，至少让“钉住子级”逻辑跳过这一个子级
        HoverTooltip.动画接管子级.Add(目标);
        return 项;
    }

    /// <summary>
    /// 动画开始前：把“直接父级”上的 HoverTooltip 停用（先还原成设计值）。
    /// 只认 parent.GetComponent，不认识更上层的实例，避免误停别的按钮。
    /// </summary>
    static void 父级悬停让路(RectTransform 目标)
    {
        if (目标 == null) return;
        if (父级悬停.ContainsKey(目标)) return;   // 之前已接管，保持停用即可

        Transform 父 = 目标.parent;
        if (父 == null) return;
        HoverTooltip ht = 父.GetComponent<HoverTooltip>();
        if (ht == null) return;

        var 记录 = new 暂停的悬停 { 组件 = ht, 原启用 = ht.enabled, 原悬停 = ht.IsHoveringNow };
        ht.交还控制权();          // 还原成设计值 + 结束悬停状态 + enabled=false
        父级悬停[目标] = 记录;
    }

    /// <summary>动画结束后：把父级 HoverTooltip 恢复成动画前的启用/悬停状态。</summary>
    static void 父级悬停交还(RectTransform 目标)
    {
        if (目标 == null) return;
        暂停的悬停 记录;
        if (!父级悬停.TryGetValue(目标, out 记录)) return;
        父级悬停.Remove(目标);
        if (记录.组件 != null) 记录.组件.恢复控制权(记录.原启用, 记录.原悬停);
    }

    static float 当前缩放比例(播放项 项)
    {
        if (项.目标 == null) return 0f;
        if (项.原缩放.y <= 0.0001f) return 0f;
        return Mathf.Clamp01(项.目标.localScale.y / 项.原缩放.y);
    }

    static void 确保打断器(RectTransform 目标)
    {
        if (目标.GetComponent<UI收起打断器>() == null)
            目标.gameObject.AddComponent<UI收起打断器>();
    }

    static void 确保驱动器()
    {
        if (驱动器 != null) { 驱动器.enabled = true; return; }

        var go = new GameObject("[UI落下动画]");
        go.hideFlags = HideFlags.HideInHierarchy;
        驱动器 = go.AddComponent<UI落下动画>();
    }

    void Update()
    {
        // 不受 timeScale / 暂停影响
        float dt = Time.unscaledDeltaTime;

        // while 遍历：收尾回调里可能开关面板（进而增删列表），先摘再回调就不会打乱遍历
        int i = 0;
        while (i < 播放中.Count)
        {
            播放项 项 = 播放中[i];
            if (项.目标 == null) { 播放中.RemoveAt(i); continue; }

            项.已播 += dt;
            float k = Mathf.Clamp01(项.已播 / 项.时长);

            switch (项.类型)
            {
                case 类型.下落: 应用下落(项, k); break;
                case 类型.收起: 应用收起(项, k); break;
                case 类型.展开: 应用展开(项, k); break;
                case 类型.折叠: 应用折叠(项, k); break;
            }

            if (k >= 1f)
            {
                播放中.RemoveAt(i);
                收尾(项);
                continue;
            }
            i++;
        }

        if (播放中.Count == 0) enabled = false;
    }

    // ---------- 下落 ----------
    static void 应用下落(播放项 项, float k)
    {
        if (项.目标 == null) return;

        float e = 回弹缓出(k);
        项.目标.anchoredPosition = 项.基准位置 + new Vector2(0f, 项.位移 * (1f - e));

        if (项.组 != null && 项.动画透明度)
        {
            float a = Mathf.Clamp01(k * 1.6f);
            项.组.alpha = 1f - (1f - a) * (1f - a);
        }
    }

    // ---------- 收起 ----------
    static void 应用收起(播放项 项, float k)
    {
        if (项.目标 == null) return;

        float e = k * k * (3f - 2f * k);
        项.目标.anchoredPosition = Vector2.Lerp(项.起点位置, 项.基准位置 + new Vector2(0f, 项.位移), e);

        if (项.组 != null && 项.动画透明度)
            项.组.alpha = Mathf.Lerp(项.起点透明度, 0f, e);
    }

    // ---------- 展开（顶部向下） ----------
    static void 应用展开(播放项 项, float k)
    {
        if (项.目标 == null) return;

        float e = 1f - Mathf.Pow(1f - k, 3f);   // 缓出：先快后稳
        float 比例 = Mathf.Lerp(项.起点比例, 1f, e);
        项.目标.localScale = new Vector3(项.原缩放.x, 项.原缩放.y * Mathf.Max(0.0001f, 比例), 项.原缩放.z);

        if (项.组 != null && 项.动画透明度)
        {
            float a = Mathf.Clamp01(k * 1.6f);
            项.组.alpha = Mathf.Lerp(项.起点透明度, 1f, 1f - (1f - a) * (1f - a));
        }
    }

    // ---------- 折叠（收回到顶部） ----------
    static void 应用折叠(播放项 项, float k)
    {
        if (项.目标 == null) return;

        float e = k * k * (3f - 2f * k);
        float 比例 = Mathf.Lerp(项.起点比例, 0f, e);
        项.目标.localScale = new Vector3(项.原缩放.x, 项.原缩放.y * Mathf.Max(0f, 比例), 项.原缩放.z);

        if (项.组 != null && 项.动画透明度)
            项.组.alpha = Mathf.Lerp(项.起点透明度, 0f, e);
    }

    /// <summary>无条件精确写回最初记录的位置/缩放/pivot/alpha，再执行一次回调（绝不采纳“当前值”）。</summary>
    static void 收尾(播放项 项)
    {
        if (项.目标 != null) 恢复原状(项);
        if (项.目标 != null) HoverTooltip.动画接管子级.Remove(项.目标);
        父级悬停交还(项.目标);   // 交还父级悬停组件（先归位、再交还，父级不会把我们写的位置改掉）

        System.Action 回调 = 项.回调;
        项.回调 = null;
        if (回调 != null) 回调();
    }

    /// <summary>把动效改过的属性精确还原到静止态。</summary>
    static void 恢复原状(播放项 项)
    {
        if (项.目标 == null) return;

        if (项.类型 == 类型.展开 || 项.类型 == 类型.折叠)
        {
            项.目标.localScale = 项.原缩放;
            项.目标.pivot = 项.原pivot;
            项.目标.anchoredPosition = 项.原位置;
        }
        else 项.目标.anchoredPosition = 项.基准位置;

        if (项.组 != null && 项.动画透明度) 项.组.alpha = 项.基准透明度;
    }

    static float 求落下高度(RectTransform 目标)
    {
        // 自身高度优先；「容器」这类只是 100×100 的空锚点（真正大小在页面子物体上），
        // 取子物体里最高的那个，落下来才看得出距离。
        float 高 = 目标.rect.height;
        for (int i = 0; i < 目标.childCount; i++)
        {
            var 子 = 目标.GetChild(i) as RectTransform;
            if (子 == null) continue;
            if (子.rect.height > 高) 高 = 子.rect.height;
        }

        if (高 <= 1f)
        {
            var 父 = 目标.parent as RectTransform;
            if (父 != null) 高 = 父.rect.height * 0.5f;   // 还没布局时的兜底
        }
        if (高 <= 1f) 高 = 120f;

        return Mathf.Clamp(高 * 位移系数, 位移下限, 位移上限);
    }

    /// <summary>
    /// Back-Out 缓动，回弹幅度比标准 1.70158 小很多：途中最多过冲约 4%，只带回“一点点”回弹。
    /// f(0)=0，f(1)=1。
    /// </summary>
    static float 回弹缓出(float t)
    {
        const float c1 = 1.06f;
        const float c3 = c1 + 1f;
        float u = t - 1f;
        return 1f + c3 * u * u * u + c1 * u * u;
    }
}

/// <summary>
/// 内部辅助：运行时挂在「收起/折叠过」的目标上。目标一旦被重新激活（= 又打开了），
/// 立刻取消还没结束的关闭动效并丢弃它的隐藏回调，避免延迟的隐藏把刚打开的面板关掉。
/// 不需要手动挂在场景/预制体上。
/// </summary>
public class UI收起打断器 : MonoBehaviour
{
    void OnEnable()
    {
        UI落下动画.取消收起(transform as RectTransform);
    }
}
