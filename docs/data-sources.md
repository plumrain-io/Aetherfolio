# 数据来源与许可

本页只列 Aetherfolio 实际读取、随构建发布或嵌入的第三方数据；不把开发期间的源码阅读或功能比较误写成产品依赖。产品展示仍以当前游戏客户端中的静态数据为准，外部资料只在下述范围内提供辅助事实。

| 数据 | 来源与许可证 | Aetherfolio 的使用范围 |
| --- | --- | --- |
| 中文拼音词典 | [mozillazg/pinyin-data](https://github.com/mozillazg/pinyin-data)；MIT，词典版本 0.15.0。随仓库固定的来源与许可副本见 [`external/pinyin-data`](../external/pinyin-data)。 | 只派生物品名称的全拼、首字母和读音匹配键；不会用词典替换游戏物品名称、描述、品质或物品链接。 |
| 物品加入版本与部分商店 NPC 参考坐标 | [ffxiv-teamcraft/ffxiv-teamcraft](https://github.com/ffxiv-teamcraft/ffxiv-teamcraft) 的开放数据；MIT。固定来源与许可副本见 [`external/teamcraft-data`](../external/teamcraft-data)。 | 使用物品加入版本映射及 NPC 地图参考坐标。坐标必须再与当前游戏中的物品、NPC、地图和地区关系核对；它不是当前出现、可购买资格或实时位置的保证。 |
| 采集节点参考坐标 | [FFXIV-CombatReborn/GatherBuddyReborn](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn) 中的静态世界位置数据；Apache-2.0。来源、许可证和采用说明见 [`external/gathering-node-data`](../external/gathering-node-data) 与 [`external/gathering-node-data.NOTICE`](../external/gathering-node-data.NOTICE)。 | 仅提供经当前游戏地图及地区关系复核的节点参考点，不提供实时节点状态，也不代表所有节点或位置。无法建立可靠关联时不猜测。 |

构建产物会携带相应许可文件/归属说明。具体随包内容以产物中的 `licenses/` 和 `*.NOTICE` 为准；更新上游数据前应一并复核许可、格式、数据关联及相关回归测试。

## 游戏数据边界

物品名称、描述、图标、品质、游戏内配方/采集/商店关系及静态分类由当前游戏客户端数据提供。静态外部数据不会被当作当前角色库存或解锁状态；游戏关系缺失、冲突或不能核实时，Aetherfolio 保留未知状态，不推断不存在或可用。

Aetherfolio 不随这些数据源附带用户的角色、雇员、库存、个人标签、筛选或设置。个人数据依照[库存缓存说明](inventory-cache.md)的角色边界保存在插件自己的配置中。