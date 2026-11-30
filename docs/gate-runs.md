# 阶段验收记录

门由 `tools/gate/launch.ps1` 执行：先跑 `build.cmd`，失败即停；通过后运行指定门。`tools/gate/gate.ps1` 在每次执行后追加一行摘要（阶段、门、提交、结论、PASS/FAIL 项数、失败项、命令）。结论取门末行 `RESULT:`；失败项最多列 5 条、每条截到 120 字符。完整日志在未跟踪的 `staging/<门>.log`。

本表只保留每道门最近一次结果，历史在 git。门未按 `RESULT:` 约定收尾时（例如 e2e），项数记 `-`，结论记 `exit <退出码>`。e2e 最近一次运行在 P5.7；之后的功能改动由 p2/p3/p4 覆盖，重跑 e2e 可验证完整的“补丁 → 压测 → 还原”闭环。

| 阶段 | 门 | 提交 | 结论 | PASS | FAIL | 失败项 | 命令 |
|---|---|---|---|---|---|---|---|
| P5.19 | p2 | 5af196c | RESULT: PASS | 42 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p2 |
| P5.19 | p3 | 5af196c | RESULT: PASS | 136 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p3 |
| P5.19 | p4 | 5af196c | RESULT: PASS | 110 | 0 | - | tools/gate/launch.ps1 -Phase P5.19 -Gate p4 |
| P5.7 | e2e | d0460f1 | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P5.7 -Gate e2e |
