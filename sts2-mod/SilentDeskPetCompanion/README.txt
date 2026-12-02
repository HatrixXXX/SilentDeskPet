Silent Desk Pet Companion 1.0.0
Slay the Spire 2 (Steam AppID 2868840), Windows, Godot 4 / .NET 9
Steam Workshop: https://steamcommunity.com/sharedfiles/filedetails/?id=3849509182

使用方法
1. 订阅模组，并在游戏中启用。模组本身不包含桌宠程序。
2. 首次使用时，点击游戏右上角的“下载桌宠”，完整解压 Windows x64 便携版，
   运行一次“启动桌宠.exe”，再点击“重试连接”。也可直接下载：
   https://github.com/HatrixXXX/SilentDeskPet/releases/latest
3. 此后启动游戏时会自动发现并启动桌宠。已经运行的桌宠不会重复启动。
   只有本模组启动的桌宠会在游戏正常退出时收到关闭消息；手动启动的桌宠会保留。
4. 提示可点 × 关闭，本次游戏会话内不再出现。模组不会暂停游戏。

桌宠响应开局、战斗开始、普通/精英战斗胜利、首领胜利、受伤和通关事件。
本地玩家状态每 0.20 秒观察一次，受伤提示间隔至少 2.5 秒；后台发送队列最多
保留 8 条，满时丢弃最早的等待消息。桌宠启动期间或管道不可用时，事件可能丢失。
联动不修改游戏数据或玩法，affects_gameplay: false。

配置
首次启动会尝试生成 %LOCALAPPDATA%\SilentDeskPet\sts2-companion.json：
{
  "autoLaunch": true,
  "autoCloseWhenLaunchedByMod": true,
  "enableEventReactions": true,
  "customLauncherPath": ""
}
autoLaunch：自动启动；autoCloseWhenLaunchedByMod：退出时关闭本模组启动的桌宠；
enableEventReactions：发送游戏反应；customLauncherPath：可指定启动器的完整路径，
JSON 中的反斜杠须写成两个反斜杠。修改后重启游戏。损坏或不可写的配置使用默认值。
默认从同目录 install.json 读取 launcher、portableRoot、pipe、version。
桌宠启动器首次运行会写入安装指针。默认管道为 \\.\pipe\SilentDeskPet.Bridge.v1。
配置必须放在上述用户目录；不要在模组目录增加 JSON 文件。

Quick start
Enable the subscribed mod in Slay the Spire 2. If the pet is missing, choose Download Pet,
extract the Windows x64 release, run 启动桌宠.exe once, then choose Retry.
The pet is a separate download. The mod discovers its install pointer and starts it with
--launched-by-sts2, unless the pipe or a SilentDeskPet process is already present.
Dismiss the banner with × for the session. Edit the config above and restart the game
to change automatic launch, automatic close, event reactions, or the launcher path.
Only a pet launched by this mod receives shutdown on normal game exit, with auto-close
enabled. Force-killing the game may skip shutdown. Reactions are best effort and do not
change gameplay. Observations use the local player's state, including in multiplayer.

Build from source
Set STS2_GAME_DIR or pass -GameDir pointing to the game's installation directory.
Run ./build-mod.ps1 -PrepareWorkshop with PowerShell 7 on Windows.
The script prefers a .NET 9/10 SDK on PATH. Otherwise set SILENT_UNITY_EDITOR to Unity.exe;
the script uses Unity's bundled .NET host and Roslyn with the game's .NET 9 assemblies.
scripts/DevelopmentPaths.ps1 is the fallback editor resolver.
Outputs: Builds/Sts2Mod/SilentDeskPetCompanion and Builds/Sts2Workshop under the repository.
No game files are installed or changed, and nothing is uploaded automatically.
The built mod and workshop content each contain exactly one manifest JSON, the DLL,
and this README. Keep dependency DLLs and user configuration outside the mod folder.
Workshop workspace schema: https://github.com/megacrit/sts2-mod-uploader
Game API compilation target: v0.114.0; live game testing and UI acceptance remain manual.

Source and licensing
https://github.com/HatrixXXX/SilentDeskPet
This bridge mod is original MIT-licensed code and includes no MateEngine source or assets.
It references game/Godot assemblies for compilation without redistributing them.
The separately downloaded desktop pet has its own licenses; this MIT license applies
only to the companion bridge mod. The workspace preview uses the repository's AppIcon.

MIT License

Copyright (c) 2026 HatrixXXX

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
