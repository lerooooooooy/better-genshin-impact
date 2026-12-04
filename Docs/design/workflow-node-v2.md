# 工作流节点架构（第二代）设计

> 状态：已实施（骨架 + 2 个识别节点） · 2026-11-24 · 关联：[实时触发器生命周期与启停设计](realtime-trigger.md)

## 0. 一句话说明

在旧的 `GameTask/Trigger/WorkflowNodeBase` 之外另起一套节点体系（`GameTask/Workflow/`），把「可选的部分都给默认值、用 override 表达节点行为」，并用它给鸣潮搭一个可热插拔的测试 trigger；旧体系（ZZZ + 鸣潮共用）一行不改。

## 1. 背景

旧 `WorkflowNodeBase` 的表达力不够：

| 旧设计 | 问题 |
| --- | --- |
| `Label` / `MaxRetries` / `SuccessTemplate` / `FailTemplate` 全是 `abstract` | 每个子类都要重复实现一遍样板代码 |
| `MaxRetries` 和两个 Template 的 setter 是 `internal` | 装配链只能在同 assembly 内改 |
| `Operation` 是 `Action<TriggerCaptureContent, TemplateMatchResult?>` **属性** | 不是方法，无法用 `override` 表达「这个节点该做什么」，只能靠外部注入 lambda |
| 基类自带 overlay 画框 | 想画/想不画都得跟基类较劲 |

目标：一套**新的**类，不动旧代码，让「可选的部分」都有默认值，节点行为靠 override 表达。

## 2. 范围

**做**

- 通用节点基类 + 两个检测基类（模板匹配 / 文字识别）
- 通用层的动作（日志、画框、点击）与默认命中行为
- 鸣潮侧：两个识别节点 + 一个测试 trigger + 挂载开关
- overlay 的行为收敛（只在游戏前台画框、不可激活）

**不做**

- 不迁移、不删除旧的 `WorkflowNodeBase` 及其所有子类
- 不做完整的鸣潮日常流程编排（只搭骨架 + 验证链路）
- 不写单元测试（这条线靠实机跑日志验证）

## 3. 架构总览

```mermaid
classDiagram
    class WorkflowNode {
        <<abstract>>
        +string Label
        +int MaxRetries
        +int RetryCount
        +int ClickCooldownMs
        +WorkflowNode? SuccessTemplate
        +WorkflowNode? FailTemplate
        +bool TryMatch(content, out result)
        +void Operation(content, result)
        +WorkflowNode? MatchAndOperation(content, out result)
    }
    class ImageWorkflowNode {
        <<abstract>>
        +string TemplatePath
        +double MatchThreshold
    }
    class OcrWorkflowNode {
        <<abstract>>
        +CvRect SearchRoi
        +string TargetText
        +double MinScore
        +CvRect? LastTextRect
        +string LastText
    }
    WorkflowNode <|-- ImageWorkflowNode
    WorkflowNode <|-- OcrWorkflowNode
    ImageWorkflowNode <|-- WuWaEmailWorkflowNode
    OcrWorkflowNode <|-- WuWaClaimAllWorkflowNode
```

文件清单：

| 文件 | 职责 |
| --- | --- |
| `GameTask/Workflow/WorkflowNode.cs` | 通用基类 |
| `GameTask/Workflow/ImageWorkflowNode.cs` | 模板匹配基类 |
| `GameTask/Workflow/OcrWorkflowNode.cs` | 文字识别基类 |
| `GameTask/Workflow/WorkflowClick.cs` | 点击原语 |
| `GameTask/Workflow/WorkflowLog.cs` | 日志 + 限流 |
| `GameTask/WuWa/Workflow/WuWaEmailWorkflowNode.cs` | 鸣潮「邮件」图标（模板匹配） |
| `GameTask/WuWa/Workflow/WuWaClaimAllWorkflowNode.cs` | 鸣潮「全部领取」（文字识别） |
| `GameTask/WuWa/Workflow/WuWaTestTaskTrigger.cs` | 测试 trigger（驱动层） |

## 4. 通用基类 `WorkflowNode`

| 成员 | 默认值 | 说明 |
| --- | --- | --- |
| `Label` | `GetType().Name` | 节点名，动态取实现类名 |
| `MaxRetries` | 30 | 连续未命中上限，达到后切 `FailTemplate` |
| `RetryCount` | 0 | miss 累加 / hit 归零（private set） |
| `SuccessTemplate` / `FailTemplate` | null | 跳转目标，public set |
| `ClickCooldownMs` | 1000 | 默认命中动作的点击冷却 |
| `TryMatch` | 不命中 | virtual，子类覆写 |
| `Operation` | 画框 + 日志 + 点击 | virtual，子类覆写（要保留默认行为就调 `base.Operation`） |

`MatchAndOperation` 语义与旧基类一致（miss → `RetryCount++`，达上限返回 `FailTemplate`；hit → 归零、执行 `Operation`、返回 `SuccessTemplate`），但**不再画框** —— 画框统一由 `Operation` 的默认实现负责。

## 5. 检测基类

两个基类是**兄弟**（都直接继承 `WorkflowNode`），因为 C# 单继承没法再叠一层「鸣潮专用基类」。

### `ImageWorkflowNode`（模板匹配）

- 子类只需给 `TemplatePath`
- `MatchThreshold` 默认 0.95
- 模板懒加载；加载失败只报一次错误（`_templateLoadFailed`），不刷屏
- 模板文件名同时充当搜索区域信息源：`<name>_<x>_<y>_<w>x<h>(_<padding>).png`，`TemplateImage` 会解析成 ROI + padding

### `OcrWorkflowNode`（文字识别）

- 子类给 `SearchRoi`（capture 坐标系）+ `TargetText`（子串匹配）
- `MinScore` 默认 0.95
- 命中时把识别到的文字 bbox 换算回 capture 坐标，**包成 `TemplateMatchResult`** 返回 —— 这样 `Operation` 拿到的 result 跟模板匹配节点同形状，画框/点击通用
- 异常走 `Log.ErrorThrottled`（每帧都跑，不能刷屏）

## 6. 动作层

### 默认命中行为

`WorkflowNode.Operation` 的默认实现 = **画框 + 记日志 + 点命中区域里的随机一点**：

```csharp
public virtual void Operation(TriggerCaptureContent content, TemplateMatchResult? result)
{
    DrawAndClick(content, result);   // 画框 → Log.InformationThrottled → WorkflowClick.ClickMatchRect
}
```

- 随机落点：避免每次都点在同一个像素上
- 冷却必需：trigger 的扫描路径每帧都会重新命中同一目标并再跑一次 `Operation`，不限速就是每帧点一次

### `WorkflowClick`

| 方法 | 行为 |
| --- | --- |
| `RandomPointInRect` | 矩形内随机一点 |
| `ClickMatchRect` | **默认**：点矩形内随机一点，后台 `PostMessage` 投递 |
| `ClickCapturePointBackground` | 纯后台投递，不抢焦点、不动用户鼠标指针 |
| `ClickCapturePoint` | 前台感知：游戏在前台 → `SendInput` 真实鼠标事件，否则退回后台投递。**只在需要真实点击时显式调用** |

PostMessage 的 lParam 用客户区坐标，而 capture 像素坐标本身就是相对客户区左上角的，直接传即可。

## 7. 日志 `WorkflowLog`

- 自己从 DI 取 logger（`App.GetService<ILoggerFactory>()`），失败退回 `NullLogger.Instance`（App 静态初始化在非 GUI 进程里会炸）
- **每实例各自一份**限流（默认 1000ms）：同一个目标会连续多帧命中，不限速会刷爆
- 信息与错误是两条独立通道：`InformationThrottled` / `ErrorThrottled`
- 节点的 category 是具体实现类的全名（基类用 `GetType()` 动态取）

## 8. Overlay

overlay 不再从 trigger 往节点传，走**全局单槽**：

- `WorkflowNode.CurrentOverlay`（`public static ... { get; internal set; }`），dispatcher 在 `ShowOverlay` 登记、`HideOverlay` 注销
- 节点用基类的 `protected TriggerOverlayWindow? Overlay => CurrentOverlay`（每次现读，不缓存 —— overlay 随 Start/Stop 重建）
- 全局只有一个位，因为同一时刻基本只会有一个游戏在采集；将来要并行多游戏再改成按游戏分槽

### 行为收敛（本次新增）

`TriggerOverlayWindow` 是 ZZZ 与鸣潮共用的，本次给它加了两道保险：

1. **只在游戏在前台时画框**：`DrawMatchRect` 里先判断 `IsTargetForeground()`（`GetForegroundWindow` + `GetAncestor(GA_ROOT)` 归一化后跟目标 hwnd 比）。overlay 是 Topmost 的，框浮在别的应用上面很碍眼；游戏切到后台时还要清掉上一帧残留，否则框不会自己消失。
2. **永不被激活**：ex-style 加 `WS_EX_NOACTIVATE`（0x08000000）。overlay 的 Owner 就是游戏窗口，Win32 里激活被拥有的窗口会连带激活 owner —— 没有这条，蒙层一旦被激活就把游戏拽到前台了。蒙层只负责画框，不需要焦点。

## 9. 驱动模型 `WuWaTestTaskTrigger`

双模式（与 `CommonWuWaTaskTrigger` 一致，只是节点类型换成新架构）：

1. **链在跑** → `MatchAndOperation` 逐帧推进一格，返回非 null 就继续本帧不扫描
2. **链空** → 按 `_scanOrder` 优先级扫描全部节点，命中第一个即执行 `Operation` 并把 `_current` 置为该节点的 `SuccessTemplate`
3. 单个节点抛异常不外溢，记日志后这条分支作废

扫描路径直接调 `node.Operation(content, result)`，不用 `MatchAndOperation` —— 后者会把 `TryMatch` 再跑一遍，固定区域的模板匹配一帧跑两遍扛不住。

### 当前节点表

| 顺序 | 节点 | 类型 | 识别目标 | 区域 / 模板 |
| --- | --- | --- | --- | --- |
| 1 | `WuWaClaimAllWorkflowNode` | 文字识别 | 「全部领取」 | `(16, 925, 463, 131)` |
| 2 | `WuWaEmailWorkflowNode` | 模板匹配 | 邮件图标 | `email_1210_1018_48x34.png` |

**顺序是有意的**：邮件面板打开时底部的邮件图标可能仍然可见，邮件节点先命中就会一直点邮件，后面的文字节点永远轮不到。

## 10. 接线

全部是纯加法，不改现有行为：

| 文件 | 改动 |
| --- | --- |
| `GameTask/WuWa/WuWaTaskTriggerDispatcher.cs` | `Start(...)` 增加 `runTestTrigger` 参数；新增 `CreateTestTrigger()`、`SetTestTriggerEnabled(bool)`；`ShowOverlay`/`HideOverlay` 登记/注销 `WorkflowNode.CurrentOverlay` |
| `Core/Config/AllConfig.cs` | 新增 `WuWaTestTriggerEnabled`（默认 false，JSON 缺字段时保留字段初始值） |
| `ViewModel/Pages/WuWaStartPageViewModel.cs` | 启动时透传开关；配置变更时热挂载/卸载 |
| `View/Pages/WuWaStartPage.xaml` | 鸣潮页新增「挂载测试 trigger（新工作流节点框架）」开关 |

## 11. 关键决策与取舍

| 决策 | 取舍 |
| --- | --- |
| 新旧两套并存，旧代码不动 | 迁移成本为零；代价是短期内有两套节点体系共存 |
| 默认点击用后台 `PostMessage` | 不抢焦点、不动用户鼠标指针；代价是鸣潮（UE）实测不消费后台鼠标消息，点击对它无效，需要真实点击的节点要显式调 `ClickCapturePoint` |
| 默认 `Operation` 放在 `WorkflowNode` 基类 | 子类不写就是「画框 + 日志 + 点击」，需要别的行为才覆写；代价是纯识别节点也要显式覆写才能只看不点 |
| 日志放基类、用 `WorkflowLog` 限流 | 每个节点实例一份限流状态，互不干扰；不需要外部注入 logger/overlay |
| 检测基类是兄弟而不是叠一层 | C# 单继承；以后加新检测方式走兄弟基类，不改继承链 |
| overlay 走全局单槽 | 同一时刻只有一个游戏在采集，够用；并行多游戏要改成按游戏分槽 |

## 12. 待实机验证

1. `WuWaClaimAllWorkflowNode` 的区域按 `x_y_wxh` 解析为 `(16, 925, 463, 131)`；若本意是 `x=925, y=463` 需改
2. 鸣潮的后台点击是否真的无效 —— 若无效，「全部领取」节点要改走前台真实点击
3. 「全部领取」与邮件图标两个节点的命中日志与实际行为是否符合预期

## 13. 扩展指引：加一个新节点

1. 模板匹配 → 继承 `ImageWorkflowNode`，只给 `TemplatePath`；文字识别 → 继承 `OcrWorkflowNode`，给 `SearchRoi` + `TargetText`
2. 需要别的动作（只记日志、连点两下）就覆写 `Operation`；要保留默认行为就调 `base.Operation(content, result)`
3. 注册进 `WuWaTestTaskTrigger._scanOrder`（顺序即优先级），用 `node.SuccessTemplate` 接跳转
4. 模板文件放 `GameTask/WuWa/Workflow/tmp/`，文件名遵守 `<name>_<x>_<y>_<w>x<h>(_<padding>).png` 约定
5. 日志直接用基类的 `Log`：连续多帧命中的用 `Log.InformationThrottled`，每帧可能失败的用 `Log.ErrorThrottled`
