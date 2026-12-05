using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

/// <summary>
/// 海洞热更 · Addressables 一键配置。
/// 只做编辑器资产分组，不改场景/预制体内容。首次使用按菜单顺序执行即可。
/// </summary>
public static class HotUpdateSetup
{
    const string Label = "hotupdate";
    const string FishFolder = "Assets/预制体/鱼预制体";
    const string CoralFolder = "Assets/预制体/珊瑚预制体";
    // 音效可能在 素材/Resources 等多个目录，直接扫整个 Assets，避免漏掉 BGM/按钮音效
    const string AudioFolder = "Assets";

    // 远端目录（按需改成你的服务器/CDN 地址）
    const string RemoteBuildPath = "ServerData/[BuildTarget]";
    const string RemoteLoadPath = "http://127.0.0.1:8000/[BuildTarget]";
    const string ConfigUrl = "http://127.0.0.1:8000/game_config.json";

    [MenuItem("Tools/海洞热更/1. 初始化 Addressables 远端分组", false, 1)]
    public static void Setup()
    {
        var settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
        if (settings == null)
        {
            EditorUtility.DisplayDialog("海洞热更", "创建 Addressables 设置失败，请确认已安装 com.unity.addressables。", "知道了");
            return;
        }

        // 1) 远端构建/加载路径 + 远端目录
        string profileId = settings.activeProfileId;
        settings.profileSettings.SetValue(profileId, "Remote.BuildPath", RemoteBuildPath);
        settings.profileSettings.SetValue(profileId, "Remote.LoadPath", RemoteLoadPath);

        settings.BuildRemoteCatalog = true;
        settings.RemoteCatalogBuildPath.SetVariableByName(settings, "Remote.BuildPath");
        settings.RemoteCatalogLoadPath.SetVariableByName(settings, "Remote.LoadPath");

        // 2) 三类资源各自一个远端组（PackTogether：同类改动只重下这一类包）
        var fishGroup = EnsureGroup(settings, "HotUpdate_Fish");
        var coralGroup = EnsureGroup(settings, "HotUpdate_Coral");
        var audioGroup = EnsureGroup(settings, "HotUpdate_Audio");

        int fishCount = AddAssets(settings, fishGroup, "t:Prefab", FishFolder);
        int coralCount = AddAssets(settings, coralGroup, "t:Prefab", CoralFolder);
        int audioCount = AddAssets(settings, audioGroup, "t:AudioClip", AudioFolder);
        int total = fishCount + coralCount + audioCount;

        // 3) 写入启动设置文件（不覆盖用户已改过的地址）
        string settingsDir = Path.Combine(Application.streamingAssetsPath, "HotUpdate");
        Directory.CreateDirectory(settingsDir);
        string settingsPath = Path.Combine(settingsDir, "hotupdate_settings.json");
        if (!File.Exists(settingsPath))
        {
            string json = "{\n" +
                          "  \"enableAddressables\": true,\n" +
                          "  \"hotUpdateLabel\": \"" + Label + "\",\n" +
                          "  \"configUrl\": \"" + ConfigUrl + "\",\n" +
                          "  \"configTimeoutSeconds\": 5.0,\n" +
                          "  \"catalogTimeoutSeconds\": 8.0,\n" +
                          "  \"downloadTimeoutSeconds\": 120.0,\n" +
                          "  \"assetLoadTimeoutSeconds\": 30.0\n" +
                          "}\n";
            File.WriteAllText(settingsPath, json);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"[热更配置] 完成：鱼 {fishCount}、珊瑚 {coralCount}、音效 {audioCount}，共 {total} 个可热更资源");
        EditorUtility.DisplayDialog("海洞热更",
            $"已配置 Addressables 远端分组：\n鱼 {fishCount}\n珊瑚 {coralCount}\n音效 {audioCount}\n\n" +
            $"远端地址：\n{RemoteLoadPath}\n\n" +
            "下一步：执行菜单 Tools > 海洞热更 > 2. 构建远端 Addressables 内容，然后上传 ServerData。",
            "知道了");
    }

    [MenuItem("Tools/海洞热更/2. 构建远端 Addressables 内容", false, 2)]
    public static void BuildContent()
    {
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        if (settings == null)
        {
            EditorUtility.DisplayDialog("海洞热更", "还没有 Addressables 设置，请先执行步骤 1。", "知道了");
            return;
        }

        try
        {
            AddressableAssetSettings.BuildPlayerContent();
            CopyConfigToServerData();
            Debug.Log("[热更配置] Addressables 远端内容构建完成，输出目录：ServerData");
            EditorUtility.DisplayDialog("海洞热更",
                "构建完成。\n\n把项目根目录 ServerData 里的内容（含 game_config.json）整体上传到你的服务器，\n" +
                "并确保 Addressables Profiles 里的 Remote.LoadPath 指向同一地址。",
                "知道了");
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[热更配置] 构建失败：{e}");
            EditorUtility.DisplayDialog("海洞热更", "构建失败，详见 Console。", "知道了");
        }
    }

    [MenuItem("Tools/海洞热更/3. 打开数值配置表", false, 3)]
    public static void OpenConfig()
    {
        string path = "Assets/StreamingAssets/HotUpdate/game_config.json";
        var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        if (asset != null) AssetDatabase.OpenAsset(asset);
        else EditorUtility.DisplayDialog("海洞热更", "找不到 " + path, "知道了");
    }

    static void CopyConfigToServerData()
    {
        try
        {
            string root = Directory.GetParent(Application.dataPath).FullName;
            string source = Path.Combine(Application.streamingAssetsPath, "HotUpdate", "game_config.json");
            string targetDir = Path.Combine(root, "ServerData");
            if (!File.Exists(source)) return;

            Directory.CreateDirectory(targetDir);
            File.Copy(source, Path.Combine(targetDir, "game_config.json"), true);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[热更配置] 复制 game_config.json 到 ServerData 失败：{e.Message}");
        }
    }

    static AddressableAssetGroup EnsureGroup(AddressableAssetSettings settings, string groupName)
    {
        var group = settings.FindGroup(groupName);
        if (group == null)
        {
            group = settings.CreateGroup(groupName, false, false, false, null,
                typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
        }

        var schema = group.GetSchema<BundledAssetGroupSchema>();
        if (schema != null)
        {
            schema.BuildPath.SetVariableByName(settings, "Remote.BuildPath");
            schema.LoadPath.SetVariableByName(settings, "Remote.LoadPath");
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
        }

        return group;
    }

    static int AddAssets(AddressableAssetSettings settings, AddressableAssetGroup group,
        string filter, string folder)
    {
        if (!AssetDatabase.IsValidFolder(folder))
        {
            Debug.LogWarning($"[热更配置] 目录不存在，跳过：{folder}");
            return 0;
        }

        var guids = AssetDatabase.FindAssets(filter, new[] { folder });
        var usedAddresses = new HashSet<string>();
        int added = 0;

        foreach (var guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || AssetDatabase.IsValidFolder(path)) continue;

            string address = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(address)) continue;

            // 地址必须唯一：重名时改用相对路径，运行时仍按资源名匹配，不影响主流程
            if (!usedAddresses.Add(address))
                address = path.Replace('\\', '/');

            var entry = settings.CreateOrMoveEntry(guid, group, false, false);
            if (entry == null) continue;

            entry.address = address;
            entry.SetLabel(Label, true, true);
            added++;
        }

        Debug.Log($"[热更配置] {group.name}：加入 {added} 个资源");
        return added;
    }
}
