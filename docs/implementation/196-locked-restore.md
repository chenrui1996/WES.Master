# 恢复 Release 构建前置条件

在 33b2267 用 global.json 指定的 10.0.103 执行 dotnet restore WES.slnx --locked-mode，Architecture 项目 NU1004。Host 已引入 Notifications，架构测试的传递项目锁缺少该引用。仅刷新受影响的项目锁，检查差异，复跑锁定还原、Release 构建及架构测试。保留严格锁定策略。

复验：锁定还原成功，Release 构建 0 警告 0 错误。差异仅 8 行项目依赖，未升级包。架构运行另发现 Linux 解析反斜杠路径失败，独立跟踪 ARCH-GRAPH-001。
