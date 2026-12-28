using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 宝物栏里单个宝物槽的「拿起」入口。
/// 拖动方式和 珊瑚放置(DragAndPlaceSystem) 保持一致：
/// 不依赖 UI 事件接口，用 Input + 矩形命中判定（同一套 RenderTexture 坐标换算），
/// 由这里发起 BeginDrag / 拖动中 Drag / 松手 EndDrag，具体落地判定交给 海神宝物系统。
/// </summary>
[DisallowMultipleComponent]
public class TreasureDraggable : MonoBehaviour
{
    public TreasureId id = TreasureId.无;

    SeaGodTreasureSystem system;
    RectTransform rt;
    Image icon;
    Color iconColor = Color.white;
    bool dragging;

    void Awake()
    {
        if (rt == null) rt = GetComponent<RectTransform>();
        重新取图标();
        if (icon != null) iconColor = icon.color;
    }

    public void Setup(SeaGodTreasureSystem owner, TreasureId treasureId, RectTransform rect)
    {
        system = owner;
        id = treasureId;
        if (rect != null) rt = rect;
        if (rt == null) rt = GetComponent<RectTransform>();
        重新取图标();
        if (icon != null) iconColor = icon.color;
    }

    /// <summary>取真正显示宝物的那张图：优先子物体“图标”，跳过槽位自己的底色 Image</summary>
    void 重新取图标()
    {
        icon = null;
        foreach (var img in GetComponentsInChildren<Image>(true))
        {
            if (img.gameObject == gameObject) continue;
            if (img.name == "图标") { icon = img; break; }
            if (icon == null) icon = img;
        }
    }

    /// <summary>已放置的宝物图标置灰用（不影响其它 UI 颜色）</summary>
    public void SetDim(bool on)
    {
        if (icon == null) return;
        icon.color = on
            ? new Color(iconColor.r * 0.5f, iconColor.g * 0.5f, iconColor.b * 0.5f, iconColor.a)
            : iconColor;
    }

    void Update()
    {
        if (system == null) return;

        if (!dragging)
        {
            if (Input.GetMouseButtonDown(0) && IsPointerOverThisUI())
            {
                BeginDrag();
            }
            return;
        }

        // 拖动中
        system.Drag();
        if (Input.GetMouseButtonUp(0))
        {
            EndDrag();
        }
        else if (Input.GetKeyDown(KeyCode.Escape))
        {
            system.CancelDrag();
            dragging = false;
        }
    }

    void OnDisable()
    {
        if (dragging)
        {
            if (system != null) system.CancelDrag();
            dragging = false;
        }
    }

    // ==================== 拖拽事件 ====================

    void BeginDrag()
    {
        dragging = true;
        system.BeginDrag(id);
    }

    void EndDrag()
    {
        dragging = false;
        system.EndDrag();
    }

    /// <summary>鼠标是否点中这个槽（与 珊瑚放置 同一套换算：RenderTexture 坐标 + 画布相机）</summary>
    bool IsPointerOverThisUI()
    {
        if (rt == null) rt = GetComponent<RectTransform>();
        if (rt == null) return false;

        Canvas parentCanvas = GetComponentInParent<Canvas>();
        Camera uiCam = (parentCanvas != null && parentCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            ? parentCanvas.worldCamera
            : null;

        Vector2 mousePos = DesktopWindowController.ScreenToRenderTexturePoint(Input.mousePosition);
        Vector2 localPoint;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, mousePos, uiCam, out localPoint);
        if (rt.rect.Contains(localPoint)) return true;

        // 备用：EventSystem 命中
        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            var results = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            var eventData = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
            eventData.position = Input.mousePosition;
            UnityEngine.EventSystems.EventSystem.current.RaycastAll(eventData, results);
            for (int i = 0; i < results.Count; i++)
                if (results[i].gameObject == gameObject) return true;
        }
        return false;
    }
}
