# 资产普查

离线工具只读可信的本地 UnityFS 文件，不向游戏注册内容。实测 Python 3.11、UnityPy 1.25.4、lz4。插件本身不需要 Python。首次使用前在独立 Python 环境中安装这两个包。

在源码目录运行。第一个路径应直接指向 Ravenfield 工坊内容目录或只含待测内容的目录。输出必须在库外，新建文件，不覆盖已有结果。

~~~powershell
python -I -B .\tools\census\scan.py '<库目录>' '.\all.jsonl' --workers 2
python -I -B .\tools\census\report.py '.\all.jsonl'
python -I -B .\tools\census\report.py '.\all.jsonl' --manifest '.\staging.sha256' --expected-files 366
python -I -B .\tools\census\test_scan.py
python -I -B .\tools\census\test_report.py
~~~

- 默认递归读取 RFC、RFL，包括当前未启用的内容。跳过目录链接。可用 --only rfc 或 --only rfl。--limit 仅用于排查。输出目录应预留每个并发任务至少 4 GiB 临时空间，内存紧张时用 --workers 1。
- 逐块解码到独立临时文件，再按资源目录读取对象表及已知的外部流。单包解码上限 4 GiB。遇到损坏、未知布局、类型树不全时记录失败或未指纹化的对象，不用文件名推断内容。无需保存解压缓存。
- 清单采用 SHA-256、两个空格、相对路径的格式，每行一项。按扩展名与摘要的出现次数匹配。缺失或数量不符时报错。多个文件可以有完全相同的内容。工具不能据此证明安装位置、Mod 启用状态或运行时关联。
- 类型指纹包含类型编号、序列化版本、类型摘要、对象正文和已核实的资源流字节。已识别的存储地址不参与比较。跨文件候选每个文件每组只算一份并保留最大一份。相同字节里的引用可能指向不同包的对象，不能自动认定可共享。不同名字或不同引用也可能导致漏计。音频 PCM16 只按采样率、声道和时长估算。
- 原始 JSONL 带指纹，限本机。分享前只使用聚合摘要。sumTotalMs 是工作进程累计时长，objectScanTimePct 是离线对象读取与指纹时间分布，不代表游戏载入时间。

## 游戏内测量

在 Diagnostics 下启用 Monitor、WriteCsv 和 AssetCensus。启动后在主菜单和对局各等待至少五秒，读取加载器日志中的 assetCensus。按顺序记录运行时已知字节、对象数、未返回有效大小的对象数和扫描毫秒数。Managed 取自 Mono 已用堆，commit 与 privateWorking 为进程级读数。rtCreated 是存在后备存储的渲染纹理数量。sameNameShaders 只按名称分组，不能视为冗余内存。

非开发版游戏可能为大量对象报告 0。只要第三列非零，对应总量就不完整，不能把零解释为未占内存。系统提交量、托管堆、已知资源大小和显存口径有重叠，不应相加。归因验证后请关闭 AssetCensus。
