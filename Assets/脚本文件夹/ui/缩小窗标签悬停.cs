using UnityEngine;

/// <summary>
/// 缩小窗按钮的悬浮文字标签：默认隐藏（CanvasGroup.alpha = 0），
/// 鼠标移进所属按钮时显示、移出时隐藏。
///
/// 由 DesktopWindowController 在运行时按名字找到标签节点后 AddComponent 装配，不改场景。
/// 只改 alpha，不 SetActive：
///   · 文字节点保持激活，LocalizedText 的注册/翻译、
///     「规整按钮文字」的断行排版都按原顺序执行，不会被悬停显示打断；
///   · 位置/尺寸/字号/字体/对齐一概不碰。
/// </summary>
[DisallowMultipleComponent]
public class 缩小窗标签悬停 : MonoBehaviour
{
    HoverTooltip 所属按钮;
    CanvasGroup 组;

    /// <summary>当前处于启用状态的实例；窗口显隐切换时统一复位用。</summary>
    static readonly System.Collections.Generic.List<缩小窗标签悬停> 全部 =
        new System.Collections.Generic.List<缩小窗标签悬停>();

    /// <summary>装配：按钮 = 这个标签所属按钮上的 HoverTooltip。</summary>
    public void 初始化(HoverTooltip 按钮)
    {
        所属按钮 = 按钮;
        确保组();
        隐藏();
    }

    void 确保组()
    {
        if (组 == null) 组 = GetComponent<CanvasGroup>();
        if (组 == null) 组 = gameObject.AddComponent<CanvasGroup>();
        组.blocksRaycasts = false;   // 标签只是提示，不参与点击
        组.interactable = false;
    }

    void OnEnable()
    {
        if (!全部.Contains(this)) 全部.Add(this);
        // 先订阅再隐藏：缩小时重新打开的那一帧就能正常接收新的悬停
        HoverTooltip.OnHoverEnter += 悬停进入;
        HoverTooltip.OnHoverExit += 悬停离开;
        if (所属按钮 == null) 所属按钮 = GetComponentInParent<HoverTooltip>();
        确保组();
        隐藏();   // 每次重新打开缩小窗 / 从挂坠切回来，都从「不显示」开始
    }

    void OnDisable()
    {
        全部.Remove(this);
        HoverTooltip.OnHoverEnter -= 悬停进入;
        HoverTooltip.OnHoverExit -= 悬停离开;
    }

    void 悬停进入(HoverTooltip 效果)
    {
        if (效果 != null && 效果 == 所属按钮) 显示();
    }

    void 悬停离开(HoverTooltip 效果)
    {
        if (效果 != null && 效果 == 所属按钮) 隐藏();
    }

    void 显示() { if (组 != null) 组.alpha = 1f; }
    void 隐藏() { if (组 != null) 组.alpha = 0f; }

    /// <summary>统一复位：所有标签立刻隐藏（不改位置/尺寸，也不改悬停判定本身）。</summary>
    public static void 全部复位()
    {
        for (int i = 全部.Count - 1; i >= 0; i--)
        {
            var t = 全部[i];
            if (t == null) { 全部.RemoveAt(i); continue; }
            t.隐藏();
        }
    }
}
