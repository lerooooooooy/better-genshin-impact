using BetterGenshinImpact.GameTask.Workflow;
using CvRect = OpenCvSharp.Rect;
using TemplateMatchResult = BetterGenshinImpact.GameTask.Trigger.TemplateMatchResult;
using TriggerCaptureContent = BetterGenshinImpact.GameTask.Trigger.TriggerCaptureContent;

namespace BetterGenshinImpact.GameTask.Hsr.Workflow;

/// <summary>
/// 星铁「确认」按钮的文字识别节点:在固定区域(973, 599, 384x379)里 OCR 找「确认」。
///
/// 点击走 <see cref="WorkflowClick.ClickCapturePoint"/> 而不是基类默认的后台投递:
/// 星铁是 Unity 游戏,后台 PostMessage 的鼠标消息它不吃(游戏在前台时才发真实鼠标事件)。
/// 这点和鸣潮的「确认」按钮是同一个坑(那边直接绕开了后台投递)。
///
/// 区域是绝对坐标(1920x1080 基准),换分辨率就对不准。
/// </summary>
public sealed class HsrSkipConfirmWorkflowNode : OcrWorkflowNode
{
    protected override CvRect SearchRoi { get; } = new(973, 599, 384, 379);

    protected override string TargetText => "确认";

    public override string Label => "HsrSkipConfirm";

    /// <summary>画框 + 记日志 + 点一下(带 1s 点击冷却 —— 弹窗没被关掉时每帧都匹配得上,不限速会连点)。</summary>
    public override void Operation(TriggerCaptureContent content, TemplateMatchResult? result)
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

        var rect = result.AbsRect;
        var x = rect.X + rect.Width / 2;
        var y = rect.Y + rect.Height / 2;

        var foreground = WorkflowClick.ClickCapturePoint(content, x, y);
        Log.Information("星铁确认按钮已点击: 位置=({X},{Y}) 方式={Way}",
            x, y, foreground ? "前台SendInput" : "后台PostMessage(游戏在后台,Unity不吃后台鼠标消息)");
    }
}
