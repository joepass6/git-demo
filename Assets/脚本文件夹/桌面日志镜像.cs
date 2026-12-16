using System;
using System.IO;
using UnityEngine;

/// <summary>
/// 打包版调试用：把所有日志（含 [桌面窗口]/[对齐诊断]）实时镜像到桌面上的文件，方便排查时回传。
/// 玩家版默认完全不产生文件；只有显式打开调试开关才写：
///   1) 启动参数 -desktoplog（或 -debuglog）
///   2) 环境变量 HD_DESKTOP_LOG=1
///   3) exe 同级目录放一个 debug_log.txt
/// 文件：桌面\珊瑚牧歌_日志.txt（每次启动覆盖；编辑器里不生成）
/// 开关关闭时诊断能力不丢：日志照旧进 Unity 默认的 Player.log（LocalLow）。
/// </summary>
public static class DesktopLogMirror
{
    static StreamWriter writer;
    static readonly object writeLock = new object();
    static string logPath;
    static int pendingLines;
    static System.Threading.Timer flushTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Init()
    {
#if !UNITY_EDITOR
        // 玩家版默认不落盘：没开调试开关就直接退出，不建文件、不挂日志回调、不起定时器
        if (!调试开关打开()) return;

        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            logPath = Path.Combine(desktop, "珊瑚牧歌_日志.txt");

            writer = new StreamWriter(logPath, false, System.Text.Encoding.UTF8) { AutoFlush = false };
            Application.logMessageReceived += OnLog;
            Application.quitting += Close;
            // 每 2 秒刷一次盘：逐行 AutoFlush 会在一次点击产生几十条日志时造成 50ms 级卡顿
            flushTimer = new System.Threading.Timer(_ => Flush(), null, 2000, 2000);

            WriteLine($"===== 会话开始 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");
            WriteLine($"OS: {SystemInfo.operatingSystem}, GPU: {SystemInfo.graphicsDeviceType}, 屏幕: {Screen.width}x{Screen.height}, DPI: {Screen.dpi:F0}");
            Debug.Log($"[桌面日志] 日志正在同时写入: {logPath}");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[桌面日志] 创建失败: " + e.Message);
        }
#endif
    }

    /// <summary>
    /// 显式调试开关：启动参数 -desktoplog / -debuglog、环境变量 HD_DESKTOP_LOG=1、
    /// 或 exe 同级目录存在 debug_log.txt（给玩家临时开启用）。默认关闭。
    /// </summary>
    static bool 调试开关打开()
    {
        try
        {
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (string.Equals(arg, "-desktoplog", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, "-debuglog", StringComparison.OrdinalIgnoreCase)) return true;
            }

            string env = Environment.GetEnvironmentVariable("HD_DESKTOP_LOG");
            if (env == "1" || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase)) return true;

            string exeDir = Path.GetDirectoryName(Application.dataPath);
            return !string.IsNullOrEmpty(exeDir) && File.Exists(Path.Combine(exeDir, "debug_log.txt"));
        }
        catch { return false; }   // 取开关失败一律按关闭处理，绝不因此写文件
    }

    // 回调可能来自非主线程，全程加锁写文件
    static void OnLog(string condition, string stackTrace, LogType type)
    {
        WriteLine($"[{type}] {condition}");
        if (type == LogType.Exception || type == LogType.Error)
        {
            WriteLine(stackTrace);
            Flush();
        }
    }

    static void WriteLine(string line)
    {
        if (writer == null) return;
        lock (writeLock)
        {
            try
            {
                writer.WriteLine(line);
                if (++pendingLines >= 64) { writer.Flush(); pendingLines = 0; }
            }
            catch { /* 写盘失败不影响游戏 */ }
        }
    }

    static void Flush()
    {
        lock (writeLock)
        {
            try { writer?.Flush(); pendingLines = 0; } catch { }
        }
    }

    static void Close()
    {
        Application.logMessageReceived -= OnLog;
        Application.quitting -= Close;
        try { flushTimer?.Dispose(); } catch { }
        flushTimer = null;
        lock (writeLock)
        {
            try { writer?.WriteLine($"===== 会话结束 {DateTime.Now:yyyy-MM-dd HH:mm:ss} ====="); } catch { }
            try { writer?.Flush(); writer?.Close(); } catch { }
            writer = null;
        }
    }
}
