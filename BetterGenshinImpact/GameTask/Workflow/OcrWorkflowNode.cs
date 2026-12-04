using System;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Trigger;
using OpenCvSharp;
using CvPoint = OpenCvSharp.Point;
using CvRect = OpenCvSharp.Rect;

namespace BetterGenshinImpact.GameTask.Workflow;

/// <summary>
/// 文字识别(OCR)类节点基类:在固定 ROI 内跑 PaddleOCR,任一 region 文本含
/// <see cref="TargetText"/> 子串即命中。
///
/// 命中时把识别到的文字 bbox 换算到 capture 坐标,包成 <see cref="TemplateMatchResult"/> 返回,
/// 这样 Operation 拿到的 result 跟模板匹配节点是同一形状 —— 画框、点击都能直接用。
/// </summary>
public abstract class OcrWorkflowNode : WorkflowNode
{
    /// <summary>OCR 搜索区域(capture 坐标系)。子类指定。</summary>
    protected abstract CvRect SearchRoi { get; }

    /// <summary>要匹配的文本(子串)。子类指定。</summary>
    protected abstract string TargetText { get; }

    /// <summary>OCR 置信度下限,低于不算命中。默认 0.8。</summary>
    public double MinScore { get; set; } = 0.95;

    /// <summary>最近一次命中时,识别到的文字所在区域(capture 坐标系);miss 时 null。</summary>
    public CvRect? LastTextRect { get; private set; }

    /// <summary>最近一次命中时识别到的原文。</summary>
    public string LastText { get; private set; } = string.Empty;

    public override bool TryMatch(TriggerCaptureContent content, out TemplateMatchResult? result)
    {
        result = null;
        LastTextRect = null;
        LastText = string.Empty;

        try
        {
            var safeRoi = ImageUtils.ClampRoi(SearchRoi, content.Image.Width, content.Image.Height);
            if (safeRoi.Width <= 0 || safeRoi.Height <= 0)
            {
                return false;
            }

            using var sub = new Mat(content.Image, safeRoi);
            var region = OcrFactory.Paddle.OcrResult(sub).FindRegionByText(TargetText);
            if (string.IsNullOrEmpty(region.Text) || region.Score < MinScore)
            {
                return false;
            }

            // region.Rect 是四边形,BoundingRect() 取轴对齐外框;
            // 坐标换算:子图 (0,0) 对应 capture 的 safeRoi 起点,加偏移回 capture 坐标。
            var bb = region.Rect.BoundingRect();
            var absRect = new CvRect(safeRoi.X + bb.X, safeRoi.Y + bb.Y, bb.Width, bb.Height);
            LastTextRect = absRect;
            LastText = region.Text;

            result = new TemplateMatchResult(safeRoi, new CvPoint(bb.X, bb.Y), region.Score, absRect);
            return true;
        }
        catch (Exception ex)
        {
            // OCR 每帧都跑,异常不能刷屏 —— 限流输出。
            Log.ErrorThrottled(ex, "OCR 识别失败: 目标={Text}", TargetText);
            return false;
        }
    }
}
