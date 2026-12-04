using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.GameTask.Workflow;

/// <summary>
/// 工作流节点的日志工具:自己从 DI 取 logger(不用外部注入),顺带封装限流。
///
/// 限流是每个实例各自一份 —— 节点实例即限流单元:
/// 同一个目标会连续多帧命中,不限速会把日志刷爆。
/// </summary>
public sealed class WorkflowLog
{
    /// <summary>默认限流间隔(毫秒)。</summary>
    public const int DefaultIntervalMs = 1000;

    private readonly ILogger _logger;

    /// <summary>上次限流日志的输出时刻(Stopwatch 时间戳)。</summary>
    private long _lastTimestamp;

    /// <summary>上次限流错误日志的输出时刻。跟信息通道分开,互不影响。</summary>
    private long _lastErrorTimestamp;

    /// <summary>限流间隔(毫秒),可按节点调整。</summary>
    public int IntervalMs { get; set; } = DefaultIntervalMs;

    private WorkflowLog(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>按类型取一份日志(category = 类型全名)。</summary>
    public static WorkflowLog For(Type categoryType)
    {
        return new WorkflowLog(CreateLogger(categoryType));
    }

    public static WorkflowLog For<T>()
    {
        return For(typeof(T));
    }

    private static ILogger CreateLogger(Type categoryType)
    {
        try
        {
            var factory = App.GetService<ILoggerFactory>();
            if (factory is not null)
            {
                return factory.CreateLogger(categoryType);
            }
        }
        catch (Exception)
        {
            // App 还没初始化好(非 GUI 进程 / 静态初始化失败)时退回空日志,
            // 不能因为拿不到 logger 就把工作流打挂。
        }

        return NullLogger.Instance;
    }

    public void Information(string message, params object?[] args)
    {
        _logger.LogInformation(message, args);
    }

    public void Error(Exception ex, string message, params object?[] args)
    {
        _logger.LogError(ex, message, args);
    }

    /// <summary>
    /// 限流日志:距上一次输出不足 <see cref="IntervalMs"/> 时直接丢弃。
    /// </summary>
    public void InformationThrottled(string message, params object?[] args)
    {
        var now = Stopwatch.GetTimestamp();
        if ((now - _lastTimestamp) * 1000.0 / Stopwatch.Frequency < IntervalMs)
        {
            return;
        }

        _lastTimestamp = now;
        Information(message, args);
    }

    /// <summary>
    /// 限流错误日志:每帧都可能失败的调用(比如 OCR)用这个,免得刷屏。
    /// 跟 <see cref="InformationThrottled"/> 是两条独立的通道。
    /// </summary>
    public void ErrorThrottled(Exception ex, string message, params object?[] args)
    {
        var now = Stopwatch.GetTimestamp();
        if ((now - _lastErrorTimestamp) * 1000.0 / Stopwatch.Frequency < IntervalMs)
        {
            return;
        }

        _lastErrorTimestamp = now;
        Error(ex, message, args);
    }
}
