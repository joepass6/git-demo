using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using SkillSystem;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Networking;
using UnityEngine.ResourceManagement.AsyncOperations;

/// <summary>
/// 启动热更管理器：
///   1. Addressables 远端目录检查 / 下载 / 加载贴图、预制体、音效等资源；
///   2. 下载远端数值配置表（StreamingAssets 里有默认表作为兜底）；
///   3. 把远端资源和数值应用到现有运行时对象上。
/// C# 代码本身不走热更，只更新资源与配置。
/// </summary>
[DisallowMultipleComponent]
public class HotUpdateManager : MonoBehaviour
{
    const string SettingsFileName = "hotupdate_settings.json";
    const string ConfigFileName = "game_config.json";

    static HotUpdateManager s_instance;
    static bool s_ready;
    static HotUpdateSettings s_settings;
    static HotUpdateGameConfig s_config;

    static readonly Dictionary<string, List<GameObject>> s_prefabsByName =
        new Dictionary<string, List<GameObject>>();
    static readonly Dictionary<string, AudioClip> s_audioByName =
        new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, HotUpdateCoral> s_coralByName =
        new Dictionary<string, HotUpdateCoral>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, HotUpdateFish> s_fishByName =
        new Dictionary<string, HotUpdateFish>(StringComparer.OrdinalIgnoreCase);

    AsyncOperationHandle<IList<UnityEngine.Object>> m_assetsHandle;

    /// <summary>热更检查（成功、失败或超时）完成后为 true；场景脚本至少等这一步再开始生成鱼。</summary>
    public static bool IsReady => s_instance == null || s_ready;

    /// <summary>数值/资源应用完成后触发一次（图鉴概率等 UI 用它刷新）。</summary>
    public static event Action Applied;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        s_instance = null;
        s_ready = false;
        s_settings = null;
        s_config = null;
        s_prefabsByName.Clear();
        s_audioByName.Clear();
        s_coralByName.Clear();
        s_fishByName.Clear();
        Applied = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void AutoCreate()
    {
        if (s_instance != null) return;
        var go = new GameObject("[HotUpdateManager]");
        go.AddComponent<HotUpdateManager>();   // AddComponent 会立即执行 Awake
    }

    void Awake()
    {
        if (s_instance != null && s_instance != this)
        {
            Destroy(gameObject);
            return;
        }

        s_instance = this;
        DontDestroyOnLoad(gameObject);
        StartCoroutine(Bootstrap());
    }

    void OnDestroy()
    {
        if (s_instance != this) return;
        s_instance = null;
        s_ready = true;

        if (m_assetsHandle.IsValid())
            Addressables.Release(m_assetsHandle);
    }

    // ==================== 启动流程 ====================

    IEnumerator Bootstrap()
    {
        LoadSettings();

        if (s_settings.enableAddressables)
            yield return SafeRun(LoadAddressables(), "Addressables 更新");
        else
            Debug.Log("[热更] 已在设置中关闭 Addressables，使用包内资源");

        yield return SafeRun(LoadRemoteConfig(), "数值配置拉取");

        try
        {
            ApplyAll();
        }
        catch (Exception e)
        {
            Debug.LogError($"[热更] 应用热更内容失败：{e}");
        }
        finally
        {
            s_ready = true;
            try { Applied?.Invoke(); }
            catch (Exception e) { Debug.LogWarning($"[热更] 刷新 UI 失败：{e.Message}"); }
            Debug.Log("[热更] 启动检查完成");
        }
    }

    /// <summary>
    /// C# 不允许在带 catch 的 try 块里 yield，这里把子流程包一层，
    /// 出错时只中断子流程，启动继续走包内资源兜底。
    /// </summary>
    IEnumerator SafeRun(IEnumerator routine, string label)
    {
        while (true)
        {
            bool moved = false;
            bool failed = false;
            object current = null;

            try
            {
                moved = routine.MoveNext();
                if (moved) current = routine.Current;
            }
            catch (Exception e)
            {
                failed = true;
                Debug.LogWarning($"[热更] {label}失败，本次继续使用包内资源：{e.Message}");
            }

            if (failed || !moved) yield break;
            yield return current;
        }
    }

    void LoadSettings()
    {
        s_settings = new HotUpdateSettings();
        string path = Path.Combine(Application.streamingAssetsPath, "HotUpdate", SettingsFileName);

        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonUtility.FromJson<HotUpdateSettings>(File.ReadAllText(path));
                if (loaded != null) s_settings = loaded;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[热更] 读取 {SettingsFileName} 失败，使用默认设置：{e.Message}");
        }

        if (s_settings.assetLoadTimeoutSeconds <= 0f) s_settings.assetLoadTimeoutSeconds = 30f;
        if (s_settings.downloadTimeoutSeconds <= 0f) s_settings.downloadTimeoutSeconds = 120f;
        if (s_settings.catalogTimeoutSeconds <= 0f) s_settings.catalogTimeoutSeconds = 8f;
        if (s_settings.configTimeoutSeconds <= 0f) s_settings.configTimeoutSeconds = 5f;
        if (string.IsNullOrEmpty(s_settings.hotUpdateLabel)) s_settings.hotUpdateLabel = "hotupdate";
    }

    IEnumerator LoadAddressables()
    {
        // 初始化
        var init = Addressables.InitializeAsync(false);
        yield return WaitHandle(init, s_settings.catalogTimeoutSeconds);

        if (!init.IsDone || init.Status != AsyncOperationStatus.Succeeded)
        {
            Debug.LogWarning("[热更] Addressables 初始化未完成，跳过远端资源检查");
            if (init.IsDone) Addressables.Release(init);
            yield break;
        }
        Addressables.Release(init);

        // 远端目录检查
        var check = Addressables.CheckForCatalogUpdates(false);
        yield return WaitHandle(check, s_settings.catalogTimeoutSeconds);

        bool catalogUpdated = false;
        if (check.IsDone && check.Status == AsyncOperationStatus.Succeeded
            && check.Result != null && check.Result.Count > 0)
        {
            Debug.Log($"[热更] 发现 {check.Result.Count} 个目录更新，开始更新目录");
            var update = Addressables.UpdateCatalogs(check.Result, false);
            yield return WaitHandle(update, s_settings.catalogTimeoutSeconds);
            if (update.IsDone && update.Status == AsyncOperationStatus.Succeeded)
            {
                catalogUpdated = true;
                // 一旦远端目录更新成功，后续每次启动都要继续从本地缓存加载远端资源；
                // 否则第二次启动会因为“没有新目录”而退回包内旧资源。
                SaveRemoteContentFlag();
                Debug.Log("[热更] 远端目录更新完成");
            }
            else
            {
                Debug.LogWarning("[热更] 远端目录更新失败");
            }
            if (update.IsDone) Addressables.Release(update);
        }
        if (check.IsDone) Addressables.Release(check);

        // 首次安装且从未更新过：不下载远端资源，直接用包内资源，避免无谓的整包下载。
        // 但一旦更新过（本地有标记），即使本次没有新目录，也要继续加载本地缓存的远端资源。
        bool remoteContentActive = catalogUpdated || HasRemoteContentFlag();
        if (!remoteContentActive)
        {
            Debug.Log("[热更] 没有远端资源更新，使用包内资源");
            yield break;
        }

        // 下载差异内容
        var sizeHandle = Addressables.GetDownloadSizeAsync(s_settings.hotUpdateLabel);
        yield return WaitHandle(sizeHandle, 10f);

        long downloadSize = (sizeHandle.IsDone && sizeHandle.Status == AsyncOperationStatus.Succeeded)
            ? sizeHandle.Result : 0L;
        if (sizeHandle.IsDone) Addressables.Release(sizeHandle);

        if (downloadSize > 0L)
        {
            Debug.Log($"[热更] 需要下载 {downloadSize / (1024f * 1024f):F1} MB 新资源");
            var download = Addressables.DownloadDependenciesAsync(s_settings.hotUpdateLabel, false);
            float nextLog = 0f;
            float deadline = Time.realtimeSinceStartup + s_settings.downloadTimeoutSeconds;

            while (!download.IsDone && Time.realtimeSinceStartup < deadline)
            {
                if (Time.realtimeSinceStartup >= nextLog)
                {
                    Debug.Log($"[热更] 下载进度 {download.PercentComplete:P0}");
                    nextLog = Time.realtimeSinceStartup + 5f;
                }
                yield return null;
            }

            if (!download.IsDone)
            {
                Debug.LogWarning("[热更] 资源下载超时，本次继续使用包内资源");
                yield break;
            }

            if (download.Status == AsyncOperationStatus.Succeeded)
                Debug.Log("[热更] 远端资源下载完成");
            else
                Debug.LogWarning($"[热更] 远端资源下载失败：{download.OperationException?.Message}");
            Addressables.Release(download);
        }

        // 加载并缓存远端资源（预制体、音频等），供现有逻辑按名称取用
        m_assetsHandle = Addressables.LoadAssetsAsync<UnityEngine.Object>(
            s_settings.hotUpdateLabel, OnAddressableAssetLoaded, Addressables.MergeMode.Union, false);

        yield return WaitHandle(m_assetsHandle, s_settings.assetLoadTimeoutSeconds);

        if (!m_assetsHandle.IsDone)
        {
            Debug.LogWarning("[热更] 远端资源加载超时，已加载的部分仍会生效");
        }
        else if (m_assetsHandle.Status != AsyncOperationStatus.Succeeded)
        {
            Debug.LogWarning($"[热更] 远端资源加载失败：{m_assetsHandle.OperationException?.Message}");
        }
        else
        {
            SaveRemoteContentFlag();
            Debug.Log($"[热更] 远端资源加载完成：预制体 {s_prefabsByName.Count} 组，音效 {s_audioByName.Count} 个");
        }
    }

    static string RemoteContentFlagPath =>
        Path.Combine(Application.persistentDataPath, "HotUpdate", "remote_content.flag");

    static bool HasRemoteContentFlag()
    {
        try { return File.Exists(RemoteContentFlagPath); }
        catch { return false; }
    }

    static void SaveRemoteContentFlag()
    {
        try
        {
            string dir = Path.GetDirectoryName(RemoteContentFlagPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(RemoteContentFlagPath, "1");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[热更] 写入远端资源标记失败：{e.Message}");
        }
    }

    void OnAddressableAssetLoaded(UnityEngine.Object asset)
    {
        if (asset == null) return;

        if (asset is GameObject prefab)
        {
            string key = NormalizeName(prefab.name);
            if (!s_prefabsByName.TryGetValue(key, out var list))
            {
                list = new List<GameObject>();
                s_prefabsByName[key] = list;
            }
            if (!list.Contains(prefab)) list.Add(prefab);
        }
        else if (asset is AudioClip clip)
        {
            s_audioByName[NormalizeName(clip.name)] = clip;
        }
    }

    IEnumerator LoadRemoteConfig()
    {
        string json = null;

        if (!string.IsNullOrEmpty(s_settings.configUrl))
        {
            using (var request = UnityWebRequest.Get(s_settings.configUrl))
            {
                request.timeout = Mathf.Max(1, Mathf.RoundToInt(s_settings.configTimeoutSeconds));
                yield return request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                    json = request.downloadHandler.text;
                else
                    Debug.LogWarning($"[热更] 数值表下载失败：{request.error}");
            }
        }

        bool fromRemote = !string.IsNullOrEmpty(json);
        if (!fromRemote) json = ReadCachedConfig();
        if (string.IsNullOrEmpty(json)) json = ReadStreamingConfig();

        if (string.IsNullOrEmpty(json))
        {
            Debug.LogWarning("[热更] 没有可用的数值配置表，保留工程内原值");
            yield break;
        }

        HotUpdateGameConfig parsed = null;
        try { parsed = JsonUtility.FromJson<HotUpdateGameConfig>(json); }
        catch (Exception e) { Debug.LogWarning($"[热更] 数值表解析失败：{e.Message}"); }

        if (parsed == null)
        {
            // 远端内容损坏时再退回包内默认表（不要缓存坏数据）
            fromRemote = false;
            string fallback = ReadStreamingConfig();
            if (!string.IsNullOrEmpty(fallback) && fallback != json)
            {
                try { parsed = JsonUtility.FromJson<HotUpdateGameConfig>(fallback); }
                catch (Exception e) { Debug.LogWarning($"[热更] 默认数值表解析失败：{e.Message}"); }
            }
        }

        if (parsed == null)
        {
            Debug.LogWarning("[热更] 数值表无效，保留工程内原值");
            yield break;
        }

        s_config = parsed;
        BuildCoralMap();
        BuildFishMap();

        if (fromRemote) SaveCachedConfig(json);
        Debug.Log($"[热更] 数值表已加载：珊瑚 {s_config.corals?.Count ?? 0}，鱼 {s_config.fish?.Count ?? 0}，技能 {s_config.skills?.Count ?? 0}");
    }

    static string ReadStreamingConfig()
    {
        try
        {
            string path = Path.Combine(Application.streamingAssetsPath, "HotUpdate", ConfigFileName);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[热更] 读取包内数值表失败：{e.Message}");
            return null;
        }
    }

    static string CachedConfigPath =>
        Path.Combine(Application.persistentDataPath, "HotUpdate", ConfigFileName);

    static string ReadCachedConfig()
    {
        try { return File.Exists(CachedConfigPath) ? File.ReadAllText(CachedConfigPath) : null; }
        catch { return null; }
    }

    static void SaveCachedConfig(string json)
    {
        try
        {
            string dir = Path.GetDirectoryName(CachedConfigPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(CachedConfigPath, json);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[热更] 缓存数值表失败：{e.Message}");
        }
    }

    // ==================== 应用热更内容 ====================

    static void ApplyAll()
    {
        if (s_config != null)
        {
            ApplyGlobal();
            ApplySkillOverrides();
            ApplyFishOverrides();
        }

        foreach (var spawner in Resources.FindObjectsOfTypeAll<ObjectSpawner>())
            ApplyToSpawner(spawner);

        ApplyAudioOverrides();
    }

    static void ApplyGlobal()
    {
        if (s_config.global == null) return;
        if (s_config.global.maxFishCount > 0)
            鱼运动.maxFishCount = s_config.global.maxFishCount;
        if (s_config.global.maxDropItemCount > 0)
            鱼运动.maxDropItemCount = s_config.global.maxDropItemCount;
    }

    /// <summary>ObjectSpawner 在开始生成鱼之前调用，保证后加载/后放置的珊瑚也吃到数值表。</summary>
    public static void ApplyToSpawner(ObjectSpawner spawner)
    {
        if (spawner == null) return;
        if (s_config == null || s_coralByName.Count == 0) { spawner.ApplySkillModifiers(); return; }

        if (!s_coralByName.TryGetValue(NormalizeSpawnerName(spawner.gameObject.name), out var cfg) || cfg == null)
        {
            spawner.ApplySkillModifiers();
            return;
        }

        if (cfg.spawnCount >= 0) spawner.SetBaseSpawnCount(cfg.spawnCount);
        if (cfg.respawnInterval >= 0f) spawner.respawnInterval = cfg.respawnInterval;

        if (cfg.entries == null || spawner.spawnEntries == null) { spawner.ApplySkillModifiers(); return; }
        foreach (var cfgEntry in cfg.entries)
        {
            if (cfgEntry == null) continue;

            ObjectSpawner.SpawnEntry target = null;

            // 优先按鱼预制体名匹配：有些珊瑚（如球珊瑚）多个槽位的 kindId 都是 0，
            // 只按 kindId 会把后面的权重全写到第一个槽位上。
            if (!string.IsNullOrEmpty(cfgEntry.fish))
            {
                string fishKey = NormalizeName(cfgEntry.fish);
                foreach (var entry in spawner.spawnEntries)
                {
                    if (entry != null && entry.prefab != null
                        && NormalizeName(entry.prefab.name) == fishKey)
                    {
                        target = entry;
                        break;
                    }
                }
            }

            if (target == null && cfgEntry.kindId >= 0)
                target = spawner.GetSpawnEntryById(cfgEntry.kindId);

            if (target != null && cfgEntry.weight >= 0f)
                spawner.SetBaseWeight(target, cfgEntry.weight);
        }

        // 基础值套完后重新叠加技能永久修正，避免数值表把技能加的鱼数量/权重冲掉
        spawner.ApplySkillModifiers();
    }

    static void BuildCoralMap()
    {
        s_coralByName.Clear();
        if (s_config.corals == null) return;
        foreach (var coral in s_config.corals)
        {
            if (coral == null || string.IsNullOrEmpty(coral.name)) continue;
            s_coralByName[NormalizeName(coral.name)] = coral;
        }
    }

    static void BuildFishMap()
    {
        s_fishByName.Clear();
        if (s_config.fish == null) return;
        foreach (var fish in s_config.fish)
        {
            if (fish == null) continue;
            if (!string.IsNullOrEmpty(fish.name)) s_fishByName[NormalizeName(fish.name)] = fish;
            if (!string.IsNullOrEmpty(fish.fishName)) s_fishByName[NormalizeName(fish.fishName)] = fish;
        }
    }

    /// <summary>对单个鱼预制体套用数值表；生成鱼之前调用，保证后加载的预制体也能吃到配置。</summary>
    public static void ApplyFishConfig(GameObject prefab)
    {
        if (prefab == null || s_fishByName.Count == 0) return;

        var fish = prefab.GetComponent<鱼运动>();
        if (fish == null) return;

        HotUpdateFish cfg = null;
        if (!s_fishByName.TryGetValue(NormalizeName(prefab.name), out cfg)
            && !s_fishByName.TryGetValue(NormalizeName(fish.fishName), out cfg))
            return;
        if (cfg == null) return;

        if (cfg.destroyTime >= 0f) fish.destroyTime = cfg.destroyTime;
        if (cfg.dropInterval >= 0f) fish.dropInterval = cfg.dropInterval;
        if (cfg.dropCount >= 0) fish.dropCount = cfg.dropCount;
        if (cfg.moveSpeed >= 0f) fish.moveSpeed = cfg.moveSpeed;
    }

    static void ApplySkillOverrides()
    {
        if (s_config.skills == null) return;
        foreach (var definition in Resources.FindObjectsOfTypeAll<SkillDefinition>())
            ApplySkillConfig(definition);
    }

    /// <summary>对单个技能定义套用数值表；SkillCaster 施放前也会调用，保证后加载的技能资产生效。</summary>
    public static void ApplySkillConfig(SkillDefinition definition)
    {
        if (definition == null || s_config?.skills == null) return;

        string key = NormalizeName(definition.name);
        string skillKey = NormalizeName(definition.skillName);
        foreach (var cfg in s_config.skills)
        {
            if (cfg == null || string.IsNullOrEmpty(cfg.name) || cfg.effects == null) continue;
            string cfgKey = NormalizeName(cfg.name);
            if (cfgKey != key && cfgKey != skillKey) continue;

            foreach (var effectCfg in cfg.effects)
            {
                if (effectCfg == null) continue;
                var effect = effectCfg.slot == 2 ? definition.effect2 : definition.effect1;
                if (effect == null) continue;

                effect.variable = (SkillVariable)effectCfg.variable;
                effect.target = (SkillTargetType)effectCfg.target;
                effect.targetName = effectCfg.targetName ?? "";
                effect.amount = effectCfg.amount;
            }
            return;
        }
    }

    static void ApplyFishOverrides()
    {
        if (s_fishByName.Count == 0) return;

        // 遍历已加载的鱼预制体（本地 + 远端副本），按名称套用数值
        foreach (var fish in Resources.FindObjectsOfTypeAll<鱼运动>())
        {
            if (fish != null) ApplyFishConfig(fish.gameObject);
        }
    }

    static void ApplyAudioOverrides()
    {
        if (s_audioByName.Count == 0) return;

        AudioManager audioManager = null;
        foreach (var candidate in Resources.FindObjectsOfTypeAll<AudioManager>())
        {
            if (candidate != null && candidate.gameObject.scene.IsValid())
            {
                audioManager = candidate;
                break;
            }
        }

        bool changed = audioManager != null && ApplyAudioTo(audioManager);
        changed |= PatchAllAudioSources();

        if (changed && audioManager != null)
            audioManager.热更后刷新BGM();
    }

    /// <summary>AudioManager 启动时主动调用，避免热更在场景加载前完成时错过音效替换。</summary>
    public static bool ApplyAudioTo(AudioManager audioManager)
    {
        if (audioManager == null || s_audioByName.Count == 0) return false;

        bool changed = false;
        changed |= ReplaceClip(ref audioManager.白天BGM);
        changed |= ReplaceClip(ref audioManager.夜晚BGM);
        changed |= ReplaceClip(ref audioManager.按钮音效);
        changed |= ReplaceClip(ref audioManager.鱼音效);
        changed |= ReplaceClip(ref audioManager.珊瑚放置音效);
        changed |= ReplaceClip(ref audioManager.拾取音效);
        changed |= ReplaceClip(ref audioManager.拒绝音效);
        changed |= ReplaceClip(ref audioManager.设置按钮音效);

        changed |= PatchAllAudioSources();
        return changed;
    }

    static bool PatchAllAudioSources()
    {
        bool changed = false;
        foreach (var source in Resources.FindObjectsOfTypeAll<AudioSource>())
        {
            if (source == null || source.clip == null) continue;
            if (s_audioByName.TryGetValue(NormalizeName(source.clip.name), out var remote)
                && remote != null && remote != source.clip)
            {
                source.clip = remote;
                changed = true;
            }
        }
        return changed;
    }

    static bool ReplaceClip(ref AudioClip clip)
    {
        if (clip == null) return false;
        if (!s_audioByName.TryGetValue(NormalizeName(clip.name), out var remote)) return false;
        if (remote == null || remote == clip) return false;
        clip = remote;
        return true;
    }

    // ==================== 供现有系统调用 ====================

    /// <summary>把本地引用替换成远端同名资源；没有远端版本时原样返回。</summary>
    public static GameObject ResolvePrefab(GameObject local)
    {
        if (local == null || s_prefabsByName.Count == 0) return local;

        if (!s_prefabsByName.TryGetValue(NormalizeName(local.name), out var candidates)
            || candidates == null || candidates.Count == 0)
            return local;

        GameObject best = null;
        if (local.GetComponent<鱼运动>() != null)
            best = candidates.Find(p => p != null && p.GetComponent<鱼运动>() != null);
        else if (local.GetComponent<ObjectSpawner>() != null)
            best = candidates.Find(p => p != null && p.GetComponent<ObjectSpawner>() != null);
        else if (local.GetComponent<DropItem>() != null)
            best = candidates.Find(p => p != null && p.GetComponent<DropItem>() != null);
        else
            best = candidates.Find(p => p != null);

        return best != null ? best : local;
    }

    /// <summary>存档系统构建完“预制体名→预制体”表后调用，让读档优先使用远端预制体。</summary>
    public static void OverridePrefabRegistry(Dictionary<string, GameObject> registry)
    {
        if (registry == null || registry.Count == 0 || s_prefabsByName.Count == 0) return;

        var keys = new List<string>(registry.Keys);
        foreach (var key in keys)
        {
            var local = registry[key];
            if (local != null) registry[key] = ResolvePrefab(local);
        }
    }

    /// <summary>等热更检查结束（含超时兜底）再继续生成鱼/读档。</summary>
    public static IEnumerator WaitUntilReady()
    {
        while (!IsReady) yield return null;
    }

    // ==================== 工具 ====================

    static IEnumerator WaitHandle(AsyncOperationHandle handle, float timeoutSeconds)
    {
        float deadline = Time.realtimeSinceStartup + Mathf.Max(1f, timeoutSeconds);
        while (!handle.IsDone && Time.realtimeSinceStartup < deadline)
            yield return null;

        if (!handle.IsDone)
            Debug.LogWarning($"[热更] 异步操作超时（{timeoutSeconds:F0}s）");
    }

    static string NormalizeName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        return name.Replace("(Clone)", "").Trim();
    }

    /// <summary>场景里复制出来的珊瑚会带 " (1)" 后缀，匹配数值表时去掉；音频/预制体名不受影响。</summary>
    static string NormalizeSpawnerName(string name)
    {
        string key = NormalizeName(name);
        int open = key.LastIndexOf(" (", StringComparison.Ordinal);
        if (open <= 0 || !key.EndsWith(")", StringComparison.Ordinal)) return key;

        string number = key.Substring(open + 2, key.Length - open - 3);
        int parsed;
        return int.TryParse(number, out parsed) ? key.Substring(0, open).Trim() : key;
    }
}
