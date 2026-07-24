# 小胡桃桌面宠物

独立 Windows 桌面宠物应用，使用现有 Codex v2 小胡桃精灵图。

功能包括真实鼠标方向跟随、悬停抚摸、脸红与爱心表情、单击跳跃、双击挥手、
拖动移动、随机互动、开机启动、大小调整，以及全部 9 组原始动画状态。

## 构建

```powershell
dotnet publish .\HuTaoDesktopPet.csproj -p:PublishProfile=PortableWin64
```

发布目录：

`bin\Release\net8.0-windows\win-x64\publish`
