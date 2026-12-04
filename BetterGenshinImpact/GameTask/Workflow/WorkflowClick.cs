using System;
using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask.Trigger;
using Vanara.PInvoke;
using CvRect = OpenCvSharp.Rect;

namespace BetterGenshinImpact.GameTask.Workflow;

/// <summary>
/// 工作流节点的点击原语:命中矩形内取随机一点,再按「后台投递」投递出去。
///
/// 默认一律后台 PostMessage —— 不抢焦点、不动用户的鼠标指针。
/// 需要真实鼠标事件(游戏只认真实点击)时,显式调用 <see cref="ClickCapturePoint"/>。
/// </summary>
public static class WorkflowClick
{
    // 同一 hwnd 复用同一个 PostMessageSimulator,hwnd 变了(游戏重启/换实例)时重建。
    private static readonly object _bgLock = new();
    private static PostMessageSimulator? _bgSim;
    private static nint _bgSimHwnd;

    /// <summary>命中矩形内随机一点(capture 坐标)。</summary>
    public static (int X, int Y) RandomPointInRect(CvRect rect)
    {
        return (
            rect.X + Random.Shared.Next(0, Math.Max(1, rect.Width)),
            rect.Y + Random.Shared.Next(0, Math.Max(1, rect.Height)));
    }

    /// <summary>点击命中矩形内随机一点(后台投递,不抢焦点)。</summary>
    public static void ClickMatchRect(TriggerCaptureContent content, CvRect rect)
    {
        var (x, y) = RandomPointInRect(rect);
        ClickCapturePointBackground(content, x, y);
    }

    /// <summary>
    /// 点击 capture 坐标内一点 —— 游戏在前台时发真实鼠标事件,后台时退回后台投递。
    /// 需要真实点击时用这个,默认的 <see cref="ClickCapturePointBackground"/> 只走后台。
    /// 返回 true = 走的前台真实鼠标事件,false = 后台投递。
    /// </summary>
    public static bool ClickCapturePoint(TriggerCaptureContent content, int captureX, int captureY)
    {
        if (!IsForeground(content.Hwnd))
        {
            ClickCapturePointBackground(content, captureX, captureY);
            return false;
        }

        // capture 像素 == 客户区像素,SendInput 要的是屏幕坐标。
        var pt = new POINT(captureX, captureY);
        User32.ClientToScreen(content.Hwnd, ref pt);
        var screenWidth = User32.GetSystemMetrics(User32.SystemMetric.SM_CXSCREEN);
        var screenHeight = User32.GetSystemMetrics(User32.SystemMetric.SM_CYSCREEN);
        if (screenWidth <= 1 || screenHeight <= 1)
        {
            return false;
        }

        var absX = pt.X * 65535.0 / (screenWidth - 1);
        var absY = pt.Y * 65535.0 / (screenHeight - 1);
        Simulation.SendInput.Mouse.MoveMouseTo(absX, absY);
        Simulation.SendInput.Mouse.LeftButtonClick();
        return true;
    }

    /// <summary>
    /// 后台点击 capture 坐标内一点(不抢焦点)。
    /// PostMessage 的 lParam 用客户区坐标,而 capture 像素坐标本身就是相对客户区左上角的,直接传即可。
    /// </summary>
    public static void ClickCapturePointBackground(TriggerCaptureContent content, int captureX, int captureY)
    {
        GetBgSim(content.Hwnd).LeftButtonClickBackground(captureX, captureY);
    }

    private static PostMessageSimulator GetBgSim(nint hwnd)
    {
        lock (_bgLock)
        {
            if (_bgSim is null || _bgSimHwnd != hwnd)
            {
                _bgSim = Simulation.PostMessage(hwnd);
                _bgSimHwnd = hwnd;
            }

            return _bgSim;
        }
    }

    /// <summary>
    /// 目标窗口是不是当前前台窗口。
    /// 句柄要归一化到顶层窗口再比 —— 手动选窗拿到的 hwnd 跟真正的前台顶层窗口可能对不上。
    /// </summary>
    private static bool IsForeground(nint hWnd)
    {
        var foreground = User32.GetForegroundWindow();
        if (foreground == nint.Zero)
        {
            return false;
        }

        return User32.GetAncestor(foreground, User32.GetAncestorFlag.GA_ROOT)
               == User32.GetAncestor(hWnd, User32.GetAncestorFlag.GA_ROOT);
    }
}
