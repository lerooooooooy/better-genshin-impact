using System;
using System.Diagnostics;
using BetterGenshinImpact.GameTask.Trigger;
using BetterGenshinImpact.View.Windows;

namespace BetterGenshinImpact.GameTask.Workflow;

/// <summary>
/// 工作流节点基类:单帧 TryMatch → 命中则执行 Operation → 按 SuccessTemplate 推进。
///
/// 与 <c>Trigger.WorkflowNodeBase</c> 是两套并存、互不影响的节点体系。
/// 相比旧基类,本类把「可选」的部分都给了默认值:
/// - <see cref="Label"/> 默认取实现类名,不用每个子类重复写;
/// - <see cref="MaxRetries"/> 默认 30、<see cref="SuccessTemplate"/>/<see cref="FailTemplate"/> 默认 null,
///   都不需要构造时传入,需要时随时改;
/// - <see cref="TryMatch"/>/<see cref="Operation"/> 是空默认实现,子类按需覆写。
/// </summary>
public abstract class WorkflowNode : IDisposable
{
    /// <summary>
    /// 当前采集会话的 overlay:dispatcher 采集时登记,停止时注销。
    /// 全局只有一个位 —— 同一时刻只会有一个游戏在采集;以后要并行多游戏再改成按游戏分槽。
    /// </summary>
    public static TriggerOverlayWindow? CurrentOverlay { get; internal set; }

    private WorkflowLog? _log;

    /// <summary>节点名(日志 / 调试用),默认取实现类名。</summary>
    public virtual string Label => GetType().Name;

    /// <summary>
    /// 节点日志:自己取,不用外部注入。每个节点实例一份,限流状态互不影响。
    /// </summary>
    protected WorkflowLog Log => _log ??= WorkflowLog.For(GetType());

    /// <summary>
    /// 当前 overlay,画框用。overlay 会随采集会话重建,所以每次现读、不缓存。
    /// </summary>
    protected TriggerOverlayWindow? Overlay => CurrentOverlay;

    /// <summary>连续未命中上限,达到后切换到 <see cref="FailTemplate"/>。默认 30。</summary>
    public int MaxRetries { get; set; } = 30;

    /// <summary>连续未命中计数,命中后归零。</summary>
    public int RetryCount { get; private set; }

    /// <summary>命中后切换到的下一节点;null = 工作流结束。</summary>
    public WorkflowNode? SuccessTemplate { get; set; }

    /// <summary>
    /// 重试耗尽后切换到的失败路径节点,用于「主路径失败 → 走备选检测」这类恢复分支;
    /// null = 失败时直接终止工作流。
    /// </summary>
    public WorkflowNode? FailTemplate { get; set; }

    /// <summary>
    /// 默认命中动作的点击冷却(毫秒)。默认 1000。
    /// 扫描式驱动每帧都会命中同一个目标(按钮没被消费掉就一直匹配得上),
    /// 不限速的话每帧都会点一次。
    /// </summary>
    public int ClickCooldownMs { get; set; } = 1000;

    private long _lastClickTimestamp;

    /// <summary>按 <see cref="ClickCooldownMs"/> 节流:现在是否允许执行点击。</summary>
    protected bool ShouldClick()
    {
        var now = Stopwatch.GetTimestamp();
        if ((now - _lastClickTimestamp) * 1000.0 / Stopwatch.Frequency < ClickCooldownMs)
        {
            return false;
        }

        _lastClickTimestamp = now;
        return true;
    }

    /// <summary>
    /// 识别类节点的默认命中反馈:画框 + 记日志。只反馈不动作 ——
    /// 需要「看到命中但不点」的节点覆写 <see cref="Operation"/> 调它。
    /// </summary>
    protected void DrawAndLog(TriggerCaptureContent content, TemplateMatchResult? result)
    {
        if (result is null)
        {
            return;
        }

        var rect = result.AbsRect;
        TriggerOverlayWindow.DrawMatchRect(
            Overlay,
            new System.Drawing.Rectangle(rect.X, rect.Y, rect.Width, rect.Height),
            content,
            $"{Label} {result.Score:F3}");

        Log.InformationThrottled("{Label} 命中: 位置=({X},{Y}) 得分={Score:F3}",
            Label, rect.X, rect.Y, result.Score);
    }

    /// <summary>
    /// 识别类节点的默认命中动作:画框 + 记日志 + 点命中区域里的随机一点(带冷却)。
    /// 默认后台投递点击 —— 不抢焦点、不动用户的鼠标指针。
    /// 随机落点是为了不每次都点在同一个像素上。
    /// </summary>
    protected void DrawAndClick(TriggerCaptureContent content, TemplateMatchResult? result)
    {
        DrawAndLog(content, result);

        if (result is null)
        {
            return;
        }

        if (!ShouldClick())
        {
            return;
        }

        WorkflowClick.ClickMatchRect(content, result.AbsRect);
    }

    /// <summary>在给定帧上尝试匹配,默认不命中。子类覆写。</summary>
    public virtual bool TryMatch(TriggerCaptureContent content, out TemplateMatchResult? result)
    {
        result = null;
        return false;
    }

    /// <summary>
    /// 命中后执行的动作,默认画框 + 记日志 + 点命中区域里的随机一点(带 <see cref="ClickCooldownMs"/> 冷却)。
    /// 子类需要别的动作(只记日志、连点两下……)就覆写它;要保留默认行为就调 <c>base.Operation</c>。
    /// </summary>
    public virtual void Operation(TriggerCaptureContent content, TemplateMatchResult? result)
    {
        DrawAndClick(content, result);
    }

    /// <summary>
    /// 工作流节点的核心入口:单帧 TryMatch + 命中则 Operation + 返回下一节点。
    /// 未命中时 RetryCount 累加,未达 <see cref="MaxRetries"/> 返回自身,达到则返回 <see cref="FailTemplate"/>。
    /// </summary>
    public WorkflowNode? MatchAndOperation(TriggerCaptureContent content, out TemplateMatchResult? result)
    {
        bool hit = TryMatch(content, out result);
        if (!hit)
        {
            RetryCount++;
            return RetryCount >= MaxRetries ? FailTemplate : this;
        }

        RetryCount = 0;
        Operation(content, result);
        return SuccessTemplate;
    }

    public virtual void Dispose()
    {
    }
}
