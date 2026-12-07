# TouchMyPad

Windows 触控板工具，提供 macOS 风格的手势、自定义映射、动态手势图解和输入帧率诊断。

## 快速开始

1. 双击 `publish/win-x64/TouchMyPad.exe`。这是 Windows x64 的免安装单文件版。
2. 进入「设备诊断」，在触控板上连续滑动。页面会自动显示 HID 回报率（Hz）、设备扫描频率（Hz）、有效触控帧率（FPS）和报告数量。USB 和蓝牙可能会暴露不同的接口。
3. 在「手势设置」点击「载入 macOS 方案」，再点「保存并启用」。三指移动会拖动，四指上划打开任务视图、下划显示当前应用的窗口、左右切换虚拟桌面，四指捏合打开开始菜单、张开显示桌面。四指各方向、轻点和捏合也可以独立改成其他动作或快捷键。
4. 「手势图解」提供手指位置和移动方向。更多两指手势可在「手势设置」按需开启，Windows 的原生点按、两指滚动、捏合缩放与滚动方向可在「性能调校」读取和应用。

应用默认暂停注入，诊断仍可使用。关掉窗口后应用留在任务栏通知区域，可从托盘暂停或退出。偏好设置保存到 `%LOCALAPPDATA%\TouchMyPad\settings.json`。

## 兼容性

- 如果应用和 Windows 同时触发三指动作，打开「手势设置 → Windows 三指设置」。关闭入口会保存当前账户的两项原设置，再写入三指划动与轻点关闭值。需要时可从同一窗口恢复。部分 Windows 版本需要重新登录，驱动或固件也可能忽略这些值。
- 如果系统提供「蓝牙和其他设备 → 触摸板」，也可在其中将三指或四指的对应动作设为「无」。只有「触控」时，该页面只管理触摸屏。
- HID 回报率根据应用收到的原始 HID 报告测量，即使报告尚未解码也可统计。设备扫描频率来自可靠的 HID 扫描时间戳；有效触控帧率则按应用收到的已解码帧计算。
- 两指补充手势通过应用快捷键实现，旋转适用于 Edge 和 Chrome 内置 PDF 阅读器，三指查询等 macOS 专有功能没有通用 Windows 对应动作。
- Windows 11 24H2 及以上可直接读写支持的触控板参数。缺少物理尺寸的设备会用典型尺寸估算手势距离。Windows 的权限隔离可能限制普通权限应用向管理员窗口发送输入。

## 排查偶发任务视图

在「设备诊断 → 任务视图排查」开始 45 秒测试，然后重复容易触发弹窗的操作。报告会显示本应用提交动作的次数、最多触点，以及经确认属于同一触控板的键盘接口发出的 Win+Tab 次数。可以暂停本应用的任务视图动作做一轮对照测试。窗口还提供可恢复的 Windows 四指划动关闭项，适用于系统也处理四指划动的情况。

## 构建

安装 .NET 10 SDK 后，在项目目录运行下面的命令。

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish/win-x64
```

[Apple 多点触控手势](https://support.apple.com/zh-cn/102482) · [Windows 触摸和触摸板手势](https://support.microsoft.com/zh-cn/windows/hardware/input-devices/touch-gestures-for-windows)
