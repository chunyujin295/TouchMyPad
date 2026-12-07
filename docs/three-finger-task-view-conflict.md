# 三指拖动时 Windows 任务视图闪现

在 Windows 11 Build 26300 上，用 TouchMyPad 三指拖动时，光标可以移动，但任务视图有时会闪现或抢占前台，横向拖动也曾触发应用切换。最终在当前 Windows 账户关闭原生三指划动和轻点，刷新 Explorer 的设置缓存。用户用同一块触控板复测，任务视图没有再闪现。

## 同一次触控为什么会触发两个动作

TouchMyPad 通过 Raw Input 接收 HID 触控板的触点。`RawTouchpad` 注册的 `RIDEV_INPUTSINK` 允许程序在后台接收输入。手势引擎用触点移动控制指针，并通过鼠标按下和松开事件完成拖动。Windows 同时可以识别触控板的系统手势，默认将三指上划映射为显示打开的窗口，将三指左右划映射为切换应用。两条处理路径可以响应同一次手指移动。[输入注册代码](../RawTouchpad.cs#L99) · [Win32 Raw Input 文档](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-rawinputdevice) · [Windows 触摸板手势](https://support.microsoft.com/zh-cn/windows/hardware/input-devices/touch-gestures-for-windows)

故障发生时检查了正在运行的 TouchMyPad 配置。三指拖动已开启，三指和四指的轻点、方向划动等映射均未配置任务视图动作。当前账户的三指关闭值也尚未写入。随后通过关闭原生三指动作进行对照，保留应用的拖动映射，复测时闪现消失。

## 为什么写入注册表后还要刷新 Explorer

当前账户的触控板设置位于 `HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad`。其中 `ThreeFingerSlideEnabled` 控制三指划动，`ThreeFingerTapEnabled` 控制三指轻点。本机测试将两项写为 `DWORD 0`，Explorer 仍返回原来的值，收到刷新通知后才读到关闭值。Explorer 缓存的行为也见于 NVDA 对 Windows 精确式触控板的实现讨论。[NVDA 工程讨论](https://github.com/nvaccess/nvda/discussions/19841#discussioncomment-16320967)

| Build 26300 测试阶段 | Explorer 读到的划动值 | Explorer 读到的轻点值 |
| --- | ---: | ---: |
| 修改前，两个注册表值均缺省 | 1 | 1 |
| 仅将两个注册表值写为 0 | 1 | 1 |
| 通知 Explorer 重新加载 | 0 | 0 |
| 在测试中恢复原设置并刷新 | 1 | 1 |

表中最后一行用于验证恢复路径。处理实际故障时，两项保持关闭。

## TouchMyPad 如何应用和恢复

1. `NativeThreeFingerSettings.TryDisable` 首次更改前将原始注册表值、值类型及是否存在写入 `HKCU\Software\TouchMyPad\NativeThreeFingerBackup`。随后写入关闭值并回读验证。再次应用时沿用原备份。[注册表备份与写入代码](../NativeThreeFingerSettings.cs#L30)
2. `WindowsGestureCache.TryRefresh` 通过 Explorer 的内部 COM 接口 `IImmersiveSettingsCache`，分别用 `OnSettingChanged` 通知划动和轻点设置已变更，再用 `GetDword` 确认缓存中的两个值都为 0。Build 26300 对应的三指设置 ID 分别是 `0x11` 和 `0x0F`。这些 ID 随系统构建而变，代码只在列出的构建上调用该接口。[缓存刷新代码](../WindowsGestureCache.cs#L10) · [接口与设置 ID 参考](https://github.com/nvaccess/nvda/discussions/19841#discussioncomment-16320967)
3. `WindowsGestureHelp` 在「关闭系统三指」按钮中串起这两步。注册表已是关闭值时也可再次点击，以便重试刷新。点击「恢复原设置」时，程序按备份还原已有值，删除本次新增的值，然后通知 Explorer 重新加载。[设置对话框代码](../WindowsGestureHelp.cs)

处理这台电脑时，直接调用了同一份设置代码，在当前账户完成备份、写入和刷新。TouchMyPad 保持运行，当前会话读到关闭值后即可复测。

## 现场复测

1. 在 TouchMyPad 打开「手势设置 → Windows 三指设置」，点击「关闭系统三指」。
2. 在「设备诊断」的试拖文字区域向上拖动，确认文字可以选中，任务视图没有闪现。再左右拖动，检查前台应用是否保持不变。
3. 若当前会话的刷新未成功，可在 Windows「设置 → 蓝牙和设备 → 触摸板 → 三指手势」将滑动和点击设为「无」。如果手势仍触发，可在 TouchMyPad 的「设备诊断 → 任务视图排查」记录应用提交动作的次数、最大触点数和同设备键盘接口的 `Win+Tab` 次数，继续判断动作来源。[Windows 触摸板设置说明](https://support.microsoft.com/zh-cn/windows/hardware/input-devices/touch-gestures-for-windows)

如需撤销，可从 TouchMyPad 的「Windows 三指设置 → 恢复原设置」恢复备份。
