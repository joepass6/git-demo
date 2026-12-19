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

        关闭交换宝();
    }

    /// <summary>
    /// 珊瑚界面关闭时，把还开着「交换宝」一起关掉。
    /// 交换宝是珊瑚UI的子物体：父级关掉后它只是 activeInHierarchy=false，activeSelf 仍是 true，
    /// 下次打开珊瑚界面会自己弹回来；这里把它的 activeSelf 也置 false。
    /// 用「立即关闭」而不是 Close()：Close() 会播收起动画，而且换到宝物的 2 秒展示期内会被保护挡住、根本关不掉。
    /// </summary>
    void 关闭交换宝()
    {
        var 列表 = GetComponentsInChildren<交换宝>(true);
        for (int i = 0; i < 列表.Length; i++)
        {
            if (列表[i] == null) continue;
            列表[i].立即关闭();
        }
    }
}
