# DeviceIntegration 页面、功能与详细测试

- 状态：评审中；DTC均designed/未执行

软件子集更新：[205](../implementation/205-t16-virtual-semantic-execution.md)/[206](../implementation/206-t16-virtual-semantic-execution-tests.md)的DEV-CORE01..08已独立验证（MySQL169、模块/领域30、架构29、Route228及Release/格式/EF）。只覆盖具名虚拟语义/规则/恢复，不把下列完整DTC、页面、真实驱动/物理安全改标passed。
- 权威：[DeviceComm](../modules/device-communication.md)；SCOPE-DEV-01；REQ-DEV-001..010
- 共用：[标准](00-shared-page-and-test-standard.md)、[案例限制](01-reference-cases.md)
- 产品阅读：受权集成工程师的配置/运行诊断，不是普通运维裸写台；DENSITY=3、DATA_COMPLEXITY=3、CONSEQUENCE=3。

## 1. 页面

| PAGE定义 | 入口/角色 | 线框/字段/校验来源 | 查询/动作 |
|---|---|---|---|
| PAGE-DEV-001 | `/devices/connections`；连接配置员 | L+F：连接 → 配置版本 → 状态/generation → 最近失败。协议、端点引用、设备身份、Rack/Slot或UnitId、secret引用、启用/期望连接；按驱动语法验证 | 协议/连接状态过滤；保存草稿/连接管理需权限与生产审查；无“连接成功=设备安全”提示 |
| PAGE-DEV-002 | 连接详情点位页；只读观察员/配置员分权 | L+F：点位表 → 地址/类型/单位/缩放 → 值/质量/时间。PointCode唯一、所属连接、结构化地址、可读写能力、范围、配置版本；配置不是实时值 | 名称/地址/质量过滤；批量配置导入如无批准用例不提供；生产不开放任意值裸写 |
| PAGE-DEV-003 | `/devices/rules`；规则管理员 | L+F：白名单DSL → 步骤/点位/触发源 → 版本验证。Monitor/MonitorThenRead/WriteThenAwait/Sequence、运算符、最大步骤/时间、停止条件、授权写集合 | 保存/验证/发布新版本；受控触发必须引用审批/操作原因；禁止任意脚本/无界循环 |
| PAGE-DEV-004 | 地图设备/`/devices/executions/:id`；受权诊断 | O：执行/command → 步骤/generation → 读写/await证据 → 超时/Unknown。执行ID、点位摘要、请求/确认时间、writer状态；owner Device | 运行/失败/Unknown过滤；查询/停止申请按支持能力，停止请求不代表物理停止；回地图保留设备 |

001/002/003适用UI-001..011（只有启用已批准控制能力时涉及C1）；004适用UI-001..008/011/012，有停止申请则另UI-010。002实时值与配置字段分区，Unknown不渲染0；003旧版执行继续旧配置；只读诊断没有“清除错误继续写”。

## 2. 功能

| FUNC定义 | PAGE/原TC | 主流程与失败 |
|---|---|---|
| FUNC-DEV-001 | 001/002；DEV-TC-001..005/013 | 1按协议解析地址/类型/范围；2验证端点/设备身份/secret；3连接generation递增；4按连接声明串行/有界并发IO；5读错误/断连有界退避。旧generation响应不能更新新会话；Disabled明确不可用 |
| FUNC-DEV-002 | 003；DEV-TC-007..008/014 | 1白名单DSL与点位权限/上限验证；2发布不可变版本；3触发固定快照；4Monitor周期不重叠失控并输出受控事件。规则不拥有库存/任务终态；更新不影响旧执行 |
| FUNC-DEV-003 | 003/004；DEV-TC-009..011 | 1校验writer/授权/运行模式/联锁/点位可写/值；2持久execution/step/目标/command；3语义Adapter写；4当前generation/sequence反馈满足await才完成；5写超时/中途错/取消Unknown或Failed并查询。非幂等写不自动重试 |
| FUNC-DEV-004 | 001/004；DEV-TC-006/012..015 | 1单写宿主检查；2恢复在途执行与物理状态；3推送中断从查询恢复；4告警防抖/聚合；5逐真实/虚拟Adapter运行同语义套件。多API副本不各自开PLC写连接，不把Route epoch未经验证当作协议安全保证 |

状态：Disabled/Disconnected/Connecting/Connected/Faulted/Reconnecting；连接层Connected不把业务层Unknown改为成功。规则反馈契约包含execution、step、command、device、generation/seq、occurred/received、schema；写凭据只由Adapter获取。生产人工触发必须在既有授权运维流程或批准维护窗口，不提供绕过Pack的同一设备并行控制通道。

## 3. 详细测试

固定隔离PLC模拟器D1、Modbus Unit1和Step7 Rack/Slot，PointP1可读、P2批准可写、P3只读，RuleR1两步骤、writerA、generation5；实际地址和值范围取驱动/现场签核夹具，不编造通用PLC地址语义。

| DTC定义/功能/原TC | 前置/编号步骤 | 断言 | 级别/环境/清理 |
|---|---|---|---|
| DTC-DEV-001 / 001 / DEV-TC-001..002 | 各驱动合法/边界/非法位偏移/类型/缺凭据/错身份；1验证配置；2连接 | 非法在IO前拒绝；正确地址映射与驱动规范一致；错身份不Ready、不写；UI/日志无secret | P0/U+C+E/C1 |
| DTC-DEV-002 / 001 / DEV-TC-003..005 | 同连接100次交错读写、另一连接并行；1执行；2断连/延迟旧gen5响应；3重连gen6 | IO遵守协议并发限制/队列上限；响应不串线；旧响应不改gen6值；退避有界；写超时不自动成功 | P0/C+B+E/C1 |
| DTC-DEV-003 / 002 / DEV-TC-007..008/014 | 合法Monitor/MonitorThenRead，32/33步、嵌套1层、无界循环、缺step await/总时限、非法op/越权点；1发布；2执行中发v2；3周期超时 | 32步且H均配置合格才可发；33步/嵌套/无界循环/缺必需时限拒绝，不借Job超时；旧执行v1/新v2，扫描不无界叠加；非法路径物理写0 | P0/U+B+C+E/C1 |
| DTC-DEV-004 / 003 / DEV-TC-009..010 | R1写P2后await；变体满足/中途错/写已生效响应丢失/取消/重复触发；1启动K1；2注入；3Query；4恢复/同K重试 | 持久执行先于写；效果最多1；await仅当前代反馈通过；未知不重放；后续步骤不跳过，审计/失败原因完整 | P0/B+C+E/C1 |
| DTC-DEV-005 / 003/004 / DEV-TC-006/011 | A/B双写宿主，U2无控制权，P3只读/模式禁止变体；1同时申请写；2直接触发R1；3失writer后新写 | 仅授权主能写；其他实例不打开写连接/宿主；拒绝副作用0；模式/联锁不被UI补齐；有安全审计 | P0/B+C+E/C1 |
| DTC-DEV-006 / 004 / DEV-TC-012..013/015/ARCH-TC-006 | SignalR断线、告警抖动，DeviceComm/HotStore/Alarm开关组合；1执行；2重连；3对虚拟/每个已实现且批准的真实Adapter跑同语义命令/反馈场景及不支持能力变体 | 查询恢复当前状态；禁用明确、不假Connected；告警按批准防抖；不支持明确拒绝而非成功；虚拟通过不标真实通过；每协议版本单独证据 | P0/C+E；真实H需批准/C1 |

### 3.1 列配置、点位与规则联动

遵循[交互合同](03-dense-page-interaction-contract.md)，数字为PAGE-DEV；G/F/R为共用测试配置，`!`必显、`+`可选。配置列和实时值列分组显示，列拖动不改规则步骤顺序。

| 页面 | 配置 | 默认顺序/可选列 | 新增/编辑/关联筛选与密集操作 |
|---|---|---|---|
| 001 | G+F | 连接码!、协议!、设备身份摘要、期望/实际状态!、generation/最近观测!；+端点安全摘要/配置版本 | 协议→批准驱动/结构化地址参数，改变协议预览清Rack/Slot或UnitId等不兼容值；secret引用仅写权限受控，不回填明文。按协议/状态分组；不自动打开生产写连接 |
| 002 | G+F | 点位码!、连接、地址/类型、读写能力!、实时值/单位、质量!、观测时间!；+缩放/范围/配置版本 | 从明确连接新增只继承该连接；连接/协议→合法地址/类型→缩放/范围/单位。切父清不兼容配置、实时值不写进草稿；同名点位以连接+码区分 |
| 003 | G+F | 规则码!、规则类型!、版本/发布状态!、触发源、校验结果；+更新时间；步骤表：序号!、操作!、点位、条件/超时 | 规则类型→允许步骤，步骤连接→点位，点位类型/读写能力→运算符/值类型。变更父引用先清不兼容条件；已发布版本只读，步骤重排只在已批准草稿编辑并显式验证，不混同显示列顺序 |
| 004 | R；执行步骤表G | execution/command!、步骤!、generation!、状态/Unknown!、请求/确认时间!、writer摘要；+安全错误/点位摘要 | execution→固定规则版本/步骤/点位身份；新配置名称与执行时快照分开。按结果分组查看记录，不改步骤顺序；停止请求仍走原能力/授权，不新增写值快捷栏 |

| DTC定义/功能/原TC | 固定前置与编号步骤 | UI/持久化/副作用断言 | 级别/环境/清理 |
|---|---|---|---|
| DTC-DEV-007 / 001..004 / DEV-TC-002..005/007..011 | 连接A Step7/P1只读bool、B Modbus/P1可写int，规则草稿R1v2与执行E1固定R1v1；1改连接/协议旧点位回；2改步骤类型；3拖表列；4回看E1；5伪造A/P1写；6隐藏质量 | 旧地址/点位/运算符清理且不串同名P1；表列变化不改规则步骤，E1仍v1/generation事实；非法写拒绝、物理写0；质量/Unknown必显、无把实时读值自动保存为写参数 | P0/E+B+C/C1 |

## 4. 输入门禁

按[已签核RULE-23及PAR-05/11](05-approved-rules-and-defaults.md)，DSL最多32步/嵌套0/禁无界循环，允许点位/缩放/endianness/扫描率/IO/总时限/每步await、query去重停止、网络/宿主fence为H，缺项拒依赖写（DTC-DEV-005、VAL-08）。设备去抖未配不抑制原事实，不套30秒通知聚合。规则/消息失败不再次写PLC。上手地址验证/连接代次→规则→写前耐久→Unknown恢复→页面。
