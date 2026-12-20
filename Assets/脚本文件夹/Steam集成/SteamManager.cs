// Steamworks 生命周期管理（基于 Steamworks.NET 官方 SteamManager 1.0.12 精简改造，
// 适配 Steamworks.NET 2025.164.1 / Steam SDK 1.64：新版无需 RequestCurrentStats，
// Steam 客户端在游戏进程启动前已自动同步成就与统计，Init 成功后可直接调用）。
// 游戏启动时自动创建，无需在场景里挂物体。
// 与官方版的行为差异：Steam 未运行 / 初始化失败时不退出游戏，
// 而是静默降级为纯本地模式（成就与云存档全部 no-op）。
// 正式 AppID = 5694430，与项目根目录 steam_appid.txt 保持一致（仅开发用，不随包发布）。
#if !(UNITY_STANDALONE_WIN || UNITY_STANDALONE_LINUX || UNITY_STANDALONE_OSX || STEAMWORKS_WIN || STEAMWORKS_LIN_OSX)
#define DISABLESTEAMWORKS
#endif

using UnityEngine;
#if !DISABLESTEAMWORKS
using Steamworks;
#endif

[DisallowMultipleComponent]
public class SteamManager : MonoBehaviour
{
#if !DISABLESTEAMWORKS
    static SteamManager s_instance;
    static bool s_everInitialized;

    /// <summary>正式 AppID（必须与 steam_appid.txt 一致）。</summary>
    const uint AppIdValue = 5694430u;

    /// <summary>SteamAPI 是否初始化成功（Steam 没开时为 false，所有 Steam 功能据此降级）。</summary>
    public static bool Initialized { get; private set; }

    SteamAPIWarningMessageHook_t m_warningHook;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void AutoCreate()
    {
        if (s_instance != null) return;
        var go = new GameObject(nameof(SteamManager));
        go.AddComponent<SteamManager>(); // AddComponent 会立即同步执行 Awake，早于任何场景脚本
    }

    // 关闭 Domain Reload 时，进 Play Mode 前重置静态状态，避免编辑器连续运行残留
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        s_instance = null;
        s_everInitialized = false;
        Initialized = false;
    }

    void Awake()
    {
        if (s_instance != null)
        {
            Destroy(gameObject);
            return;
        }
        s_instance = this;
        if (s_everInitialized) return;
        DontDestroyOnLoad(gameObject);

        if (!Packsize.Test() || !DllCheck.Test())
        {
            Debug.LogWarning("[Steam] Steamworks 二进制版本校验失败，本次运行使用纯本地模式");
            return;
        }

        // RestartAppIfNecessary 必须尽早执行：Steam 未运行时拉起客户端重启游戏，本次进程应退出。
        try
        {
            if (SteamAPI.RestartAppIfNecessary(new AppId_t(AppIdValue)))
            {
                Debug.Log("[Steam] 非 Steam 启动，已请求通过 Steam 客户端重启游戏，本进程退出");
                Application.Quit();
                return;
            }
        }
        catch (System.DllNotFoundException e)
        {
            Debug.LogWarning($"[Steam] 找不到 steam_api 库，本次运行使用纯本地模式。{e.Message}");
            return;
        }

        // SteamAPI.Init() 是同步阻塞调用（Steam 客户端响应慢时会卡几百毫秒~几秒），
        // 放在 Awake 里会阻塞整个 Unity 启动链路，导致窗口黑屏/空白几秒。
        // 改到 Start 里延迟一帧执行，让首帧先渲染出来。
        StartCoroutine(DelayedInit());
    }

    System.Collections.IEnumerator DelayedInit()
    {
        // 等一帧，确保首帧先渲染出来，用户打开游戏立刻能看到画面
        yield return null;

        if (!SteamAPI.Init())
        {
            Debug.LogWarning($"[Steam] SteamAPI.Init() 失败（Steam 未登录/未授权 AppID {AppIdValue}），本次运行使用纯本地模式；云开关状态：{CloudStatusText()}");
            yield break;
        }

        s_everInitialized = true;
        Initialized = true;

        m_warningHook = new SteamAPIWarningMessageHook_t(OnDebugTextHook);
        SteamClient.SetWarningMessageHook(m_warningHook);

        Debug.Log($"[Steam] SteamAPI 初始化成功（AppID {AppIdValue}，成就/云存档可用）；云开关状态：{CloudStatusText()}");

        // 初始化前（首帧生成鱼/放置珊瑚）触发的成就先记在本地 pending，这里补发
        SteamAchievements.FlushPending();
    }

    /// <summary>
    /// 打印玩家/游戏级别的云同步开关，用于判断云存档是否被关闭。
    /// Steam 未初始化时这些接口会抛异常，这里静默降级为「无法查询」。
    /// </summary>
    static string CloudStatusText()
    {
        try
        {
            return $"IsCloudEnabledForAccount={SteamRemoteStorage.IsCloudEnabledForAccount()}，" +
                   $"IsCloudEnabledForApp={SteamRemoteStorage.IsCloudEnabledForApp()}";
        }
        catch (System.Exception e)
        {
            return $"无法查询（{e.Message}）";
        }
    }

    [AOT.MonoPInvokeCallback(typeof(SteamAPIWarningMessageHook_t))]
    static void OnDebugTextHook(int severity, System.Text.StringBuilder text)
    {
        Debug.LogWarning($"[Steamworks] {text}");
    }

    void Update()
    {
        if (Initialized) SteamAPI.RunCallbacks();
    }

    void OnDestroy()
    {
        if (s_instance != this) return;
        s_instance = null;
        if (Initialized)
        {
            // SteamAPI.Shutdown 是同步原生调用，个别环境下会长时间阻塞；
            // 这里打点用于定位，超时由 安全退出 守护线程兜底。
            Debug.Log("[Steamworks] 开始 Shutdown");
            try { SteamAPI.Shutdown(); }
            catch (System.Exception e) { Debug.LogWarning($"[Steamworks] Shutdown 异常：{e.Message}"); }
            Debug.Log("[Steamworks] Shutdown 完成");
        }
        Initialized = false;
    }
#else
    // 非桌面平台：Steam 功能全部禁用
    public static bool Initialized => false;
#endif
}
