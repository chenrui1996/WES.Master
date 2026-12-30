# Host 架构检查的跨平台源码范围

混合 Debug 和 Release 输出时 Linux 的 ActualHost_ContainsOnlyCompositionAndHttpAdapters 失败，29 项中 1 项报 CS0579。原 Windows 分隔符筛选误收两套 obj 生成源码。对 Host 项目相对路径按本机路径分隔符判断首段，仅排除项目输出目录，保留相似名称及业务子目录。显式补齐 Web SDK 的三个隐式 using。以两套真实输出共存和路径边界测试验证，不删除生成文件来规避。

验证：原始 Host 架构检查 28 通过、1 失败。修复后保留原有 Debug 与 Release obj，新增五个文件选择边界用例，Architecture 34/34 通过，变更文件格式通过。
