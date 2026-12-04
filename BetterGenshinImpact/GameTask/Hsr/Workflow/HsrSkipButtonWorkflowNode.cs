using System;
using System.Diagnostics;
using BetterGenshinImpact.GameTask.Trigger;
using BetterGenshinImpact.GameTask.Workflow;
using BetterGenshinImpact.View.Windows;

namespace BetterGenshinImpact.GameTask.Hsr.Workflow;

/// <summary>
/// 星铁「跳过」按钮(画面右上角四个 HUD 按钮里最左边那个)的工作流节点。
///
/// 识别走 <see cref="HsrSkipButtonDetector"/>:最小通道灰度 + CCoeffNormed 模板匹配,
/// 对半透明图标常见的背景/亮度变化免疫。
///
/// 识别门槛 <see cref="HsrSkipButtonDetector.MatchThreshold"/>(0.75,低门槛是为了把所有候选都画出来看得分),
/// 点击门槛另算(0.90):分数不够高只画框不点,避免误点。
///
/// 画框自己画(不借基类的自动画框):命中结果存在字段里,Operation 里画,
/// 这样触发器扫描到命中后可以直接执行 Operation,不用再跑一次检测。
/// </summary>
public sealed class HsrSkipButtonWorkflowNode : WorkflowNode
{
    /// <summary>
    /// 点击门槛(CCoeffNormed)。比 <see cref="HsrSkipButtonDetector.MatchThreshold"/> 高一档:
    /// 分数不够高只画框不点。
    ///
    /// 0.70 的来历:负样本最高 0.528(「快进」图标挪到按钮位),真按钮最低 0.74。
    /// 点击比画框更危险(误点会点到游戏 UI),所以门槛往负样本那边留余量。
    /// 得分每帧都在飘,1s 冷却内会撞到 0.74 以上,不会因为这一档而漏点。
    /// </summary>
    private const double ClickThreshold = 0.70;

    /// <summary>写匹配得分的最小间隔(毫秒)。同一目标会连续多帧命中,不限速会刷爆日志。</summary>
    private const int ScoreLogCooldownMs = 1000;

    /// <summary>写「未命中最高得分」的间隔帧数。</summary>
    private const int MissLogEveryN = 100;

    private readonly HsrSkipButtonDetector _detector = new();

    /// <summary>最近一次命中的检测结果(画框 / 点击用)。</summary>
    private HsrSkipButton? _hit;

    /// <summary>搜索区域匹配的历史最高得分,用于观察实际能到多少分。</summary>
    private double _bestScore;

    /// <summary>打「未命中」日志的计数。</summary>
    private int _missCounter;

    /// <summary>上次点击的时刻(Stopwatch 时间戳)。</summary>
    private long _lastClickTimestamp;

    /// <summary>上次写匹配得分的时刻(Stopwatch 时间戳)。</summary>
    private long _lastScoreLogTimestamp;

    public HsrSkipButtonWorkflowNode()
    {
        Label = "HsrSkipButton";
        MaxRetries = 30;
        SuccessTemplate = null;
    }

    public override string Label { get; }

    public override bool TryMatch(TriggerCaptureContent content, out TemplateMatchResult? result)
    {
        // 结果不是模板匹配对象 —— 画框在 Operation 里自己做。
        result = null;

        _hit = _detector.Detect(content.Image, out var bestScore);
        if (_hit is null)
        {
            _bestScore = Math.Max(_bestScore, bestScore);
            if (++_missCounter % MissLogEveryN == 0)
            {
                Log.Information("星铁跳过按钮:最高得分={Best:F3}(本次 {Cur:F3},阈值 {Threshold:F2})",
                    _bestScore, bestScore, HsrSkipButtonDetector.MatchThreshold);
            }

            return false;
        }

        return true;
    }

    public override void Operation(TriggerCaptureContent content, TemplateMatchResult? _)
    {
        var hit = _hit;
        if (hit is null)
        {
            return;
        }

        TriggerOverlayWindow.DrawMatchRect(
            Overlay,
            new System.Drawing.Rectangle(hit.Rect.X, hit.Rect.Y, hit.Rect.Width, hit.Rect.Height),
            content,
            $"HsrSkip {hit.Score:F3}");

        var now = Stopwatch.GetTimestamp();

        // 得分每秒写一条,方便观察识别质量(同一目标会连续多帧命中)。
        if ((now - _lastScoreLogTimestamp) * 1000.0 / Stopwatch.Frequency >= ScoreLogCooldownMs)
        {
            _lastScoreLogTimestamp = now;
            Log.Information("星铁跳过按钮: 位置=({X},{Y}) 得分={Score:F3}", hit.Rect.X, hit.Rect.Y, hit.Score);
        }

        // 分数不够高只画框,不点。
        if (hit.Score < ClickThreshold)
        {
            return;
        }

        if ((now - _lastClickTimestamp) * 1000.0 / Stopwatch.Frequency < ClickCooldownMs)
        {
            return;
        }

        _lastClickTimestamp = now;

        // 游戏在前台时发真实鼠标事件,后台时退回后台投递(不抢焦点)。
        WorkflowClick.ClickCapturePoint(
            content,
            hit.Rect.X + hit.Rect.Width / 2,
            hit.Rect.Y + hit.Rect.Height / 2);

        Log.Information("星铁跳过按钮命中: 位置=({X},{Y}) 得分={Score:F3},已点击",
            hit.Rect.X, hit.Rect.Y, hit.Score);
    }

    public override void Dispose()
    {
        _detector.Dispose();
        base.Dispose();
    }
}
