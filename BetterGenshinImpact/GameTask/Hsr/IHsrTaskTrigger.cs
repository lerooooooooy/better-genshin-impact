using BetterGenshinImpact.GameTask.Trigger;

namespace BetterGenshinImpact.GameTask.Hsr;

public interface IHsrTaskTrigger
{
    string Name { get; }
    bool IsEnabled { get; set; }
    void OnCapture(TriggerCaptureContent content);
}
