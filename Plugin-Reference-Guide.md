# HMEReborn v0.1.0-beta 插件引用说明

其他插件要调用 HMEReborn 的公开 API 时，直接引用服务器正在使用的 `HMEReborn.dll`，不要把另一份 HMEReborn.dll 或游戏 DLL 复制进自己的插件目录。这样能避免同名类型出现两份、加载旧版 API 或覆盖服务器程序集。

```xml
<ItemGroup>
  <Reference Include="HMEReborn">
    <HintPath>路径\到\HMEReborn.dll</HintPath>
    <Private>false</Private>
  </Reference>
</ItemGroup>
```

如果插件代码直接使用 HMEReborn API 参数或返回值中的 LabAPI、Mirror、SCP:SL 类型，再从服务器对应目录引用需要的程序集，并保持 `Private=false`。只使用 HMEReborn 类型时，不要为未出现在调用签名中的包添加额外引用；跨插件 API 调用优先使用公开类型和方法，不要复制 HMEReborn 的源码。

当前 HMEReborn 面向 SCP:SL 15 Beta / .NET Framework 4.8 构建。HMEReborn 自身的游戏程序集、LabAPI、Mirror 和 Harmony 引用均设为不复制到输出目录。音频源码编入 HMEReborn.dll；音频功能依赖 SecretLabNAudio、NAudio、NLayer 与 NVorbis 运行库，服务器应提供对应依赖。插件如果不直接调用这些音频类型，无需再单独引用它们。

`using` 只控制源文件里的名称解析，不会自动解决版本或加载冲突。遇到同名类型时用类型别名或完整命名空间，不要用全局 using 把冲突扩散到整个插件程序集。

原有 C# 命名空间 ProjectMER 保留。旧版二进制引用须切换为 HMEReborn.dll 并重新编译。
