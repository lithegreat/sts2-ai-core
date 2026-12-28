# AGENTS.md

本文件面向在 `lithegreat/sts2-ai-core` 工作的 AI 编程代理，采用**渐进式披露（Progressive Disclosure）**组织：
- **第 0 层（常驻必读）**：不可违背的系统不变量与核心验证命令。
- **第 1 层（按任务路由）**：根据当前任务定位需要深入的模块，避免无关上下文加载。
- **第 2 层（按需深读）**：仅在触及对应边界前，按指引核对契约、上游基线与下游同步流程。

---

## 第 0 层：核心不变量（Always-On）

本仓库是 `lithegreat/sts2-ai`（`Sts2AiAutoPlay`）与 `lithegreat/sts2-ai-teammate`（`Sts2AiTeammate`）共同以 Git 子模块（`third_party/sts2-ai-core`）复用的**共享核心库**。在任何改动中都必须满足以下硬约束：

1. **严格 POMDP（零隐藏状态泄漏）**
   - 观测与决策扫描只允许读取玩家 UI 可见的白名单字段；严禁读取或泄露 `Rng`、种子、抽牌堆顺序、未揭示事件、未来掉落、怪物内部隐藏状态或对象哈希/GUID。
2. **纯托管 .NET 9 与 Steam Workshop PE 合规**
   - `.NET SDK` 锁定为 `global.json` 中的 `9.0.321`；`Sts2Rl.Inference` 与 `Sts2Rl.SpireObs` 必须保持纯托管（零原生 DLL、零 P/Invoke、零 `System.IO` / `System.Net` / 进程调用，全部资源由调用方经 `ModStorage` 传入），确保通过 `Sts2Rl.PeAudit` 规则 1–5 检查。
   - 仓库内不得硬编码机器路径（盘符、用户主目录、WSL 挂载点等）；代码相对仓库根目录或运行时动态探测。
3. **上下游兼容与双开幂等安全**
   - 本仓任何公开类型、签名、`.snm` 算子或 HUD 主题改动都会直接影响 `sts2-ai` 与 `sts2-ai-teammate` 两个下游仓库；跨 Mod 常量集中定义在 `SharedModContract`，ABI 版本由 `CoreApiVersion` 与 `Sts2Rl.Core.Tests` 反射契约测试守卫，并由 `scripts/check_cross_mod_compat.py` 与 CI `downstream-compat` 作业自动对两个下游仓库做契约校验和纯 .NET 测试；推送本仓后再同步提升两个下游子模块指针并分别验证。
   - `SpireObsBridge.EnsureObsHooksInstalled()` 与 `RegisterRunContextProvider()` 必须保持双开幂等；`RunContext` 按 `RunState` 共享 `DrawPileKnowledge`；`HudExtensionRegistry` 供插件无冲突挂载至主 Mod 面板，不得破坏独立运行体验。
4. **上游 `spire-advisor` 最小化复用（0 漂移）**
   - 复用 `third_party/spire-advisor` 严格遵循优先级：**`.csproj` 直接链接编译 > 代码生成（`codegen_ux_guard.py`） > 编译期精确锚点补丁（`UpstreamPatch.targets` + `upstream_patches.xml`，辅助逻辑放 `Support/`） > 本地覆写**；严禁为微小改动整份拷贝上游文件。
   - 上游 `HostSrc/` 全部 `.cs` 文件须 100% 纳入受控清单（直链 / 补丁 / `ignored_hostsrc_files`），并与本地覆写及 `server/ux_guard.py` 一起记录在 `schemas/spirenet/spire_advisor_sync.json`；改动后必须通过 `python3 scripts/sync_spire_advisor.py --check` 校验 0 漂移。
5. **共享玩家说明书数据源**
   - `site/shared/` 存放 `sts2-ai` 与 `sts2-ai-teammate` 共同复用的通用玩家手册页面、样式与预览图，经 `scripts/mkdocs_shared_docs.py` hook 在构建期叠加到各下游仓库的 `site/docs/` 之下（本地同名文件优先）；修改通用玩家教程（安装、按键、HUD、收益数字、联机、胜率、FAQ）应直接改 `site/shared/`，不要在下游复制副本。
6. **文档与代码同步 & 原子化提交**
   - 改动架构、公开 API、同步工具或共享文档结构时，在同一任务中更新 `README.md` 与 `AGENTS.md`；每次提交只包含一个逻辑完整、可独立回滚的变更。

### 核心验证命令

```bash
# 纯 .NET 9 核心单元测试（仓库根目录，无需游戏 DLL）
dotnet run --project tests/Sts2Rl.Core.Tests/Sts2Rl.Core.Tests.csproj -c Release

# 上游 spire-advisor 同步与锚点完整性校验（仓库根目录）
python3 scripts/sync_spire_advisor.py --check

# 跨 Mod（AutoPlay + Teammate）契约与静态 API 表面校验（本机有游戏 DLL 时可加 --build）
python3 scripts/check_cross_mod_compat.py
```

---

## 第 1 层：按任务路由（Task Routing）

仅根据当前任务阅读对应入口，无需通读全仓：

| 任务领域 | 关注目录 / 核心入口 | 修改前必读（第 2 层） | 最小验证范围 |
|---|---|---|---|
| **纯 .NET 9 推理引擎 / 守卫逻辑** | `src/Sts2Rl.Inference/`（`SpireNet/`、`TensorOps.cs`、`CharacterModelResolver.cs`、`ActionQueueActivityClassifier.cs`、`CoopYieldGuard.cs`、`SaveLoadGuard.cs`、`ActionStabilityGuard.cs`、`PlayerUxGuard.cs`、`PotionDiscardGuard.cs`、`UxGuardTables.g.cs`、`HudPreferences.cs`、`HudStrings.cs`） | 下游 `sts2-ai/python/tests/test_spirenet_parity.py`（若动算子/权重格式） | `dotnet run --project tests/Sts2Rl.Core.Tests/Sts2Rl.Core.Tests.csproj -c Release` + 下游 `Sts2Rl.Tests` |
| **游戏观测 / 决策扫描 / 共享 HUD 主题** | `src/Sts2Rl.SpireObs/`（`Decisions/Scanner.cs`、`Decisions/Rooms.cs`、`Support/SpireAdvisorShims.cs`、`Support/SpireUxBanHelper.cs`、`Ui/HudTheme.cs`、`Ui/InkFrame.cs`、`Ui/HudExtensionRegistry.cs`、`UpstreamPatch.targets`、`upstream_patches.xml`）、`third_party/spire-advisor/` | `schemas/spirenet/spire_advisor_sync.json` | `python3 scripts/sync_spire_advisor.py --check` + 在下游执行 `package_player_mod.py` / `package_mod.py` 实编译与 PE 自检 |
| **代码生成 / 上游同步脚本 / PE 审计** | `python/sts2_export/`（`codegen_snm_loader.py`、`codegen_ux_guard.py`）、`scripts/sync_spire_advisor.py`、`src/Sts2Rl.PeAudit/`、`tools/Publicizer/` | `schemas/spirenet/spire_advisor_sync.json` | `python3 scripts/sync_spire_advisor.py --check` + 下游 `pytest tests/test_ux_guard_sync.py` |
| **共享玩家说明书页面与 Hook** | `site/shared/`（中英双语通用手册、`stylesheets/extra.css`、`assets/preview.png`）、`scripts/mkdocs_shared_docs.py` | 下游两仓 `mkdocs.yml`（确认导航路径一致） | 在下游 `sts2-ai` 与 `sts2-ai-teammate` 均通过 `mkdocs build --strict`（`sts2-ai` 另加 `sync_docs_site.py --check`） |

---

## 第 2 层：按需深读指引（On-Demand Deep Context）

只有在触及以下边界时，才加载对应深层信息：

- **查 `sts2.dll` API 与引擎边界**：核对游戏程序集元数据或反编译源码，切勿凭方法名臆测。例如：`ActChangeSynchronizer.IsWaitingForOtherPlayers()` 源码只检查其他座位是否未就绪、**不检查本机座位是否就绪**，因此在 `Scanner.cs` 中必须经 `ActionQueueActivityClassifier.IsWaitingForActChangeTeammates()` 校验 `_readyPlayers[localSeat]` 后再等待。
- **同步 `third_party/spire-advisor` 上游更新**：依次运行 `python3 scripts/sync_spire_advisor.py --update [--ref <tag>]` → `--diff` 审查本地覆写与 `ux_guard.py` → 修复补丁锚点或补充 `HostSrc` 清单 → `--ack` 刷新基线 → 下游验证编译、单测与 PE 合规。
- **发布变更到下游**：详见 `docs/CROSS_MOD_COMPAT.md`。本仓推送 `main`（`downstream-compat` CI 全绿）后，分别在 `sts2-ai` 和 `sts2-ai-teammate` 更新 `third_party/sts2-ai-core` 子模块指针，并在发版前执行 `python scripts/check_teammate_compat.py --strict-submodule --build` 验证双仓联合编译与 PE 合规。
