using AutoLoginNet.Presentation.Mvvm;
using CommunityToolkit.Mvvm.Input;

namespace AutoLoginNet.Tests;

/// <summary>
/// 视图模型基础设施的回归测试：属性变更通知与异步命令的执行状态。
/// 这些行为被所有页面共用，出问题时症状分散在各页面，因此集中钉住。
/// </summary>
[TestClass]
public sealed class MvvmTests
{
    [TestMethod]
    public void SetProperty_WhenValueChanges_RaisesPropertyChangedOnce()
    {
        // 值真正变化时只通知一次，界面才不会被重复重绘
        var target = new TestObservable();
        var changed = new List<string?>();
        target.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        target.Count = 1;

        Assert.AreEqual(1, changed.Count, "值变化只应触发一次 PropertyChanged");
        Assert.AreEqual(nameof(TestObservable.Count), changed[0], "通知的属性名应与被改属性一致");
    }

    [TestMethod]
    public void SetProperty_WhenValueIsUnchanged_RaisesNothing()
    {
        // 同值赋值必须被吞掉，否则绑定会做无意义的刷新
        var target = new TestObservable { Count = 1 };
        var changed = new List<string?>();
        target.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        target.Count = 1;

        Assert.AreEqual(0, changed.Count, "同值赋值不应触发 PropertyChanged");
    }

    [TestMethod]
    public void OnPropertiesChanged_NotifiesEveryPropertyNameExactlyOnce()
    {
        // 批量通知用于一次改动影响多个派生属性：每个属性名各发一次，且保持传入顺序
        var target = new TestObservable();
        var changed = new List<string?>();
        target.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        target.NotifyAll(nameof(TestObservable.Count), nameof(TestObservable.Label), nameof(TestObservable.IsReady));

        CollectionAssert.AreEqual(
            new[] { nameof(TestObservable.Count), nameof(TestObservable.Label), nameof(TestObservable.IsReady) },
            changed,
            "每个属性名应各通知一次，不得重复或遗漏");
    }

    [TestMethod]
    public async Task AsyncRelayCommand_WhileExecuting_DisablesAndThenRestoresCanExecute()
    {
        // 执行期间自锁是为了防止连点造成并发操作（例如并发写 hosts 或系统跃点）
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int executions = 0;
        var command = new AsyncRelayCommand(async () =>
        {
            executions++;
            await gate.Task;
        });

        Assert.IsTrue(command.CanExecute(null), "命令初始应可用");

        Task execution = command.ExecuteAsync(null);

        Assert.AreEqual(1, executions, "ExecuteAsync 应立即开始执行");
        Assert.IsFalse(command.CanExecute(null), "执行期间 CanExecute 应为 false");

        gate.SetResult();
        await execution;

        Assert.IsTrue(command.CanExecute(null), "执行结束后 CanExecute 应恢复 true");
    }

    [TestMethod]
    public async Task AsyncRelayCommand_WhenExecutionThrows_ExceptionIsObservableThroughExecutionTask()
    {
        // 不能用 async void 的 Execute 断言异常：异常只会被静默吞掉，
        // 因此这里走 ExecuteAsync，从 ExecutionTask 观察原始异常。
        // 先 await 一次再抛，确保异常落在任务上而不是 ExecuteAsync 调用点。
        var command = new AsyncRelayCommand(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("测试异常");
        });

        _ = command.ExecuteAsync(null);

        Assert.IsNotNull(command.ExecutionTask, "启动后应记录执行任务");
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => command.ExecutionTask!);

        Assert.AreEqual("测试异常", error.Message, "ExecutionTask 应带回原始异常");
        Assert.IsTrue(command.CanExecute(null), "异常后应恢复可用，允许用户重试");
    }

    /// <summary>暴露基类 protected 成员的测试子类。</summary>
    private sealed class TestObservable : ObservableObject
    {
        private int _count;
        private string _label = string.Empty;
        private bool _isReady;

        public int Count
        {
            get => _count;
            set => SetProperty(ref _count, value);
        }

        public string Label
        {
            get => _label;
            set => SetProperty(ref _label, value);
        }

        public bool IsReady
        {
            get => _isReady;
            set => SetProperty(ref _isReady, value);
        }

        public void NotifyAll(params string[] propertyNames) => OnPropertiesChanged(propertyNames);
    }
}
