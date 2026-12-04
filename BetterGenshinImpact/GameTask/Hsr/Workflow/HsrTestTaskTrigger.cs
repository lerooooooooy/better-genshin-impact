using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Trigger;
using BetterGenshinImpact.GameTask.Workflow;

namespace BetterGenshinImpact.GameTask.Hsr.Workflow;

/// <summary>
/// 星铁测试 trigger:新工作流节点框架的挂载点。
///
/// 驱动模型与 <c>CommonWuWaTaskTrigger</c> 一致(双模式),只是节点类型换成新架构:
/// 1) 链在跑 → 逐帧推进一格;
/// 2) 链空 → 按 <see cref="_scanOrder"/> 的优先级扫描全部节点,命中第一个即激活;
/// 3) 单个节点抛异常不外溢,记日志后这条分支作废,不影响其他 trigger。
///
/// 当前只有一个节点:右上角「跳过」按钮(命中即点一下)。
/// </summary>
public sealed class HsrTestTaskTrigger : IHsrTaskTrigger, IDisposable
{
    public string Name => "Hsr Test Trigger";

    public bool IsEnabled { get; set; } = true;

    /// <summary>每帧扫描的优先级(从前往后找第一个命中的节点)。新节点加到这里。</summary>
    private readonly List<WorkflowNode> _scanOrder = new();

    /// <summary>当前工作流节点(链上的位置);null = 本帧走全节点扫描。</summary>
    private WorkflowNode? _current;

    private WorkflowLog? _log;

    private WorkflowLog Log => _log ??= WorkflowLog.For<HsrTestTaskTrigger>();

    public HsrTestTaskTrigger()
    {
        // 新节点在这里注册:建节点 → 用 node.SuccessTemplate 接跳转 → 加进 _scanOrder。
        //
        // 链:跳过按钮 → 「是否跳过当前段落对话」提示 → 「确认」按钮。
        // 提示节点只识别不动作,它存在的意义是把链推进到点「确认」那一步 ——
        // 弹窗弹出时提示文字和「确认」按钮是同时在屏幕上的,提示节点先命中,
        // 光靠扫描列表的话「确认」节点永远轮不到。
        var skip = new HsrSkipButtonWorkflowNode();
        var prompt = new HsrSkipDialogPromptWorkflowNode();
        var confirm = new HsrSkipConfirmWorkflowNode();

        skip.SuccessTemplate = prompt;
        prompt.SuccessTemplate = confirm;

        _scanOrder.Add(skip);
        _scanOrder.Add(prompt);
        _scanOrder.Add(confirm);
    }

    public void OnCapture(TriggerCaptureContent content)
    {
        if (_current != null)
        {
            var node = _current;
            WorkflowNode? next;
            try
            {
                next = node.MatchAndOperation(content, out _);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "星铁测试工作流节点 {Label} 异常", node.Label);
                next = null;
            }

            _current = next;
            if (_current != null)
            {
                // 链还在推进(节点可能处于重试中),本帧不扫描其他节点。
                return;
            }
        }

        // 全节点扫描:按优先级找第一个命中的节点。
        foreach (var node in _scanOrder)
        {
            if (!node.TryMatch(content, out var result))
            {
                continue;
            }

            try
            {
                // 命中:直接执行动作并进入链。
                // 不用 MatchAndOperation —— 它会把 TryMatch 再跑一遍,
                // 固定区域的模板匹配一帧跑两遍扛不住。
                node.Operation(content, result);
                _current = node.SuccessTemplate;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "星铁测试工作流节点 {Label} 异常", node.Label);
                _current = null;
            }

            return;
        }
    }

    public void Dispose()
    {
        _current = null;

        foreach (var node in _scanOrder)
        {
            node.Dispose();
        }
    }
}
