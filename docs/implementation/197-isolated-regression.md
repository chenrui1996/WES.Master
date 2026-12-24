# Linux 隔离回归环境

目标是让开发机和 CI 使用同一条命令，保留 [T02](02-mysql-isolated-test-environment.md) 的 wes_test 数据库限制。需要 Bash、Docker、OpenSSL、.NET SDK（global.json）、Node 24、npm 和 Chromium 系统依赖。运行前确保 Docker daemon 位于本机。

在仓库根运行 `bash scripts/check-isolated.sh`。脚本只在不存在同级 Seven.Master 的独立检出中创建测试配置，遇到既有目录立即失败。MySQL 仅发布到 IPv4 回环随机端口，使用随机库级账号密码。先确认应用账号查询成功，再执行锁定还原、Release 构建、前端单测和生产构建、Playwright 浏览器安装及串行解决方案测试。退出时回收容器、临时配置和空目录。禁止使用 shell 跟踪输出凭据。强制终止后需人工核实残留资源。

针对性复验可传入 dotnet test 的 --filter 表达式作为唯一参数，仅限制后端测试。仅在完整执行成功时认定全量通过。DirectoryReceipts 的共享用例由 Persistence 覆盖。

为单独验证环境，使用 `bash scripts/check-isolated.sh --smoke`，在解决方案锁定还原后仅构建 Persistence 并执行 MYSQL-CONNECT-001、连接守卫和配置解析测试。该模式不运行前端。Linux 无法验证 IDENTITY-HTTP-011 的 Windows DPAPI 成功路径，完整平台验收仍需 Windows。不得禁用密钥保护以获得绿色结果。

## 验证记录

- bash -n 通过。已有同级目录时返回 2，未覆盖既有配置。
- 同时运行两个实例时，Docker vfs 层复制耗尽磁盘，第二实例创建失败。释放首个临时实例并串行执行后，独立检出 --smoke 通过 23 项，无跳过。已核实脚本退出后临时目录消失。
- 本次只验证脚本的环境模式，完整回归模式未跑完验收。全量运行还需为浏览器、构建产物及 Docker 镜像层预留空间。运行脚本前安装 global.json 指定的 10.0.103 SDK，确保 dotnet 在 PATH。
