# 构建 Windows 桌宠

安装 Unity 6000.2.6f2 和 Windows x64 Mono 构建模块，并在 Unity Hub 激活许可。工程使用 Built-in Render Pipeline、Direct3D 11 和 UniVRM 0.128.3。

在项目根目录打开 PowerShell 7。如果编辑器装在自定义位置，先将 `SILENT_UNITY_EDITOR` 设为 Unity.exe 的完整路径。

```powershell
$env:SILENT_UNITY_EDITOR = 'C:\path\to\Unity.exe'
```

## 编译和打包

```powershell
./scripts/run-unity.ps1 -Action Compile
./scripts/run-unity.ps1 -Action Build
./scripts/Package-IndependentPet.ps1 -ValidateOnly
./scripts/Package-IndependentPet.ps1 -OutputDirectory ./Builds/SilentDeskPet-v1.0.0-Windows-x64
```

`Build` 更新 `unity/` 中的角色预制体和动画控制器，并将 Windows Player 写入 `Builds/Windows/`。只更新 Unity 资源时可执行 `./scripts/run-unity.ps1 -Action Generate`。也可使用 Unity Hub 打开 `unity/`。

打包需要 `global.json` 指定的 .NET SDK，或脚本支持的 Visual Studio Roslyn 编译器，以及 Visual Studio 安装的 x64 Visual C++ 可再发行组件。可用 `./scripts/install-toolchain.ps1 -SkipUnity` 把指定版本的 .NET SDK 安装到项目内，也可用打包脚本的 `-DotnetPath` 指向现有安装。

打包脚本要求输出目录尚未创建。ZIP 写到输出目录旁。使用 `-SkipArchive` 只生成便携目录，使用 `-IncludeSource` 可附带完整的 `Source/`。如果已经构建好 Windows Player，可用 `-BuildDirectory` 指定其目录。

## 模型和动画

`models/` 提供 Blender 角色与动作工程，以及与 Unity 资源对应的 VRM。建模和动作维护工具位于 `model-tools/`。运行时动作库包含 40 条主体动作轨和 2 条站坐过渡轨。

修改模型后，可用 `scripts/prepare-q-character.py` 转换布料绑定，在 Blender 中运行 `scripts/sample-q-head-field.py` 重建头部碰撞场。模型、布料绑定、眼部校准、头部碰撞场和动作索引必须与同一份 VRM 对应。打包时会检查模型和动作轨的 SHA-256，以及源码和 Player 中对应的动作数据。
