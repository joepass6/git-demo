 using System.Collections;
 using System.Collections.Generic;
 using UnityEngine;
 using UnityEngine.UI;

 public class 设置 : MonoBehaviour
 {
 public GameObject panel; // 拖入要关闭的面板
 public GameObject 分辨率; // 拖入"设置"物体

 [Header("音量 - 可选：在设置面板里放 Slider 并拖进来")]
 public Slider BGM音量滑条;
 public Slider SE音量滑条;

 [Header("窗口行为 - 可选：设置面板里放 Toggle 并拖进来")]
 public Toggle 置顶Toggle;
 public Toggle 开机自启动Toggle;
 [Tooltip("控制神明显隐的 Toggle；留空则按名字（含\"神明\"）自动查找")]
 public Toggle 神明Toggle;

 [Header("窗口控制器")]
 public DesktopWindowController windowController;

 [Header("关闭设置菜单时一并收起的补充子页面（可选；语言选择/教程/名单会自动处理）")]
 public GameObject[] 关闭时一并收起;

 // 社区页面平台按钮：运行时按子物体名字绑定，不改场景里的 Button 持久化事件。
 // QQ群保持场景里已有的「Click_加qq玩家群」绑定，这里不碰；文字/感谢名单不是外链，跳过。
 // tiktok 按钮对应抖音主页（账号 Planb工作室，抖音号 33260953097）。
 static readonly Dictionary<string, string> 社区平台链接 = new Dictionary<string, string>
 {
     { "x", "https://x.com/j0jfxz" },
     { "小红书", "https://www.xiaohongshu.com/user/profile/67159998000000001d023cd0" },
     { "discord", "https://discord.gg/nRAEPQ5deu" },
     { "youtobe", "https://www.youtube.com/channel/UCH1YqAp_AwhZ_dCBQCwejfw" },
     { "bilibili", "https://space.bilibili.com/3747563377265739" },
     { "tiktok", "https://www.douyin.com/user/MS4wLjABAAAA9SmrHy7aVq7Q5CSULBE2YVKPtJ1TzJJl3wJ8gQgTekZ6TCpht-9LOtfkdVmAuGyz" },
     { "微博", "https://weibo.com/u/6271538685" },
 };

 void Awake()
 {
     BindCommunityButtons();
     // 窗口行为开关（置顶）不能等 AudioManager 初始化：以前绑定写在 Start 里、
     // 而 Start 第一行就在等 AudioManager，一旦音乐系统没起来，置顶开关点了就没反应。
     BindWindowToggles();
 }

 void BindCommunityButtons()
 {
     Transform 社区页面 = FindChildByName(transform, "社区页面");
     if (社区页面 == null)
     {
         Debug.LogWarning("[设置] 没找到「社区页面」，社区平台按钮未绑定");
         return;
     }

     foreach (var kv in 社区平台链接)
     {
         Transform child = 社区页面.Find(kv.Key);
         if (child == null)
         {
             Debug.LogWarning($"[设置] 社区页面里没找到「{kv.Key}」");
             continue;
         }

         Button button = child.GetComponent<Button>();
         if (button == null)
         {
             Debug.LogWarning($"[设置] 「{kv.Key}」上没有 Button 组件");
             continue;
         }

         string url = kv.Value;
         button.onClick.RemoveAllListeners();
         button.onClick.AddListener(() => Application.OpenURL(url));
         Debug.Log($"[设置] 社区按钮「{kv.Key}」已绑定：{url}");
     }
 }

 static Transform FindChildByName(Transform root, string childName)
 {
     if (root.name == childName) return root;

     for (int i = 0; i < root.childCount; i++)
     {
         Transform found = FindChildByName(root.GetChild(i), childName);
         if (found != null) return found;
     }
     return null;
 }

 IEnumerator Start()
 {
     // 等 AudioManager 初始化好（它挂在另一物体上，执行顺序不确定）
     while (AudioManager.Instance == null) yield return null;

     // BGM 滑条绑定
     if (BGM音量滑条 != null)
     {
         BGM音量滑条.onValueChanged.AddListener(AudioManager.Instance.设置BGM音量);
     }
     // SE 滑条绑定
     if (SE音量滑条 != null)
     {
         SE音量滑条.onValueChanged.AddListener(AudioManager.Instance.设置SE音量);
     }
     // 手柄对位放到绑定之后：开机时若玩家已在缩小窗静音过，这里就是 0
     同步音量滑条();

     // 找窗口控制器（如果没手动拖）
     if (windowController == null)
         windowController = FindObjectOfType<DesktopWindowController>();

     // 置顶 Toggle：绑定与状态同步都在 Awake/OnEnable 做过，这里只补一次同步
     SyncTopMostToggle();

     // 开机自启动 Toggle 初始化 + 绑定
     if (开机自启动Toggle != null)
     {
         开机自启动Toggle.onValueChanged.RemoveAllListeners();
         开机自启动Toggle.isOn = RegistryHelper.IsAutoStartEnabled();
         开机自启动Toggle.onValueChanged.AddListener(OnAutoStartChanged);
     }

     // 神明开关：场景里新加的 Toggle 没拖也能用，按名字自动查找
     if (神明Toggle == null)
     {
         foreach (Toggle t in FindObjectsOfType<Toggle>(true))
         {
             if (t != null && t.name.Contains("神明")) { 神明Toggle = t; break; }
         }
     }
     if (神明Toggle != null)
     {
         神明Toggle.onValueChanged.RemoveAllListeners();
         神明Toggle.isOn = windowController != null && windowController.IsGodVisible();
         神明Toggle.onValueChanged.AddListener(OnGodVisibleChanged);
         Debug.Log($"[设置] 神明开关已绑定: {神明Toggle.name}, controller={(windowController != null ? "有" : "空")}, 初始 isOn={神明Toggle.isOn}");
     }
     else
     {
         Debug.LogWarning("[设置] 没找到名字含“神明”的 Toggle，神明开关不会生效");
     }

     // 兜底本地化：设置面板里没挂 LocalizedText 的文本（含 Legacy Text）按当前文字自动认领 key
     if (LocalizationManager.Instance != null)
     {
         if (分辨率 != null) LocalizationManager.Instance.LocalizeTree(分辨率.transform);
         if (panel != null) LocalizationManager.Instance.LocalizeTree(panel.transform);
     }
 }

 // 这些开关标签是 legacy Text（LocalizedText 组件只支持 TMP），
 // 按父节点名显式绑定到 ui 表的 key：不依赖"当前文字是否正好等于 key"，也不依赖 Start 协程时序。
 static readonly string[] 兜底文本父节点 = { "开机自启动", "是否置顶", "神明显示开关", "缩小窗挂件开关" };
 static readonly string[] 兜底文本Key = { "开机自启动", "是否置顶", "是否显示神明", "是否变成挂件？" };

 void OnEnable()
 {
     BindFallbackTexts();
     // 打开设置页时把手柄对到 AudioManager 的真实音量上：
     // 缩小窗「声音关闭」静音/恢复只改 AudioManager，滑条自己不会动，手柄就会停在旧位置。
     AudioManager.音量变化 += 音量变化回调;
     同步音量滑条();
     // 面板每次打开都重新同步：控制器可能在更晚的 Awake/Start 里从 PlayerPrefs 读到别的值
     BindWindowToggles();
     SyncTopMostToggle();
     BindCloseButton();

     // 打开设置页：从顶部向下展开（设置页是独立 Canvas，不用图鉴/交换宝那套整体下落）
     UI落下动画.展开(面板Rect);
 }

 Button 关闭按钮;

 /// <summary>
 /// 把设置页里新加的「关闭按钮」接到已有的 ClosePanel()。
 /// 只认 设置页面/图像/关闭按钮 这颗（精确名）：语言选择、感谢名单里也有叫「关闭」的按钮，
 /// 按“含关闭”扫会扫错，把子页的关闭变成整页关闭。
 /// 只增量挂自己这一条监听，不 RemoveAllListeners，保留按钮音效等其它回调。
 /// </summary>
 void BindCloseButton()
 {
     if (关闭按钮 == null)
     {
         Transform t = transform.Find("图像/关闭按钮");
         if (t == null) t = transform.Find("关闭按钮");
         if (t != null) 关闭按钮 = t.GetComponent<Button>();
     }
     if (关闭按钮 == null)
     {
         Debug.LogWarning("[设置] 没找到「关闭按钮」，设置面板的关闭按钮不会生效");
         return;
     }
     关闭按钮.onClick.RemoveListener(ClosePanel);
     关闭按钮.onClick.AddListener(ClosePanel);
 }

 /// <summary>
 /// 窗口行为开关兜底绑定：场景里的「是否置顶」Toggle 没拖进 Inspector 时按名字自动认领。
 /// 缺这一段时点开关只会翻转图形，DesktopWindowController.SetTopMost 根本不会被调用，
 /// 窗口继续被 RepairWindowStyle 按旧值强制置顶，玩家看到的就是"关了也没用"。
 /// </summary>
 void BindWindowToggles()
 {
     if (windowController == null)
         windowController = FindObjectOfType<DesktopWindowController>();

     if (置顶Toggle == null)
     {
         foreach (Toggle t in GetComponentsInChildren<Toggle>(true))
         {
             if (t != null && t.name.Contains("置顶")) { 置顶Toggle = t; break; }
         }
     }
     if (置顶Toggle == null)
     {
         foreach (Toggle t in FindObjectsOfType<Toggle>(true))
         {
             if (t != null && t.name.Contains("置顶")) { 置顶Toggle = t; break; }
         }
     }

     if (置顶Toggle == null)
     {
         Debug.LogWarning("[设置] 没找到名字含“置顶”的 Toggle，置顶开关不会生效");
         return;
     }

     置顶Toggle.onValueChanged.RemoveAllListeners();
     置顶Toggle.onValueChanged.AddListener(OnTopMostChanged);
 }

 void SyncTopMostToggle()
 {
     if (置顶Toggle == null) return;
     置顶Toggle.SetIsOnWithoutNotify(windowController != null && windowController.IsTopMost());
 }

 RectTransform 面板Rect
 {
     get { return (panel != null ? panel : gameObject).transform as RectTransform; }
 }

 // 设置菜单（设置页面）关闭时，把它内部打开过的子页面一起收起，避免下次打开时还停在上次的状态。
 // 各页面自己的「关闭」按钮行为不变：只在父级菜单关闭时做级联收起。
 void OnDisable()
 {
     AudioManager.音量变化 -= 音量变化回调;
     if (!gameObject.scene.isLoaded) return; // 退出播放/卸载场景时不处理
     收起设置子页面();
 }

 // ==================== 音量滑条 ← AudioManager ====================

 void 音量变化回调(float bgm音量, float se音量)
 {
     同步音量滑条(bgm音量, se音量);
 }

 /// <summary>把两个手柄挪到 AudioManager 当前保存的音量位置。</summary>
 void 同步音量滑条()
 {
     if (AudioManager.Instance == null) return;
     同步音量滑条(AudioManager.Instance.获取BGM音量(), AudioManager.Instance.获取SE音量());
 }

 /// <summary>
 /// 只挪手柄、不回调：SetValueWithoutNotify 不触发 onValueChanged，
 /// 否则拖滑条 → 设置音量 → 事件 → 再写滑条，会和拖动/静音互相打断。
 /// </summary>
 void 同步音量滑条(float bgm音量, float se音量)
 {
     if (BGM音量滑条 != null) BGM音量滑条.SetValueWithoutNotify(bgm音量);
     if (SE音量滑条 != null) SE音量滑条.SetValueWithoutNotify(se音量);
 }

 void 收起设置子页面()
 {
     // 语言选择：有独立「关闭」按钮，单页逻辑照旧，这里只在父级收起时一并关掉
     if (LocalizationManager.Instance != null)
         LocalizationManager.Instance.CloseLanguagePanel();

     // 教程页 / 感谢名单：交给它们自己的状态机收起，避免布尔状态和实际显示不一致
     教程与感谢名单UI.收起所有();

     // 手动拖进来的补充子页面
     if (关闭时一并收起 != null)
     {
         for (int i = 0; i < 关闭时一并收起.Length; i++)
         {
             GameObject go = 关闭时一并收起[i];
             if (go != null && go != gameObject) go.SetActive(false);
         }
     }
 }

 void BindFallbackTexts()
 {
     var mgr = LocalizationManager.Instance;
     if (mgr == null) return;

     Transform root = panel != null ? panel.transform : transform;
     foreach (Text legacy in root.GetComponentsInChildren<Text>(true))
     {
         if (legacy == null || legacy.transform.parent == null) continue;
         string parentName = legacy.transform.parent.name;
         for (int i = 0; i < 兜底文本父节点.Length; i++)
         {
             if (parentName == 兜底文本父节点[i])
             {
                 mgr.BindLegacyText(legacy, 兜底文本Key[i]);
                 break;
             }
         }
     }
 }

 void OnTopMostChanged(bool isOn)
 {
     // 兜底：Start 里没找到控制器（执行顺序/物体未激活）时，点开关再找一次，
     // 否则点了只会翻转按钮、SetTopMost 根本没被调用，看起来就是“没反应”。
     if (windowController == null)
     {
         windowController = FindObjectOfType<DesktopWindowController>();
         if (windowController == null)
         {
             Debug.LogError("[设置] 没找到 DesktopWindowController，置顶/神明开关无法生效");
             return;
         }
     }
     Debug.Log($"[设置] 置顶开关 -> {isOn}（编辑器内 ApplyTopMost 是空实现，只能用打包版验证）");
     windowController.SetTopMost(isOn);
 }

 void OnAutoStartChanged(bool isOn)
 {
     RegistryHelper.SetAutoStart(isOn);
 }

 void OnGodVisibleChanged(bool isOn)
 {
     if (windowController != null)
         windowController.SetGodVisible(isOn);
 }

 public void Click_加qq玩家群()
 {
    Application.OpenURL("https://qm.qq.com/q/9aFiHqswn0");
 }

public void Click_关闭游戏()
 {
    Application.Quit();
    
 }

public void ClosePanel()
{
    // 先朝顶部折叠收起，动画结束再隐藏；OnDisable 里的级联收起逻辑不变，只是晚 0.24 秒执行
    GameObject 目标 = panel != null ? panel : gameObject;
    if (UI落下动画.折叠(面板Rect, () => { if (目标 != null) 目标.SetActive(false); })) return;
    if (目标 != null) 目标.SetActive(false);
}

public void Click_分辨率()
{
  分辨率.SetActive(true);
}
}

