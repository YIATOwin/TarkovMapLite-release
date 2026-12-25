# 任务面板回归

破冰船专项使用桌面检查导出的手机状态。先运行 `dotnet run --project tests/DesktopChecks -c Release -- --all C:\temp\desktop-checks`，再运行 `node tests/mobile/icebreaker.cjs C:\temp\desktop-checks`。检查 360 像素宽度下的 16 个甲板按钮、图片缓存和选中项滚动。

任务坐标专项：先运行 `dotnet run --project tests/FloorRegression -c Release -- --locations-only C:\temp\locations-checks`，再运行 `node tests/mobile/task-locations.cjs C:\temp\locations-checks`。验证真实邮递员工厂点位与楼层、未记录／完成／失败任务的显式选中预览、取消选中后的仅进行中过滤，以及多点连线。

先运行 Windows 桌面测试，生成真实手机状态快照：

```powershell
dotnet run --project tests/FloorRegression -c Release -- --tasks-only C:\temp\task-checks
```

安装测试工具 `npm install --no-save playwright`，或将环境变量 `PLAYWRIGHT_MODULE` 指向已有安装。用已安装的 Edge/Chrome 时设置 `BROWSER_PATH`；否则先执行 `npx playwright install chromium`。

```powershell
node tests/mobile/task-filters.cjs C:\temp\task-checks
```

主线专项：先运行 `dotnet run --project tests/FloorRegression -c Release -- --story-only C:\temp\story-checks`，再运行 `node tests/mobile/story-tasks.cjs C:\temp\story-checks`。
验证默认隐藏、手动开启、两端同步、系列切换、关闭移除、日志状态隔离、橙红色绘制与无底图/无坐标处理。

桌面测试验证实际筛选谓词、旧缓存补全、未知值、持久化、选中和跨图跳转。浏览器测试使用桌面导出的选项与任务快照，验证两台客户端同步、异步动作回执、IME、防止轮询重置编辑、标签更新、独立地图状态、空态和 320/360px 布局。浏览器内的模拟服务仅转发筛选字段，不重复实现任务筛选谓词。
