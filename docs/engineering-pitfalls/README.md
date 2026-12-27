# 开发与测试踩坑知识库

2026-11-17 T16隔离虚拟执行更新既有GEN-005/006：[206](../implementation/206-t16-virtual-semantic-execution-tests.md)记录独立effect与owner失败边界、真实32步/边沿/多观测、并发Advance与Query/输入串行、超时后显式原query和monitor后read。两轮保留RED分别12/8失败，独立MySQL169、模块/领域30、架构29、Route228及Release/格式/EF通过；不新增编号，不代签真实设备/完整T16。

2026-11-17 T15实际WMS集成更新既有GEN-005/006：[204](../implementation/204-t15-wms-transport-integration-tests.md)记录五组审查缺口、原身份混合冲突/actor绑定/配置共享校验、最终位置提交前核验、ACK完整metadata及提交间隙/成功ack后重复协调。9例7行为RED/2原GREEN，独立MySQL132、领域25/架构29、Release0/0/双owner本地EF无漂移通过；无新增编号，不把显式进程内真实owner/库存事务测试当Pack/物理证据或全部T15验收。

2026-11-17 T15耐久续片更新既有INF-005/009、GEN-005/006：[202](../implementation/202-t15-durable-transport-owner-tests.md)记录完整双Leg派发唯一键、clean tracker旧版本、重复同步/新claim、原完成身份、PAD SPACE与损坏计划的RED/GREEN，以及实际派发SQL保存后取消/故障回滚补证。最终独立MySQL44、领域25、架构29、Release0/0和本地EF10.0.7无漂移通过；Down仅审阅，无新增编号，不代签可信Pack/WMS接线、现场或HARD-11/12根因修复。

2026-11-17 T15领域首片更新既有GEN-005/006：[200](../implementation/200-t15-transport-domain-core-tests.md)记录6项审查缺口的行为RED/GREEN、运行时交接身份、未派发取消、独立序列和丢失进度边界。最终运输19/联合入库领域25、架构29及Release0/0通过；无新增编号，不代签持久化、可信反馈或HARD-11/12根因修复。

2026-11-04 Jobs手动基本子片更新既有INF-009与GEN-006：[198](../implementation/198-t14-jobs-basic-tests.md)记录真实MySQL逻辑fire唯一身份及600请求/630Unknown/实际观察停止的RED/GREEN、准确post-save撤权检查。没有新增编号或代签HARD-11/HARD-12根因修复。

- 状态：实施中，持续维护；首次整理：2026-10-28。
- Owner：当前工作包实施者记录，评审者复核；跨模块规则由对应 canonical 文档 owner 决策。
- 范围：WES.Master 实现中已发现的问题，以及已批准但容易误用的默认值和通用边界。不是新的业务规则来源，也不替代设计、ADR、测试证据或 TodoList。
- 依据：[工程治理](../03-engineering-governance.md)、[规则基线](../detailed-design/05-approved-rules-and-defaults.md)、[就绪台账](../implementation/readiness-register.md)。

## 分类入口

| 文档 | 内容 | 使用时机 |
|---|---|---|
| [默认值与边界](01-defaults-and-boundaries.md) | 参数来源、关闭开关、Unknown、数量/时间/行数限制 | 设计 DTO、配置、状态机、页面校验与边界测试前 |
| [底层与基础设施](02-platform-and-provider.md) | MySQL/EF 查询、事务/锁、迁移历史、构建/格式和测试环境 | 查询/迁移/并发修改及定位底层异常时 |
| [通用开发与测试](03-development-and-testing.md) | 原键重放、当前权限、组件生命周期、契约联动、验证和证据 | 实现前检查、修复中记录、工作包收口前核对 |
| [公开网络与GitHub来源](04-public-source-register.md) | 官方机制、版本条件、issue状态与检索边界 | 核对外部经验依据及升级后复验时 |

## 维护方式：开发、测试中随发现随记录

1. **开始前**：先读本索引，再按工作包涉及的技术/业务搜索相关条目，选择适用检查；不用每次加载全部历史记录。
2. **发现时**：确认可复用的坑后，在当前工作包内立即新增或更新条目，不等整包结束。先记现象、环境、证据和风险；根因未确认必须标“待定位”，不能写成确定结论。
3. **修复时**：补充根因、最小修复、禁止的绕过、回归用例与实际结果。相同问题更新原 ID，不按每次失败复制条目；历史失败不得抹去。
4. **收口前**：在工作包证据中列出本次新增/更新的条目 ID，或明确“已检查，无新增通用问题”；未解决项链接到[TodoList](../implementation/TodoList.md)或原工作包阻断，不能只在知识库里悬挂。
5. **默认值变更**：先更新批准规则/详细设计与测试，再更新这里的引用。知识库只能解释现行规则，不能自行批准新默认值、放宽权限或安全边界。
6. **验证失效**：Provider/SDK/框架升级后重新跑相关复现；未重测不得把历史规避删除或宣称不再适用。解决记录保留并注明适用版本。

此机制通过仓库治理和根目录 Agent 规则落实，不是后台自动扫描或自动汇总服务；只有实际执行开发/测试时才会更新。不要为此新增生成器、无证据定时报告或重复日志仓库。

2026-10-29 T12实际开发补录：[DEF-016](01-defaults-and-boundaries.md#def-016-正则尾锚和类型校验不等于完整字符串或必填)的正则尾换行/required空白7项RED/GREEN；[GEN-006](03-development-and-testing.md#gen-006-验证准确门槛和副作用不能只看http成功)补错误path索引1项RED/GREEN与100字段/节点真实容量，GEN-007补本地PowerShell文档检查显式UTF-8。证据见[188](../implementation/188-t12-definition-validation-core-tests.md)，新增1条后合计48条；不改变此前外部经验待核验状态。

## 条目约定

2026-11-03公告续片更新既有INF-001/004/009、GEN-002/006：多角色Guid参数绑定、Host provider类型边界、EF约定重复collation/实际DDL类型、真实父子Unknown及fixture失败与行为RED区分。公告MySQL37/关联122、最终HTTP103（含三套实际HTTPS/MySQL浏览器）、前端1415通过，重叠不合计；完整证据见[196](../implementation/196-t14-announcements.md)。没有新增条目ID，总数仍48；未扩大外部经验/其他Provider核验范围。

2026-11-02缓存能力片更新GEN-003/006，见[195](../implementation/195-t14-cache-diagnostics.md)：HARD-10非法枚举测试基线已先复现后修正，HARD-11本次未复现但根因未明。新增fixture缺header导致登录400与真正缺路由404明确区分；5秒预算/取消传递、实际HTTPS浏览器及字段/投影验证有分别证据，无新增条目ID。

2026-11-01 T14控制台续片补录既有INF-004/009、GEN-003/004/006：生成迁移格式门禁、真实浏览器版本类型不一致、Platform16字段上限/全批次creator交集，以及转义后receipt容量预防性验证；失败与GREEN分别记录于[194](../implementation/194-t14-alarm-console-tests.md)。Modules全回归两项原基线失败及窄复测保留在HARD-10/11；没有新增条目ID，不把预防性容量测试写成已复现失败或把focused绿灯写成全套通过。

2026-11-01 T14更新既有INF-005（ambient事务遗漏1RED）、INF-009（Provider实际binary DDL/大小写身份2RED）、GEN-006（确定性1062竞争及实际数据库元数据/精度）。最终本片44真实MySQL/联合66通过，见[192](../implementation/192-t14-durable-alarm-occurrences-tests.md)；没有新增条目ID，总数仍48，未扩大外部经验已核验范围。

- ID 固定：`DEF-xxx` 默认值/边界，`INF-xxx` 底层/基础设施，`GEN-xxx` 通用开发测试；新条目递增，不复用旧 ID。
- 证据标签：**已复现**（已有失败/修复记录）、**基线约束**（规范要求，非已发生缺陷）、**待定位**（尚无确定根因）、**外部经验待核验**（其他项目的风险提示，不能作为WES已发生缺陷或运行证据）。
- “已修复”只对引用的工作包/版本成立；“基线约束”不得写成历史缺陷已修复。
- 每条至少含适用范围、现象/风险、原因/规则、处理/禁用绕过、验证和证据。优先链接持久化仓库文档与测试，不把会话临时路径作为唯一证据。
- 不记录连接密码、令牌、生产原始数据或完整敏感 payload；TRX/日志/临时 SQL 仍放验证目录，不复制进这里。

新增条目使用以下结构，填完再收口，不保留空模板条目：

```markdown
## GEN-xxx 标题

- 记录/更新：YYYY-MM-DD；证据标签：待定位 / 已复现 / 基线约束。
- 适用范围：模块、Provider/SDK版本、入口或状态。
- 现象与影响：输入/并发/故障条件及实际后果。
- 根因或规则：已确认事实；未知部分明确列出。
- 处理与禁用绕过：采用的修复或检查，不得采用的捷径。
- 验证：测试名/Case ID、边界输入、实际结果或尚未运行原因。
- 证据与后续：相对链接；未解决项的责任工作包/TodoList条目。
```

## 首次整理范围

本次按已持久化的 T08–T11 设计与证据整理，不宣称穷尽全部历史问题。主要来源为[174](../implementation/174-t08-warehouse-operational-state.md)、[176](../implementation/176-t08-legal-stock-resources.md)、[178](../implementation/178-t09-authorized-inbound-execution-tests.md)、[180](../implementation/180-t09-durable-inbound-transport-tests.md)、[182](../implementation/182-t10-outbound-basic-flow-tests.md)、[183](../implementation/183-t11-blind-count-and-local-lock.md)、[184](../implementation/184-t11-blind-count-tests.md)。没有重新执行这些历史业务测试；本次文档更新不能当作新的运行证据。

## LES2参考材料补充（2026-10-28）

参考用户提供的LES2 `Doc\注意事项\默认上限.md`与`Doc\注意事项\通用框架与底层.md`提炼风险，不复制旧系统实现、环境凭据或种子密码。来源位于仓库外，不建立依赖本机盘符的文档链接；以下映射供核对，来源不可用时仍可按条目内检查步骤验证。

| 外部材料主题 | 本库条目 |
|---|---|
| 表单/集合/深度、正文、请求行/头、代理最小上限 | DEF-007、DEF-008 |
| SQL/HTTP/代理/会话超时、分页、SignalR大小 | DEF-009、DEF-010 |
| 文化/时区、缺字段、JSON外形、代理与Cookie | DEF-011、DEF-012、DEF-013 |
| 多context迁移、密码验证、IQueryable、跟踪缓存 | INF-003、INF-005、INF-008、INF-010、GEN-009 |
| 数据库精度/级联/排序规则、IN列表 | DEF-004、INF-001、INF-009 |
| 执行线程/内存锁、日志旁路、连接并发 | INF-011、INF-012 |
| Web/App入口、角色授权树、列布局、重复加载前端库 | GEN-004、GEN-008、GEN-010 |
| 大整数传输 | DEF-012 |

新增 **DEF-007..013、INF-008..012、GEN-008..010** 共15条，总计35条。外部经验条目是按需核验清单，不代表发现了15个WES缺陷；一旦核验发现真实问题，再关联对应工作包和TodoList，修复后补实际结果。

迁移材料时必须纠正或限定容易误传的结论：

- 不把LES2的MVC/Newtonsoft/SQL Server/Kendo配置当成WES的Minimal API/System.Text.Json/MySQL/Vue配置。
- 不把 `DateTime.Now` 自身称为Unspecified；它是本地时间，写入不保留Kind/时区的字段或重新构造后才可能丢失语义。WES以既有受控UTC/TimeProvider合同为准，不统一改为某个本地TZ。
- Cookie的same-site与same-origin不同，不能只因端口不同就断言SameSite阻断；TLS反代还要单独检查可信转发头、Secure与浏览器凭据策略。
- 旧执行栈的 `Task.Run`、READ UNCOMMITTED、日志丢弃策略、管理员仓库例外均不直接迁入WES。
- 数值默认只有绑定具体组件版本、配置和部署链路才成立；不能把某个代理的默认值或单条header限制当作所有部署事实。

## 网络/GitHub补充（2026-10-28）

新增 **DEF-014..015、INF-013..018、GEN-011..014** 共12条，并为DEF-013补网络依据，合计 **47条**。覆盖流式读取期限/预算、Vue组件默认值、context池化状态、直接批量DML、提交未知重试、MySQL DDL隐式提交、query filter关联、HttpClient复用、异步watcher/解构、分页一致性及浏览器断言/隔离。

逐来源的公开URL、阅读范围、版本/issue状态及失败检索边界见[来源登记](04-public-source-register.md)。官方机制已查不等于WES已出现或修复；新增验证清单本次未执行，未改程序、部署配置或现有默认值。继续按本索引要求，在实际工作包触及相关能力时核验并回写证据。
