using System;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using OpenCvSharp;
using CvRect = OpenCvSharp.Rect;

namespace BetterGenshinImpact.GameTask.Hsr;

/// <summary>
/// 星铁「跳过」按钮的识别结果。
/// </summary>
public sealed class HsrSkipButton
{
    /// <summary>按钮图标外接矩形(绝对坐标,capture 坐标系)。</summary>
    public CvRect Rect { get; init; }

    /// <summary>匹配得分(CCoeffNormed),越接近 1 越像。</summary>
    public double Score { get; init; }
}

/// <summary>
/// 星铁「跳过」按钮识别:画面右上角四个 HUD 按钮里最左边那个,图标是「竖条 + 右指三角 + 竖条」。
///
/// 图标是**半透明白色**(白色 α≈0.5 叠在场景上),亮度会随背景变 —— 用绝对亮度阈值会全灭,
/// 直接拿 RGB 做模板匹配也不稳。这里只做两件事:
/// 1) 取 BGR 三通道的**最小值**当灰度:图标是白的(三通道都高),HUD 底板是蓝的(R 最低),
///    最小通道把「图标 vs 底板」的对比拉到最大(实测图标 149 / 底板 44);
/// 2) 用 **CCoeffNormed**(去均值 + 归一化)做相关 —— 它对亮度/对比度的线性缩放免疫,
///    所以背景明暗、图标透明度变化几乎不影响得分,只看形状对不对。
///
/// 图标这一小块里的背景是半透明蓝色 HUD 底板,局部基本均匀,背景整体变亮/变暗对
/// CCoeffNormed 只是一个线性变换,所以不做局部背景消减。
/// </summary>
public sealed class HsrSkipButtonDetector : IDisposable
{
    /// <summary>模板文件(相对程序目录)。图标裁切自 1920x1080 客户区 (1444,47) 处 31x26。</summary>
    private const string TemplatePath = @"GameTask\Hsr\tem\skip_1444_47_31x26.png";

    /// <summary>所有尺寸的基准分辨率高度。</summary>
    public const int ReferenceHeight = 1080;

    /// <summary>1080p 基准下「跳过」图标的矩形(capture 坐标系)。图标实体在 1446..1472 / 49..70。</summary>
    private static readonly CvRect BaseIconRect = new(1446, 49, 27, 22);

    /// <summary>1080p 基准下的搜索区域(图标位置向外扩 20px)。</summary>
    private static readonly CvRect BaseSearchRoi = new(1426, 29, 67, 62);

    /// <summary>
    /// 命中阈值(CCoeffNormed)。低于这个分不算命中,连框都不画。
    /// 调低这个值可以看到所有候选位置及其得分,方便观察识别质量。
    ///
    /// 0.62 是量出来的,不是拍的:把各种东西贴到「跳过」按钮位置实测相似度,
    /// 最高的负样本是 HUD 里的「快进」图标(0.528 —— HUD 少一个按钮时它会挪过来),
    /// 其余负样本 0.20~0.48;真按钮实机得分 0.74~0.99(99 个样本 min 0.751 / 中位数 0.921)。
    /// 分界线落在 (0.53, 0.74) 中间,取 0.62:离负样本 0.09,离真样本 0.12。
    /// </summary>
    public const double MatchThreshold = 0.62;

    /// <summary>原始模板(BGR),懒加载一次。</summary>
    private Mat? _rawTemplate;

    /// <summary>按当前缩放系数处理好的模板(最小通道灰度)。</summary>
    private Mat? _scaledTemplate;

    /// <summary><see cref="_scaledTemplate"/> 对应的缩放系数。</summary>
    private double _scaledFor = -1;

    /// <summary>
    /// 在帧里找「跳过」按钮。找不到返回 null,<paramref name="bestScore"/> 给出本次的最高得分。
    /// </summary>
    public HsrSkipButton? Detect(Mat frame, out double bestScore)
    {
        bestScore = 0;
        if (!TryGetRawTemplate(out var rawTemplate))
        {
            return null;
        }

        var scale = frame.Height / (double)ReferenceHeight;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        // 自己算交集:ImageUtils.ClampRoi 在 ROI 完全越界时会退回整帧,
        // 搜索区会被悄悄放大成全屏。
        var searchRoi = ScaleRect(BaseSearchRoi, scale);
        var x1 = Math.Max(0, searchRoi.X);
        var y1 = Math.Max(0, searchRoi.Y);
        var x2 = Math.Min(frame.Width, searchRoi.X + searchRoi.Width);
        var y2 = Math.Min(frame.Height, searchRoi.Y + searchRoi.Height);

        var template = GetScaledTemplate(scale);
        if (x2 - x1 < template.Width || y2 - y1 < template.Height)
        {
            return null;
        }

        var roi = new CvRect(x1, y1, x2 - x1, y2 - y1);
        using var sub = new Mat(frame, roi);
        using var gray = ToMinChannel(sub);

        var (loc, score) = TemplateMatchHelper.MatchTemplate(gray, template, TemplateMatchModes.CCoeffNormed);
        bestScore = score;
        if (score < MatchThreshold)
        {
            return null;
        }

        return new HsrSkipButton
        {
            Rect = new CvRect(roi.X + loc.X, roi.Y + loc.Y, template.Width, template.Height),
            Score = score,
        };
    }

    /// <summary>
    /// 取原始模板(懒加载)。失败只返回 false,不抛 —— 模板缺失不该把整个 trigger 打挂。
    /// </summary>
    private bool TryGetRawTemplate(out Mat template)
    {
        if (_rawTemplate is not null)
        {
            template = _rawTemplate;
            return true;
        }

        template = null!;
        try
        {
            var path = Global.Absolute(TemplatePath);
            if (!File.Exists(path))
            {
                return false;
            }

            var mat = new Mat(path, ImreadModes.Color);
            if (mat.Empty())
            {
                mat.Dispose();
                return false;
            }

            _rawTemplate = mat;
            template = mat;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取按缩放系数处理好的模板(最小通道 + 缩放),同系数复用。</summary>
    private Mat GetScaledTemplate(double scale)
    {
        if (_scaledTemplate is not null && Math.Abs(_scaledFor - scale) < 0.01)
        {
            return _scaledTemplate;
        }

        _scaledTemplate?.Dispose();
        _scaledTemplate = null;
        _scaledFor = scale;

        var raw = _rawTemplate!;
        using var resized = new Mat();
        if (Math.Abs(scale - 1.0) < 0.01)
        {
            raw.CopyTo(resized);
        }
        else
        {
            var interp = scale > 1.0 ? InterpolationFlags.Cubic : InterpolationFlags.Area;
            Cv2.Resize(
                raw,
                resized,
                new Size((int)Math.Round(raw.Width * scale), (int)Math.Round(raw.Height * scale)),
                0,
                0,
                interp);
        }

        _scaledTemplate = ToMinChannel(resized);
        return _scaledTemplate;
    }

    /// <summary>
    /// BGR 图取三通道最小值当灰度。
    ///
    /// 图标是白色的(R/G/B 都高),HUD 底板是蓝色的(R 最低),最小通道把两者的差拉到最大;
    /// 场景偏暖时最小通道会自动切到 B/G 通道,依然比固定用某个通道稳。
    /// </summary>
    private static Mat ToMinChannel(Mat bgr)
    {
        using var ch0 = new Mat();
        using var ch1 = new Mat();
        using var ch2 = new Mat();
        Cv2.ExtractChannel(bgr, ch0, 0);
        Cv2.ExtractChannel(bgr, ch1, 1);
        Cv2.ExtractChannel(bgr, ch2, 2);

        var min = new Mat();
        Cv2.Min(ch0, ch1, min);
        Cv2.Min(min, ch2, min);
        return min;
    }

    /// <summary>按缩放系数缩放矩形。</summary>
    private static CvRect ScaleRect(CvRect rect, double scale)
    {
        return new CvRect(
            (int)Math.Round(rect.X * scale),
            (int)Math.Round(rect.Y * scale),
            (int)Math.Round(rect.Width * scale),
            (int)Math.Round(rect.Height * scale));
    }

    public void Dispose()
    {
        _scaledTemplate?.Dispose();
        _scaledTemplate = null;
        _rawTemplate?.Dispose();
        _rawTemplate = null;
    }
}
