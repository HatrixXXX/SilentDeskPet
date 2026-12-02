# SilentDeskPet

Silent 是一只运行在 Windows 10/11 64 位系统上的 3D 桌宠，使用 Unity 的 Built-in Render Pipeline 和 Direct3D 11，由 UniVRM 0.128.3 导入角色，使用 UniWinC 实现透明窗口和鼠标穿透。

- 透明区域可以点击下方窗口。拖动 Silent 可以调整位置，鼠标悬停在角色上时可滚动缩放。
- 把 Silent 拖到任务栏或窗口上沿附近松手，她会吸附到边缘坐下。窗口移动时她会跟随，窗口最小化或消失时她会自动起身。
- 40 个定制动作，包括 19 个待机动作、13 个音乐节拍舞蹈、连续向左或向右走、窗沿坐姿和边缘躲藏，另有 2 个站坐过渡动作。
- 眼神平滑跟随鼠标，衣物采用简化的布料解算。设置界面支持 13 种语言。

## 快速使用

在 [GitHub Releases](https://github.com/HatrixXXX/SilentDeskPet/releases) 下载 Windows x64 便携版，完整解压后双击 `启动桌宠.exe`。设置保存在启动器同目录的 `UserData/`。操作方式见[使用说明](docs/USAGE.md)。

## 目录

| 目录 | 内容 |
| --- | --- |
| [unity/](unity/) | Unity 工程、运行代码与游戏资产 |
| [models/](models/) | Blender 模型、动作工程及导出的 VRM |
| [model-tools/](model-tools/) | Blender 建模和动作维护工具 |
| [scripts/](scripts/) | 构建、打包和资产处理脚本 |
| [sts2-mod/](sts2-mod/) | Slay the Spire 2 桌宠联动模组源码与构建脚本 |
| [docs/](docs/) | 使用说明和构建指南 |
| [licenses/](licenses/) | 上游许可和第三方组件许可 |

`sts2-mod/SilentDeskPetCompanion/` 是独立采用 MIT 许可的原创联动模组，不含 MateEngine 源码或资产，通过本地管道让桌宠响应游戏事件。可在 [Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3849509182) 订阅。

## 从源码构建

安装 Unity 6000.2.6f2 和 Windows x64 Mono 构建模块，在项目根目录打开 PowerShell 7。工具依赖和编辑器路径设置见[构建指南](docs/BUILD.md)。

```powershell
./scripts/run-unity.ps1 -Action Build
./scripts/Package-IndependentPet.ps1 -ValidateOnly
./scripts/Package-IndependentPet.ps1 -OutputDirectory ./Builds/SilentDeskPet-v1.0.0-Windows-x64
```

## 许可与致谢

项目使用从 [Mate Engine X3.3.0](https://github.com/shinyflvre/Mate-Engine/tree/Public-Release-X3.3.0) 衍生的动作资产，遵循 [MateEngine Pro License v2.1](LICENSE)，仅限非商业开源使用。发布衍生版本时须公开对应的完整源码，动作资产不得单独分发。

项目还使用 UniVRM/MToon、UniGLTF、UniWinC、NAudio 和 Noto Sans 系列字体。作者署名及运行时许可见 [NOTICE.md](NOTICE.md)。
