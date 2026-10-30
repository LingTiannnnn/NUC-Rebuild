# 审查延后项

本文件记录暂不实施的审查问题。除注明由侧边任务处理的条目外，不改变对应代码、脚本或文档行为。

## P2：等待后的健康断言缺少独立覆盖

真实后端的 `Wait-Dump` 已要求 `lastError` 为空且 `errorSource=none`，随后再次检查同一条件，因此该断言不能独立失败。候选修复是等待 3 秒后重新读取 dump，确认后续 watch 帧没有污染健康样本；暂不修改现有断言结构。

## P2：PLAN 的 dry-run 命令参数不完整

P3.1.6 部分文字只写 `NUCFix.Patcher restore --dry-run` 返回 0，但服务运行时还需要 `--stop-service` 才能通过服务状态保护。实际门禁使用 `--dry-run --stop-service`，该组合在 dry-run 下不会停止服务。相关文字校准延后。

## P3：Git 行尾规则是路径白名单

`.gitattributes` 当前只覆盖指定目录，新的安装载荷目录若不在规则内，仍可能受到全局 `core.autocrlf=true` 的换行转换影响。此项由侧边任务处理，本阶段不修改 `.gitattributes` 或 baseline。

## P3：`ErrorPrimary` 没有 `MinValue` 保护

请求错误和 stale 文案直接格式化 `lastRefreshUtc`。当前所有终态写点都同时设置终态与时刻，因此 `00:00:00` 分支不可达；未来新增写点需要维持成对赋值。防御性保护或重构延后。

## P3：探针只发送一次的自检覆盖的是本地发送失败

现有探针重试用例通过未启动客户端得到 `send-failed`，验证了重试谓词，但没有覆盖生产中的「发送成功 → Core 返回 stale → 未连接快照不补发」链路。更完整的假管道集成测试延后。

## P3：busy 文案存在短暂相位竞态

`_phase` 通过 Dispatcher 异步更新，`_writable` 在客户端线程同步变化。拒绝连接后的极短窗口内点击刷新，仍可能记录为 `send-failed` 而非 `busy: local`。该问题只影响短暂外观，不扩大当前修复范围。

## P3.2：profile 应用后的 benchmark/passive 回落

UI 写入 `benchmarkMode` 当下可 `confirmed/observed=true`，但 `profile` 应用后真机可能把 live 回落为 `false`，`desired` 仍保留 `true`；`passiveCooling` 也可能被之后的 profile 重新应用改写。p3 已记录该回落、在末尾按原值恢复并通过；是否将 benchmark 留在控制集合、或在应用结束后二次校验/重写，延后决定，不阻塞 P3.2 关闭。

## P3.2.4：基准互斥只在 Core 写入口保证

后端在基准开启时仍接受 `ApplyProfile`、`UpdateProfile` 与被动散热，只有写 Whisper 会关闭基准；直接绕过 Core 的 WCF 客户端仍可造成冲突。当前由 UI 锁灰与 Core 守卫拒绝冲突写入，未修改厂商服务行为。

## P3.2.4：Whisper 类型会重置后端帧率

`SetWhisperModeType` 会把 FPS 重置为该风量档默认值（平衡 60、低噪声 40、更低噪声 30）。UI 固定先写类型再写目标帧率；外部调用方只写类型时，目标帧率会被后端重置，Core 不保存/回放旧帧率。

## P3.2.4：性能配置只校验目标档位

`profileConfig` 写入后只回读并比对目标档位，不检测其他档位是否被外部改动；`ProfileSetting` 通知只更新对应档位缓存。完整三档一致性校验延后。

## P3.3：回放轮内已确认项不重复

服务在回放轮内重启可能重置已确认项；按「已完成项不重复」的设计，本轮不会补写，下一次 Core 启动才按状态文件重放。是否在轮内重新校验已确认项并补写，延后决定。

## P3.3：基准开启时回放直接部分失败

基准开启时回放被 Core 守卫拒绝，每项尝试 3 次后整轮 `partial`，不会等基准关闭后自动继续；继续需要下一次 Core 启动。是否把守卫拒绝视为暂停而非失败，延后决定。

## P3.3：状态保存失败只进日志

状态文件保存失败只写 `core.log`，快照 `restore.error` 不体现；已确认的硬件写入不回滚。是否需要 UI 可见或重试保存，延后决定。

## P4：原生 NSS 启动任务按 State 直接读写

安装器通过 `SystemAppData\<包族名>\NucSoftwareStudioStartupTask\State` 读取和关闭原生启动任务，没有调用 `Windows.ApplicationModel.StartupTask` API；门禁验证了 State 2→1→2 的读写与恢复，但未在下次登录时实测任务是否启动。若某些 Windows 版本忽略直接写入，需要在系统设置中手动关闭该启动任务。

## P4：管道 ACL 仍允许 BuiltinUsers

安装器没有收紧 `\\.\pipe\NUCFix.Core.v1` 的 ACL，仍是创建者与 `LocalSystem` 完全控制、`BuiltinUsers` 读写。按安装用户收紧需要 Core 读取允许的 SID 配置；WCF 端点本身无认证，ACL 不构成机密边界，收紧延后。

## P4：NSS 包缺失只有文案级覆盖

`detect`、预检与还原/卸载报告在 NSS 包缺失时的文案由安装器自检覆盖；WindowsApps 包无法在不破坏用户环境的前提下临时移除，因此没有真机「包缺失」演练。该路径只读、不改系统，风险限于报告文案。

## P4：回滚降级路径未单独注入

卸载在 T0 损坏时的降级路径由 p4 门禁实测；回滚与卸载共用 `RestoreVendorBinary` 分支，但门禁没有在安装中途同时破坏安装器自己的 T0 再触发回滚。注入需要改写 snapshot 之后、失败之前的 T0，暂无独立用例。
