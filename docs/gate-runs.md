# 阶段验收记录

`tools/gate/launch.ps1` 每次执行按 PLAN 的顺序跑 `build.cmd` 与指定阶段门，并在此追加一行：阶段标签、门、被验收的提交、门结论、PASS 与 FAIL 项数、失败项与执行命令。项数与失败项取自该门自己的记录输出（`staging/<门>.log` 中的 `PASS:` 与 `FAIL:` 行），结论取自末行 `RESULT:`；失败项最多列出前 5 条、每条截到 120 字符，其余以 `(+ N more)` 计数。门未按该约定收尾时（例如 e2e）项数与失败项记为 `-`，结论记 `exit <退出码>`。本文件只存一行摘要，完整运行日志与临时脚本留在未跟踪的 `staging/`；它不改变任何门的判定内容。

| 阶段 | 门 | 提交 | 结论 | PASS | FAIL | 失败项 | 命令 |
|---|---|---|---|---|---|---|---|
| P4 | p4 | a76a086 | RESULT: PASS | 36 | 0 | - | tools/gate/launch.ps1 -Phase P4 -Gate p4 |
| P5.1 | p3 | bc45ef0 | RESULT: PASS | 77 | 0 | - | tools/gate/launch.ps1 -Phase P5.1 -Gate p3 |
| P5.2 | p3 | f60c199 | RESULT: PASS | 78 | 0 | - | tools/gate/launch.ps1 -Phase P5.2 -Gate p3 |
| P4 | p4 | 05f7c6e | RESULT: FAIL (3) | 21 | 3 | native startup install returned 1; full install failed: exit 1; exception: full install failed | tools/gate/launch.ps1 -Phase P4 -Gate p4 |
| P4 | p4 | 26a61e1 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P4 -Gate p4 |
| P5.2-fix | p4 | 05d3002 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.2-fix -Gate p4 |
| P5.2-fix | e2e | 05d3002 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P5.2-fix -Gate e2e |
| P5.2-fix | p3 | 05d3002 | RESULT: PASS | 78 | 0 | - | tools/gate/launch.ps1 -Phase P5.2-fix -Gate p3 |
| P5.2-fix | p4 | 05d3002 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.2-fix -Gate p4 |
| P5.3 | p3 | 20a67c3 | RESULT: FAIL (4) | 23 | 4 | restore failed: set keyboardColor=FF7300 failed: exit=1 response={"ok":false,"item":"keyboardColor","requested":"FF73...; exception: performance restore failed; restore failed: set keyboardColor=FF7300 failed: exit=1 response={"ok":false,"item":"keyboardColor","requested":"FF73...; performance restore failed in finally | tools/gate/launch.ps1 -Phase P5.3 -Gate p3 |
| P5.3 | p3 | 20a67c3 | RESULT: PASS | 88 | 0 | - | tools/gate/launch.ps1 -Phase P5.3 -Gate p3 |
| P5.3 | p4 | 20a67c3 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.3 -Gate p4 |
| P5.3 | p3 | 20a67c3 | RESULT: PASS | 88 | 0 | - | tools/gate/launch.ps1 -Phase P5.3 -Gate p3 |
| P5.3 | p4 | 20a67c3 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.3 -Gate p4 |
| P5.4 | p3 | 3ef21c5 | RESULT: FAIL (1) | 89 | 1 | ui lighting page: requested=FF0000 selected=00FF00 expected=00FF00 rows=6 | tools/gate/launch.ps1 -Phase P5.4 -Gate p3 |
| P5.4 | p3 | 3ef21c5 | RESULT: PASS | 90 | 0 | - | tools/gate/launch.ps1 -Phase P5.4 -Gate p3 |
| P5.4 | p3 | 3ef21c5 | RESULT: PASS | 90 | 0 | - | tools/gate/launch.ps1 -Phase P5.4 -Gate p3 |
| P5.4 | p4 | 3ef21c5 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.4 -Gate p4 |
| P5.5 | p2 | 21b156e | RESULT: PASS | 40 | 0 | - | tools/gate/launch.ps1 -Phase P5.5 -Gate p2 |
| P5.5 | p3 | 21b156e | RESULT: PASS | 90 | 0 | - | tools/gate/launch.ps1 -Phase P5.5 -Gate p3 |
| P5.5 | p4 | 21b156e | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.5 -Gate p4 |
| P5.5 | e2e | 21b156e | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P5.5 -Gate e2e |
| P5.6 | p3 | ece2f02 | RESULT: FAIL (1) | 11 | 1 | exception: fan mode write changed the active profile | tools/gate/launch.ps1 -Phase P5.6 -Gate p3 |
| P5.6 | p3 | ece2f02 | RESULT: FAIL (1) | 14 | 1 | exception: fan rpm metric is missing after the default curve read | tools/gate/launch.ps1 -Phase P5.6 -Gate p3 |
| P5.6 | p3 | ece2f02 | RESULT: PASS | 97 | 0 | - | tools/gate/launch.ps1 -Phase P5.6 -Gate p3 |
| P5.6 | p4 | ece2f02 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.6 -Gate p4 |
| P5.6 | p2 | ece2f02 | RESULT: PASS | 40 | 0 | - | tools/gate/launch.ps1 -Phase P5.6 -Gate p2 |
| P5.6 | e2e | ece2f02 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P5.6 -Gate e2e |
| P5.7 | p3 | d0460f1 | RESULT: FAIL (3) | 98 | 3 | ui lighting page: requested=00FF00 selected=00FF00 expected=00FF00 rows=13; lighting page did not open: page=lighting group=lighting rows=13; could not invoke the fan tile | tools/gate/launch.ps1 -Phase P5.7 -Gate p3 |
| P5.7 | p3 | d0460f1 | RESULT: PASS | 104 | 0 | - | tools/gate/launch.ps1 -Phase P5.7 -Gate p3 |
| P5.7 | p3 | d0460f1 | RESULT: PASS | 105 | 0 | - | tools/gate/launch.ps1 -Phase P5.7 -Gate p3 |
| P5.7 | p4 | d0460f1 | RESULT: PASS | 73 | 0 | - | tools/gate/launch.ps1 -Phase P5.7 -Gate p4 |
| P5.7 | p2 | d0460f1 | RESULT: PASS | 40 | 0 | - | tools/gate/launch.ps1 -Phase P5.7 -Gate p2 |
| P5.7 | e2e | d0460f1 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P5.7 -Gate e2e |
| P5.8 | p3 | d0460f1 | RESULT: PASS | 112 | 0 | - | tools/gate/launch.ps1 -Phase P5.8 -Gate p3 |
| P5.8 | p3 | d0460f1 | RESULT: PASS | 113 | 0 | - | tools/gate/launch.ps1 -Phase P5.8 -Gate p3 |
| P5.9 | p3 | d0460f1 | RESULT: PASS | 118 | 0 | - | tools/gate/launch.ps1 -Phase P5.9 -Gate p3 |
| P5.9 | p4 | d0460f1 | RESULT: PASS | 82 | 0 | - | tools/gate/launch.ps1 -Phase P5.9 -Gate p4 |
| P5.10 | p3 | d0460f1 | RESULT: FAIL (1) | 33 | 1 | exception: editing Reading disturbed Video | tools/gate/launch.ps1 -Phase P5.10 -Gate p3 |
| P5.10 | p3 | d0460f1 | RESULT: FAIL (1) | 39 | 1 | exception: set displayModeConfig=NoSuchMode/40/55/60/6000/120/130/140 expected error display mode not found but got {... | tools/gate/launch.ps1 -Phase P5.10 -Gate p3 |
| P5.10 | p3 | d0460f1 | RESULT: FAIL (1) | 39 | 1 | exception: set displayModeConfig=NoSuchMode/40/55/60/6000/120/130/140 expected error invalid value but got {"ok":fals... | tools/gate/launch.ps1 -Phase P5.10 -Gate p3 |
| P5.10 | p3 | d0460f1 | RESULT: PASS | 127 | 0 | - | tools/gate/launch.ps1 -Phase P5.10 -Gate p3 |
| P5.10 | p3 | d0460f1 | RESULT: PASS | 128 | 0 | - | tools/gate/launch.ps1 -Phase P5.10 -Gate p3 |
| P5.10 | p3 | d0460f1 | RESULT: PASS | 129 | 0 | - | tools/gate/launch.ps1 -Phase P5.10 -Gate p3 |
| P5.10 | p4 | d0460f1 | RESULT: FAIL (3) | 21 | 3 | native startup install returned 1; full install failed: exit 1; exception: full install failed | tools/gate/launch.ps1 -Phase P5.10 -Gate p4 |
| P5.10 | p4 | d0460f1 | RESULT: PASS | 85 | 0 | - | tools/gate/launch.ps1 -Phase P5.10 -Gate p4 |
| P5.10 | p3 | d0460f1 | RESULT: PASS | 129 | 0 | - | tools/gate/launch.ps1 -Phase P5.10 -Gate p3 |
| P5.9 | p4 | d0460f1 | RESULT: PASS | 85 | 0 | - | tools/gate/launch.ps1 -Phase P5.9 -Gate p4 |
| P5.11 | p3 | d0460f1 | RESULT: PASS | 131 | 0 | - | tools/gate/launch.ps1 -Phase P5.11 -Gate p3 |
| P5.11 | p4 | d0460f1 | RESULT: PASS | 85 | 0 | - | tools/gate/launch.ps1 -Phase P5.11 -Gate p4 |
| P5.11 | p3 | d0460f1 | RESULT: PASS | 131 | 0 | - | tools/gate/launch.ps1 -Phase P5.11 -Gate p3 |
| P5.11 | p4 | d0460f1 | RESULT: PASS | 85 | 0 | - | tools/gate/launch.ps1 -Phase P5.11 -Gate p4 |
| P5.12 | p2 | 6d1af73 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.12 -Gate p2 |
| P5.12 | p3 | 6d1af73 | RESULT: PASS | 133 | 0 | - | tools/gate/launch.ps1 -Phase P5.12 -Gate p3 |
| P5.13 | p2 | 6d1af73 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.13 -Gate p2 |
| P5.13 | p4 | 6d1af73 | RESULT: FAIL (2) | 98 | 2 | verify drifted under an enabled-state T0: exit 1; verify drifted under an enabled-state T0: exit 1 | tools/gate/launch.ps1 -Phase P5.13 -Gate p4 |
| P5.13 | p4 | 6d1af73 | RESULT: PASS | 103 | 0 | - | tools/gate/launch.ps1 -Phase P5.13 -Gate p4 |
| P5.14 | p3 | bf64910 | RESULT: PASS | 133 | 0 | - | tools/gate/launch.ps1 -Phase P5.14 -Gate p3 |
| P5.14 | p2 | bf64910 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.14 -Gate p2 |
| P5.16 | p3 | bf64910 | RESULT: FAIL (5) | 128 | 5 | ui set-once results: total=26 confirmed=0 failed=0 writeState=idle message=测试写入未开始：无效写入：profileNext; ui lighting page: requested=FF0000 selected=FF0000 expected=00FF00 rows=13; ui osd autostart: runKey=False process=False error= liveRunValue= liveProcess=False; ui did not relaunch the renderer: dumpProcess=False liveProcess=False error=; ui write state: desiredOk=False liveOk=False profile=Performance whisper=Off/45 battery=AcMode/80 balanced=Balanced/2... | tools/gate/launch.ps1 -Phase P5.16 -Gate p3 |
| P5.17 | p3 | bf64910 | RESULT: FAIL (1) | 132 | 1 | ui write state: desiredOk=True liveOk=False profile=BatterySaver whisper=Balanced/45 battery=Custom/90 balanced=Balan... | tools/gate/launch.ps1 -Phase P5.17 -Gate p3 |
| P5.17 | p3 | bf64910 | RESULT: PASS | 133 | 0 | - | tools/gate/launch.ps1 -Phase P5.17 -Gate p3 |
| P5.17 | p4 | bf64910 | RESULT: PASS | 103 | 0 | - | tools/gate/launch.ps1 -Phase P5.17 -Gate p4 |
| P5.17 | p2 | bf64910 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.17 -Gate p2 |
| P5.17 | p3 | bf64910 | RESULT: FAIL (1) | 133 | 1 | hotkey preference restore: now=0 expected= | tools/gate/launch.ps1 -Phase P5.17 -Gate p3 |
| P5.17 | p3 | bf64910 | RESULT: FAIL (1) | 24 | 1 | exception: keyWinLock writeback call returned in 623 ms; the same-key gap was not enforced | tools/gate/launch.ps1 -Phase P5.17 -Gate p3 |
| P5.17 | p3 | bf64910 | RESULT: FAIL (1) | 24 | 1 | exception: keyWinLock writeback call returned in 618 ms; the same-key gap was not enforced | tools/gate/launch.ps1 -Phase P5.17 -Gate p3 |
| P5.17 | p3 | bf64910 | RESULT: FAIL (1) | 133 | 1 | hotkey preference restore: now=0 expected=1 | tools/gate/launch.ps1 -Phase P5.17 -Gate p3 |
| P5.17 | p3 | bf64910 | RESULT: PASS | 133 | 0 | - | tools/gate/launch.ps1 -Phase P5.17 -Gate p3 |
| P5.17 | p2 | bf64910 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.17 -Gate p2 |
| P5.17 | p4 | bf64910 | RESULT: PASS | 103 | 0 | - | tools/gate/launch.ps1 -Phase P5.17 -Gate p4 |
| P5.18 | p4 | 91ea980 | RESULT: FAIL (2) | 108 | 2 | rollback left the vendor binary patched: FC9D7522653442579A045329B6260EE758E243D3E318FA90468F695372E2D5BD; managed .bak survived the NSS failure: C:\Windows\System32\UniwillService\UniwillService.exe.bak | tools/gate/launch.ps1 -Phase P5.18 -Gate p4 |
| P5.18 | p4 | 91ea980 | RESULT: PASS | 110 | 0 | - | tools/gate/launch.ps1 -Phase P5.18 -Gate p4 |
| P5.18 | p3 | 91ea980 | RESULT: PASS | 133 | 0 | - | tools/gate/launch.ps1 -Phase P5.18 -Gate p3 |
| P5.18 | p2 | 91ea980 | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.18 -Gate p2 |
| P5.19 | p3 | 5af196c | RESULT: FAIL (2) | 0 | 2 | ui selftest exit 1: PASS status: connecting before any snapshot; exception: core selftest failed: exit=1, PASS count=355 (required >= 50), output: PASS coalesce: same key collapses i... | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
| P5.19 | p2 | 5af196c | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p2 |
| P5.19 | p3 | 5af196c | RESULT: PASS | 134 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
| P5.19 | p4 | 5af196c | RESULT: PASS | 110 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p4 |
| P5.19 | p2 | 5af196c | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p2 |
| P5.19 | p3 | 5af196c | RESULT: PASS | 135 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
| P5.19 | p3 | 5af196c | RESULT: FAIL (2) | 133 | 2 | numpad row did not flip the system toggle: live=True dump=False expected=true; numpad row left the system toggle at True expected=False | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
| P5.19 | p3 | 5af196c | RESULT: PASS | 135 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
| P5.19 | p4 | 5af196c | RESULT: PASS | 110 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p4 |
| P5.19 | p3 | 5af196c | RESULT: PASS | 136 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
