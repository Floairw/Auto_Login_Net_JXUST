using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoLoginNet.Presentation.Mvvm;

/// <summary>
/// 视图模型基类：属性变更通知由 CommunityToolkit.Mvvm 的 ObservableObject 提供，
/// 这里只补一个批量通知辅助方法。
/// <para>
/// 新代码优先使用源生成器：字段标 [ObservableProperty] 即生成属性，
/// 方法标 [RelayCommand] 即生成命令，不再手写 setter 与命令字段。
/// 存量视图模型仍可继续使用 SetProperty/OnPropertyChanged，行为保持不变。
/// </para>
/// </summary>
public abstract class ObservableObject : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    /// <summary>批量通知依赖属性。</summary>
    protected void OnPropertiesChanged(params string[] propertyNames)
    {
        foreach (string name in propertyNames)
        {
            OnPropertyChanged(name);
        }
    }
}
