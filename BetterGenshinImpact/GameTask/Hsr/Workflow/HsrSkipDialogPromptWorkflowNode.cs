using BetterGenshinImpact.GameTask.Workflow;
using CvRect = OpenCvSharp.Rect;
using TemplateMatchResult = BetterGenshinImpact.GameTask.Trigger.TemplateMatchResult;
using TriggerCaptureContent = BetterGenshinImpact.GameTask.Trigger.TriggerCaptureContent;

namespace BetterGenshinImpact.GameTask.Hsr.Workflow;

/// <summary>
/// 星铁「是否跳过当前段落对话」提示的文字识别节点:在固定区域(752, 165, 410x359)里 OCR 找这句提示。
///
/// 命中后画框 + 记日志,但不点击 —— 这个节点只负责「确认弹窗确实出来了」,
/// 它的作用是把工作流链推进到「确认」节点,由那个节点去点按钮。
///
/// 区域是绝对坐标(1920x1080 基准),换分辨率就对不准。
/// </summary>
public sealed class HsrSkipDialogPromptWorkflowNode : OcrWorkflowNode
{
    protected override CvRect SearchRoi { get; } = new(752, 165, 410, 359);

    protected override string TargetText => "是否跳过当前段落对话";

    public override string Label => "HsrSkipDialogPrompt";

    /// <summary>只反馈不动作:画框 + 记日志,不点击。</summary>
    public override void Operation(TriggerCaptureContent content, TemplateMatchResult? result)
    {
        DrawAndLog(content, result);
    }
}
