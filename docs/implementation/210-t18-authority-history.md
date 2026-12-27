# T18 写入者记录丢失保护

依据 [207](207-t18-private-durable-reservations.md) 的 RES-05/06 和 REQ-ROUTE-029、ROUTE-TC-041/042。仅作用于两个 Pack 的私有虚拟预约，不涉及现场调度。

首次申请允许在同一租户与 Pack 没有历史时初始化 epoch。若写入者记录丢失或归零，但已有回执、审计或预约事实，重新初始化会复用旧 epoch。锁内验证，拒绝任何新写入，临时插入随事务回滚，不猜测下一版本或自动清除占用。保留正常首次申请、续租、竞争、接管和历史重放语义。仅在隔离 wes_test 中模拟记录丢失，逐 Pack 验证旧请求与新申请、回执和审计数量及数据库状态。该修复不处理整库回滚或所有历史同时丢失。

## 设计与用例

- 入口统一在 FOR UPDATE 后、查找历史操作之前验证。epoch 为 0 的占位记录只允许 writer 与租期为空、两个状态标记关闭且当前租户和 Pack 六类关联表均为空。对已有正 epoch 不增加历史查询。异常占位返回 Rejected / InvalidAuthorityHistory，事务不提交。此时原请求也不返回成功或可调度凭据。
- TC-T18-RES-06：分别首次申请、只移除该隔离租户和 Pack 的 authority、以新操作号或原操作号再次申请。重新开启上下文核验没有残留占位、回执与审计没有增加。正常重放、续租和竞争由已有用例回归。

## 复验记录

在独立 MySQL 8.4 的 wes_test 上运行 Release 测试。TRX 留在工作区外 /tmp/wes210。每个用例使用新租户并定向清理，不执行 Down。

- RED：MissingAuthorityCannotReuseEpochOrCommitBootstrapOnReplay 四项全部失败。两个 Pack 各一次错误 Acquired 和一次 Replayed。
- GREEN：完整 RouteReservationTests 58/58，含前述四项。Release 全解决方案构建 0 警告、0 错误。Architecture 29/29、Route 228/228，DeviceRuleTests、DeviceSemanticTests、TransportPlanningTests、TransportExecutionTests、InboundOrderTests 30/30。
- 只验证虚拟 Pack 软件行为，不含物理占用确认、实际控制、部署或完整 T18 验收。
- 设备、运输和入库编排持久化回归 169/169，两个独立 Route 上下文均无待迁移模型变更。三个变更 C# 文件经 dotnet format 验证通过，包含原测试文件已有的空白整理。整理前后非空白内容相同。
- 复现命令：在隔离库准备好后串行执行 `dotnet build WES.slnx -c Release -m:1`、`dotnet test tests/Persistence -c Release --no-build --filter FullyQualifiedName~RouteReservationTests`。相关回归选择器为 `FullyQualifiedName~DeviceIntegrationTests|FullyQualifiedName~TransportOwnerTests|FullyQualifiedName~InboundOrchestrationIntegrationTests|FullyQualifiedName~WmsMasterDataTests.InboundTransport`。
