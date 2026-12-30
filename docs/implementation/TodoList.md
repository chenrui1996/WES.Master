# 基本功能优先交付与后续补强

- 状态：实施中。

- [ ] 正在实施[207 T18各Pack私有耐久预约](207-t18-private-durable-reservations.md)：全资源原子grant、lease/epoch/owner释放、跨版物理域与Unknown保护；未验收，不带生产Ready或物理控制。
- [x] [210 写入者记录丢失保护](210-t18-authority-history.md) 已验证，保留 T18 父项开放。
- [x] [211 写入者记录完整性与 epoch 上界](211-t18-authority-validation.md) 已验证，仍限虚拟环境。
- [x] [214 预约状态损坏保护](214-t18-grant-history.md) 已验证，T18 父项继续开放。
- [x] [215 双 Pack 独立交叉口回归](215-t18-intersection.md) 已验证。RES-05 实际锁竞争证据见 218。
- [x] [216 四向车轴向轨道覆盖](216-fourway-route-migration.md) 离线审查已验证。地图接入、调度与恢复仍开放。
- [x] [217 FourWay 虚拟车队调度](217-fourway-fleet.md) 完成虚拟调度循环和日志回放。T18、T19 持久化和设备集成继续开放。
- [x] [218 连续调度、停车、恢复及 MySQL 预约衔接](218-fourway-prefix.md) 已完成虚拟验证和 RES-05 补测。派发事务、设备回执对账及 T18 整项验收仍开放。
- [x] [219 FourWay 虚拟派发、回执和跨层交接](219-fourway-dispatch.md) 已通过隔离回归。仅覆盖具名虚拟流程，T19 父项保持开放。
- [ ] T19 后续接入真实适配器前，完成具名虚拟设备收发、目标层路线/停车交接、调度检查点与持久回执联合恢复；不得从回执重放二次派发。
- 决策来源：2026-10-27 发起人授权优先实现并验证基本功能，外部验证不再阻断软件阶段推进，非主体事项后置。
- 本清单调整交付顺序，不删除原需求或将未测试行为标为通过。外部项关闭的是本轮实施阻断，不是现场/生产验收。
- 执行责任：当前软件实施；外部验收责任由部署方具名确认。复核点为相关模块基本功能交付及部署前，不虚构到期承诺。

## 当前基本功能门槛

- [x] T15运输编排**纯领域首片**：[199](199-t15-transport-domain-core.md)/[200](200-t15-transport-domain-core-tests.md)。规划、串行Leg、唯一交接/双侧证据、Unknown/取消和独立同步标记已验证；审查6项RED/GREEN修复，运输19/联合入库领域25、架构29、Release0/0及格式通过。仅关闭此领域子片，不能标T15或全计划完成。
- [x] T15内部耐久owner：[201](201-t15-durable-transport-owner.md)/[202](202-t15-durable-transport-owner-tests.md)。原意图/执行/完成身份、永久回执/审计、原运行时交接token、真实MySQL事务CAS/跨单排他和逐Leg/最终Outbox验证通过：独立MySQL44、领域25、架构29、Release0/0、格式与本地EF10.0.7无漂移；不是Inbox/发布器或父T15完成。
- [x] T15实际WMS入库接线：[203](203-t15-wms-transport-integration.md)/[204](204-t15-wms-transport-integration-tests.md)。完整原envelope绑定、实际owner最终完成核验、现有WMS worker最终一次记账/PendingSync修复和跨owner提交间隙恢复；审查修复后独立MySQL132（新16/owner44/既有72）、领域25、架构29、Release0/0/格式/双owner EF无漂移通过。只关闭显式进程内入库子片，不是Pack/设备或消息总线验收。
- [ ] T15剩余可信Pack/Inbox及发布器、出库/TransferOrder运输接线、当前用户受权查询/具名页面；不生产假Ready或人工改Completed。依赖的[205隔离虚拟设备语义执行](205-t16-virtual-semantic-execution.md)/[206证据](206-t16-virtual-semantic-execution-tests.md)已独立通过MySQL169、模块/领域30、架构29、Route228及Release/格式/EF检查，不以仿真代签实机或整个T16；继续T18各Pack耐久预约与epoch。
- [x] Jobs注册定义与**手动**基本链路：[197](197-t14-jobs-basic-design.md)/[198](198-t14-jobs-basic-tests.md)。真实owner139（新Jobs17）、HTTP/HTTPS浏览器90（Jobs22）、架构29、前端1438/严格构建及Release0/0通过，独立默认关闭、不自动grant，无物理handler或自动worker。只关闭本首子片，以下历史“下一主体Jobs”不表示本片尚未实现。
- [ ] Jobs自动Quartz/AdoJobStore、后台服务主体、计划/DST/misfire/集群及丢失claim的独立可信对账；Unknown保护不自动清除。T14父任务、真实渠道/缓存运行、HARD-11/HARD-12根因与T12门禁不变。

2026-11-04续轮完整复验：真实MySQL Persistence1726、完整Modules1425、Route228、架构29、前端1415和严格构建通过，Release0/0及Notifications EF无漂移；定向Notifications122/HTTP15为重叠子集，见[196续验](196-t14-announcements.md#continuation-verification-2026-11-04)。这是既有基本功能复验，不是Jobs或剩余计划已经实现，也不关闭HARD-11/HARD-12的根因调查。

T04–T08 已验证切片继续有效；先完成当前附件客户端并验证前端回归、构建和相关后端主流程，再按依赖进入 T09。不得把缺失的主体功能作为“可靠性优化”跳过。权限/租户隔离、库存唯一账本、精度/非负库存、原操作幂等与未知结果、运输最终事实不属于可推迟项。

当前附件客户端需要修正实际父子组合生命周期：无实体不挂载；预览锁父目标但不得反向关闭子组件；附件区位于详情查询状态容器之外，避免刷新/离线导致卸载原操作。原操作在线恢复不要求父详情重新变为新鲜，仍需当前字段权限、原冻结上下文和服务端复验。

## 后置清单

| ID | 范围 | 后置事项 | 状态 / 重新触发条件 |
|---|---|---|---|
| EXT-01 | T04 | 生产最小权限、保留容量、运维验收 | 本轮阻断关闭；部署前仍须真实验证 |
| EXT-02 | T05 | 真实 Broker、ACK 丢失及 OS 崩溃窗口 | 本轮外部阻断关闭；启用真实投递前验证；adapter/Inbox 等软件缺口不因此完成 |
| EXT-03 | T06 | PDA/OS/扫码枪真机矩阵 | 本轮阻断关闭；终端交付前验证 |
| EXT-04 | T07 | ClamAV/病毒库/识别健康、存储 ACL | 本轮阻断关闭；扫描/存储生产启用前验证，不用 clean seed 代签 |
| EXT-05 | T08 | 实际 Pack schema/资源归属与现场许可 | 本轮阻断关闭；现场集成前验证；不伪造默认 schema 或到达成功 |
| HARD-01 | T04/T06 | 父 DTC 全变体、全页面矩阵及扩展终端体验 | 待办；基本页面链路验证后集中补强 |
| HARD-02 | T04/T05 | 日志→Outbox→job 完整关联、跨 owner 聚合及统一核对快照 | 待办；基础操作可追踪，扩展诊断交付时补齐 |
| HARD-03 | T06/T08 | 其他 owner 固定快照、核对导出 | 待办；不影响基本查询/记账，提供核对能力前补齐 |
| HARD-04 | T08 | 完整层级交互、扩展候选链和流水来源页面跳转 | 待办；基础仓/位及后续单据入口交付后补齐 |
| HARD-05 | T07 | 新实体附件组合专用真实浏览器全矩阵、下载失效/可访问性扩展 | 待办；基本组件/合同和现有 owner/API 回归后，集成验收补齐 |
| HARD-06 | T08 | 单位/物料/容器目录候选链和关联回填 | 待办；当前具名登记与已知UUID查询已基本验证，扩展运营交互时补齐；不以候选替代提交复验 |
| HARD-07 | T10 | pending来源/目标元组逐动作全矩阵、HTTP保存后撤权拦截变体及扩展页面/终端矩阵 | 待办；当前受权基本链/持久撤权和真实双账号浏览器已验证，后续覆盖深化补齐；不替代库存保护 |
| HARD-08 | T11 | 多库位大计划调度、提醒渠道升级/PDA专页及扩展终端矩阵 | 待办；位置级盲盘/持久锁/原子调整已验证，集成调度/Notifications/PDA能力时补齐；1800秒不得自动解锁 |
| HARD-09 | T14 | 密集告警/投递表、时间/来源/状态筛选、列偏好、地图/问题跳转及渠道受众偏好 | 待办；193固定完整投影基本页面已接通，运营交互深化时补齐；不以基本列表代签完整PAGE/DTC |
| HARD-10 | T11/测试基线 | 旧ledger非法查询用例仍把已批准AdjustmentIn=3当非法 | 已修复验证，见195：先复现1失败，再覆盖合法0..4、非法-1/5/int边界与筛选无写；账本/消息HTTP43及关联88通过，重叠不相加。不回退已批准业务；194原失败历史保留 |
| HARD-11 | Platform/测试环境 | MessageCounts缺LeasedCount变体在SignInAsync偶发500 | 待定位；194全Modules失败发生在登录、尚未查counts，窄复测全部字段变体通过。196续验定向15及完整Modules1425通过，仍不等于根因已修复；保留失败，不无证据归因负载，复现时采安全correlation诊断 |
| HARD-12 | WMS/测试生命周期 | 中断的Modules运行报告keyed schema启动异常类型不符、counts夹具启用库位503 | 待定位；原运行无最终TRX或完整持久日志，只保留报告观察，不推断产品根因。父级定向15/完整1425均通过且有TRX，不能冒称两项已修复；后续复现保留安全correlation、完整日志与每用例超时证据，见196续验 |
| COMPAT-01 | 全局 | SQL Server/PostgreSQL 兼容 | 按 ADR-0002 延后；恢复支持前独立验证 |

## 尚不能按“外部验证”关闭的软件事项

- T14公告基本续片按[196](196-t14-announcements.md)接通草稿/修订/发布/撤回留史、当前受众、七天默认/有效期/PDA显式feed、永久幂等与具名页面。真实MySQL关联122（公告37）、前端1415和严格构建、实际HTTPS/MySQL浏览器通过；最终门禁以196为准。独立默认关闭、不自动grant；下一主体为Jobs，不整体关闭T14/父DTC。候选/密集/PDA客户端、真实渠道和缓存运行仍待办，HARD-11/T12门禁不变。

- 前序T14只读缓存**能力诊断**基本子片已按[195](195-t14-cache-diagnostics.md)实现验证：独立默认关闭HTTP、当前All四字段前后授权、安全Disabled/Available/Unavailable投影及具名页面，实际HTTPS/MySQL浏览器/关联HTTP88、最终扩展缓存18、前端1358、架构29、Release0/0通过，重叠不合计。没有真实缓存运行适配、domain投影/年龄/重建和安全降级，不能整体关闭FUNC-NTF-005/DTC-NTF-007。下一主体仍为Jobs/公告；完整T14与T12管理门禁不变。

- T14控制台续片按[193](193-t14-alarm-console-design.md)/[194](194-t14-alarm-console-tests.md)实现30秒聚合/高危即时、当前字段与creator/部门权限、确认/人工源清除/普通静默、独立耐久InApp与两张基本页面，最终验证状态见194。独立默认关闭HTTP、新权限不自动授予；普通Pending由受权查询驱动，无worker/在线推送。**下一主体**：Jobs/公告/缓存诊断；可信设备源认证/权威恢复、邮件/SignalR仍是软件待办，扩展页面见HARD-09。父T14与DTC不整体关闭，不从Sent推导已读或设备恢复。

- 前序T14按[191](191-t14-durable-alarm-occurrences.md)/[192](192-t14-durable-alarm-occurrences-tests.md)关闭内部原始occurrence耐久接收（历史MySQL44、联合Workflow22共66、架构29）。当时尚无聚合/当前授权/HTTP/UI/独立投递；这些软件子集由上方193/194续片覆盖，源认证/恢复与实际渠道仍未完成，不从原事实接收推导通知成功。

- T12按[187](187-t12-definition-validation-core.md)/[188](188-t12-definition-validation-core-tests.md)完成纯校验内核，按[189](189-t12-management-surface-blocker.md)/[190](190-t12-management-surface-blocker-tests.md)完成内部草稿/不可变历史、CAS/幂等/审计及发布内核衔接修复（最新MySQL22、内核113、架构29、Release0/0/EF/格式通过）。**下一主体**：管理permission/field合同批准与当前权限/候选/文件适配、严格默认关闭HTTP及001/004具名页面；显示/格式/保留策略和角色组织候选同属软件待办。当前未获新增管理合同确认，保持gated，不把内部持久store当已接通管理功能；T13实例/会签竞争/hook另按依赖实施。

- T11多行TransferOrder按[185](185-t11-transfer-order.md)/[186](186-t11-transfer-order-tests.md)已实现验证整单原子审核、人工逐单元耐久到达/只补账和Unknown/ClosedPartial；关联MySQL977、修复后Transfer70、最后HTTP/配置/真实浏览器32、架构29、前端1219/严格构建及Release0/0/EF/格式通过，重叠不合计，复审状态见186。当前同容器账本约束下仅单正维度整量单元，不将多维度整容器编组、拆容器/来源10移动3、可信运输接线及实际T15、Outbox发布记为已实现。这些仍属软件主体依赖，不因无现场验证而关闭。

- T11位置级盲盘及全库存写共同依赖的持久局部锁已按[183](183-t11-blind-count-and-local-lock.md)/[184](184-t11-blind-count-tests.md)实现验证并关闭本子片：最终真实MySQL923、HTTP/配置/真实浏览器165、架构29、前端1164/严格构建、Release0/0/EF无漂移及格式通过，关联6项审查问题修复并复审关闭。多行TransferOrder的全行审核/逐实物单元记账、已到待同步及Unknown保护/ClosedPartial仍是下一主体，不属于外部验证或可靠性增强；T11不整包关闭。多库位调度/提醒渠道/PDA专页见HARD-08，不将锁TTL当自动释放许可。

- T10基本出库已实现验证：[设计](181-t10-outbound-basic-flow.md)/[证据](182-t10-outbound-basic-flow-tests.md)。本片覆盖显式合法来源、多行原子预留、实拣/短缺、非原人复核释放、一次直发及取消/ClosedPartial和具名页面；需运输分支不手工发运。最终MySQL392、HTTP/配置/真实浏览器120、架构29、前端1107/严格构建、Release0/0/EF无漂移通过，审查5项修复并复审关闭。效期/完整日期与FEFO、自动FIFO候选分配、来源维度拆行、多次部分发运及T15实际出库运输仍是软件能力依赖，不伪装外部验收关闭；不整体关闭T10，下一基本工作包T11。
- T09 最终运输：按[耐久意图与最终到达移账设计](179-t09-durable-inbound-transport-design.md)及[计划](../superpowers/plans/2026-10-28-inbound-transport.md)已实现WMS契约链，新运输63/相关MySQL533通过；独立审查和最终发布门禁见[独立记录](180-t09-durable-inbound-transport-tests.md)。在途不可再分配、可信完成Inbox、唯一移账与保护释放均为主体。T15实际编排/Pack适配器尚未接通，不以外部验证关闭代替代码；没有默认可信adapter或人工Completed入口。
- T05 实际 transport adapter、运行能力登记、WMS 消费 Inbox：默认关闭功能仍保持关闭；相关消费依赖接入前必须实现。
- T08 容器及后续单据所需主数据生命周期：按 T09–T11 的实际依赖实现；仓库与库位逻辑启停子集已补齐，不把剩余未实现写为已完成。
- T07 实体附件客户端：基本软件已验证，见[证据](172-t07-current-entity-attachment-client-tests.md)；完整组合浏览器矩阵列于 HARD-05。

## 执行位置

- T09耐久运输最终收口：[证据](180-t09-durable-inbound-transport-tests.md)记录运输72、修复相关268、HTTP/配置及真实浏览器89、架构29、Release0/0、EF无漂移通过；独立审查补齐目标冲突保护并复审通过。WMS契约侧已交付，实际T15/Pack适配器仍是后续主体工作，不能伪装成已接入；整容器多维度编组保留后续设计。
- 前置已实现主体基线：前端 770、真实 MySQL owner 482、HTTP/既有浏览器/WMS 领域 178、架构 29 项通过；互有重叠，不合计宣称新覆盖。
- T09：已验证[入库领域与内部持久事务](173-t09-inbound-basic-flow.md)：单据/收货事实/唯一账本同事务、永久重放、父单 fence 防超收、故障/取消全回滚。最终账本120、领域118、架构29通过、Release0/0及模型无漂移；较早联合主数据353通过，重叠不合计。
- T09 只读续片：已交付[当前授权HTTP/入库详情页](173-t09-inbound-basic-flow.md)，独立八字段/真实creator与部门/两时点核验、完整一致快照、计划/实收/待收及待运输。最终owner143、Modules137（含14HTTP/118领域/5真实浏览器）、前端824/严格构建通过，重叠不重复累计。
- T09 目录续片：已交付[当前授权实时入库目录](173-t09-inbound-basic-flow.md)，完整字段creator交集在SQL分页前过滤、查询后二次核权、精确单号/仓库/状态与稳定分页；选择后重读详情、双侧403清旧。最终owner167、Modules147（24HTTP/118领域/5真实浏览器）、前端856/严格构建、架构29和Release0/0通过；替代上一片143/137/824，不重复累计。
- T09 草稿创建续片：已交付[当前受权owner/严格POST/具名多行表单](173-t09-inbound-basic-flow.md)，永久回执只返回原Id、当前版本另读；当前写字段和真实父仓读取两时点核验、保存后撤权回滚，独立默认关闭开关，预览确认/原键Unknown恢复、无库存/运输效果。新增46owner/33HTTP/8配置/41前端；最终owner213、相关Modules188含5真实浏览器、前端897/严格构建、架构29/Release0/0通过，替代167/147/856而不重复累计。
- T09 草稿修订续片：已交付[当前受权owner/严格PUT/具名多行表单](173-t09-inbound-basic-flow.md)，不可变原Plan+append-only revision、永久原版本回执、Draft/版本并发守卫，当前真实creator的完整写/read与保存后复验回滚；实际父子组合清详情保留Unknown、原id/version/key/body恢复、成功后另读。新增39owner/34HTTP/8配置/25前端；最终owner252、相关Modules230含5真实HTTPS浏览器、前端922/严格构建、架构29、Release0/0及模型无漂移通过，替代213/188/897，不重复累计。
- T08/T09 依赖续片：已交付[仓库逻辑启停](174-t08-warehouse-operational-state.md)，真实creator完整read/Enabled写、父仓版本/永久原回执、活动阻断和保存后复验回滚；独立默认关闭PUT与预览确认/原键Unknown恢复页面。相关owner527、最终Release本片38/HTTP配置与五浏览器41、前端956/严格构建、架构29/Release0/0及模型无漂移通过，重叠不合计。仅新增状态事实表、不伪造创建Outbox；design-time迁移历史已与runtime owner对齐。
- T08/T09 库位续片：已交付[库位逻辑启停](175-t08-location-operational-state.md)，真实双creator/完整字段、父仓→库位锁、固定Pack/schema/父仓启用校验、实际库存/预留/待运输禁用阻断与永久原回执；独立默认关闭PUT和共享具名页面支持原key/body恢复及显式locations GET。相关owner576、最终Release本片53/Modules293含五真实HTTPS浏览器、前端982/严格类型及生产构建、架构29/Release0/0/EF无漂移通过，重叠不合计。新表不伪造创建Outbox、不改库存或发运输。
- T08/T09 资源续片：已交付[合法单位/物料/容器与零余额账维度](176-t08-legal-stock-resources.md)，真实多creator完整权限、单位/批次与精度派生、父仓→库位→容器锁和当前schema/Enabled、永久原回执/回滚；独立默认关闭四POST/三GET与具名面板支持预览/确认/原键Unknown及另读。本片最终owner109、较早相关owner682、Release Modules636/最后HTTP配置与五真实HTTPS浏览器37、前端1016/严格构建、架构29/Release0/0/EF无漂移通过，重叠不合计。仅新增四表，零余额不占位/收货或发运输，目录增强列HARD-06。
- T09 执行续片：已接通[当前受权审核/收货与容器保护](177-t09-authorized-inbound-execution.md)/[独立测试](178-t09-authorized-inbound-execution-tests.md)，合法计划/注册账维度、真实多creator完整权限、保存后撤权回滚、schema/Enabled及正库存/预留/待运输保护；独立默认关闭两个POST和具名预览确认/原键Unknown恢复/显式另读。最终owner127、旧账本/资源/库位相关529、HTTP/配置及六浏览器192、前端1051/严格构建通过，重叠不合计，最后发布门禁见测试记录。异址真实收货只入源位账，仍Executing/待运输，不回假Completed。
- T09 下一主体依赖：来源类型深化、耐久运输意图/Outbox、Orchestration订单/Leg及精确最终到达持久移账。内部收货primitive不能绕过公开运营授权；已收货后运输创建/分配失败不撤销真实收货，未确认到达与同步仍保护容器/源目标。上述代码不归入可靠性增强，不以外部项关闭代替实施。

原始工作包及全部验收要求继续保留于[开发计划](../superpowers/plans/2026-10-23-wes-development-work-packages.md)。
