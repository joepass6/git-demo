using UnityEngine;

/// <summary>
/// 让场景侧的「倒水女神」美术严格跟随珊瑚页（珊瑚UI）一起显示 / 隐藏。
/// 挂在珊瑚UI上：OnEnable / OnDisable 与面板自身的开关是同一次 SetActive，
/// 不轮询、不依赖具体是谁打开的（徽章点击、教程兜底打开、缩小窗收起等路径都能覆盖）。
/// </summary>
public class CoralGoddessVisibility : MonoBehaviour
{
    [Tooltip("跟随珊瑚页显隐的场景对象（倒水女神）")]
    public GameObject goddess;

    void OnEnable()
    {
        if (goddess != null) goddess.SetActive(true);
    }

    void OnDisable()
    {
        if (goddess != null) goddess.SetActive(false);
    }
}
