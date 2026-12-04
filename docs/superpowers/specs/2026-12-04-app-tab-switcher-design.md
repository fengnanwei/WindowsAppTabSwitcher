# AppTabSwitcher 设计

## 目标

接管系统 Alt+Tab：一级按 App 切换；多窗口时 ↓/Enter/Space 展开二级窗口列表；未展开松 Alt 则激活该 App 最近窗口。

## 行为

- 拦截 Alt+Tab / Alt+Shift+Tab
- App 按 Z 序（最近使用）排序，显示图标、名称、窗口数
- 托盘常驻、开机自启、防杀拉起（respawn.on + 计划任务）
- 排除工具窗、不可见窗、自身 UI

## 技术

.NET 8 WPF + WinForms 托盘；WH_KEYBOARD_LL；EnumWindows 聚合。
