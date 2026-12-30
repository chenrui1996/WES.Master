# T18 云端回归门槛

[209](209-windows-candidate.md) 的 validate 作业调用 cloud-check.sh。此前数据库只执行连接和配置守卫，纯 Route 测试无法覆盖事务和预约历史。保留轻量 --smoke 模式，新增 --route 模式，在同一个临时 wes_test 中串行执行连接守卫及双 Pack 预约测试。cloud-check.sh 的 mysql 与默认模式均选择 --route。失败须传播到 validate，阻止打包，退出回收容器及配置。无需持久凭据、生产库或现场设备。

验收：在 Linux x64 独立工作区运行 bash scripts/cloud-check.sh mysql，核对两个测试集的计数、退出码与临时目录回收。该检查不替代全量数据库测试、现场安全或 Windows 验收。

验证：两份 Bash 脚本语法通过。独立运行 mysql 模式，连接守卫 23/23、RouteReservationTests 74/74，退出码 0，临时配置目录已回收。预约结果是 [211](211-t18-authority-validation.md) 的重跑，不重复累计。
