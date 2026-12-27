# 库存账本筛选回归

依据 [T11 盘点设计](183-t11-blind-count-and-local-lock.md) 和 [T14 验证记录](194-t14-alarm-console-tests.md)。T11 增加调整后，原 HTTP 负例与现行契约冲突。仅修改 Modules 测试，不修改授权、库存写入或查询协议。

在隔离 wes_test 中先运行 WmsStockLedgerRejectsInvalidQueriesExplicitly 与 MessageCountsHttpDoesNotReturnPartialProjection，分别记录。将非法上界改为 5，保留 -1 和非数字拒绝。用仅含收货的已授权夹具验证 3、4 返回 200 且结果为空，避免接口忽略筛选也能通过。登录异常独立跟踪。

## 执行证据

.NET 10.0.103、MySQL 8.4 隔离容器、Release，在仓库根构建后执行：

```sh
dotnet test tests/Modules -c Release --no-build --no-restore --filter 'FullyQualifiedName~MessageCountsHttpDoesNotReturnPartialProjection|FullyQualifiedName~WmsStockLedger'
```

- 修改前 34 通过、1 失败。唯一失败是 ?kind=3 预期 400 实际 200。
- 修改后重新编译 Modules，0 警告 0 错误。35 通过，无失败和跳过。收货正例以及 1 至 4 筛除收货、5 越界均已覆盖。
- 七个消息汇总字段拒绝用例两轮均通过。历史登录 500 未复现，原因未明，保持开放。下次失败保留关联 ID 和脱敏错误类别，禁止记录请求密码或令牌。
- 同次工作区前端 52 文件 1313 项通过，类型检查及 Vite 构建成功，Route 228 项通过。未执行完整 Persistence、Modules 或 Windows DPAPI 回归。

## 合并说明

合入 1742343 后采用其独立参数化测试 WmsStockLedgerAcceptsEveryApprovedNumericKindWithoutReturningOtherKinds，覆盖 0 至 4、响应缓存策略与账本行数。非法值保留 5 及新增的 2147483647、2147483648。原组合查询不再重复验证 2 至 4。上文 35 项结果仅对应合并前版本。
