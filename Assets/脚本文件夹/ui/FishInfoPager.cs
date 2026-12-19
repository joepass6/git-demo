using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 纯按钮翻页。挂在容器物体上，子物体名字含数字的就当页面（如 "1页"、"2页"），
/// 按名字里的数字排序；按钮叫"上一个"/"下一个"自动绑定；没数字的子物体（如"放置信息"、按钮自身）会被跳过。
/// 到边界按钮自动禁用，不循环。
/// </summary>
public class FishInfoPager : MonoBehaviour
{
    [Tooltip("按顺序填写页面，留空则自动按子物体名字里的数字排序")]
    public GameObject[] pages;

    [Tooltip("上一页按钮，留空自动找子节点'上一个'")]
    public Button prevButton;

    [Tooltip("下一页按钮，留空自动找子节点'下一个'")]
    public Button nextButton;

    [Tooltip("循环翻页：到最后一页点下一页回到第一页，第一页点上一页到最后一页")]
    public bool loop = true;

    [Tooltip("关闭按钮：留空自动找子节点“关闭按钮”。点击后隐藏本容器（= 关闭整个图鉴，和再点一次“鱼图鉴”徽章等价）")]
    public Button closeButton;

    static readonly Regex NumberInName = new Regex(@"\d+", RegexOptions.Compiled);

    int currentIndex;

    // 打开面板这一帧：整块（容器）下落，页面本身不再单独下落，避免位移叠加
    bool 打开中;

    void Awake()
    {
        CollectPages();
        FindButtons();
    }

    void OnEnable()
    {
        CollectPages();
        FindButtons();

        打开中 = true;
        ShowCurrent();
        打开中 = false;

        // 打开鱼图鉴：整块「容器」从上方落下来
        UI落下动画.Play(transform as RectTransform);
    }

    void CollectPages()
    {
        if (pages != null && pages.Length > 0) return;

        var found = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, GameObject>>();
        foreach (Transform c in transform)
        {
            Match m = NumberInName.Match(c.name);
            if (!m.Success) continue;
            int num = int.Parse(m.Value);
            found.Add(new System.Collections.Generic.KeyValuePair<int, GameObject>(num, c.gameObject));
        }
        found.Sort((a, b) => a.Key.CompareTo(b.Key));

        pages = new GameObject[found.Count];
        for (int i = 0; i < found.Count; i++) pages[i] = found[i].Value;
        currentIndex = 0;
    }

    void FindButtons()
    {
        if (prevButton == null) prevButton = FindDeep(transform, "上一个")?.GetComponent<Button>();
        if (nextButton == null) nextButton = FindDeep(transform, "下一个")?.GetComponent<Button>();
        if (closeButton == null) closeButton = FindDeep(transform, "关闭按钮")?.GetComponent<Button>();

        if (prevButton != null)
        {
            prevButton.onClick.RemoveListener(PrevPage);
            prevButton.onClick.AddListener(PrevPage);
        }
        if (nextButton != null)
        {
            nextButton.onClick.RemoveListener(NextPage);
            nextButton.onClick.AddListener(NextPage);
        }
        if (closeButton != null)
        {
            // 只摘掉/重挂自己这一条，不用 RemoveAllListeners，保留按钮音效等其它回调
            closeButton.onClick.RemoveListener(ClosePanel);
            closeButton.onClick.AddListener(ClosePanel);
        }
    }

    /// <summary>关闭图鉴：隐藏本组件所在的「容器」。与再点一次「鱼图鉴」徽章（LocalTimeManager 的 targetObject）结果一致。</summary>
    public void ClosePanel()
    {
        // 先向上收起淡出，动画结束再隐藏；没播成（动效关闭/未激活）就按老方式立刻隐藏
        if (UI落下动画.收起(transform as RectTransform, () => gameObject.SetActive(false))) return;
        gameObject.SetActive(false);
    }

    Transform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        foreach (Transform c in root)
        {
            Transform hit = FindDeep(c, name);
            if (hit != null) return hit;
        }
        return null;
    }

    public void RefreshAndFlipToFirst()
    {
        CollectPages();
        FindButtons();
        ShowCurrent();
    }

    public void PrevPage()
    {
        if (pages == null || pages.Length == 0) return;
        if (loop)
            currentIndex = (currentIndex - 1 + pages.Length) % pages.Length;
        else
        {
            if (currentIndex <= 0) return;
            currentIndex--;
        }
        ShowCurrent();
    }

    public void NextPage()
    {
        if (pages == null || pages.Length == 0) return;
        if (loop)
            currentIndex = (currentIndex + 1) % pages.Length;
        else
        {
            if (currentIndex >= pages.Length - 1) return;
            currentIndex++;
        }
        ShowCurrent();
    }

    void ShowCurrent()
    {
        if (pages == null) return;
        for (int i = 0; i < pages.Length; i++)
        {
            if (pages[i] != null) pages[i].SetActive(i == currentIndex);
        }

        // 图鉴条目挂在场景里默认 inactive 的「容器」上，页面被翻出来时不会触发它们的 OnEnable；
        // 之前只有「该鱼本次生成」或「鼠标悬停该格」才会刷新颜色，
        // 结果是上次会话解锁、本次还没生成过的鱼打开图鉴仍是场景默认的黑色。
        // 这里在翻开页面（含打开图鉴时的首次显示）时主动刷新当前页全部条目。
        if (currentIndex >= 0 && currentIndex < pages.Length && pages[currentIndex] != null)
        {
            foreach (var journal in pages[currentIndex].GetComponentsInChildren<FishJournalPage>(true))
            {
                if (journal != null) journal.Refresh();
            }

            // 翻页：新页也从上方落下来（打开时已在整块下落，这里跳过）
            if (!打开中)
                UI落下动画.Play(pages[currentIndex].transform as RectTransform, UI落下动画.翻页时长);
        }

        if (prevButton != null) prevButton.interactable = loop || currentIndex > 0;
        if (nextButton != null) nextButton.interactable = loop || currentIndex < pages.Length - 1;
    }
}
