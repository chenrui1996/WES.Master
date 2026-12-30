# T18 预约状态损坏时保留保护

沿用 [207](207-t18-private-durable-reservations.md) 的虚拟边界。两个 Pack 在租户及 Pack 范围内共用同一判定规则。仅精确的 Released 且有不早于创建时间、在 DateTime 范围内的释放时间才可排除。Reserved 和 Unknown 不应带释放时间。其余组合阻止新 grant（ProtectedHistoryCorrupt），过期接管和完成恢复均保持 RecoveryRequired。历史回放不产生新授权。

隔离 MySQL 在正常授权后单独注入非法状态或缺少时间的 Released，分别验证同一租期和换届。保留正常释放、重放及跨版容量回归。无表结构修改，不推断现场释放，也不自动修复历史。

## RES 回归索引

下表列出 [RouteReservationTests](../../tests/Persistence/RouteReservationTests.cs) 的代表性方法名前缀，供复核 207 的场景。索引本身不构成整项验收。

| 场景 | 用例入口 |
| --- | --- |
| RES-01 输入与版本 | InvalidVirtualConfiguration、TamperedOrIncompleteCandidates |
| RES-02 资源与区间 | SharedPhysicalDomainsUseHalfOpenBufferedWindows |
| RES-03 峰值与方向 | CapacityUsesActualPeak、RepairC_NarrowEdgeCapacity |
| RES-04 原子性 | SecondResourceConflict、SaveAfterSqlBeforeCommitFailure |
| RES-05 竞争 | ConcurrentMysqlWriterAndGrantRaces |
| RES-06 换届与恢复 | LeaseExpiryFencesOldEpoch、CorruptGrantHistoryBlocksGrantAndRecovery |
| RES-07 重放与释放 | RequestReplayBindsActorBodyOwnerAndVersion |
| RES-08 跨版保护 | RenamedMapRequiresActualLineageReview |
| RES-09 未知保护 | UnknownProtectionSurvivesWindowLeaseExpiryAndOwnerRestart |
| RES-10 隔离与重试 | TenantAndPackSaveGuards、ProviderLockTimeoutRollsBack |

本次注入没有模拟状态与时间同时被伪造成合法值、整行丢失或现场设备反馈。T19 的真实退出对账仍独立。

## 本批验证

修复前四例均未返回预期拒绝，修复后隔离 MySQL 预约 78、关联设备与运输入库 169、Route 228、领域 30、架构 34 全通过。Release 零警告零错误，两套 EF 模型无待迁移变更，修改文件格式通过。未运行全仓测试或现场部署。
