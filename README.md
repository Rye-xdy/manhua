# 书间 · 本地阅读器

在 Windows 10 或 11 的 64 位电脑上双击 **Shujian.exe**。程序使用 .NET Framework 4.8、WPF 和 Windows 自带的 SQLite，可离线阅读 TXT 小说和以单张图片构成书页的 EPUB 漫画。首次使用可在书架打开《凡人修仙传》或《烙印战士》样书。

| 操作 | 用法 |
| --- | --- |
| 打开书籍 | 点击“打开书籍”、按 Ctrl+O，或将 TXT、EPUB 文件拖入窗口 |
| 跳章、跳页 | 展开左侧卷目录并点击章名，或在右下角输入全书页码后按 Enter |
| 搜索正文 | 按 Ctrl+F。点结果跳到原文。F3 和 Shift+F3 切换命中项，“回到搜索前”返回原处 |
| 翻页 | 点击页边、按左右方向键或 Page Up / Page Down，也可拖动页角。短距离拖动后松手会回弹 |
| 调整显示 | “阅读设置”中可调整字号、纸张颜色和翻页动画。遇到乱码，可预览并指定文件编码 |
| 续读 | 关闭后重新打开程序，自动回到上次阅读的书和位置。书架中双击书名可继续阅读其他书籍 |

TXT 的页码随字号和窗口宽高变化。首次排版时可先阅读、跳章和搜索，全书页数计算完成后即可按页码跳转。每本书按文字位置保存进度。

## 漫画

- 在右上角选择单页或双页，以及跟随原书、左开本或右开本。左右方向键随开本切换，Page Down 始终前进，Page Up 始终后退。
- 双页中点击某页的画面可将它设为当前页。切到单页会保留该页。左侧可用目录或缩略图定位，右下角输入原书页码可直接跳转。
- 鼠标指向画面后滚动滚轮，以光标为中心缩放。放大后按住左键拖动画面。点击右上角的百分比或按 0 恢复适合窗口，翻页时也会恢复适合窗口。
- 右键单张书页或打开右上角的“旋转”菜单，可顺时针或逆时针每次旋转 90°，也可恢复原始方向。旋转按原书页保存。
- 右键画面或点击“调整双页配对”，选择与相邻哪一页合并。预览确认后，可只调整这一组，也可从这组起重新配对。跨页画可勾选保留原书左右位置。配对菜单也可以恢复原书配对。
- 阅读页、单双页模式、方向和手动配对均按书保存。

书籍保留在原路径。书架、索引、设置和进度保存在当前 Windows 用户的 %LOCALAPPDATA%\ShujianReader\library.sqlite3 中。

## 构建和验证

在项目目录运行以下命令。构建脚本使用 Windows 自带的 64 位 .NET Framework C# 编译器，生成 Shujian.exe。

~~~powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -STA -NoProfile -ExecutionPolicy Bypass -File .\tests\verify.ps1
powershell -STA -NoProfile -ExecutionPolicy Bypass -File .\tests\verify-comic.ps1
~~~

验证脚本使用 ziliao 里的两本样书和各自的临时书架，覆盖 TXT 编码、目录、分页、搜索，以及 EPUB 摆页、方向、配对、翻页和续读。
