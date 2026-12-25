using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.Tests;

/// <summary>共享网络写闸：并发调用必须排队执行，不能丢弃后一次操作。</summary>
[TestClass]
public sealed class NetworkWriteGateTests
{
    [TestMethod]
    public async Task RunAsync_ConcurrentCalls_QueueAndBothRunInOrder()
    {
        var gate = new NetworkWriteGate();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<int>();
        var statusMessages = new List<string>();

        Task first = gate.RunAsync(
            async () =>
            {
                order.Add(1);
                firstEntered.SetResult();
                await releaseFirst.Task.ConfigureAwait(false);
                order.Add(2);
            },
            statusMessages.Add);

        await firstEntered.Task.ConfigureAwait(false);
        Task second = gate.RunAsync(
            async () =>
            {
                await Task.Yield();
                order.Add(3);
            },
            statusMessages.Add);

        Assert.IsFalse(second.IsCompleted, "后到的网络写入应排队等待而不是被丢弃");
        releaseFirst.SetResult();
        await Task.WhenAll(first, second).ConfigureAwait(false);

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, order);
        Assert.AreEqual(0, statusMessages.Count, "排队执行不应再用忙提示覆盖调用方状态");
    }
}
