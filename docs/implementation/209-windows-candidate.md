# Windows 测试候选包与首次部署门槛

## 构建和验收

针对 main 的 push、PR 和手动运行触发 verify.yml。使用 GitHub 托管的临时执行器，权限仅 contents:read，不注入推送令牌或服务器凭据。运行 [208](208-cloud-development.md) 的校验。构建失败即停止。保留 7 天的候选包以提交 SHA 命名。Linux 和 Windows Server 2022 分别运行同一启动检查。只认可 main 上对应 SHA 且两个作业均成功的包。PR 包不得用于部署。工作流不执行数据库迁移或部署。

本地在干净检出中依次运行：

```bash
bash scripts/cloud-check.sh
bash scripts/package-candidate.sh ../candidate-$(git rev-parse --short HEAD)
```

输出 host、web、revision.txt。Host 是依赖 ASP.NET Core 10 运行时的可移植 DLL，使用 dotnet Wes.Host.dll 启动。Windows 验收端需要 Node 24，在同一提交下执行 `node scripts/check-candidate.mjs candidate <完整提交号>`。检查仅使用回环动态端口、禁用业务的默认配置。要求提交号一致、前端入口包含构建资源、设备通信和身份未开启、存活 200、就绪 503。503 仅用于验证当前保护措施，不满足上线条件。禁止把未连接数据库的存活探针作为就绪证明。

## 首次部署前必须完成

1. 接入独立 Windows 测试机，记录目标环境、隔离网络、HTTPS 与可审计的发布身份。托管 CI 与实际部署凭据隔离，禁止在公共 PR 上运行服务器代理。
2. 在固定低权限 Windows 用户下验证 DPAPI 密钥目录的独占 ACL、重启后解密和会话续期。配置 Wes__Web__Root 为 web 绝对目录。仅授权测试库及模拟设备。禁止把密钥、账号或连接字符串打入包内。
3. 完成业务依赖装配，以真实业务条件替代 ApplicationNotAssembled，保留缺配置及依赖失效时的 503。同步变更启动检查，测试健康时 200 和故障时 503。执行完整 MySQL、Windows DPAPI、HTTPS 登录和浏览器主流程回归。
4. 对 main 最新通过的 SHA 演练版本切换、失败回滚、备份恢复。保存上一版包、独立配置及证据。若数据库不向后兼容，应阻止自动切换，单独审批迁移。
5. 验收通过并接入服务器后，才启用受保护的 Windows 测试发布作业。每次 main 更新触发，串行发布，仅部署最新已验证版本，发布后回读版本并检查 live、ready 与业务冒烟。失败时恢复上版并报警。当前未实现服务器发布作业。

首次 Linux Production 启动因缺失受保护密钥目录被拒绝。即使禁用身份入口，Data Protection 在宿主启动时仍会校验目录。Linux 冒烟仅用 Testing 和临时 HOME，验证默认 live 200 / ready 503。Windows 作业使用 Production 和一次性测试目录，走现有 DPAPI 保护，结束后清理。测试目录不得用于实际发布。Windows 作业、服务账号重启与持久化验证仍需 Windows 环境。actionlint 1.7.9 本地校验通过。
