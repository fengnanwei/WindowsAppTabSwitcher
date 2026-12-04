# Windows App Tab Switcher

按 App 分组的 Alt+Tab 切换器（类 macOS），接管系统 Alt+Tab。

## 要求

- Windows 10/11 x64
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)

## 构建

```powershell
dotnet publish .\AppTabSwitcher.csproj -c Release -r win-x64 --self-contained false -o .\publish
```

运行：`.\publish\AppTabSwitcher.exe`

## 操作

| 按键 | 行为 |
|------|------|
| Alt+Tab | 打开，选中下一个 App |
| Alt+Shift+Tab | 打开，选中上一个 App |
| ← → ↑ ↓ | 在 App 网格（或已展开的窗口列表）里移动 |
| 鼠标滚轮 | 循环 App（切换器打开时全局生效） |
| Tab | 顺序循环 App |
| 空格 | 多窗口展开 / 再按收起（不切换 App） |
| Enter / 松开 Alt | 确认切换 |
| Esc | 取消 |
| 右键图标 | 隐藏该 App |

浮层会显示在**鼠标所在屏幕**中央（多屏跟屏）。

## 托盘

- 启用 Alt+Tab 接管
- 开机自启（HKCU Run）
- 防杀复活（计划任务每分钟探测）
- 已隐藏的 App（取消隐藏）
- 退出

## 配置

`%APPDATA%\AppTabSwitcher\config.json`
