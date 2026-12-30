# WES.Master 项目启动文档

WES.Master 是面向仓储执行与设备调度的新项目。已从文档启动阶段进入**受控实施**：项目发起人批准现有设计作为软件基线，并明确允许在 main 编码。每个切片按文档→失败测试→实现→复测推进。2026-10-23后续授权允许验证后的工作包提交推送到既有GitHub；该授权不自动放行生产连接、设备控制或现场H签字。

## 权威设计

- [项目启动设计规格](docs/00-project-startup-design.md)：已确认的项目目标、业务范围、架构边界、Route 重构方向、工程规范和文档计划。
- [Agent 开发约束](AGENTS.md)：本阶段文档范围及后续实现不可偏离的架构边界。

## 文档工作区

四向车虚拟调度见 [217 车队](docs/implementation/217-fourway-fleet.md)、[218 预约衔接](docs/implementation/218-fourway-prefix.md) 和 [219 派发与跨层交接](docs/implementation/219-fourway-dispatch.md)。当前只运行隔离仿真与 MySQL 验证，未启用现场控制。

2026-11-17 T16隔离虚拟语义执行按[205](docs/implementation/205-t16-virtual-semantic-execution.md)/[206证据](docs/implementation/206-t16-virtual-semantic-execution-tests.md)独立验证：真实MySQL169（设备37+既有运输132）、模块/领域30、架构29、Route228、Release0/0、格式及本地EF无漂移。两轮真实RED修复并发推进/独立effect恢复、动态观测/边沿、完整32步、多次观测、超时后显式对账和先监测后读取；不重复计数。仅具名虚拟夹具，无实机/用户权限页面/Pack接线或完整T16验收；下一步T18各Pack耐久预约/epoch。

2026-11-17 T15实际WMS入库运输接线按[203](docs/implementation/203-t15-wms-transport-integration.md)/[204证据](docs/implementation/204-t15-wms-transport-integration-tests.md)已验证：public契约跨owner、全原envelope同事务关联、无需重规划的恢复、最终一次WMS移账/PendingSync修复及WMS已提交而编排未ack的原键恢复。审查五组修复后，独立真实MySQL132（新集成16/owner44/既有WMS运输72）、领域25、架构29、Release0/0、格式及双owner本地EF无漂移通过；Route228亦通过，不重复加总。只有显式进程内协调，Leg事实为测试输入，无Pack/物理证据、发布器/用户HTTP页面或全T15验收。已继续[205隔离虚拟设备执行](docs/implementation/205-t16-virtual-semantic-execution.md)，未commit/push。

2026-11-17 T15耐久owner续片按[201](docs/implementation/201-t15-durable-transport-owner.md)/[202证据](docs/implementation/202-t15-durable-transport-owner-tests.md)实现原意图/执行/完成身份、原交接token与typed journal、永久receipt/audit、MySQL事务CAS/跨单容器保护及逐Leg/最终Outbox。完整双Leg与审查修复后，独立MySQL44、联合领域25、架构29、Release0/0、格式和本地EF10.0.7无漂移通过；前端56文件1438及严格构建通过，结果重叠不加总。只在wes_test应用Up，Down仅生成审阅；此owner片无Inbox/发布器/Pack/HTTP/页面，实际WMS接线由上述203/204接续。

2026-11-17 T15运输编排领域首片按[199设计](docs/implementation/199-t15-transport-domain-core.md)/[200验证](docs/implementation/200-t15-transport-domain-core-tests.md)实现单/跨Pack确定性规划、串行Leg、唯一运行时交接、Unknown/取消保护和独立WMS同步标记。审查6项问题先红后绿修复，最终运输19/联合入库领域25、架构29、Release0警告0错误及格式验证通过，重叠不合计。该历史首片仅内存领域核心；持久化子集由上述201/202接续，不将领域测试当数据库、物理安全或上线验收。既有公告/缓存/Jobs未提交成果保留。

2026-11-04 Jobs首个手动基本子片按[197](docs/implementation/197-t14-jobs-basic-design.md)/[198独立证据](docs/implementation/198-t14-jobs-basic-tests.md)接通：Notifications注册定义/永久receipt与claim保护、显式当前会话手动runner、独立默认关闭严格HTTP和具名`/jobs`。关联owner139（Jobs17）、HTTP/真实HTTPS浏览器90（Jobs22）、架构29、前端1438与严格构建通过，Release0/0、EF无漂移、Up/Down SQL已审且仅wes_test应用Up。结果重叠不叠加，不重跑30分钟完整Modules/Persistence；自动Quartz/服务主体/跨节点丢失执行对账保持gated，不整体关闭T14，原公告/缓存成果和HARD-11/T12门禁保留。

- [开发与测试踩坑知识库](docs/engineering-pitfalls/README.md)：默认值与边界、底层/Provider和通用问题；后续开发测试前查阅，发现后随工作包及时补录证据与回归结果。

本轮继续T14公告基本链路，实施与验证见[196](docs/implementation/196-t14-announcements.md)：草稿/修订/发布/撤回留史、当前组织与用户/角色受众、七天默认、有效期/PDA显式渠道、永久原操作恢复和具名页面已接通。当前真实MySQL关联122、前端1415、严格构建与实际HTTPS/MySQL公告浏览器通过；最终HTTP/发布门禁以196为准。独立默认关闭，不自动授予权限，不整体关闭T14或项目；下一主体为Jobs，真实渠道/缓存运行与T12管理门禁仍待办。

2026-11-04[续轮完整复验](docs/implementation/196-t14-announcements.md#continuation-verification-2026-11-04)：Persistence1726、Modules1425、Route228、架构29与前端1415通过，严格前端构建、Release0/0及Notifications EF无漂移。首个中断运行及未复现观察保留在HARD-12，HARD-11根因仍未关闭；本轮没有新增业务功能，不把现有套件通过等同剩余计划全部完成。

前序T14只读缓存能力诊断按[195](docs/implementation/195-t14-cache-diagnostics.md)实现验证：独立默认关闭HTTP、当前All四字段授权前后复验和具名页面；未注册检查明确Disabled，实际失败为Unavailable，无缓存/预约写入口。关联HTTP与真实浏览器88、最终缓存18、前端1358、架构29及Release0/0通过，结果重叠不相加。HARD-10旧枚举非法测试已修正；HARD-11偶发登录500未复现、未查明。真实缓存适配/投影重建、Jobs/公告及T12管理门禁仍待办，不整体关闭T14或项目。

前序T14控制台续片：[聚合/当前授权/独立投递与页面设计](docs/implementation/193-t14-alarm-console-design.md)/[验证记录](docs/implementation/194-t14-alarm-console-tests.md)。基本告警及投递页面、永久原操作恢复、30秒聚合/高危即时、人工源清除/普通静默、独立InApp记录已接通；完整字段与Platform当前creator/部门交集、不自动授予权限，HTTP独立默认关闭。最新验证及收口以194为准；普通投递由受权查询驱动，无邮件/SignalR或真实设备源认证/恢复，不整体关闭T14。Jobs/公告/真实缓存适配及T12门禁保持待办。

前序T14独立基础子片：[原始告警事实耐久接收](docs/implementation/191-t14-durable-alarm-occurrences.md)/[证据](docs/implementation/192-t14-durable-alarm-occurrences-tests.md)。内部Notifications owner已验证每事件保留、永久源身份重放/冲突、确定性唯一键竞争、租户隔离、完整SaveChanges不可变守卫、UTC源ticks/接收微秒精度。真实MySQL本片44、连同Workflow22共66、架构29通过；修复并记录ambient事务遗漏与MySQL实际DDL忽略通用collation。无HTTP/UI/worker或源认证适配，不将接收事实当已通知/已恢复；聚合/确认清除/投递/Jobs/公告/缓存诊断仍待后续，父T14未关闭，T12管理门禁保留。

当前推进T12：[有限流程/表单校验内核](docs/implementation/187-t12-definition-validation-core.md)及[T12a持久化](docs/implementation/189-t12-management-surface-blocker.md)已交付独立WorkflowForm模块。2026-11-01发布衔接续片修复合法候选去重后发布失败，以及构造编译记录绕过有限图校验；真实MySQL22、内核113、架构29及Release0/0、EF无漂移/格式通过，[证据](docs/implementation/190-t12-management-surface-blocker-tests.md)。当前具备内部草稿/不可变历史、CAS/幂等/审计；管理权限/字段映射和候选/文件当前授权、HTTP/两管理页仍gated且未实现，不整体关闭T12或T11剩余能力。

最新T11多行移库基本子片：[TransferOrder设计](docs/implementation/185-t11-transfer-order.md)/[证据](docs/implementation/186-t11-transfer-order-tests.md)已实现单仓单正维度整容器全行原子审核、人工逐单元耐久到达/唯一移账、Pending仅补账、Unknown保护与安全ClosedPartial，严格默认关闭HTTP及具名页面已接通。关联真实MySQL977、修复后Transfer70、最后HTTP/配置/真实HTTPS浏览器32、架构29、前端1219及严格构建通过，Release0/0、EF无漂移、增量SQL/格式通过；重叠不合计。两项审查问题已修复，复审状态见证据。多维度编组/拆容器、可信运输接线及实际T15、Outbox发布仍是软件依赖，不整体关闭T11，不授予现场/生产许可。

前序T11盘点基本子片已交付：[盲盘及持久局部锁](docs/implementation/183-t11-blind-count-and-local-lock.md)/[证据](docs/implementation/184-t11-blind-count-tests.md)。位置级全部合法维度盲盘、独立差异复核、全行原子调整/解锁、人工失效重盘、共享库存写保护及默认关闭HTTP/具名页面已接通。6项关联审查问题修复并复审无显著剩余问题；最终真实MySQL923、HTTP/配置/真实HTTPS浏览器165、架构29、前端1164通过，Release0/0、EF无漂移、增量SQL/格式通过，重叠不合计。下一主体工作为多行TransferOrder，不整体关闭T11；实际T15/Pack、PDA真机和生产许可未包含在本软件证据中。

最新T10基本软件子片已交付：[出库预留、拣选与无运输直发](docs/implementation/181-t10-outbound-basic-flow.md)/[证据](docs/implementation/182-t10-outbound-basic-flow-tests.md)。多行草稿/全行原子预留、实拣/短缺、非原人复核释放、一次直发与取消/ClosedPartial、独立默认关闭HTTP及具名出库/拣选页已接通。5项审查问题先红后绿修复并复审通过；最终真实MySQL392、HTTP/配置/真实HTTPS浏览器120、架构29、前端1107通过，Release0/0、EF无漂移和格式通过，重叠不合计。FEFO/完整效期、自动FIFO来源、多次部分发运及实际T15出库运输仍是软件依赖，不整体关闭T10或项目；下一基本工作包T11盘点与移库。

上述运输续片最终收口：独立审查补齐目标另容器占位/预留/未决执行锁内保护，9项先红后绿；最终运输72、修复相关268、最后HTTP/配置与真实浏览器89、架构29通过，Release0/0、EF无漂移和格式验证通过。较早63/533/192为历史回归、不重复累计；详见[证据](docs/implementation/180-t09-durable-inbound-transport-tests.md)。

最新T09运输续片：[WMS耐久运输契约闭环](docs/implementation/179-t09-durable-inbound-transport-design.md)/[独立证据](docs/implementation/180-t09-durable-inbound-transport-tests.md)已实现原消息/意图、同事务在途保护、可信关联/完成Inbox及唯一最终Transfer。新运输63、相关MySQL533、前端1051/严格构建通过，重叠不合计；独立审查与最终发布门禁见证据。仅WMS契约夹具，无人工Completed接口、默认可信adapter或自动投递；实际T15订单/Leg、Pack和物理到达未接入，仍明确待运输。两新表仅在wes_test应用，不改旧账；来源深化/整包T09仍不因此关闭。

最新T09续片：[当前受权审核、收货与容器保护](docs/implementation/177-t09-authorized-inbound-execution.md)/[独立测试](docs/implementation/178-t09-authorized-inbound-execution-tests.md)已接通独立owner、默认关闭两个POST与具名预览确认/原键Unknown恢复/显式另读。合法计划/真实多creator完整权限、保存后撤权回滚、源目标schema/Enabled、唯一容器账面位置和正库存/预留/待运输保护已验证；同址完成、异址明确Executing且待运输。最终本片owner127、相关旧账本/资源/库位回归529、HTTP/配置与六浏览器192、前端1051及严格构建通过，结果重叠不合计；最后发布门禁见测试记录。新增请求身份表仅在wes_test应用，不改旧账。来源深化、耐久运输意图/Orchestration及最终到达移账仍是主体待办，T09未关闭。

最新T08/T09依赖片：[合法资源与零余额账维度](docs/implementation/176-t08-legal-stock-resources.md)已交付受权单位/物料/仓内容器及精度派生零维度owner、独立默认关闭四POST/三GET和具名预览确认/原键Unknown恢复/显式查询面板。最终本片owner109、较早相关owner682、相关Release Modules636及最后HTTP配置/五真实HTTPS浏览器37、前端1016/严格构建、架构29/Release0/0/EF无漂移通过（重叠不合计）。新增四表仅在wes_test应用，不改旧余额。登记不入账/占位；唯一容器账面位置/执行保护、受权审核收货及最终运输仍待实施，不关闭T08/T09。

最新T08/T09依赖片：[库位逻辑启停](docs/implementation/175-t08-location-operational-state.md)已验证独立owner/默认关闭PUT与共享具名页面；真实库位/父仓双creator完整字段、父仓→库位串行锁、启用时固定Pack/schema及父仓状态、禁用实际库存/预留/待运输保护、永久原版本回执和原键Unknown恢复已接通。相关owner576、最终Release本片53/Modules293含五套实际HTTPS浏览器、前端982/严格类型与生产构建、架构29/Release0/0及EF无漂移通过（重叠不合计）。仅新增库位状态事实表，无库存/运输效果；仓/位逻辑启停子集已补齐，合法容器/账维度与物料单位、受权审核收货及最终运输仍是主体待办，T08/T09未整体关闭。

前序T08/T09依赖片：[仓库逻辑启停](docs/implementation/174-t08-warehouse-operational-state.md)已接通当前真实creator/完整字段、独立默认关闭PUT与页面，版本/永久原回执、活动阻断、保存后撤权回滚及原键Unknown恢复已验证。相关owner527、最终Release本片38及HTTP/配置/五套真实HTTPS浏览器41、前端956/严格构建、架构29、Release0/0及模型无漂移通过（重叠不合计）。仅新增状态事实表，修正design-time脚本与runtime的owner迁移历史一致性；不启用子位/改库存/发运输。当时剩余库位启停已由上述续片补齐，其他主体缺口未因此关闭。

2026-10-27 起按[基本功能优先与 TodoList](docs/implementation/TodoList.md)推进：外部验证关闭本轮阻断而非记录通过，非主体增强后置。前置已实现软件本轮验证为前端770/严格构建、真实MySQL owner482、HTTP/既有HTTPS浏览器/WMS领域178、架构29通过（有重叠不重复累计）。[实体附件客户端](docs/implementation/171-t07-current-entity-attachment-client.md)/[证据](docs/implementation/172-t07-current-entity-attachment-client-tests.md)已基本交付；继续T09，不将缺失主体代码或现场验收标为完成。

T09 [入库领域与内部持久收货事务](docs/implementation/173-t09-inbound-basic-flow.md)已接通单据/事实/唯一账本同事务、永久原回执、父单版本防并发超收与故障/取消回滚；最终真实账本120、领域118、架构29通过，Release0/0及EF无漂移，较早联合主数据353通过（不重复累计）。当前为内部primitive，运营启停/容器、当前授权HTTP/页面和运输最终持久移账仍待实施，异址保留真实收货并明确待运输。

T09 后续[当前授权只读入库详情](docs/implementation/173-t09-inbound-basic-flow.md)已交付独立owner/GET/具名页面，真实creator/部门与完整字段、读后核验、完整一致快照、精确计划/实收/待收及待运输。新增23owner/14HTTP/54前端和1真实浏览器变体；最终owner143、Modules137含五WMS浏览器、前端824/严格构建通过。替代上片无HTTP/页面的只读部分，目录/草稿/审核/收货写表单、运营主数据与最终运输仍待实施。

T09 目录续片：[当前受权实时入库目录](docs/implementation/173-t09-inbound-basic-flow.md)已接通SQL分页前完整字段creator交集、精确单号/仓库/状态筛选和读取后二次核验，页面选择重新GET、双侧403清旧。新增24owner/10HTTP/32前端；最终owner167、Modules147含五WMS浏览器、前端856/严格构建、架构29及Release0/0通过，替代上一片143/137/824而不重复累计。目录已补齐；多行草稿/审核/收货写表单、运营主数据及最终运输仍是主体待办，T09未关闭。

T09 草稿续片：[当前受权创建owner/严格POST/具名多行表单](docs/implementation/173-t09-inbound-basic-flow.md)已交付，原Id-only永久回执、当前完整写/真实父仓权限和保存后复验回滚、独立默认关闭开关、全量预览/二次确认/原tuple未知恢复及手工详情读回。新增46owner/33HTTP/8配置/41前端；最终owner213、相关Modules188含5真实HTTPS浏览器、前端897/严格构建、架构29/Release0/0通过，替代167/147/856，不重复累计。草稿不改库存/启用仓位/发运输；修订及来源深化、受权审核/收货、运营主数据与最终运输仍未完成，不关闭T09。

T09 修订续片：[当前受权草稿修订owner/严格PUT/具名多行表单](docs/implementation/173-t09-inbound-basic-flow.md)已交付，原创建Plan不覆盖、revision历史与原版本回执永久保留，草稿状态/父单版本防并发、当前真实creator完整写/read及保存后复验回滚。新增39owner/34HTTP/8配置/25前端；最终owner252、相关Modules230含5真实HTTPS浏览器、前端922/严格构建、架构29、Release0/0及模型无漂移通过，替代213/188/897不重复累计。创建→修订→另读当前详情与原操作Unknown恢复已验证；无库存/运输/主数据启用效果。修订缺口已补齐，来源深化、受权审核/收货、运营主数据与最终运输仍待实施，T09未关闭。

T07目录续片：[当前实体附件目录](docs/implementation/169-t07-current-entity-attachment-catalog.md)/[证据](docs/implementation/170-t07-current-entity-attachment-catalog-tests.md)实现仓/位固定集合GET、当前实体两时点核验、精确实际引用及九字段scope在SQL分页前交集，复用暂存查询且不触碰物理存储/扫描。新增30真实owner/28 HTTP，相关333项含既有HTTPS文件浏览器、精确最终28项新API/架构29及Release0/0通过，不重复累计。历史“无业务附件目录API”由本片替代；附件客户端、真实病毒库/ACL及T04–T08整包仍缺。

T07写续片：[永久具名附件绑定/解绑](docs/implementation/167-t07-durable-business-file-bindings.md)/[证据](docs/implementation/168-t07-durable-business-file-bindings-tests.md)实现当前双owner明确Attach/Detach、全部持久来源实体read、引用/计数/版本/审计/永久回执原子提交及严格PUT/DELETE。新增30真实owner/32 HTTP，首轮620项、来源权限RED修正后的最终相关282项含六套既有HTTPS浏览器及Release0/0通过（不重复累计）。真实MySQL1213由父文件锁顺序根治；来源撤权/未登记旧owner不允许另绑绕权，同键恢复只返回原事实。复用两个默认关闭开关；业务附件目录/客户端、真实病毒库/ACL及T04–T08整包仍缺。

T07读取续片：[具名实体附件读取](docs/implementation/165-t07-entity-authorized-file-reads.md)/[证据](docs/implementation/166-t07-entity-authorized-file-reads-tests.md)接通仓/位固定类型、精确持久绑定、当前WMS实体与Platform文件权限交集，复用IO后复验/摘要/审计下载及缓冲清零。新增26真实MySQL/21 HTTP，相关Release221项含五套既有HTTPS浏览器通过、构建0/0。两个既有部署开关AND、默认关闭；该读取片当时未含绑定/解绑，现由后续写片补齐。目录/客户端和真实病毒库/ACL仍缺，T04–T08不关闭。

T08客户端续片：[禁用库位创建](docs/implementation/163-t08-disabled-location-creation-client.md)/[证据](docs/implementation/164-t08-disabled-location-creation-client-tests.md)复用仓库确认/未知恢复状态机，接通当前五字段/父仓read、完整tuple预览/原key冻结、二次确认和手工读回执。新增35前端，全套730/严格构建通过，相关.NET158含五套真实HTTPS浏览器、Release0/0通过；实际201/完整body及owner单效果已核验。无默认schema或真实Pack/完整层级链、启停/容器，T04–T08不虚关闭。

T08续片：[当前授权库位创建HTTP](docs/implementation/161-t08-authorized-location-creation-http.md)/[证据](docs/implementation/162-t08-authorized-location-creation-http-tests.md)接通独立默认关闭写开关、唯一具名singleton schema启动门禁、当前五字段/父仓read、201/200永久幂等及原子禁用位置/事实/Outbox。新增65 HTTP/启动及8配置，最终Release相关395项含四套HTTPS浏览器通过、构建0/0。无默认schema/真实Pack验收，库位创建表单、启停/层级/容器与T04–T08整包仍缺。

T05续片：[默认关闭WMS托管发布](docs/implementation/159-t05-hosted-wms-publisher.md)/[证据](docs/implementation/160-t05-hosted-wms-publisher-tests.md)接通严格tenant/batch/周期、独立owner runner、60秒合作取消与未确认警告。新增27 Host/真实进程及1真实MySQL runner测试；最终Release相关147项（含四套真实HTTPS浏览器）通过，构建0/0。真实Program仍由未登记的Outbox/MessageQueue runtime owner门禁拒绝启用，不伪造Broker能力；实际adapter/运行能力登记、Inbox、统一快照与T04–T08整包仍缺。

T05续片：[WMS owner发布器](docs/implementation/157-t05-wms-owner-outbox-publisher.md)/[证据](docs/implementation/158-t05-wms-owner-outbox-publisher-tests.md)已交付耐久90秒租约/CAS、实际认领最多6次和15分钟预算、有限退避/隔离、提交后发送前复验及未确认恢复；同步原九字段四态诊断/三字段Pending计数和客户端。新增33真实owner/3HTTP/4前端，最终owner238+HTTP/四套真实HTTPS浏览器32+架构29=299、前端695/严格构建、Release0/0通过。默认无Host worker/transport外发，真实Broker、WMS Inbox和T04–T08整包仍未完成。

T08/T06续片：[当前授权库存流水](docs/implementation/153-t08-authorized-stock-ledger-query.md)/[证据](docs/implementation/154-t08-authorized-stock-ledger-query-tests.md)已交付独立All完整19字段owner/API/客户端，真实正负量/历史前后余额/来源、微秒UTC半开筛选及当前撤权。新增32真实owner/28HTTP/85前端；并按实测修共享外壳375px+200%文字溢出。关联[T04新建用户加载门禁](docs/implementation/155-t04-user-create-loading-gate.md)/[证据](docs/implementation/156-t04-user-create-loading-gate-tests.md)新增2项先红后绿。最终前端691/严格构建、相关.NET106+46HTTP+4真实HTTPS浏览器+29架构=185通过、Release0/0。固定核对快照/导出、来源业务跳转、完整生命周期及T04–T08整包仍未完成。

T04字典续片：[数字稳定码与语言回退](docs/implementation/151-t04-numeric-dictionary-code.md)/[证据](docs/implementation/152-t04-numeric-dictionary-code-tests.md)修复已批准code`0`被技术标识校验拒绝的问题，仅放宽字典业务码，不改角色/部门/分类/语言键。新增18领域/9HTTP/1真实owner，相关81.NET含真实HTTPS键盘创建/改译/回退/引用删除409通过，Release0/0；完整父DTC及T04–T08整包仍未关闭。

T05第二owner统计：[WMS创建事件范围计数](docs/implementation/149-t05-wms-creation-event-counts.md)/[证据](docs/implementation/150-t05-wms-creation-event-counts-tests.md)接通当前完整统计字段creator交集、SQL全量计数与共享owner计数组件。WMS只返回Pending三字段，不虚构Inbox/发布状态、不跨owner求和；前端604/严格构建、主数据205+HTTP/三套浏览器36+架构29=270通过，Release0/0。统一快照、WMS发布消费与真实Broker仍缺，整包不关闭。

T08库存客户端：[设计](docs/implementation/147-t08-inventory-query-client.md)/[证据](docs/implementation/148-t08-inventory-query-client-tests.md)已交付独立Wms库存入口、All完整字段、精确筛选/数量字符串与取消清旧；全前端581/严格构建、真实HTTP及三套HTTPS浏览器21、架构29通过，Release零警告错误。历史“库存客户端缺失”已由本片替代；固定核对快照/授权流水/导出及完整生命周期仍缺，T04–T08整包不虚关闭。

T08库存续片：[当前受权库存读取](docs/implementation/145-t08-authorized-inventory-query.md)/[证据](docs/implementation/146-t08-authorized-inventory-query-tests.md)接通独立WMS owner与GET，当前All完整字段、精确维度过滤、RepeatableRead保护量并集及无损十进制字符串，不开放改账。真实owner74+HTTP18+架构29=121通过，Release零警告错误、无模型漂移；客户端/核对快照/导出及完整生命周期仍缺。

T05客户端续片：[消息owner选择与WMS事件客户端](docs/implementation/143-t05-owner-selected-message-client.md)/[证据](docs/implementation/144-t05-owner-selected-message-client-tests.md)接通同一路由Platform/Wms成对模块+权限门禁、切换清旧/取消与独立九字段Pending读取，保留Platform筛选/统计/受权重放并锁操作期间owner切换。前端521/严格构建、真实HTTP及三套HTTPS浏览器16、架构29通过，Release零警告错误；跨owner统计/统一快照、WMS发布消费与真实Broker仍缺。

T05第二owner续片：[WMS创建事件只读诊断](docs/implementation/141-t05-wms-creation-event-diagnostics.md)/[证据](docs/implementation/142-t05-wms-creation-event-diagnostics-tests.md)增加独立当前消息字段/creator授权、SQL前过滤与精确九字段API，无payload/虚构投递状态；新增38真实owner/13HTTP，相关367通过、Release零警告错误、无模型漂移。第二owner客户端/聚合、WMS发布消费与真实Broker仍未完成。

T08客户端续片：[禁用仓库创建表单](docs/implementation/139-t08-disabled-warehouse-creation-client.md)/[证据](docs/implementation/140-t08-disabled-warehouse-creation-client-tests.md)接通当前write字段、预览/二次确认、冻结原键未知恢复及显式GET。前端462/严格构建通过，WMS领域/HTTP/两套真实HTTPS浏览器146+架构29通过、Release零警告错误；默认不开放后端写装配，无库位创建/启停或完整生命周期。

T08 HTTP续片：[当前授权仓库创建](docs/implementation/137-t08-authorized-warehouse-creation-http.md)/[证据](docs/implementation/138-t08-authorized-warehouse-creation-http-tests.md)新增独立默认关闭写开关、HTTPS/可信主体/严格body/永久key，复用WMS writer原子创建。38新HTTP+7配置，相关145+架构29通过，Release零警告错误；位置创建/表单/启停和整包仍未完成。

T05/T08最新续片：[WMS创建原子Outbox](docs/implementation/135-t05-t08-wms-creation-outbox.md)/[测试证据](docs/implementation/136-t05-t08-wms-creation-outbox-tests.md)，新增默认禁用主数据时同owner事务派生精确待发布事件，重放不重复、晚期失败三表均回滚。相关MySQL/领域/HTTP/真实浏览器/架构270通过，Release零警告错误；不含WMS publisher/Inbox、跨owner统计或真实Broker，T04–T08整包仍未关闭。

页面/功能深化入口：[全模块页面、功能与详细测试设计](docs/detailed-design/README.md)。包含文本线框、字段/权限/状态、功能流程及逐步骤测试；已批准为软件实施基线，不代表实现或测试通过。

实施排程：[开发与测试总计划](docs/superpowers/plans/2026-10-23-wes-development-and-testing.md)、[34个开发工作包](docs/superpowers/plans/2026-10-23-wes-development-work-packages.md)、[测试执行与证据计划](docs/superpowers/plans/2026-10-23-wes-test-execution.md)。当前进展与阻断见[实施就绪台账](docs/implementation/readiness-register.md)；跨owner接口见[契约基线](docs/contracts/01-business-and-execution-contracts.md)。数据库按[MySQL先行决策](docs/adr/ADR-0002-mysql-first-implementation.md)，其他两种延后验收。

已实现入口：[无数据库Host首片](docs/implementation/01-foundation-host.md)、[MySQL Provider基础切片与复跑命令](docs/implementation/03-mysql-provider-foundation.md)。真实测试仅使用已获授权的wes_test库；原工程凭据只在本机测试装配内存中读取，不进入WES配置或日志。Host尚未装配业务持久化，就绪检查仍返回503；T02整包尚未完成。
当前连续批次已补齐[HTTP运行时与依赖门禁](docs/implementation/04-host-runtime-foundation.md)，并进入[T03会话核心](docs/implementation/05-platform-session-core.md)；精确交付边界、复跑方式与尚未实现项目见[review交接](docs/implementation/06-review-handoff.md)。T02软件基础已可供内部后续使用，不等于完整系统/生产验收；T03尚无可用登录页面或签发API。

新增内部实现：[T04当前权限、租户、配置及审计基础](docs/implementation/08-platform-access-settings-audit.md)、[T17 Pack私有Route内核记录](docs/implementation/07-route-kernel.md)。完整状态仍以[就绪台账](docs/implementation/readiness-register.md)为准；内部算法/持久化通过不等于已交付64个页面、全部T04–T34或真实设备调度。

身份链路续实施：[T03可信来源耐久登录准入](docs/implementation/09-durable-login-source-admission.md)，已用真实MySQL验证跨账号/租户的30次/60秒预算与并发，不放宽业务租户上下文，也不代表账号/验证码/JWT/登录页面已经装配。新增专用来源DbContext后EF CLI须显式指定`--context`，具体命令见实现记录。

账号风险续实施：[T03耐久账号失败窗口与暂锁](docs/implementation/10-durable-account-login-risk.md)，已验证租户内3后验证码门槛、5后锁900秒及版本冲突保护；只是内部风险状态，不将其当作完整原子登录或会话签发许可。

验证码续实施：[T03验证码耐久一次消费](docs/implementation/11-durable-login-challenges.md)，已验证120秒有效期、绑定账号/来源的正确与错误一次消费、并发CAS及答案MAC保护；不含可用图片渲染、生产秘密装配或完整登录页面。

会话续实施：[T03当前会话登出与原子审计](docs/implementation/12-audited-current-session-logout.md)，已验证只撤当前自有family、审计与撤销原子提交、幂等及refresh两方向竞争；不替代HTTP适配或改密/禁用撤全部会话。

凭据续实施：[T03 Seven兼容密码编码器](docs/implementation/13-compatible-password-codec.md)，新设SHA384增强BCrypt不截断128个Unicode标量，旧Seven模式只返回受限验证；全量545项通过，不替代账号目录、历史/泄漏证据服务或完整登录。

改密续实施：[T03耐久凭据历史与受控改密](docs/implementation/14-durable-password-change.md)，最近5个已设置值含当前值、真实历史验证、当前主体旧密/版本复验，凭据与既有自有family撤销/审计原子提交；全量582项通过。外部泄漏检查、账号目录/禁用、并发新family签发栅栏及HTTP/页面仍待接线。

登录续实施：[T03耐久登录协调与签发栅栏](docs/implementation/15-coordinated-password-login.md)，统一来源/账号/一次性挑战/真实凭据核验，risk与凭据CAS后才提交family和安全事件；旧格式会话持久受限，已关闭login/改密的新family竞态。全量613项通过，尚未公开HTTP/JWT或可用登录页面。

管理续实施：[T03/T04当前授权禁用用户](docs/implementation/16-audited-account-disable.md)，实时复验Enabled字段/资源范围，禁用凭据、全部目标family撤销与版本审计显式原子提交；login/refresh两方向竞争及真实审计故障回滚已验证，最新全量638项通过。用户目录、公开API/页面及整包验收仍未完成。

查询续实施：[T03/T04受权登录安全事件查询](docs/implementation/17-authorized-login-event-query.md)，当前All范围/字段权限、时间/结果/关联筛选后有界分页；Own/部门无不可变主体归属时拒绝，隐藏字段不能作为查询oracle。24项真实MySQL查询测试，最新全量662项通过；保留/归档、导出、HTTP和页面仍待完成。

T04/T05/T06/T08续实施：[批次计划](docs/superpowers/plans/2026-10-26-platform-retention-candidates-stock-protection.md)分别跟踪Platform目录回执/Inbox的可选租户级清理、关联候选撤权/旧响应边界，以及WMS执行单元保护量并集。清理默认关闭，不包含审计删除或真实Broker；WMS仍为未装配Host的纯领域基础。验证结果和未关闭项以[就绪台账](docs/implementation/readiness-register.md)为准，不将局部切片等同四个工作包整体完成。

T07续实施：[隔离文件生命周期与存储/扫描基础](docs/implementation/93-t07-quarantined-file-lifecycle.md)及[测试证据](docs/implementation/94-t07-quarantined-file-lifecycle-tests.md)新增精确字节证据、扫描attempt/截止、删除fence、本地私有存储、loopback ClamAV协议和MySQL文件/引用表。协议测试不是病毒清除，持久化约束不替代实体授权；应用协调、API、页面和真实扫描仍待完成，不能据此关闭T07。

T07协调续实施：[持久扫描与孤儿删除协调](docs/implementation/101-t07-file-processing-coordination.md)及[测试证据](docs/implementation/102-t07-file-processing-coordination-tests.md)接通内部attempt/删除fence、外部IO及确认CAS；慢claim不延长60秒截止，迟到结果不覆盖新attempt，存储/墓碑保存故障保留可恢复状态。真实私有存储与MySQL联动已测，仍无受权上传/绑定/下载或HTTP/页面，真实病毒清除验收继续阻断。

T07权限续实施：[当前授权的暂存文件入口](docs/implementation/103-t07-authorized-staging-file-access.md)及[测试证据](docs/implementation/104-t07-authorized-staging-file-access-tests.md)接通元数据、扫描/删除授权与审计后下载；真实creator/当前部门/会话/字段范围复验，读取中撤权或绑定不交付内容，未交付缓冲清零。仅限未绑定暂存文件，业务附件明确拒绝；上传、业务实体授权、HTTP/页面与真实扫描仍待完成。

T07上传续实施：[持久受权上传](docs/implementation/105-t07-durable-authorized-uploads.md)及[测试证据](docs/implementation/106-t07-durable-authorized-uploads-tests.md)新增永久tenant/operation身份、创建审计后不可覆盖写、精确字节确认与恢复；同operation换actor/名字/内容拒绝，真实20MiB边界成功仍隔离。完整串行回归1174项通过；业务实体绑定、HTTP流限额/API/页面和真实病毒清除仍待验收，不关闭整包。

T07传输续实施：[暂存文件HTTP](docs/implementation/107-t07-staging-file-http.md)及[测试证据](docs/implementation/108-t07-staging-file-http-tests.md)接通默认关闭的受权上传/元数据/下载/扫描/孤儿删除；私有根和loopback端点须显式配置，未知长度最多读M+1判界，中文名规范UTF-8转义，下载审计后attachment交付且清零。真实HTTPS Kestrel验证20MiB/+1与中文往返，46项新增测试、完整串行1220项通过；页面、业务实体绑定与真实扫描/ACL仍待验收，整包未关闭。

T07客户端续实施：[暂存文件工作区](docs/implementation/109-t07-staging-file-client.md)及[证据](docs/implementation/110-t07-staging-file-client-tests.md)接通真实上传进度、当前授权读取/扫描/审计下载/版本删除、显式原operation重试和撤权/目标变更清理。前端220项及严格构建、真实HTTPS Chromium文件交互和完整.NET 1221项通过；不是全局文件目录，业务实体绑定、真实病毒库与部署ACL仍未验收，T07保持partial。

T04导出续实施：[当前授权固定审计快照导出](docs/implementation/111-t04-authorized-audit-export.md)及[证据](docs/implementation/112-t04-authorized-audit-export-tests.md)补齐独立export字段授权、显式列CSV、固定成员/600秒TTL、永久操作防重和审计/Outbox提交后交付。8项HTTP、14项真实MySQL owner、前端228项及真实HTTPS Chromium下载通过；最终当前编译源的完整.NET 1243项通过。既有1秒依赖健康探测曾波动，未隐藏失败；T04/T06整体及其他工作包仍未关闭。

T07目录续实施：[当前授权暂存目录](docs/implementation/113-t07-authorized-staging-catalog.md)及[证据](docs/implementation/114-t07-authorized-staging-catalog-tests.md)补齐SQL内逐字段Own/部门/All交集、引用隔离后实时分页、状态筛选和目录选择后重读详情。新增14项HTTP/8项真实MySQL/12项客户端，前端240项/严格构建及真实HTTPS Chromium通过；全solution构建0警告/0错误，完整.NET 1265项通过。业务文件绑定/附件授权、真实ClamAV与部署ACL仍未验收，五个工作包不整体关闭。

T05续实施：[托管Platform发布调度](docs/implementation/95-t05-hosted-platform-publisher.md)及[测试证据](docs/implementation/96-t05-hosted-platform-publisher-tests.md)接通默认禁用的显式tenant/batch周期和公共owner发布边界；缺少显式transport时拒绝启用，不提供None/成功fallback。调度器、lease和真实MySQL测试不代替真实Broker、Notifications聚合及T05整体合同。

T08续实施：[WMS owner账本核心](docs/implementation/97-t08-owner-ledger-core.md)及[测试证据](docs/implementation/98-t08-owner-ledger-core-tests.md)新增独立余额/永久记账身份/不可变流水、精确收发和成对移账事务、版本与业务身份防重。内部记账原语没有Host/API接线，不代替实体授权、主数据、保护量持久化与完整业务用例；T08仍未整体关闭。

T08保护续实施：[持久预留与账本保护](docs/implementation/99-t08-durable-stock-reservations.md)及[测试证据](docs/implementation/100-t08-durable-stock-reservations-tests.md)把保护量并集接入WMS独立事务：部分释放永久防重、Unknown不释放、预留与记账共享余额版本、确认消费与成对流水原子提交；跨余额execution冒用明确拒绝。仍是未装配Host的内部owner原语，不代表完整业务授权、主数据、Outbox或T08整体验收。

以下是本轮已整理的文档章节。每份功能规格都有测试设计，并在总追踪矩阵中关联需求 ID、设计章节、测试 ID 和验收结果；测试用例尚非自动化测试结果。

T08主数据续实施：[禁用仓库/库位创建基础](docs/implementation/115-t08-location-master-data.md)及[证据](docs/implementation/116-t08-location-master-data-tests.md)补齐不可变仓/Pack/schema归属、tenant复合约束、永久operation与创建事实同事务。新增14项领域/34项真实MySQL测试通过，实际列属性反例驱动修正Provider忽略binary注解问题；完整.NET **1313项通过**、Release构建0警告/0错误。未装配业务授权/Host/API/页面或启停/容器绑定/Outbox，T08及其他整包仍未关闭。

T08授权详情续实施：[当前主数据读取](docs/implementation/117-t08-current-master-data-reads.md)及[证据](docs/implementation/118-t08-current-master-data-reads-tests.md)以WMS创建事实和Platform当前会话/角色/creator部门衔接公开应用边界，Own/Departments/All逐次复验完整字段，无私表跨引用。新增22项真实MySQL联动，联合159项、领域32项及架构29项通过；构建零警告/错误。尚无Host生产注册/HTTP/列表/页面或创建授权，不把应用详情基础当作T08整体关闭。

T08详情HTTP续实施：[默认关闭的只读接线](docs/implementation/119-t08-master-data-detail-http.md)及[证据](docs/implementation/120-t08-master-data-detail-http-tests.md)接通真实Platform当前授权适配器、既有JWT subject和仓/位两个GET。新增6项配置/11项HTTP，最终完整.NET **1352项通过**、构建零警告/错误；跨tenant、撤权/登出、HTTPS/no-store和无写入口已测。仅显式部署装配，不自动迁移/授予权限；列表/树/页面、创建授权、完整主数据生命周期及T08整包仍未完成。

T08只读页面续实施：[仓库/库位详情客户端](docs/implementation/121-t08-master-data-detail-client.md)及[证据](docs/implementation/122-t08-master-data-detail-client-tests.md)在`/wms/locations`提供显式UUID详情查询，双层模块/字段门禁、严格投影、目标/主体切换与迟到丢弃、离线陈旧且不重放。新增38项客户端用例，前端全套**278 passed**及严格构建通过；真实HTTPS/MySQL/Chromium验证双资源与当前字段撤权403清除旧详情、三种宽度/键盘/无业务缓存。完整Modules525+Architecture29=**554 passed**，Release构建零警告/错误；本片未重跑Persistence/Route。仅详情子集，列表/树、创建授权、启停/容器绑定/Outbox与五个整包仍不关闭。

T08目录续实施：[当前授权仓库/库位目录](docs/implementation/123-t08-authorized-master-data-catalog.md)及[证据](docs/implementation/124-t08-authorized-master-data-catalog-tests.md)新增两个GET及实时发现入口：Platform逐字段范围交集解析真实creator，WMS在tenant内先授权过滤再排序分页，无total或私表跨引用。新增30项真实owner、18项HTTP、28项客户端；前端全套**306 passed**及严格构建，真实HTTPS Chromium目录选取后重读与双向撤权清旧通过。完整.NET **1399 passed**后补SQL物化完成时取消反例，修正后全部主数据/HTTP/浏览器/架构**145 passed**，不叠加冒充一次全套；Release零警告/错误。树、授权创建/写生命周期、库存查询/Outbox及整包仍未完成。

T08创建授权续实施：[默认禁用创建应用边界](docs/implementation/125-t08-current-authorized-master-data-creation.md)及[证据](docs/implementation/126-t08-current-authorized-master-data-creation-tests.md)新增显式writer，真实当前角色/会话/字段及creator当前部门复验后才执行永久operation；库位另需当前父仓read与显式schema证据，撤权也阻断重放且不泄漏旧Id/Version。新增38项真实owner，最终联合主数据124、领域/只读HTTP/真实浏览器50、架构29共**203 passed**，构建零警告/错误。无Host写端点/表单、默认schema/权限、迁移或依赖变化；T08完整生命周期与五包未关闭。

T05诊断续实施：[Platform消息只读客户端](docs/implementation/127-t05-platform-message-diagnostics-client.md)及[证据](docs/implementation/128-t05-platform-message-diagnostics-client-tests.md)接通现有受权GET，明确仅Platform、Broker确认不代表业务完成，当前All字段门禁/实时分页/撤权清旧/离线不重读。前端346项及严格构建通过，真实HTTPS Chromium+HTTP3项、MySQL查询1项通过。跨owner聚合、真实Broker和重放表单仍未完成，不关闭T05或五个整包。

T05最新续片：[Platform受权重放客户端](docs/implementation/129-t05-authorized-message-replay-client.md)/[证据](docs/implementation/130-t05-authorized-message-replay-client-tests.md)：准备前重读、理由/expected/原operation预览与二次确认，未知结果冻结原键不自动重发；前端379、严格构建、真实HTTPS浏览器/HTTP3和MySQL重放2通过。跨owner/过滤/Inbox计数/真实Broker及整包仍未完成。

T05筛选续片：[状态与UTC创建时间查询](docs/implementation/131-t05-filtered-message-diagnostics.md)/[证据](docs/implementation/132-t05-filtered-message-diagnostics-tests.md)在owner SQL先筛选后分页，客户端清旧/准备预读保留筛选与精确时间文本，原GET无新参数兼容。前端396/严格构建、HTTP/真实HTTPS浏览器13、MySQL18、架构29通过，Release零警告错误。跨owner/Inbox统计/真实Broker及整包仍未完成。

T05计数续片：[Platform owner消息计数](docs/implementation/133-t05-owner-message-counts.md)/[证据](docs/implementation/134-t05-owner-message-counts-tests.md)新增显式All统计字段授权的Outbox四状态与现存Inbox收据API/页面，失败不转零、重放后标陈旧且手工重读。前端427/严格构建、MySQL38、HTTP/真实HTTPS浏览器21、架构29通过；不表示统一快照/业务效果数/Broker健康，跨owner及整包仍未完成。

| 文档组 | 内容 |
|---|---|
| 项目治理 | [业务范围与现状矩阵](docs/01-business-scope-and-status.md)、[系统架构](docs/02-system-architecture.md)、[工程/注释/文档规范](docs/03-engineering-governance.md)、[需求追踪矩阵](docs/04-requirement-design-test-traceability.md)、[ADR](docs/adr/README.md) |
| Platform | [身份认证、RBAC、数据权限、多租户、配置、文件、审计与安全](docs/modules/platform-and-security.md) |
| Workflow/Form | [审批与动态表单](docs/modules/workflow-and-forms.md)、[Quartz/消息/outbox/邮件/告警与通知](docs/modules/notifications-and-jobs.md) |
| WMS/PDA | [WMS 与库存账本](docs/modules/wms-and-ledger.md)、[PDA](docs/modules/pda.md)：入库、出库/拣选/发运、盘点、移库；UniApp 离线只读 |
| Orchestration/WCS | [Orchestration](docs/modules/orchestration.md)：跨包运输与以 2D 监控地图为主入口的 WCS 执行/运维控制；[Stacker](docs/modules/wcs-stacker.md)、[FourWay](docs/modules/wcs-fourway.md)：包内执行与命令最终校验；[外部 WCS/设备适配器](docs/modules/external-wcs-and-device-adapters.md) |
| 环境搭建、仿真与现场可视化 | [DeviceComm](docs/modules/device-communication.md)、[环境/仿真/SCADA](docs/modules/environment-simulation-and-scada.md)：设备接入环境、地图 Deploy、仿真测试、Promote 真机切换与 SCADA 状态投影；SCADA 是地图数据源，不拥有运维控制 |
| Route 专项 | [现状与论文适配分析](docs/route/01-as-is-and-research-review.md)、[目标规划/调度](docs/route/02-target-routing-and-scheduling.md)、[测试目录与基准协议](docs/route/03-route-test-catalog.md) |
| 验收 | [跨模块 E2E、Provider 兼容、非功能测试、部署与可追踪验收矩阵](docs/acceptance/01-cross-module-and-provider-matrix.md) |

## 基线参考

- [Seven.Master 文档索引](../Seven.Master/doc/README.md)
- [Seven.Master WMS/WCS 实现说明](../Seven.Master/doc/20-WMS与WCS实现说明.md)
- [Seven.Master 功能开关](../Seven.Master/doc/14-功能开关.md)
- [Seven.Master 测试方法](../Seven.Master/doc/keypoint/09-测试方法与落库回归.md)
- [系统架构设计参考](../系统架构设计.md)
- [Route 研究资料目录](../Route)

## 当前软件复跑

在仓库根目录运行；真实MySQL测试需要本机已获授权的隔离库`wes_test`及[安全连接来源](docs/implementation/02-mysql-isolated-test-environment.md)，不要将凭据放进命令、配置或测试输出。

```powershell
dotnet restore WES.slnx --locked-mode
dotnet build WES.slnx --configuration Release --no-restore
dotnet test WES.slnx --configuration Release --no-build --no-restore -m:1
dotnet format WES.slnx --no-restore --verify-no-changes
```

`-m:1`将依赖同一共享MySQL实例的项目测试顺序执行，不改变生产健康探针期限。Route内部纯逻辑测试不连接设备，Host默认就绪门禁仍保持503；运行测试不会解除业务/现场许可。失败输出必须处理，不能用InMemory或跳过测试代替真实成功。

## 设计原则

1. 以 Seven.Master 当前代码、文档、测试可证明的功能作为保留基线；对未实现、部分实现、预留和新增能力分别标记。
2. WES.Master 的功能设计和测试用例是后续实现的前置依据。任何功能变更都必须同步更新设计、追踪关系和验收用例。
3. 业务接口和单据扩展向上稳定；设备协议和供应商差异向下由适配器隔离。
4. WMS 是库存账本权威；各 WCS 包拥有自己的路网、交通与设备模型；跨包运输通过编排契约。
5. 文档先行，按依赖实施真实功能；不批量生成空工程、模板CRUD或无测试证据的“完成”。

## Linux 隔离测试

在无同级 Seven.Master 的独立检出中，运行 `bash scripts/check-isolated.sh --smoke` 验证 MySQL 测试环境。完整命令、平台限制及清理见[隔离回归说明](docs/implementation/197a-isolated-regression.md)。

跨端开发、仓库同步及验证命令见[云开发环境](docs/implementation/208-cloud-development.md)。

[Windows 测试候选包及首次部署验收条件](docs/implementation/209-windows-candidate.md)。
