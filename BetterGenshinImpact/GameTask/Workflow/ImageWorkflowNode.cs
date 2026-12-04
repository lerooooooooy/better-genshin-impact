using System;
using BetterGenshinImpact.GameTask.Trigger;

namespace BetterGenshinImpact.GameTask.Workflow;

/// <summary>
/// 模板匹配类节点基类:把「加载模板 → 在帧上匹配 → 按阈值判命中」收在基类,
/// 子类只要给出模板路径,以及命中之后要做什么(画框/点击/记日志)。
///
/// 模板文件名同时充当搜索区域信息源 —— <see cref="TemplateImage"/> 会把它解析成
/// name / ROI / padding,所以这里不需要额外的搜索区配置。
/// </summary>
public abstract class ImageWorkflowNode : WorkflowNode
{
    /// <summary>模板文件路径(相对程序目录)。子类指定。</summary>
    protected abstract string TemplatePath { get; }

    /// <summary>模板匹配阈值(CCoeffNormed)。默认 0.95。</summary>
    public double MatchThreshold { get; set; } = 0.95;

    private TemplateImage? _template;

    /// <summary>模板加载失败后置位,避免每帧都打一条异常日志。</summary>
    private bool _templateLoadFailed;

    /// <summary>默认识别实现:模板匹配 + 阈值判定。子类一般不用覆写。</summary>
    public override bool TryMatch(TriggerCaptureContent content, out TemplateMatchResult? result)
    {
        result = null;

        var template = GetTemplate();
        if (template is null)
        {
            return false;
        }

        var match = template.TryMatch(content);
        if (match.Score < MatchThreshold)
        {
            return false;
        }

        result = match;
        return true;
    }

    /// <summary>取(并懒加载)模板;null = 加载失败,不再重试。</summary>
    protected TemplateImage? GetTemplate()
    {
        if (_template is not null)
        {
            return _template;
        }

        if (_templateLoadFailed)
        {
            return null;
        }

        try
        {
            _template = TemplateImage.FromFile(TemplatePath, MatchThreshold);
        }
        catch (Exception ex)
        {
            _templateLoadFailed = true;
            Log.Error(ex, "模板加载失败: {Path}", TemplatePath);
            return null;
        }

        return _template;
    }

    public override void Dispose()
    {
        _template?.Template.Dispose();
        _template = null;
        base.Dispose();
    }
}
