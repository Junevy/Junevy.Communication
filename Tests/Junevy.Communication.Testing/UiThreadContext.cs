using System.Collections.Concurrent;

namespace Junevy.Communication.Testing;

/// <summary>
/// 模拟界面线程（WPF 的 Dispatcher、WinForms 的消息循环）：一个专用线程按投递顺序执行回调，
/// 线程上的 <see cref="SynchronizationContext.Current"/> 指向它自己，因此线程上的 <c>await</c> 会回到这个线程继续。
/// </summary>
/// <remarks>
/// 与真实界面线程一样，在这个线程上同步等待一个需要回到它的任务会死锁。用它验证库的同步 API（例如 <c>Dispose()</c>）
/// 不依赖调用方的同步上下文：把调用放进 <see cref="RunAsync(Action)"/>，再用 <see cref="Arrival"/> 限时等待。
/// 死锁时线程永远阻塞；它是后台线程，不会阻止测试进程退出。
/// </remarks>
public sealed class UiThreadContext : IDisposable
{
    private readonly BlockingCollection<Callback> queue = new();
    private readonly Context context;

    /// <summary>启动界面线程。</summary>
    public UiThreadContext()
    {
        context = new Context(this);
        var thread = new Thread(Pump) { IsBackground = true, Name = "Simulated UI thread" };
        thread.Start();
    }

    /// <summary>在界面线程上执行一个同步操作。</summary>
    /// <param name="action">要执行的操作。</param>
    /// <returns>操作在界面线程上执行完时完成；操作抛出的异常经它原样抛出。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> 为 null。</exception>
    public Task RunAsync(Action action)
    {
        if (action == null)
            throw new ArgumentNullException(nameof(action));

        return RunAsync(() =>
        {
            action();
            return Task.CompletedTask;
        });
    }

    /// <summary>在界面线程上执行一个异步操作；操作里的 <c>await</c> 回到界面线程继续，与界面事件处理器相同。</summary>
    /// <param name="action">要执行的操作。</param>
    /// <returns>操作结束时完成；操作抛出的异常经它原样抛出。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> 为 null。</exception>
    public Task RunAsync(Func<Task> action)
    {
        if (action == null)
            throw new ArgumentNullException(nameof(action));

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(_ => Start(action, completion), null);
        return completion.Task;
    }

    /// <summary>停止接收新的回调；线程执行完已投递的回调后退出（死锁时不会退出）。</summary>
    public void Dispose() => queue.CompleteAdding();

    // 操作在界面线程上开始（它内部的 await 回到界面线程）；结果在线程池上转交，不再占用界面线程。
    private static void Start(Func<Task> action, TaskCompletionSource<bool> completion)
    {
        Task running;
        try
        {
            running = action();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
            return;
        }

        running.ContinueWith(
            finished =>
            {
                if (finished.IsFaulted)
                    completion.TrySetException(finished.Exception!.InnerExceptions);
                else if (finished.IsCanceled)
                    completion.TrySetCanceled();
                else
                    completion.TrySetResult(true);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void Pump()
    {
        SynchronizationContext.SetSynchronizationContext(context);
        foreach (Callback callback in queue.GetConsumingEnumerable())
            callback.Invoke();
    }

    private readonly struct Callback
    {
        private readonly SendOrPostCallback callback;
        private readonly object? state;

        public Callback(SendOrPostCallback callback, object? state)
        {
            this.callback = callback;
            this.state = state;
        }

        public void Invoke() => callback(state);
    }

    // 只支持 Post：Send 需要在调用方线程上等待界面线程，测试用不到，按界面框架的做法也不在这里实现。
    private sealed class Context : SynchronizationContext
    {
        private readonly UiThreadContext owner;

        public Context(UiThreadContext owner) => this.owner = owner;

        public override void Post(SendOrPostCallback d, object? state) => owner.queue.Add(new Callback(d, state));

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The simulated UI thread only supports Post.");

        public override SynchronizationContext CreateCopy() => this;
    }
}
