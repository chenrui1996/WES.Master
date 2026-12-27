# ARCH-GRAPH-001 Linux 项目依赖检查

Linux Release 26 通过、3 失败。两个 XML 命名空间夹具与生产项目引用均将反斜杠当作文件名。先将 MSBuild 分隔符转换为本机路径，再解析绝对地址、检查仓库边界和文件存在性。夹具也需按本机目录建文件，保留非法跨模块依赖断言。Linux 比较目录名区分大小写。

复验：dotnet test tests/Architecture -c Release --no-restore -m:1，29/29 通过，无跳过。仅在 Linux 执行。
