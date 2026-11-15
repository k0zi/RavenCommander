# RavenCommander 帮助

RavenCommander 是一款双面板文件管理器，融合了 Total Commander 和 Midnight Commander 的工作方式。
每个操作都有对应的按键；**Alt+X** 命令面板（MC 配置下为 F9）可按名称查找所有命令。顶部的功能区按主题
存放命令（主页、视图、工具、压缩包、网络；设置和帮助位于 **文件** 下）；其右端的箭头可将其折叠为仅显示
选项卡。不在功能区上的命令（光标移动、历史记录…）可通过按键和命令面板使用。F9 显示功能区的快捷键提示（TC 配置）。

## 面板

| 按键 | 操作 |
| --- | --- |
| Tab | 切换面板 |
| Enter | 进入、打开（包括压缩包） |
| Backspace | 上级目录 |
| Insert / Space | 标记（Space：同时计算目录大小） |
| Num+ / Num− / Num* | 按掩码标记、取消标记、反选 |
| Ctrl+F3…F7 | 按名称、扩展名、日期、大小排序，不排序 |
| Ctrl+H | 隐藏文件 |
| Ctrl+F1 / Ctrl+F2 / Ctrl+Shift+F1 | 简要、详细、缩略图视图 |
| Ctrl+B | 分支视图：将各子目录中的文件显示在一个列表中（再按一次：返回） |
| Ctrl+Q / Ctrl+Shift+I / Ctrl+F8 | 在另一面板中显示快速查看、信息、目录树 |
| Ctrl+T / Ctrl+W | 新建标签页、关闭标签页 |
| Alt+F1 / Alt+F2 | 在左 / 右面板中打开卷 |
| Ctrl+D | 常用目录 |
| Ctrl+Alt+L | 联动导航（另一面板随之跟随） |

## 文件操作

| 按键 | 操作 |
| --- | --- |
| F3 / F4 | 查看器 / 编辑器 |
| F5 / F6 | 复制 / 移动（也可使用目标掩码：`*.bak`；用 `;` 指定多个目标：`/mnt/a; ~/b`） |
| Shift+F6 / F2 | 重命名 |
| F7 | 新建目录 |
| F8 / Shift+F8 | 移到回收站 / 永久删除 |
| Ctrl+M | 批量重命名（F2 模板，F3 在外部编辑器中编辑名称列表） |
| Alt+Enter | 属性（权限、所有者、chattr） |
| Alt+F5 / Alt+F9 | 打包 / 解包 |
| Ctrl+Shift+F3 | 十六进制编辑 |
| Ctrl+Shift+U | 工具（分割、校验和、分段编码、打印…） |

## 搜索

**Alt+F7** 搜索窗口可按名称、内容（文本、全字匹配、正则表达式、十六进制字节）、大小和日期搜索；
“输出到面板”按钮将搜索结果显示为一个面板，在其中所有文件操作都作用于实际文件。它还能查找重复文件。
**Shift+F2** 比较两个面板的目录，**Ctrl+Shift+D** 比较两个文件。

## 查看器

Esc 关闭 · Space/PageDown 翻页 · H 十六进制 · W 自动换行 · E 编码 · F7 / F3 搜索 · Ctrl+G 转到某一行、某个 `0x…`
偏移或某个百分比 · N / P 下一个 / 上一个文件 · Ctrl+B / Alt+B 书签 · F 跟随（tail） · T 在 Markdown 和 HTML 的源代码
与格式化视图之间切换。`.gz`、`.bz2`、`.xz` 和 `.zst` 文本文件将以解包后的形式显示。

## 编辑器

Ctrl+S 保存（保留编码和换行符） · Ctrl+F / Ctrl+H 查找和替换 · Ctrl+G 转到行 ·
Ctrl+F2 / F2 书签 · Ctrl+B 匹配括号 · Ctrl+Space 补全 · Ctrl+] ctags · Ctrl+Shift+R / Ctrl+Shift+P
宏 · Ctrl+Shift+X 过滤 · Alt+Q 段落 · Insert 改写 · Ctrl+E 编码和换行符 · Alt+拖动或
Alt+Shift+方向键：列（矩形）选择；输入、删除、复制和粘贴将作用于其中的每一行 ·
Ctrl+Z / Ctrl+Y 撤销、重做。

## 命令行和终端

面板下方的命令行在内置终端的 shell 中运行；**Ctrl+O** 显示或隐藏终端。内置的 `cd` 也可用于压缩包和远程位置。
宏：`%f` 光标所在文件，`%F` 另一面板中光标所在文件，`%d` / `%D` 目录，`%s` / `%S` 已标记的项目，`%t` / `%T`
仅已标记的项目。Tab 补全，Up/Down 浏览历史记录，Ctrl+Enter 插入光标所在文件的名称，Ctrl+Shift+Enter 插入其路径。
面板会跟随 shell（bash、zsh、fish）的当前目录。

## 网络和压缩包

**Ctrl+F**：连接（SFTP、FTP、FTPS、GVfs）、活动连接、日志。**Ctrl+Shift+Y**：同步。Enter 可打开压缩包；
ZIP 和 tar 系列格式也可以修改。

## 设置

**Ctrl+Alt+K** 按键（TC / MC 配置、自定义按键、冲突、恢复出厂设置）。**文件 → 设置 → 语言**：English、
Magyar、Deutsch、Français、Español、Português、简体中文、日本語，或系统语言；重启后生效。**文件 → 编辑功能区**：
可以修改功能区（选项卡、分组、按钮及其大小）。设置保存在 `~/.config/RavenCommander` 中；“设置”命令可将其
导出和导入。Ctrl+Plus / Ctrl+Minus / Ctrl+0：缩放。
