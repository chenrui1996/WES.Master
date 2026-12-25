# 2D 运维工作台、运输编排与问题详细设计

- 状态：评审中；DTC均designed/未执行
- 权威：[Orchestration](../modules/orchestration.md)、[架构](../02-system-architecture.md)
- 范围SCOPE-BUS-01、SCOPE-OPS-01；REQ-BUS-001..012、REQ-SITE-012..016、REQ-OPS-001..005/008..010
- 共用：[标准](00-shared-page-and-test-standard.md)、[Pack设计](wcs-stacker.md)、[FourWay](wcs-fourway.md)、[案例](01-reference-cases.md)
- 产品阅读：现场调度/问题处置的统一地图与关联队列；DENSITY=3、DATA_COMPLEXITY=3、CONSEQUENCE=3。

已签核规则：[WES-RULES-1.0](05-approved-rules-and-defaults.md) RULE-08/17/19/24及PAR-07/08；RVT-03/05/07与VAL-08并入下表DTC必测，未执行。不以项目签核代替现场动作/握手证据。

局部实施状态（2026-11-17）：[199领域核心](../implementation/199-t15-transport-domain-core.md)/[200证据](../implementation/200-t15-transport-domain-core-tests.md)已覆盖FUNC-BUS-001..003及DTC-BUS-001..004的纯领域子集；运输19/联合入库领域25、架构29、Release0/0及格式验证通过。双侧交接使用订单范围唯一token，Ready不激活、取消不伪造终止、最终执行与WMS同步分离。持久化/跨单排他/可信Adapter/HTTP/所有PAGE及完整父DTC仍未验收；下方“designed/未执行”父项不因领域测试整体改为通过。

## 1. 页面信息架构

实际WMS入库接线（2026-11-17）已按[203](../implementation/203-t15-wms-transport-integration.md)/[204](../implementation/204-t15-wms-transport-integration-tests.md)验证：原envelope/身份/回执恢复、最终一次记账、PendingSync修复与提交间隙/重复协调，独立MySQL132、领域25、架构29、Release0/0/格式/双owner EF无漂移通过。仅内部显式进程内服务，不能据测试Leg事实关闭真实Pack/物理/发布器、所有PAGE及父DTC。以下203“正在实施”是此前owner阶段历史，由本入库子集接续。

耐久续片（2026-11-17）：[201](../implementation/201-t15-durable-transport-owner.md)/[202](../implementation/202-t15-durable-transport-owner-tests.md)验证真实MySQL44、领域25、架构29、Release0/0/格式/EF无漂移，覆盖原token/journal/回执审计、锁后CAS、跨单容器排他与完整双Leg逐段Outbox及最终唯一完成消息。此前“无持久化”仅该子集被替代；无Inbox/发布器/可信Pack/WMS投递及所有PAGE，父DTC仍未关闭。[203实际WMS接线](../implementation/203-t15-wms-transport-integration.md)正在实施，不是本条已验证结果。

| PAGE定义 | 角色/入口 | 线框/字段与来源 | 查询/动作/返回 |
|---|---|---|---|
| PAGE-BUS-001 | 查看/调度/运维分权；默认`/operations/map` | M：环境/仓/Pack/部署 → 地图图层 → 对象检查器 → 下方任务/问题/未定位队列。资源稳定ID、坐标绑定、类型、状态、sourceVersion/freshness；SCADA只读空间投影，告警来自Notifications，任务来自Pack/Bus | 图层设备/车辆/库位/任务/预约/告警、区域/层/Pack/状态筛选；聚合展开；点击队列定位或显示未定位原因；常用动作进004，不离开地图 |
| PAGE-BUS-002 | 运输查看/协调员；地图任务或`/transport/orders` | L：订单表 → 串行Leg链/交接 → 当前attempt/问题 → WMS结果。业务引用/容器/源目标、优先/组、状态、版本、Leg序号/Pack/依赖、外部taskID | 单号/容器/Pack/状态/时间；暂停/取消按能力申请；无手工改Completed；复杂详情深链回地图恢复范围/对象 |
| PAGE-BUS-003 | 问题处理/班组主管；地图下队列或`/operations/issues` | L+F：问题/未定位队列 → 来源/occurrence → 诊断/责任 → 处置/验证/历史。severity、首次/最近、asset/Leg/alarm/deployment引用、assignee/team、版本、证据 | 状态/未指派/未定位/陈旧/责任组过滤；确认、指派、调查、升级、待验证、解决/复开；告警确认是单独动作，不能合并为“关闭” |
| PAGE-BUS-004 | 具备动作权限操作者/复核者；001/003内动作面板 | F：环境/目标/当前状态 → 影响预览 → 理由 → 所需审批 → 执行/回读。operationID、目标版本、能力、mode/联锁、ownerPack、grant/command引用、最后回读时间 | 常用暂停/恢复/取消、启停/模式、申请点禁用按实际能力；强完/重发/解除类要求增强门禁，无法软件绕过安全PLC；默认取消，完成后回原对象 |
| PAGE-BUS-005 | 跨包配置/诊断员；`/transport/handover` | L+F：HandoverLink → 有向Pack/位置关系 → 校验/引用中任务。linkID、源/目标Pack与交接点、能力/启用/版本；实体配置owner按编排契约 | 受权配置合法链接，拒绝引用冲突/错误方向；运行中变更不能悄改已规划Leg；不编辑Pack内部路网 |

```text
环境/仓/Pack/部署  数据更新时间  查询/图层
地图（节点/设备/车辆/任务/预约） | 对象/任务/告警详情
                              | 联锁/能力/反馈
                              | 常用操作 / 复杂诊断
任务 | 问题 | 未定位/Unknown    | 处置/指派/验证
```

### 地图可发现性和焦点

地图+队列应可查看全部已知资产：过滤显示“当前范围/过滤数量”，未知或未定位保留独立队列；不能因为图层关闭使未处理问题永久消失。车辆/重叠节点聚合后提供列表展开；选择队列项与画布对象互相同步但不改业务事实。键盘用户从范围→图层→对象列表→检查器→动作→结果；Canvas不能成为唯一内容或操作路径。

状态矩阵：001..005均适用UI-001..012；002/003有L分页，001对象定位不是分页选择，005配置无实时流可不适用UI-012；004无first-empty/filtered-empty/列表选择。001部分Pack离线只失败该图层并显示Unknown；不能整张地图一片绿色。布局窄屏优先地图/问题队列切换，检查器覆盖但可返回，禁止堆三层模态框。

## 2. 功能/状态与持久化

| FUNC定义 | 页面/需求/原TC | 主流程及拒绝 |
|---|---|---|
| FUNC-BUS-001 | 002/005；REQ-BUS-001..012；BUS-TC-001..005/010 | 1验业务引用/源目标/Pack归属；2同址交WMS无运输分支；3单Pack单Leg、跨Pack按合法有向交接配置；4确定性选择；5持久order/Leg/幂等/Outbox后才首派。无Pack/断链接/歧义拒绝且无设备副作用 |
| FUNC-BUS-002 | 001/002；REQ-BUS-001..012；BUS-TC-006..009/013..016 | 1持久竞争待dispatch；2稳定commandID接受；3Unknown先query；4核来源/Pack/Leg/generation/seq及业务版本，可信迟到事实持久核验不覆盖新位置；5源完成与目的接受同handover后原子转唯一保管权/激活下一Leg，ReadyToReceive不是激活；6全Leg完成才通知WMS最终移动。订单完成/WMS同步独立，交接Unknown持续保护容器及物理口 |
| FUNC-BUS-003 | 002/004；REQ-BUS-001..012；BUS-TC-011..012 | 1记录CancelRequested；2向活动Pack申请；3核终止/当前位置；4停未执行Leg、保留已完成事实；5让WMS按事实补偿。Completed竞态按当前版本和物理核验处理，Unknown不直接释放库存/占用 |
| FUNC-BUS-004 | 001/004；REQ-OPS-001..005、REQ-SITE-012..016；SITE-TC-012..023 | 1选对象回查owner状态/版本；2授权/理由/影响预览/现场复核；3持久operation/审批引用；4Pack最终检查模式/联锁/epoch/资源；5语义命令；6权威回读/必要WMS对账；7显示确定结果或未知/升级。不支持动作明确拒绝 |
| FUNC-BUS-005 | 001/003；REQ-OPS-008..010、REQ-OPS-002/004；SITE-TC-024..028 | 1按(sourceSystem,occurrenceID)幂等建立issue；2确认/指派/调查；3处置引用command；4AwaitingVerification收集新鲜WCS/Device及必要WMS证据；5Resolved；6新权威证据可审计复开或新occurrence新问题。告警Cleared不自动Resolved |

运维问题初始状态严格沿用：

```text
Open -> Acknowledged -> Assigned -> Investigating -> AwaitingVerification -> Resolved
任一未解决状态 -> Escalated -> 经授权Assigned/Investigating
Resolved -> 经权威证据与审计复开（保留原历史）
```

issue transition带issue/version/targetState/actor/reason/evidenceRefs/幂等键。解决证据匹配对象/命令，发生于处置之后且按现场freshness有效；处置前回读不能解决，人工/自行恢复须可信观测及原因。运营P1响应5分钟/未解决15分钟升级，P2为15/60，P3为60/240，缺主/备责任人阻断投用；复开保留历史并新计响应周期。解决、告警清除和Accepted不合并。

地图分开WMS账面位/在途可用性、执行保管权、权威观测位置/时间/质量；来源账面仍在不代表容器能再次分配。高后果批准绑定环境/目标/动作/参数摘要/版本/策略，提交人与复核人不同，10分钟到期、单operation；换参数/目标或撤权立即失效，执行仍核最新现场条件。

## 3. 详细测试

夹具TA/WA；PackST/FW，交接H1方向ST→FW；orderO1有L1/L2串行；任务/容器C1；issueI1关联alarmA1，seq10、version1。设备采用隔离Adapter。

| DTC定义/功能/原TC | 数据和编号步骤 | 页面/持久化/副作用断言 | 级别/层级/清理 |
|---|---|---|---|
| DTC-BUS-001 / 001 / BUS-TC-001..005/010 | 1同键并发提交单包/两包/同址变体；2缺起点/无Pack/断H1/反向H1/同分候选 | 合法1order与一套Leg、确定路线；同址不建设备任务；非法无残留活动Leg/物理命令；前段依赖可查 | P0/B+E/C1 |
| DTC-BUS-002 / 002 / BUS-TC-006..009/014..016 | L1接受响应丢；1重启/query；2重复/错Pack/跨租户；3ST卸C1、FW接受响应丢且WMS最终回写暂停；4第二订单申请C1；5query确认双方handover；6L1失败独立变体 | 无二次接受；无效事件不推进；ReadyToReceive/单方完成不激活L2；未知有唯一handover token、保管权Unknown、C1二次分派拒绝；双方证据后仅一次转保管权/激活L2，无中间库存流水。RVT-03必测 | P0/B+C+E/C1 |
| DTC-BUS-003 / 002 / BUS-TC-013/E2E-TC-005 | L1/L2完成；1WMS回写已执行但ACK丢；2恢复消费重投；3查看订单/WMS状态 | order完成和WMS同步状态分开；最终库存移动一次；不因同步失败重复物理运输；审计引用完整 | P0/B+C+E/C1 |
| DTC-BUS-004 / 003 / BUS-TC-011..012 | L1完成/L2运行；1取消与Completed竞争；2取消Unknown；3实际完成T1迟到T3、T2已有新遥测；4另发过deadline新控制 | L1事实保留，合法终态一次；Unknown不释放；可信迟到事实持久核验/对账但不覆盖T2位置、不无条件翻终态；过期新控制发0；WMS只按最终事实处置。RVT-05必测 | P0/B+C+E/C1 |
| DTC-BUS-005 / 004 / SITE-TC-012..016/023 | 活动设备/联锁ON；1无理由/审批/旧版本申请；2U1提交U4批准，独立改参数/环境/目标/资源或策略版本、撤权、自批；3批准后599/600秒；4重启查operation | 不合规新写0；599秒其他前提全部合法可执行一次，600秒拒绝；参数摘要/版本变更不得沿用审批；不以软件EStop解除证明安全；重启只查询/对账不重复命令。RVT-07必测 | P0/B+C+E/C1 |
| DTC-BUS-006 / 004 / SITE-TC-019..022 | PAR-10基准含1000资产/50车/100用户/100事件每秒，10未定位/20Stale及重叠；1关图层/过滤/定位/键盘；2离线控制；3预热5分钟/稳态30分钟独立3次并记录硬件/Provider/网络 | 全部资产/问题可发现、计数可解释，陈旧/离线拒控制；本地选择→骨架每次p95≤100/p99≤250ms，非安全投影≤1/3秒，API≤500/1500ms，越1ms失败、缺报告未执行；owner回读结果非Accepted，显示目标不作物理freshness。RVT-09必测 | P0/E+B+C/C1 |
| DTC-BUS-007 / 005 / SITE-TC-024..026 | occ1送3次/另occ2；I1运营P1无位置；1清A1；2未确认推进300秒；3未解决推进900秒及重复轮询；4旧版转派；5复开 | occ1一问题/occ2独立，告警清不解决；300秒响应告警/900秒一次升级有审计，不每轮重发；未定位可见/旧版拒绝，复开保留历史并新计响应时钟；无控制/库存副作用 | P0/B+E/C0 |
| DTC-BUS-008 / 005 / SITE-TC-027..028 | I1 AwaitingVerification；变体仅Accepted/旧回读/错对象/WMS差异；1解决；2新鲜正确设备证据+WMS核对；3同occurrence新证据复开；4新occurrence | 无效证据拒绝解决；有效后仅一次Resolved；复开留历史；新occurrence不静默并入旧问题；审计/责任/来源保留 | P0/B+C+E/C1 |
| DTC-BUS-009 / 004/005 / E2E-TC-007/009/011/013 | 设备故障→alarm→issue，合法处置commandC1；1地图定位；2申请/审批；3命令超时；4新鲜回读；5必要WMS对账 | 链路告警/问题/command/Leg/WMS可追；超时不解决；最终证据才闭环；所有拒绝有安全原因/关联ID，普通用户不能绕接口控制 | P0/B+C+E；H另批/C1 |

### 3.1 地图队列与关联配置

遵循[交互合同](03-dense-page-interaction-contract.md)，数字为PAGE-BUS；G/F/R/M为共用测试配置，`!`必显、`+`可选。地图与表格各有作用域，个人列设置不控制资产是否存在。

| 页面 | 配置 | 默认顺序/可选列 | 关联筛选/输入与密集操作 |
|---|---|---|---|
| 001 | M；任务/问题队列G | 范围/环境!、观测时间!持续可见；队列：资源码!、类型、状态/质量!、问题数、当前任务；+Pack/层/部署版本 | 环境→仓→Pack→层/区域，改父清无效子层/选择；同名资产显示Pack+码。按类型/状态分组队列，收起仍保留Unknown/未定位计数；队列排序不改派发优先级；常用动作仍进004 |
| 002 | G+R | 运输单号!、源/目标、容器、当前Leg/Pack、订单状态!、WMS同步状态!、更新时间；+优先/组/业务引用 | 仓/Pack→合法任务筛选；业务引用→只读WMS单据。主单→Leg从表（序号!、Pack、依赖/阶段!、attempt）→command/反馈；无自由新增订单/Leg或手改优先级，创建仍由原应用契约 |
| 003 | G+F | 问题号!、严重度!、状态!、资源/质量!、责任组/人、最近时间、验证状态!；+occurrence/告警/运输/部署引用 | 责任组→该范围有效可指派人；改组确认清失效人。来源→受权对象候选，受限对象不泄露。按问题状态/责任组/等级分组，拖组不指派/解决；问题与告警分开联链 |
| 004 | F+R | 无可配业务列表：环境/目标码!、动作!、当前版本/状态/联锁!、理由、复核、operation/结果! | 来源选中对象只作入口，面板再查询权威目标，动作→允许理由/审批策略；不能在确认中悄换目标。换目标丢弃旧preview/审批并重查；无“首个可用设备”默认 |
| 005 | G+F | Link业务码!、方向!、源Pack/点、目标Pack/点、启用!、引用中任务数；+能力/版本 | 源Pack→其合法出交接点，目标Pack→其合法入点；仓/能力限制有向组合，不按同名口绑定。编辑已引用链显示影响且拒绝非法变更；按源/目标Pack分组，不编辑包内图 |

| DTC定义/功能/原TC | 固定前置与编号步骤 | UI/持久化/副作用断言 | 级别/环境/清理 |
|---|---|---|---|
| DTC-BUS-010 / 001/002/004/005 / BUS-TC-003..005/SITE-TC-019..028 | ST口H1/FW口H2同显示名，issueI1未定位+Stale，责任组G1/U1与G2/U4；1改Handover源Pack后旧口回；2I1改组；3收起过滤队列并调列；4从I1开动作后选择另一设备；5从Leg深链返回 | 非法方向/旧口提交拒绝，无新增Leg；改组不保留非法人；I1/未定位/陈旧计数可发现；换设备旧preview/审批失效，派发0；返回地图恢复合法范围/对象，告警/issue均未因视图操作终结 | P0/E+B+C/C1 |

## 4. 未决输入与交接

交接语义/动作分级双人门禁/issue初始SLA及地图基准已按[规则基线](05-approved-rules-and-defaults.md)定案。具体联锁/急停能力、handover双方信号、新鲜度、真实责任人名单和目标硬件仍为H，缺项禁相关控制；基准1000资产不是实测上限。复杂配置/诊断保持对象回链，不塞进画布；先owner状态机再投影。
