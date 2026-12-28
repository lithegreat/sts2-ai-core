# 跨 Mod 兼容性架构与校验指南（`Sts2AiAutoPlay` × `Sts2AiTeammate`）

本文档说明共享核心 `lithegreat/sts2-ai-core` 与两个下游 Mod（宿主 `lithegreat/sts2-ai` / `Sts2AiAutoPlay`、插件 `lithegreat/sts2-ai-teammate` / `Sts2AiTeammate`）之间的二进制 ABI、运行时共装隔离与三仓自动联检机制。

---

## 一、三仓关系与单一事实源

```text
                    lithegreat/sts2-ai-core (共享核心子模块)
                    ├── Sts2Rl.Inference.dll  (CoreApiVersion / SharedModContract / SharedSnmModelCache / SpireNet)
                    ├── Sts2Rl.SpireObs.dll   (SpireObsBridge / RunContext / HudExtensionRegistry / HudTheme)
                    ├── Sts2Rl.PeAudit        (Steam Workshop 规则 1–5 PE 自检)
                    └── scripts/check_cross_mod_compat.py  (三仓统一兼容校验)
                             ▲                                    ▲
                随包分发核心 DLL（Private=true）         编译期仅引用（Private=false，零重复 DLL）
                             │                                    │
            lithegreat/sts2-ai (Sts2AiAutoPlay)   ◄── dependencies ──  lithegreat/sts2-ai-teammate (Sts2AiTeammate)
            (宿主 HUD + 词表 + COOP.snm 模型)       (共享内存模型 + 嵌入式 HUD 扩展 + 虚拟 AI 队友)
```

核心设计原则：**把跨 Mod 的所有共享符号、常量、内存状态和校验逻辑都收口在 `sts2-ai-core`**，让破坏兼容的改动在编译期、单测期或三仓 CI 中第一时间失败，而不是留到玩家联机时才暴露。

---

## 二、让兼容更难被破坏的 6 项结构性保障

| 机制 | 位置 | 解决的隐患 |
|---|---|---|
| **`SharedModContract`** | `src/Sts2Rl.Inference/SharedModContract.cs` | 集中定义 `AutoPlayModId`、`TeammateModId`、`SharedObsHarmonyId`、共享词表/本地化路径与 `DefaultCatalogHash`，杜绝两边手写魔法字符串漂移。 |
| **`CoreApiVersion`** | `src/Sts2Rl.Inference/CoreApiVersion.cs` | 显式语义化核心 ABI 版本（`Major` / `Minor` + `Supports(requiredMajor, minMinor)`）。插件在 `Init()` 主动校验主/次版本，不兼容时明确报错而不中途崩溃。 |
| **`SharedSnmModelCache`** | `src/Sts2Rl.Inference/SpireNet/SharedSnmModelCache.cs` | 进程级线程安全只读模型缓存 + 轻量 `TryPeekHeader` 文件头探测。双方用规范键 `MakeKey("Sts2AiAutoPlay", false, "models/COOP.snm")` 共享同一份内存中的 `SpireNetModel` 实例，免去 ~40 MB 重复内存与重复加载耗时。 |
| **同局共享 `DrawPileKnowledge`** | `src/Sts2Rl.SpireObs/Shim/RunContext.cs` | 通过 `ConditionalWeakTable<RunState, DrawPileKnowledge>` 按 `RunState` 实例共享公开抽牌堆追踪，确保 `DrawKnowledgeTracker` 的更新对双开的两个 Mod 实时一致，换局/读档自动切换新表。 |
| **双开幂等与异常隔离** | `SpireAdvisorShims.cs`、`HudExtensionRegistry.cs` | `SpireObsBridge.EnsureObsHooksInstalled()` 保证 Harmony 钩子全进程只装一次；`RegisterRunContextProvider()` 与 `ResolveRunContext()` 多提供者组合且隔离异常；`HudExtensionRegistry.Changed` 及宿主 `AiModOverlay` 对所有扩展回调做 `try/catch` 隔离与同 `Id` 热替换清理。 |
| **反射 ABI 契约单测** | `tests/Sts2Rl.Core.Tests/Program.cs` | `TestCrossModPublicAbiContract` 通过反射锁定跨 Mod 公共方法签名，任何误删或破坏性改签名在单测阶段直接红灯。 |

---

## 三、修改公共 API 必须遵守的演进规则

1. **只增不删、只扩不改（Additive-only）**：
   - 禁止删除或重命名被下游消费的 `public` 类型、方法、属性或事件；
   - 禁止直接给现有方法追加带默认值的可选参数（C# 默认参数编译期嵌入调用方，会导致旧编译的另一方抛出 `MissingMethodException`），应改用**新增重载方法**；
   - 在 `IHostHudExtension` 等接口新增成员时，必须提供**默认接口实现**（如 `void OnHostCompactChanged(bool compact) { }`）；
   - `record` / `struct` 主构造函数参数顺序不可破坏性调整。
2. **版本递增约定**：
   - 向后兼容的新增公开 API：递增 `CoreApiVersion.Minor`（如 `1.1` → `1.2`），并在使用新 API 的插件中更新 `CoreApiVersion.Supports(1, 2)` 与 `Sts2AiTeammate.json` 的 `dependencies[0].min_version`；
   - 确需破坏性变更：递增 `CoreApiVersion.Major`，并同步发布三个仓库的新版本。
3. **零重复分发核心 DLL**：
   - `Sts2AiAutoPlay`（宿主）负责打包并声明 `extra_dlls: ["Sts2Rl.Inference.dll", "Sts2Rl.SpireObs.dll"]`；
   - `Sts2AiTeammate`（插件）的 `.csproj` 必须对两者设置 `<Private>false</Private>`，打包输出中绝不允许出现这两份 DLL。

---

## 四、改任一仓库时的自动校验矩阵（本地 + CI）

统一校验入口为 `scripts/check_cross_mod_compat.py`（在 `sts2-ai` 中也可通过薄封装 `scripts/check_teammate_compat.py` 调用）。

### 校验内容

- **核心契约**：验证 `CoreApiVersion`、`SharedModContract`、`SharedSnmModelCache`、`IHostHudExtension`、`HudExtensionRegistry`、`SpireObsBridge`、`RunContext` 均完整导出；
- **清单与引用**：验证 `Sts2AiAutoPlay.json` 的 `extra_dlls`、`Sts2AiTeammate.json` 的 `dependencies.min_version <= 宿主版本`、`min_game_version` 一致、插件无重复 `extra_dlls` 且 `.csproj` 设置 `<Private>false</Private>`；
- **静态跨 Mod API 表面（无需游戏 DLL，纯 Linux CI 可跑）**：扫描两个 Mod 对 `CoreApiVersion` / `SharedModContract` / `SharedSnmModelCache` / `HudExtensionRegistry` / `SpireObsBridge` / `HudTheme` 的成员访问，确保每个符号都在 `sts2-ai-core` 中存在，且 `TeammateHudOverlay` 完整实现 `IHostHudExtension` 成员；
- **联合编译与双份 PE 审计（`--build`，本机有游戏 DLL 时）**：用同一份 `sts2-ai-core` 编译两个 Mod（插件输出至隔离临时目录），校验零共享 DLL 泄漏并对双端输出分别执行 `Sts2Rl.PeAudit` 规则 1–5 审计。

### 三仓对称 CI 门禁

| 修改仓库 | CI 自动执行的跨仓检查 |
|---|---|
| **`sts2-ai-core`** | `.github/workflows/ci.yml` 的 `downstream-compat` 作业自动检出 `lithegreat/sts2-ai` 与 `lithegreat/sts2-ai-teammate`，挂载本次提交的 core，运行 `check_cross_mod_compat.py` 并直接编译运行**两个下游仓库的纯 .NET 单元测试**（`Sts2Rl.Tests` + `Sts2AiTeammate.Tests`）。 |
| **`sts2-ai`（AutoPlay）** | `.github/workflows/ci.yml` 自动浅克隆 `lithegreat/sts2-ai-teammate`，运行 `python scripts/check_teammate_compat.py --teammate-repo _teammate_compat` 及 `Sts2Rl.Core.Tests` / `Sts2Rl.Tests`。 |
| **`sts2-ai-teammate`** | `.github/workflows/ci.yml` 自动浅克隆 `lithegreat/sts2-ai`，运行 `python3 third_party/sts2-ai-core/scripts/check_cross_mod_compat.py --core third_party/sts2-ai-core --autoplay _autoplay_compat --teammate . --no-auto-discover`；本地运行 `scripts/package_mod.py` 打包时也会自动执行该检查。 |

---

## 五、日常开发与发版验证命令

```bash
# 1. 在 sts2-ai-core 目录：纯 .NET 核心与 ABI 契约单测 + 静态跨 Mod 校验
dotnet run --project tests/Sts2Rl.Core.Tests/Sts2Rl.Core.Tests.csproj -c Release
python3 scripts/check_cross_mod_compat.py

# 2. 在 sts2-ai 目录：同时校验同级 sts2-ai-teammate、强制子模块一致并做联合编译 + 双份 PE 审计
python scripts/check_teammate_compat.py --strict-submodule --build

# 3. 在 sts2-ai-teammate 目录：纯 .NET 单测 + 打包（内置跨 Mod 契约检查与 PE 审计）
dotnet run --project tests/Sts2AiTeammate.Tests/Sts2AiTeammate.Tests.csproj -c Release
python3 scripts/package_mod.py --game-dir <游戏目录>
```

### 跨仓改动标准顺序

1. 先在 `sts2-ai-core` 完成修改、通过 `Sts2Rl.Core.Tests` 并推送 `main`（确认 `downstream-compat` CI 通过）；
2. 在 `sts2-ai` 与 `sts2-ai-teammate` 中同步将 `third_party/sts2-ai-core` 子模块更新到同一提交；
3. 发版前运行 `python scripts/check_teammate_compat.py --strict-submodule --build`，确认双仓编译零警告、零重复 DLL、双份 PE 自检全过。
