using BetterGenshinImpact.GameTask.Trigger;
using BetterGenshinImpact.GameTask.Workflow;

namespace BetterGenshinImpact.GameTask.WuWa.Workflow;

/// <summary>
/// 鸣潮「邮件」元素的工作流节点:模板匹配命中后画框 + 记日志 + 点一下。
/// 动作全走基类的默认 <c>Operation</c>,这里只给模板路径。
///
/// 模板文件名同时充当搜索区域的信息源 —— <see cref="TemplateImage"/> 会把它解析成
/// name=email、ROI=(1210,1018,48,34)、padding=20(默认),实际搜索区 = (1190,998,88,74)。
/// 模板是绝对坐标(1920x1080 基准),换分辨率就对不上。
/// </summary>
public sealed class WuWaEmailWorkflowNode : ImageWorkflowNode
{
    protected override string TemplatePath => @"GameTask\WuWa\Workflow\tmp\email_1210_1018_48x34.png";
}
