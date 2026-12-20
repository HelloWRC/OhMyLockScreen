# SDK 构建任务

- 任务运行于 Visual Studio 的 MSBuild.exe 和 .NET SDK 的 MSBuild，保持 netstandard2.0 兼容。
- MSBuild 运行库由构建宿主提供，其他任务依赖随 SDK 放入 tools，不进入插件。
