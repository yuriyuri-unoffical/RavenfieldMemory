# 0.3.0 退局回收与脚本兼容性

本版把退局回收、同一批 Mod 手动重载和脚本异常分开处理。设置在 `BepInEx/config/org.ravenfield.memory.cfg`。先退出游戏，在已有分组中修改，重启生效。新配置采用以下默认值，升级时保留已保存的值。

~~~ini
[Memory]
CollectOnReturn = true

[Experimental]
UnloadOnReturn = false
RetireReplaced = false
CollectAfterReload = true
GuardHudSource = false
GuardCopyRotation = false
RetryFaultingUpdates = false
~~~

普通退局默认只请求一次托管垃圾回收。脚本保护各自独立。遇到 HUD 异常、动作不连贯或触发器时序变化时，先关掉对应选项并重启。需要无补丁对照时设置 General / ObserveOnly 为 true。受支持平台和游戏构建见[说明](../README.md)。

## 回收发生在哪里

- **普通退局**　从真实对局调用 ReturnToMenu 时检查是否为重开、战役、内容测试或异常加载。仅在主菜单场景已加载、场景唯一、地图包已释放、内容加载线程空闲时取得一次回收机会。首次确认后再等两帧，在 LateUpdate 复核同一菜单。开始新局、启动编辑器、播放过场、重载内容或条件变化都会取消等待。过期或已有任务时放弃，局内不补做。不会清空操作系统工作集。
- **额外扫描**　开启 UnloadOnReturn 后，托管回收结束再调用一次 Unity 的 UnloadUnusedAssets。引擎切换场景已有自动清理，额外扫描可能没有新增收益。已交给 Unity 的异步请求不能撤销，玩家随后立刻切场景仍可能遇到停顿。第三方脚本直接发起的场景切换没有完整覆盖。
- **手动重载**　只有显式开启 RetireReplaced、确认同一批内容成功替换、旧引用确实移除且菜单空闲，才会按 CollectAfterReload 请求一次 Unity 回收。它与退局共用一个异步任务槽。旧配置的 CollectAfterReload 若为 false，需自行改成 true。上一版九包实验的 131.4、155.3、133.8 毫秒是[重载时测得的最大 Update 间隔](SESSIONS.zh-CN.md)，不能用来预测普通退局或几百个 Mod 的耗时。
- **读数**　日志中的 returnCollection 对应退局，collection 对应重载。gcMs 是同步托管回收的耗时，maxUpdateGapMs 记录异步扫描期间两次采样之间的最大间隔。monoDelta、privateDelta 和 unityDelta 分别为 Mono 已用量、进程私有工作集和 Unity 已分配量的变化，单位为字节。负数表示下降。Mono 堆腾出的空间可以被后续分配复用，进程私有工作集可能不变。

## 哪些错误可以处理

| 现象 | 选项 | 限制 |
|---|---|---|
| `CustomHUD_DamageIndicatorManager` 第 43 行反复出现 NilIndex | GuardHudSource | 只处理已核验的 HUD 版本。仅在脚本实际编译前插入一次空值检查，保持换行。其他版本或缓存命中保留原行为 |
| 调用栈有 `CopyRotation.LateUpdate` 且目标可能丢失 | GuardCopyRotation | 只在目标未绑定或已销毁的当帧跳过同步。重新绑定立即恢复。未修改动画或模型文件 |
| 同一实例的 Update 在同一位置持续访问空值 | RetryFaultingUpdates | 连续八次同错后每 0.25 秒重试一次。成功或来源改变恢复正常，错误变化重新计数，超过一秒的间断丢弃旧累计 |

HUD 检查直接读取内置 TextAsset 的方法、脚本名、资源名、包标识组成的缓存键和完整源码 SHA-256。只包装游戏原来的读取委托，缓存命中时不额外读取。不会按作者名、工坊编号或本地路径批量替换。未包含任何第三方脚本正文。关闭选项并重启即可加载原文。

限频只包装 ScriptedBehaviour.Update 内的单个调用点。对报错的脚本实例使用弱键，匹配直接调用、所属源码名和特定的空值错误文本。不改监视器、LateUpdate、其他实例或原来的错误输出。因未执行某些 Update，错误发生前本会完成的逻辑也可能延后，因此默认关闭。它不能修复 Mod 中失效的引用，也不处理资源不可读、字段不存在等其他错误。

在源码目录使用 `ScriptReport.ps1`。按 Loading scene 分段，只计独立的 Lua Error 主行。加 -IncludeWarnings 可以单列带 ScriptRuntimeException 来源说明的 Lua Warning。堆栈、Rethrow 和带色提示不重复计入。匿名编号只在一份日志内稳定。-IncludeNames 显示经过字符过滤的短名称，仅供本机排查。每行只解析前 2048 个字符，过长或无位置信息的记录可能无法归属脚本。

~~~powershell
.\ScriptReport.ps1 -Log .\Player.log -IncludeWarnings
.\ScriptReport.ps1 -Log .\Player.log -IncludeWarnings -IncludeNames -Json
~~~

## 2026-12-13 隔离复测

Windows x64、Unity 2020.3.49f1、BepInEx 5.4.23.5。独立游戏副本使用 Direct3D 11 后台批处理，加载一个本机 HUD 内容包，进入内置地图。最终各组使用同一份 0.3.0 DLL 和探针。运行时测试不写回工坊。短局由探针触发返回，未测前台画面、自然长局、大型库或实际严重卡顿时的帧率。

| 项目 | 对照 | 开启后 |
|---|---|---|
| HUD 模拟输入中缺来源、缺事件信息两例 | 两例均复现第 43 行异常 | 两例均安全返回，未创建指示器 |
| HUD 其余六例 | 有效来源、自己、失效玩家等 | 六例调用次数均保持一致，脚本仍有 62 个换行符 |
| 临时旋转目标失效 | 7 行对应异常堆栈 | 0 行，跳过 7 帧。初次绑定和重新绑定的角度校验都通过 |
| 同源双实例的故障窗口 | 故障实例报告 49 次 | 报告 8 次，正常实例仍执行 49 次，两者 LateUpdate 各 50 次 |
| 重新提供有效数据后 | 连续 30 帧正常 | 等待 0.65 秒后再测 30 帧，两者各执行 30 次 |

HUD 由游戏在真实场景内加载。探针从该局 MoonSharp 引擎读回实际编译源码，用独立解释器执行其中的回调并提供受控输入。故障输入和双实例脚本由测试构造，未在前台自然触发旧日志中的事件。限频验证使用一个临时脚本创建两个真实的 ScriptedBehaviour，仅让其中一个在 Update 访问空值，随后调用其恢复函数。以下是可自行复现的最小逻辑。

~~~lua
behaviour("RetryExample")
function RetryExample:Update()
    self.calls = (self.calls or 0) + 1
    local value = self.input.value
    self.success = (self.success or 0) + value
end
function RetryExample:Recover()
    self.input = {value = 1}
end
~~~

连续五局组同时开启统计回调去重、代理映射清理、脚本保护和重载观察。第 1、4、5 局正常返回分别耗时 16.4、17.1、14.5 毫秒进行托管回收，Mono 已用量分别下降 9.01、8.99、9.01 MiB，三个采样点的私有工作集变化均为 0。第 2 局回菜单首帧再次开局、第 3 局直接重开，均跳过回收。每局的统计回调均为一份。三次菜单分别移除 318、954、318 个已销毁对象的代理映射。这两项连局修复仍需独立开启。

单独的同集手动重载组启用 RetireReplaced，初次加载不回收。两次重载各移除一条旧登记，回收窗口最大间隔为 51.6 和 54.3 毫秒。配置键计数仍从 15 增至 17、19。为避免丢失设置，本版未删除这些配置键。

追加 Unity 扫描组总窗口为 69.3 毫秒，包括 14.6 毫秒托管回收。Unity 在场景切换时已卸载 1695 项，追加扫描卸载 0 项。该样本支持将二次扫描留作实验。纯观察组即使配置了全部脚本保护，也保持原脚本摘要、7 行旋转异常栈和 49 次合成异常，未触发退局回收。

以上为本机兼容性检查。样本包含一次对照、一次开启、五局切换、同集重载、额外扫描和纯观察六组。部分退出日志没有写入最后的计数汇总行。以游戏进程退出码、各阶段记录、重新绑定结果、独立回调调用数和原始错误行交叉核对。没有将合成脚本的报错降幅折算为 FPS 或整机物理内存节省量。

另用只增加退出前读数的探针复测五局切换和额外扫描，插件 DLL 未变。两组在退出前直接读到旋转保护跳过 7 帧，重新绑定校验通过。五局复测的三次普通退局回收为 15.0、16.6、16.4 毫秒，快速切换和直接重开均跳过。额外扫描组窗口为 73.8 毫秒，仍额外卸载 0 项。
