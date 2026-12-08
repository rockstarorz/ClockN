# ClassicDesk Clock (ClockN)

轻量、无广告、无打扰的 Windows 10 / 11 桌面经典指针时钟，还原 Windows 7 桌面表盘体验。

## 功能特性

- **经典指针表盘**：圆形无边框透明渲染（`UpdateLayeredWindow` + Per-Monitor V2 高分屏适配），支持跳秒 / 扫秒 / 隐藏秒针、4 档尺寸与 20%~100% 不透明度。
- **桌面防打扰层级**：支持 **贴合桌面**（不遮挡普通应用窗口，`Win+D` 保持可见）、**置于底层**、**窗口置顶** 三种模式，不在任务栏与 `Alt+Tab` 中显示。
- **网络校时（NTP）**：启动及每 6 小时自动校准毫秒偏移（默认 `ntp.aliyun.com` / `time.windows.com`），不修改系统时间，断网自动回退本地时间。
- **灵活时区管理**：支持跟随系统时区、标准时区搜索（自动切换夏冬令时 DST）、以及自定义固定偏移（`GMT-12` ~ `GMT+14`，半小时步进）。
- **轻量持久化**：自由拖拽、多屏记忆与断屏回弹、位置锁定、托盘快捷菜单、可选开机自启，配置保存在 `%AppData%\ClassicDeskClock\settings.json`。

## 快速运行

环境要求：Windows 10 / 11（64 位）与 .NET 8 SDK。

直接双击根目录的 [run.cmd](run.cmd) 即可编译并启动（附带实时诊断日志输出），或命令行执行：

```powershell
dotnet run --project src/ClassicDeskClock -c Release
```

## 文档

详细需求与设计见 [PRD.md](PRD.md)。
