# MCP

OMLS 的 MCP 参考 Use Figma 的设计，实现 Agent 操作编辑器的能力。

## 工具

| 工具名 | 功能 |
| --- | --- |
| get_app_version | 获取应用版本信息 |
| get_schema_component | 获取组件设置类型的 schema |
| get_schema_feature | 获取特性类型的 schema |
| get_schema_rule | 获取规则集规则的 schemna |
| list_components | 获取可用的组件 |
| list... | ... |
| run_script | 运行编辑脚本 |
| upload_blob | 上传文件到 blob 存储，返回 blobid |

一切核心的对场景的读写操作都在 run_script 中通过 js 脚本完成。

## 脚本

脚本使用 Jint 托管，可以与 CLR 互操作，可以用于操作编辑系统，从中读写数据。

脚本引擎应该承载到 ScriptService 中，并暴露接口给插件以便插件扩展类型映射等功能。

同时，脚本也可以返回值到工具结果。

脚本应该提供给 agent 易于修改的接口，并且提供按照节点 ID 查询节点的功能。

API 对象（`omls`）提供以下接口：

| 成员 | 说明 |
| --- | --- |
| scene : SceneSettings? | 获取当前打开的场景 |
| selected : INode? | 获取当前编辑器选择的节点 |
| sceneService : SceneManager | 获取场景服务的投影并进行操作 |

实现时按需补充 api 接口。

对于含多态的对象，可以复用 json 的多态发现逻辑解析到对应的类型。

***


