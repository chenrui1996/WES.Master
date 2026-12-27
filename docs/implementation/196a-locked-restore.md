# 恢复 Release 构建前置条件

在 33b2267 用 global.json 指定的 10.0.103 执行 dotnet restore WES.slnx --locked-mode，Architecture 项目 NU1004。Host 已引入 Notifications，架构测试的传递项目锁缺少该引用。仅刷新受影响的项目锁，检查差异，复跑锁定还原、Release 构建及架构测试。保留严格锁定策略。

复验：锁定还原成功，Release 构建 0 警告 0 错误。差异仅 8 行项目依赖，未升级包。架构运行另发现 Linux 解析反斜杠路径失败，独立跟踪 ARCH-GRAPH-001。

## 合并 1742343 后复验

锁定还原首次出现 NU1004。刷新 Architecture 经 WMS 引入的 Orchestration.Contracts 项目依赖和 Route 经两个路径项目引入的 MySql.EntityFrameworkCore 传递依赖。未修改直接包版本。15 项目锁定还原通过，Release 构建 0 警告 0 错误，架构 29/29、Route 228/228 通过。未复跑数据库集成与前端测试。
