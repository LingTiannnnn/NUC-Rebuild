# 阶段验收记录

门由 `tools/gate/launch.ps1` 执行：先跑 `build.cmd`，失败即停；通过后运行指定门。`tools/gate/gate.ps1` 在每次执行后追加一行摘要（阶段、门、提交、结论、PASS/FAIL 项数、失败项、命令）。结论取门末行 `RESULT:`；失败项最多列 5 条、每条截到 120 字符。完整日志在未跟踪的 `staging/<门>.log`。

本表按执行逐轮追加：同一道门可保留多轮，判断当前状态取最新一行，完整历史在 git。门未按 `RESULT:` 约定收尾时（例如 e2e），项数记 `-`，结论记 `exit <退出码>`；e2e 以退出码 0 为通过，覆盖完整的“补丁 → 压测 → 还原”闭环。

| 阶段 | 门 | 提交 | 结论 | PASS | FAIL | 失败项 | 命令 |
|---|---|---|---|---|---|---|---|
| P5.19 | p2 | 5af196c | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p2 |
| P5.19 | p3 | 5af196c | RESULT: PASS | 136 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
| P5.19 | p4 | 5af196c | RESULT: PASS | 110 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p4 |
| P5.7 | e2e | d0460f1 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P5.7 -Gate e2e |
| P6 | p2 | 2b3f345 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p2 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (1) | 13 | 1 | exception: 无法将值 "/" 转换为类型 "System.Int32"。错误:“The input string '/' was not in a correct format.” | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (1) | 15 | 1 | exception: cpuPower readback did not reach the snapshot | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (1) | 15 | 1 | exception: cpuPower readback did not reach the snapshot: | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (1) | 15 | 1 | exception: cpuPower readback did not reach the snapshot: known=False rows=0 json= blob=41 5A 2D 41 23 41 64 6E | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (1) | 145 | 1 | could not invoke the power wall config button | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: PASS | 147 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p4 | 2b3f345 | RESULT: FAIL (3) | 24 | 3 | native startup install returned 1; full install failed: exit 1; exception: full install failed | tools/gate/launch.ps1 -Phase P6 -Gate p4 |
| P6 | p4 | 2b3f345 | RESULT: PASS | 115 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p4 |
| P6 | e2e | 2b3f345 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P6 -Gate e2e |
| P6 | p3 | 2b3f345 | RESULT: FAIL (4) | 100 | 4 | cpuPower set reply snapshot: BatterySaver/30/60 expected=BatterySaver/35/65; exception: set cpuPower response is not json (exit 2): FAIL IOException: 绠￠亾宸蹭腑鏂€?; core unavailable; cannot restore performance settings; restore core exit code 4 | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (4) | 145 | 4 | cpuPower set reply snapshot: BatterySaver/30/60 expected=BatterySaver/35/65; osd autostart restore: runValue= expected="E:\S.H.I.T\NUC Rebuild\src\NUCFix.Ui\bin\NUCFix.Osd.exe" process=False exp...; power wall page state: rows=性能=65/90 平衡=45/65 省电=30/60 狂暴=100/110 locked=False staged=0 expected=55/85 45/65 30/60 10...; could not invoke the power wall reset button | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: PASS | 150 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p2 | 2b3f345 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p2 |
| P6 | p4 | 2b3f345 | RESULT: PASS | 115 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p4 |
| P6 | e2e | 2b3f345 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P6 -Gate e2e |
| P6 | p3 | 2b3f345 | RESULT: FAIL (1) | 151 | 1 | the foreign EC read did not stop the push: 111 -> 133 | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (1) | 151 | 1 | the foreign EC reads never stopped the push in 8 rounds | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: FAIL (4) | 151 | 4 | push stayed frozen after the watchdog window: 78 -> 78; watchdog path: resubscribed=False dropped=False; cpu metric age after recovery: 73577; stale banner on a live push: 监控推送已停止，最新数据 2 分钟前；控制服务正在尝试恢复。外部工具读 EC（如 AIDA64）会打断厂商推送。 | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p3 | 2b3f345 | RESULT: PASS | 155 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p2 | 2b3f345 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p2 |
| P6 | p3 | 2b3f345 | RESULT: PASS | 155 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p3 |
| P6 | p4 | 2b3f345 | RESULT: PASS | 115 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p4 |
| P6 | p2 | 2b3f345 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P6 -Gate p2 |
| P6 | e2e | 2b3f345 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P6 -Gate e2e |
| P5.20 | p2 | 6982838 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.20 -Gate p2 |
| P5.20 | p3 | 6982838 | RESULT: FAIL (1) | 151 | 1 | sysmon push is not flowing before the fault: 22 -> 22 | tools/gate/launch.ps1 -Phase P5.20 -Gate p3 |
| P5.20 | p3 | 6982838 | RESULT: PASS | 155 | 0 | - | tools/gate/launch.ps1 -Phase P5.20 -Gate p3 |
| P7.1 | p4 | ba12637 | RESULT: PASS | 116 | 0 | - | tools/gate/launch.ps1 -Phase P7.1 -Gate p4 |
| P7.3 | p3 | ba12637 | RESULT: FAIL (1) | 169 | 1 | ui control page structure: page=control tiles=6 pending=0 ready=6 unsupported=0 unknown=0 catalog=23/19 lightingRows=... | tools/gate/launch.ps1 -Phase P7.3 -Gate p3 |
| P7.4 | p3 | ba12637 | RESULT: PASS | 170 | 0 | - | tools/gate/launch.ps1 -Phase P7.4 -Gate p3 |
| P7.4 | p2 | ba12637 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P7.4 -Gate p2 |
| P7.4 | p4 | ba12637 | RESULT: PASS | 116 | 0 | - | tools/gate/launch.ps1 -Phase P7.4 -Gate p4 |
| P7.4 | e2e | ba12637 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P7.4 -Gate e2e |
| P7 | p2 | ba12637 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P7 -Gate p2 |
| P7 | p3 | ba12637 | RESULT: PASS | 170 | 0 | - | tools/gate/launch.ps1 -Phase P7 -Gate p3 |
| P7 | p4 | ba12637 | RESULT: PASS | 116 | 0 | - | tools/gate/launch.ps1 -Phase P7 -Gate p4 |
| P7 | e2e | ba12637 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P7 -Gate e2e |
| P7 | e2e | 1511201 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P7 -Gate e2e |
| P8 | p3 | 59eac7c | RESULT: FAIL (3) | 78 | 3 | forced curve did not raise the running fan duty within 60s: 20 -> 20; sysmon push is not flowing before the fault: 444 -> 444; exception: UniwillService pid changed during writes | tools/gate/launch.ps1 -Phase P8 -Gate p3 |
| P8 | p3 | 59eac7c | RESULT: FAIL (4) | 122 | 4 | custom active table did not raise fan duty within 90s: 20 -> 20 temp=50 mode=1 side=ac profile=Performance; exception: core status failed: exit 1; core unavailable; cannot restore performance settings; restore core exit code 4 | tools/gate/launch.ps1 -Phase P8 -Gate p3 |
| P8 | p3 | 59eac7c | RESULT: FAIL (2) | 187 | 2 | custom table for fan mode 2 did not raise fan duty within 90s: 20 -> 20 temp= side=ac profile=Performance; osd autostart restore: runValue= expected="E:\S.H.I.T\NUC Rebuild\src\NUCFix.Ui\bin\NUCFix.Osd.exe" process=False exp... | tools/gate/launch.ps1 -Phase P8 -Gate p3 |
| P8 | p3 | 59eac7c | RESULT: PASS | 190 | 0 | - | tools/gate/launch.ps1 -Phase P8 -Gate p3 |
| P8 | p4 | 59eac7c | RESULT: PASS | 120 | 0 | - | tools/gate/launch.ps1 -Phase P8 -Gate p4 |
| P8 | p2 | 59eac7c | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P8 -Gate p2 |
| P8 | e2e | 59eac7c | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P8 -Gate e2e |
| P9 | p3 | 59eac7c | RESULT: PASS | 190 | 0 | - | tools/gate/launch.ps1 -Phase P9 -Gate p3 |
| P9 | p3 | 59eac7c | RESULT: PASS | 190 | 0 | - | tools/gate/launch.ps1 -Phase P9 -Gate p3 |
| log | p2 | 2e2f6c4 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase log -Gate p2 |
| log | p3 | 2e2f6c4 | RESULT: PASS | 190 | 0 | - | tools/gate/launch.ps1 -Phase log -Gate p3 |
| log | p4 | 2e2f6c4 | RESULT: PASS | 120 | 0 | - | tools/gate/launch.ps1 -Phase log -Gate p4 |
| log | e2e | 2e2f6c4 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase log -Gate e2e |
| P10 | p2 | 413ecc7 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P10 -Gate p2 |
| P10 | p3 | 413ecc7 | RESULT: PASS | 194 | 0 | - | tools/gate/launch.ps1 -Phase P10 -Gate p3 |
| P11 | p3 | 68dd4db | RESULT: PASS | 202 | 0 | - | tools/gate/launch.ps1 -Phase P11 -Gate p3 |
| P11 | p2 | 68dd4db | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P11 -Gate p2 |
| P11 | e2e | 68dd4db | exit 1 | - | - | - | tools/gate/launch.ps1 -Phase P11 -Gate e2e |
| P11 | e2e | 68dd4db | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P11 -Gate e2e |
| P12 | p3 | d968a61 | RESULT: FAIL (7) | 164 | 7 | ui lighting page: requested=00FF00 selected=00FF00 expected=00FF00 rows=13; ui control page structure: page=control tiles=6 pending=0 ready=6 unsupported=0 unknown=0 catalog=23/20 lightingRows=...; lighting page did not open: page=lighting group=lighting rows=13; could not invoke the shortcuts tile; could not invoke the display tile; (+ 2 more) | tools/gate/launch.ps1 -Phase P12 -Gate p3 |
| P12 | p3 | d968a61 | RESULT: FAIL (1) | 201 | 1 | could not scroll the display page to the recover section | tools/gate/launch.ps1 -Phase P12 -Gate p3 |
| P12 | p3 | d968a61 | RESULT: PASS | 202 | 0 | - | tools/gate/launch.ps1 -Phase P12 -Gate p3 |
| P14 | p2 | 354e544 | RESULT: PASS | 51 | 0 | - | tools/gate/launch.ps1 -Phase P14 -Gate p2 |
| P14 | p4 | 354e544 | RESULT: FAIL (3) | 27 | 3 | native startup install returned 1; full install failed: exit 1; exception: full install failed | tools/gate/launch.ps1 -Phase P14 -Gate p4 |
| P14 | p4 | 354e544 | RESULT: PASS | 127 | 0 | - | tools/gate/launch.ps1 -Phase P14 -Gate p4 |
| P15 | p3 | 6514476 | RESULT: FAIL (2) | 203 | 2 | the custom table did not raise the duty under load: 20 -> 20 side=dc profile=BatterySaver; verify after restore: 1 | tools/gate/launch.ps1 -Phase P15 -Gate p3 |
