using System.Collections.ObjectModel;
using System.Diagnostics;
using AiImageTool.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiImageTool.Ui;

public sealed record DrawingRequest(Site Site, Options Options, string Prompt, byte[][] Images, string Folder, bool Remember,
    string? Pair = null, string? Parent = null, string? TaskId = null, long Created = 0);

public enum JobState { Waiting, Running, Stopping, Saving, Completed, Failed, Cancelled, Interrupted }
public sealed record DrawingJobRestore(DrawingRequest Request, JobState State, string Message, Work? Result, long Created);

public sealed partial class DrawingJob : ObservableObject
{
    private readonly DrawingRequest request;
    public DrawingJob(int number, DrawingRequest request)
    {
        Number = number;
        this.request = request;
    }
    public int Number { get; }
    public string Id => request.TaskId ?? $"job-{Number}";
    public DateTime Created => request.Created > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(request.Created).LocalDateTime : DateTime.Now;
    public string Model => request.Options.Model;
    public string Title => $"#{Number} · {request.Site.Name} · {Model}";
    public string Kind => request.Pair != null ? "双模型" : request.Images.Length > 0 ? "改图" : "文生图";
    public string Description => request.Prompt.ReplaceLineEndings(" ");
    public string? Pair => request.Pair;
    internal DrawingRequest Request => request;
    internal CancellationTokenSource? Cancellation { get; set; }
    internal Stopwatch Watch { get; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Label)), NotifyPropertyChangedFor(nameof(CanStop)),
     NotifyPropertyChangedFor(nameof(CanRetry)), NotifyPropertyChangedFor(nameof(Finished))]
    private JobState _state;
    [ObservableProperty] private string _message = "等待执行";
    [ObservableProperty] private string _duration = "—";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasResult))] private Work? _result;
    public bool HasResult => Result != null;
    public bool CanStop => State is JobState.Waiting or JobState.Running;
    public bool CanRetry => State is JobState.Failed or JobState.Cancelled or JobState.Interrupted;
    public bool Finished => CanRetry || State == JobState.Completed;
    public string Label => State switch
    {
        JobState.Waiting => "排队中", JobState.Running => "生成中", JobState.Saving => "保存中",
        JobState.Stopping => "取消中", JobState.Cancelled => "已取消", JobState.Completed => "已完成", JobState.Interrupted => "上次中断", _ => "失败"
    };
    public void Stop()
    {
        if (!CanStop) return;
        if (State == JobState.Waiting)
        {
            State = JobState.Cancelled;
            Message = "已取消，未发送请求。";
        }
        else
        {
            State = JobState.Stopping;
            Cancellation?.Cancel();
        }
    }
}

// 队列只在 UI 线程调度。请求和文件写入异步完成；降低并发不会中断正在执行的任务。
public sealed partial class DrawingQueue : ObservableObject
{
    private readonly Func<DrawingJob, CancellationToken, Task> _execute;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _next, _running;
    public ObservableCollection<DrawingJob> Jobs { get; } = [];
    public int[] Limits { get; } = [1, 2, 3, 4];
    [ObservableProperty] private int _limit = 1;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _summary = "任务队列";
    public event Action<DrawingJob>? Ended;
    public event Action<DrawingJob>? Changed;
    public DrawingQueue(Func<DrawingJob, CancellationToken, Task> execute)
    {
        _execute = execute;
        _clock.Tick += (_, _) =>
        {
            foreach (var job in Jobs.Where(j => j.Watch.IsRunning)) job.Duration = $"{job.Watch.Elapsed.TotalSeconds:F0} 秒";
        };
    }

    partial void OnLimitChanged(int value) => Pump();

    public DrawingJob[] Submit(params DrawingRequest[] requests)
    {
        var normalized = requests.Select(r => r.TaskId is null ? r with { TaskId = Guid.NewGuid().ToString("N") } : r).ToArray();
        if (Jobs.Count(j => !j.Finished) + normalized.Length > 30) throw new InvalidOperationException("最多同时保留 30 个未完成任务。");
        // 同一次对比共用一份只读的参考图字节，避免同时提交大图时无限占用内存。
        long bytes = Jobs.Select(j => j.Request).Concat(normalized).SelectMany(r => r.Images).Distinct().Sum(b => b.LongLength);
        if (bytes > 256L * 1024 * 1024) throw new InvalidOperationException("队列参考图超过 256 MB，请先清理已结束的任务。");
        var batch = normalized.Select(r => new DrawingJob(++_next, r)).ToArray();
        foreach (var job in batch) { Jobs.Insert(0, job); Changed?.Invoke(job); }
        foreach (var old in Jobs.Where(j => j.Finished).Skip(100).ToArray()) Jobs.Remove(old);
        Pump();
        return batch;
    }

    public DrawingJob[] Restore(IEnumerable<DrawingJobRestore> entries)
    {
        var batch = entries.OrderBy(e => e.Created).Select(entry =>
        {
            var job = new DrawingJob(++_next, entry.Request) { State = entry.State, Message = entry.Message, Result = entry.Result };
            Jobs.Insert(0, job);
            Changed?.Invoke(job);
            return job;
        }).ToArray();
        Pump();
        return batch;
    }

    public void Cancel(DrawingJob job)
    {
        bool wasWaiting = job.State == JobState.Waiting;
        job.Stop();
        if (wasWaiting) Ended?.Invoke(job);
        Changed?.Invoke(job);
        Pump();
        Update();
    }

    [RelayCommand]
    private void StopJob(DrawingJob? job)
    {
        if (job != null) Cancel(job);
    }

    [RelayCommand]
    private void RetryJob(DrawingJob? job)
    {
        if (job is not { CanRetry: true }) return;
        Submit(job.Request with { TaskId = Guid.NewGuid().ToString("N"), Created = DateTimeOffset.Now.ToUnixTimeMilliseconds() });
    }

    [RelayCommand] private void ClearFinished()
    {
        foreach (var job in Jobs.Where(j => j.Finished).ToArray()) Jobs.Remove(job);
        Update();
    }

    private void Update()
    {
        int waiting = Jobs.Count(j => j.State == JobState.Waiting);
        Busy = waiting + _running != 0;
        Summary = Busy ? $"队列 · {_running} 运行 / {waiting} 等待" : $"任务队列 ({Jobs.Count})";
        if (Busy) _clock.Start(); else _clock.Stop();
    }

    private void Pump()
    {
        while (_running < Math.Clamp(Limit, 1, 4) && Jobs.LastOrDefault(j => j.State == JobState.Waiting) is { } next)
        {
            _running++;
            next.State = JobState.Running;
            Changed?.Invoke(next);
            _ = Execute(next);
        }
        Update();
    }

    private async Task Execute(DrawingJob job)
    {
        using var cancel = new CancellationTokenSource();
        job.Cancellation = cancel;
        job.Watch.Start();
        job.Message = "生成中，取消等待不保证停止服务端计费。";
        Changed?.Invoke(job);
        try
        {
            await _execute(job, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            job.State = JobState.Completed;
            Changed?.Invoke(job);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            job.State = JobState.Cancelled;
            job.Message = "已停止等待，服务端仍可能计费。";
            Changed?.Invoke(job);
        }
        catch (Exception ex)
        {
            job.State = JobState.Failed;
            job.Message = ImageApi.Explain(ex);
            Changed?.Invoke(job);
        }
        finally
        {
            job.Watch.Stop();
            job.Duration = $"{job.Watch.Elapsed.TotalSeconds:F1} 秒";
            job.Cancellation = null;
            Changed?.Invoke(job);
            _running--;
            Pump();
            Ended?.Invoke(job);
        }
    }
}
