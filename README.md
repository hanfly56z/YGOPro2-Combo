# YGOPro2 Combo 推导

YGOPro2 Windows 版的本地人机练习插件。支持单步回退、从操作历史回到指定操作之前，以及在历史中查看操作对应的卡名。

## 安装

1. 从 [Releases](https://github.com/hanfly56z/YGOPro2-Combo/releases/latest) 下载 `YGOPro2.ComboSetup.exe`。
2. 退出 YGOPro2，将安装器放在与 `YGOPro2.exe` 同一层的目录，再双击运行。安装器检查客户端和本地人机是否兼容，备份原客户端，然后安装插件。
3. 打开游戏，在主菜单右上角点击 **combo推导**，选择卡组和对手。对局中按 `Ctrl+Z` 回退一步，或点击操作历史中的记录回到该操作之前。

游戏更新后，可以在新版目录重新运行安装器。兼容性检查失败时，安装器会给出提示并保留原客户端。

## 恢复原版

退出游戏，再次打开安装器，点击 **一键恢复原版**。安装器会恢复该版本的原始客户端、移除 combo 运行文件，并保留游戏设置和原版备份。

## 仓库内容

`src` 是发布安装器内嵌的插件运行源码。完整安装器在 Releases 提供。安装需要一份独立的 YGOPro2 游戏。安装器内嵌的 Mono.Cecil 许可证见 [Cecil-LICENSE.txt](Cecil-LICENSE.txt)。
