using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Trigger;
using BetterGenshinImpact.GameTask.Workflow;
using BetterGenshinImpact.GameTask.Hsr.Workflow;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.View.Windows;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Timers;
using System.Windows;
using Fischless.GameCapture;

using Timer = System.Timers.Timer;

namespace BetterGenshinImpact.GameTask.Hsr;

/// <summary>
/// 星铁触发器调度器:独立 timer、capture 生命周期、overlay 生命周期。
/// 与原神 / 绝区零 / 鸣潮子系统完全解耦。
/// </summary>
public sealed class HsrTaskTriggerDispatcher : IDisposable
{
    private static readonly ILogger Logger = App.GetLogger<HsrTaskTriggerDispatcher>();

    private readonly Timer _timer = new();
    private readonly Timer _overlayRefreshTimer = new();
    private readonly object _locker = new();
    private readonly IMaskWindowHost _maskWindowHost;

    private IGameCapture? _capture;
    private List<IHsrTaskTrigger> _triggers = new();
    private TriggerOverlayWindow? _overlay;
    private nint _hWnd;
    private int _frameIndex;

    private int _nullFrameCount;

    public IGameCapture? GameCapture => _capture;

    public bool IsRunning => _capture != null;

    public event EventHandler? UiTaskStopTickEvent;
    public event EventHandler? UiTaskStartTickEvent;

    public HsrTaskTriggerDispatcher(IMaskWindowHost maskWindowHost)
    {
        _maskWindowHost = maskWindowHost;
        _timer.Elapsed += Tick;
        _timer.AutoReset = true;

        _overlayRefreshTimer.Interval = 100;
        _overlayRefreshTimer.AutoReset = true;
        _overlayRefreshTimer.Elapsed += OnOverlayRefresh;
    }

    public void Start(nint hWnd, CaptureModes mode, bool runTestTrigger = false)
    {
        Stop(); // 兜底

        _hWnd = hWnd;
        _frameIndex = 0;

        _capture = GameCaptureFactory.Create(mode);
        try
        {
            _capture.Start(hWnd, new Dictionary<string, object>
            {
                { "autoFixWin11BitBlt", false },
            });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "星铁截图器启动失败");
            return;
        }

        // 提前到 trigger 创建之前:trigger 需要 overlay 引用来画命中框。
        ShowOverlay(hWnd);

        // 遮罩窗口跟随星铁窗口,游戏窗口左下角的日志框由它渲染。
        _maskWindowHost.Attach(hWnd);

        var triggers = new List<IHsrTaskTrigger>();
        if (runTestTrigger)
        {
            triggers.Add(CreateTestTrigger());
        }

        _triggers = triggers;
        _nullFrameCount = 0;

        Logger.LogInformation("星铁截图器已启动: hwnd=0x{Hwnd:X}, 模式={Mode}, 触发器数={Count}",
            hWnd, mode, triggers.Count);

        _timer.Interval = 50;
        _timer.Start();
        _overlayRefreshTimer.Start();
        UiTaskStartTickEvent?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        _timer.Stop();
        _overlayRefreshTimer.Stop();

        try
        {
            _capture?.Stop();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "星铁截图器停止失败");
        }

        _capture?.Dispose();
        _capture = null;

        foreach (var t in _triggers)
        {
            (t as IDisposable)?.Dispose();
        }

        _triggers = new List<IHsrTaskTrigger>();
        _frameIndex = 0;
        _hWnd = 0;

        _maskWindowHost.Detach();
        HideOverlay();
        UiTaskStopTickEvent?.Invoke(this, EventArgs.Empty);
    }

    private HsrTestTaskTrigger CreateTestTrigger()
    {
        return new HsrTestTaskTrigger();
    }

    /// <summary>
    /// 热挂载/卸载测试 trigger(新工作流节点框架)。
    /// </summary>
    public void SetTestTriggerEnabled(bool enabled)
    {
        lock (_locker)
        {
            if (_capture == null)
            {
                return;
            }

            var has = _triggers.Exists(t => t is HsrTestTaskTrigger);
            if (enabled == has)
            {
                return;
            }

            var newList = new List<IHsrTaskTrigger>(_triggers);
            if (enabled)
            {
                newList.Add(CreateTestTrigger());
                Debug.WriteLine("[Hsr] test trigger 已挂载");
            }
            else
            {
                var trig = newList.Find(t => t is HsrTestTaskTrigger);
                if (trig != null)
                {
                    newList.Remove(trig);
                    (trig as IDisposable)?.Dispose();
                }

                Debug.WriteLine("[Hsr] test trigger 已卸载");
            }

            _triggers = newList;
        }
    }

    private void Tick(object? sender, ElapsedEventArgs e)
    {
        // 抢锁失败直接丢弃(同一帧不重复算)。
        if (!Monitor.TryEnter(_locker, 0))
        {
            return;
        }

        try
        {
            GameCaptureFrame? frame;
            try
            {
                frame = _capture?.Capture();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "星铁截图失败");
                return;
            }

            if (frame is null)
            {
                _nullFrameCount++;
                // 连续空帧说明截图器抓不到画面(游戏最小化/被遮挡/模式不兼容),要让人知道。
                if (_nullFrameCount % 100 == 1)
                {
                    Logger.LogWarning("星铁截图:连续 {Count} 帧空画面", _nullFrameCount);
                }

                // 空帧一般是游戏最小化/被遮挡,遮罩保持原状不乱跳。
                ReportGameWindow(capturing: true);
                return; // 最小化/失焦等情况
            }

            _nullFrameCount = 0;

            var intervalMs = _timer.Interval;
            _frameIndex = (_frameIndex + 1) % Math.Max(1, (int)(60_000 / intervalMs));

            // 每帧重新计算 captureRect(物理像素) + dpiScale(用游戏 hWnd 所在监视器拿)。
            var captureRect = SystemControl.GetCaptureRect(_hWnd);
            var dpiScale = DpiHelper.GetScale(_hWnd).Y;

            ReportGameWindow(capturing: true);

            using var content = new TriggerCaptureContent(frame.Frame, _frameIndex, intervalMs, _hWnd, captureRect, dpiScale);
            foreach (var trigger in _triggers)
            {
                if (!trigger.IsEnabled)
                {
                    continue;
                }

                try
                {
                    trigger.OnCapture(content);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "星铁触发器 {Name} 异常", trigger.Name);
                }
            }
        }
        finally
        {
            Monitor.Exit(_locker);
        }
    }

    /// <summary>
    /// 上报游戏窗口状态。遮罩窗口(游戏窗口左下角的日志框)据此决定显隐和跟随位置,
    /// 显隐策略统一由遮罩宿主判断,这里只报事实。
    /// </summary>
    private void ReportGameWindow(bool capturing)
    {
        _maskWindowHost.ReportGameWindow(new GameWindowState(
            capturing,
            SystemControl.IsHsrActiveByProcess(_hWnd),
            SystemControl.IsHsrMinimized(_hWnd),
            SystemControl.IsForegroundOwnedByBetterGiOrGame(_hWnd),
            SystemControl.GetCaptureRect(_hWnd)));
    }

    private void OnOverlayRefresh(object? sender, ElapsedEventArgs e)
    {
        var overlay = _overlay;
        if (overlay == null)
        {
            return;
        }

        // 必须切到 UI 线程执行，否则 WPF DP 抛"调用线程无法访问此对象"。
        Application.Current?.Dispatcher.BeginInvoke(() => overlay.RefreshPosition());
    }

    private void ShowOverlay(nint hWnd)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            _overlay = new TriggerOverlayWindow
            {
                // overlay 只用来画框,不能激活:激活它会把用户的焦点抢走。
                ShowActivated = false,
            };
            _overlay.AttachTo(hWnd);
            _overlay.Show();

            // 登记给节点用:节点画框直接读 WorkflowNode.CurrentOverlay,不用从 trigger 往下传。
            WorkflowNode.CurrentOverlay = _overlay;

            Logger.LogInformation("星铁 overlay 已创建: 可见={Visible} 位置=({Left},{Top}) {W}x{H}",
                _overlay.IsVisible, _overlay.Left, _overlay.Top, _overlay.Width, _overlay.Height);
        });
    }

    private void HideOverlay()
    {
        var overlay = _overlay;
        _overlay = null;

        // 全局槽是单例,只有槽里还是自己的 overlay 时才清 ——
        // 否则会把别的游戏(原神/鸣潮/绝区零)的 overlay 槽一起清掉。
        if (WorkflowNode.CurrentOverlay == overlay)
        {
            WorkflowNode.CurrentOverlay = null;
        }

        if (overlay == null)
        {
            return;
        }

        Application.Current?.Dispatcher.Invoke(() => overlay.Hide());
    }

    public void Dispose()
    {
        Stop();
        var overlay = _overlay;
        _overlay = null;
        Application.Current?.Dispatcher.Invoke(() => overlay?.Close());
        _timer.Dispose();
        _overlayRefreshTimer.Dispose();
    }
}
