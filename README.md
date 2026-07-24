# 小胡桃桌面宠物

独立 Windows 桌面宠物应用，使用现有 Codex v2 小胡桃精灵图。

功能包括 16 方向视线、悬停抚摸、脸红与爱心表情、单击挥手、双击跳跃、
精确拖动、环境互动、开机启动、大小调整，以及全部 9 组原始动画状态。

运行结构参考 `legeling/awesome-codex-pet` 的 v2 动作规范与
`NanmiCoder/cc-haha` 的桌面宠物实现：待机动画放慢并穿插挥手和跳跃，拖动时窗口
与鼠标位移保持 1:1，左右跑按最近的拖动方向切换。松开鼠标后立即停止移动，
不存在延时追随或自动追逐。

## 构建

```powershell
dotnet publish .\HuTaoDesktopPet.csproj -p:PublishProfile=PortableWin64
```

发布目录：

`bin\Release\net8.0-windows\win-x64\publish`
