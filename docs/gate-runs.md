# 阶段验收记录

门由 `tools/gate/launch.ps1` 执行：先跑 `build.cmd`，失败即停；通过后运行指定门。`tools/gate/gate.ps1` 在每次执行后追加一行摘要（阶段、门、提交、结论、PASS/FAIL 项数、失败项、命令），并把表裁剪到每道门的最新一轮。结论取门末行 `RESULT:`；失败项最多列 5 条、每条截到 120 字符。完整日志在未跟踪的 `staging/<门>.log`。

每道门只保留最新一轮，完整历史见 git 提交历史。门未按 `RESULT:` 约定收尾时（例如 e2e），项数记 `-`，结论记 `exit <退出码>`；e2e 以退出码 0 为通过，覆盖完整的“补丁 → 压测 → 还原”闭环。

| 阶段 | 门 | 提交 | 结论 | PASS | FAIL | 失败项 | 命令 |
|---|---|---|---|---|---|---|---|
| P17 | p2 | 511e507 | RESULT: PASS | 51 | 0 | - | tools/gate/launch.ps1 -Phase P17 -Gate p2 |
| restore-scope | p3 | e35d677 | RESULT: PASS | 229 | 0 | - | tools/gate/launch.ps1 -Phase restore-scope -Gate p3 |
| restore-scope | p4 | e35d677 | RESULT: PASS | 135 | 0 | - | tools/gate/launch.ps1 -Phase restore-scope -Gate p4 |
| P11 | e2e | 68dd4db | exit 0 | - | - | - | tools/gate/launch.ps1 -Phase P11 -Gate e2e |
