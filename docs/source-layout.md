# 源码目录约定

项目使用按业务能力划分的目录，同时保留现有 `Aetherfolio.Core`、`Aetherfolio.Infrastructure`、`Aetherfolio.Game`、`Aetherfolio.UI` 命名空间。目录移动不改变类型身份或产品行为。

## Core

- `Achievements/`：成就目录查询、完成状态及进度样本。
- `Inventory/`：库存快照、采样缓存、布局、整理分析与清单。
- `Items/`：物品目录检索、文本与表达式、品质及分类过滤。
- `Knowledge/`：物品用途/来源、消耗品、装备与探险事实。
- `Recipes/`：配方检索、目标及反向索引。
- `Retainers/`：雇员名单、探险与持有摘要。
- `Personal/`：角色个人标签、策略、筛选与制作清单。
- `Shared/`：跨领域的会话、持久化分区、本地化、公共游戏状态与通用模型。

## Plugin infrastructure

- `Diagnostics/`、`Inventory/`、`Integrations/`、`Knowledge/`、`Localization/`、`Preferences/`：各自具备明确生命周期的服务。
- `Workspace/`：按 Achievements、Inventory、Items、Knowledge、Navigation、Recipes、Search 拆分的主工作区状态和动作；`Workspace.cs` 只保留构造、调度与跨领域编排。
- `Game/`：Framework 线程内的游戏数据读取及受检原生读取器。
- `UI/`：页面与共享绘制控件，界面保持 `Aetherfolio.UI` 命名空间。

## 文件归属规则

新增文件放入最具体的功能目录，不再扩展 Core/Infrastructure 根目录。跨领域公共类型仅在确实被多个能力复用时放进 `Shared/`；单一页面的状态扩展放进对应 `Workspace/<Feature>/`。测试项目显式链接源码时跟随文件物理路径更新。
