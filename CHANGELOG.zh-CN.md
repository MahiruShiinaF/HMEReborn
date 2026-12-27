# HMEReborn v1.0.15 更新说明

适用环境：SCP: Secret Laboratory 15、LabAPI 2.0。基于 Michal78900 的 MapEditorReborn，维护者 MahiruShiinaF。

## 从 v0.1.0-beta 升级时值得关注的变化

- 蓝图加载：自动优化可将符合条件的静态装饰轻量化，合并相邻且兼容的立方体，减少服务端对象数量，原始 JSON 保持不变。新增蓝图缓存与预制件成本估算。
- 网络发送：使用空间索引优先发送附近装饰，支持全局及单玩家每帧字节预算。
- 工具枪：新增仪表面板、扫描和遥测信息。
- 旧版已有稳定乘坐和音频播放。依赖独立 Transform 的插件可在 SchematicSpawning 中设置 ev.PreserveTransforms = true，避免自动转换。检查 SchematicCacheDirectory 是否可写；不使用 SQL 时将 PerformanceSqlInstance 设为空字符串。
- EPO 2.0：启用 AutoOptimization 后，A 门、机房、核弹分别使用独立的加载成本记录，避免不同类型的样本混在一起。运行时采样按类型和实例标识展示。
- 机房与核弹：修复经过行程中点时短暂减速、下一帧突然补位的问题。
- 原梯接管：ReplaceNative 重新计算上下层门高度缓存，卸载时恢复原门和轿厢。
- A 门：轿厢与乘客参考系配对同步，验证了双乘客同帧到站、外部观察者同步和上下层双向通行。

## 升级与验证

保存配置与蓝图，停服后替换 LabAPI/plugins/<端口>/HMEReborn.dll，保留兼容依赖。重启后检查启动版本 v1.0.15。正式服使用 ReplaceNative 或 ReuseFreeGroup；Independent 仅用于隔离测试。运行 mp perf elevator profile 30 并在 30 秒内乘梯，查看采样结果。

隔离服完成 A 门上下行、机房和核弹各 4 趟测试。所测配对同步均未发生拆帧，3 个轿厢、6 扇层门和 3 个乘客参考系全部释放。测试不代表所有客户端渲染零抖动，也未测定性能提升百分比。

## APO 5.0 默认设置

AutoOptimization 和 UseClientSideStaticToys 默认开启。装饰发送预算每帧全局 32768 字节、单玩家 16384 字节。将 SchematicCacheDirectory 默认值 F:\SCPSL\HMER15\Cache\Schematics 改为本机可写目录。PerformanceSqlInstance 默认 (localdb)\HMER15；可选的 SQL Server 初始化脚本位于源码包 Database/Performance.sql，使用实例默认数据目录。通过 mp perf auto 和 mp perf network 查看状态。

## Unity 预制件附件

独立附件含 295 个 .prefab，保留 00 下 01 至 06（两个 04 均保留），排除 07 管道系统。未附 .meta、脚本或外部依赖，请在兼容工程中检查引用。
