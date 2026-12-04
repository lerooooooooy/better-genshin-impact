using BetterGenshinImpact.GameTask.Workflow;
using CvRect = OpenCvSharp.Rect;

namespace BetterGenshinImpact.GameTask.WuWa.Workflow;

/// <summary>
/// 鸣潮「全部领取」文字识别节点:在固定区域(16, 925, 463x131)里 OCR 找「全部领取」。
/// 命中后走基类的默认动作:画框 + 记日志 + 点一下(后台投递)。
///
/// 区域是绝对坐标(1920x1080 基准),换分辨率要对不准。
/// </summary>
public sealed class WuWaClaimAllWorkflowNode : OcrWorkflowNode
{
    protected override CvRect SearchRoi { get; } = new(16, 925, 463, 131);

    protected override string TargetText => "全部领取";
}
