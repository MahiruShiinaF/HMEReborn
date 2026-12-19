# HMEReborn v0.1.0-beta · 服务端源码

SCP:SL 15 Beta 专用服务器 Managed、LabAPI 2.0.0、.NET SDK 11 与 PowerShell 7。

运行：
./Get-Dependencies.ps1
./Build.ps1 -GameManaged '路径/SCPSL_Data/Managed' -Cecil '路径/Mono.Cecil.dll'

也可使用 -CompileRefs 指向匹配的 Mirror 和 Northwood.SCPSL 编译引用。Build.ps1 用 Mono.Cecil 临时生成所需编译引用，不改写游戏目录。输出位于 ProjectMER/bin/Release/net48/HMEReborn.dll。只部署 HMEReborn.dll，编译引用不用于运行。

程序名 HMEReborn，版本 v0.1.0-beta，C# 内部命名空间 ProjectMER。依赖版本见 dependencies.json。
