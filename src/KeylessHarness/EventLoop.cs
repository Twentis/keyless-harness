using System.Collections.Concurrent;

namespace KeylessHarness;

/// <summary>
/// One thread runs all of the program's state, like Node's event loop. HTTP requests, process output, timers and
/// console input are posted here, and every await inside resumes here, so the state needs no locks.
/// </summary>
public sealed class EventLoop : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback cb, object state)> _queue = new();
    Thread _thread;
    public Action<Exception> OnError;

    public bool IsLoopThread => Thread.CurrentThread == _thread;

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "keyless loop" };
        _thread.Start();
    }

    void Run()
    {
        SetSynchronizationContext(this);
        foreach (var (cb, state) in _queue.GetConsumingEnumerable())
        {
            try { cb(state); } catch (Exception e) { try { OnError?.Invoke(e); } catch { } }
        }
    }

    public override void Post(SendOrPostCallback d, object state) => _queue.Add((d, state));

    public override void Send(SendOrPostCallback d, object state)
    {
        if (IsLoopThread) { d(state); return; }
        using var done = new ManualResetEventSlim();
        Exception err = null;
        Post(_ => { try { d(state); } catch (Exception e) { err = e; } finally { done.Set(); } }, null);
        done.Wait();
        if (err != null) throw err;
    }

    public override SynchronizationContext CreateCopy() => this;

    public void Post(Action a) => Post(_ => a(), null);

    /// <summary>Runs an async function on the loop; the task completes when it does.</summary>
    public Task InvokeAsync(Func<Task> f)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { await f(); tcs.TrySetResult(); }
            catch (Exception e) { tcs.TrySetException(e); }
        }, null);
        return tcs.Task;
    }

    public Task<T> InvokeAsync<T>(Func<Task<T>> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { tcs.TrySetResult(await f()); }
            catch (Exception e) { tcs.TrySetException(e); }
        }, null);
        return tcs.Task;
    }

    /// <summary>setTimeout: the callback runs on the loop unless the returned source is cancelled first.</summary>
    public CancellationTokenSource SetTimeout(int ms, Action a)
    {
        var cts = new CancellationTokenSource();
        Task.Delay(Math.Max(0, ms), cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Post(() => { if (!cts.IsCancellationRequested) a(); });
        }, TaskScheduler.Default);
        return cts;
    }

    public static void Clear(CancellationTokenSource cts) { try { cts?.Cancel(); } catch { } }

    /// <summary>setInterval with an async body; runs until the program ends.</summary>
    public void Every(int ms, Func<Task> f) => Post(async () =>
    {
        while (true)
        {
            await Task.Delay(ms);
            try { await f(); } catch (Exception e) { OnError?.Invoke(e); }
        }
    });

    /// <summary>Runs <paramref name="f"/> on a fresh loop and waits for it (used by tests and short tools).</summary>
    public static T RunSync<T>(Func<Task<T>> f)
    {
        var loop = new EventLoop();
        loop.Start();
        return loop.InvokeAsync(f).GetAwaiter().GetResult();
    }

    public static void RunSync(Func<Task> f) => RunSync<bool>(async () => { await f(); return true; });
}

/// <summary>Promise-chain style serial queue: each job starts after the previous one settled.</summary>
public sealed class SerialQueue
{
    Task _tail = Task.CompletedTask;

    public Task<T> Run<T>(Func<Task<T>> fn)
    {
        var prev = _tail;
        var run = After(prev, fn);
        _tail = run.ContinueWith(_ => { }, TaskScheduler.Default);
        return run;
    }

    static async Task<T> After<T>(Task prev, Func<Task<T>> fn)
    {
        try { await prev; } catch { }
        return await fn();
    }
}
