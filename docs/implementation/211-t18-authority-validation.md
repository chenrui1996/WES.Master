# T18 已有写入者状态校验

依据 [207](207-t18-private-durable-reservations.md) RES-05/06、[210](210-t18-authority-history.md)、REQ-ROUTE-029 和 ROUTE-TC-041/042。两个 Pack 分别实现，不共享业务表。仅针对隔离虚拟预约。

在同一事务锁定并重读后，正 epoch 必须有合法 writer、可表示的正 UTC 到期刻度，并且 Ready 与 RecoveryRequired 恰有一项成立。禁止在非法记录上续租、接管、重放或授权其他写入。异常沿用 InvalidAuthorityHistory，保留原记录供核查。合法过期记录仍可接管，但 epoch 已达到 Int64 上界时拒绝再次递增，不回绕，不抛出算术溢出。不改变正常租期、设备执行或恢复策略。

TC-T18-RES-06 使用真实 wes_test，按独立租户与 Pack 注入异常，重新打开上下文申请写入者，要求拒绝且权威行、回执、审计、预约均无新增或改写。正常申请、接管、竞争、保护与重放由原用例验证。此项不能识别结构合法的整库回滚，不代表完整 T18 验收。

## 验证记录

- 先在原代码上执行 InvalidPersistedAuthorityCannotRenewOrTakeOver，16 个预期拒绝均未达到。6 次 Acquired、4 次 Renewed、2 次 RecoveryRequired、2 次 LiveWriter 和 2 次 OverflowException。LiveWriter 也是拒绝，但未识别损坏的持久状态。
- 修复后 RouteReservationTests 74/74，包括 16 个新增场景。设备、运输与入库编排持久化回归 169/169，相关领域 30/30，Route 228/228。架构检查在 [213](213-host-source-paths.md) 修复后 34/34。
- 全解决方案 Release 构建无警告或错误，变更 C# 格式验证通过，两个 Pack 的 EF 模型均无待迁移差异。TRX 在本次环境 /tmp/wes211，复验方式同 [210](210-t18-authority-history.md)。不关闭 T18 父项。
