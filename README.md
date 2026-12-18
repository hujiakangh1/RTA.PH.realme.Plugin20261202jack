# 菲律宾 realme 金蝶 BOS 业务插件

`RTA.PH.realme.Plugin20261202jack` 是面向菲律宾 realme 业务的金蝶云星空（K3Cloud）BOS 插件类库，主要用于生成客户对账单（SOA，Statement of Account）、计算应收账龄、处理 Sell-thru 补录，以及维护和查询 IMEI／序列号的 Latest DT 信息。

项目使用 C# 和 .NET Framework 4.8，编译输出 DLL，由金蝶业务平台加载运行。运行时依赖目标账套的表单元数据、自定义字段和业务数据。

> 本说明对应当前源码。源码中部分扩展仍标有待业务确认或待测试，提交代码不代表已经在金蝶环境部署或通过业务验收；实际功能需结合部署的 DLL、数据库结构与 BOS 注册配置确认。

## 功能用途

### 1. 单张 SOA：查询客户往来与应收账龄

实现文件：`SOASGBillEditNew.cs`。

在 SOA 单据点击加载按钮后，根据客户、币别、起止日期和选项，读取应收单、其他应收单、收款单、退款单及核销记录，生成期初余额、往来明细和账龄汇总，供财务对账与查看客户未结余额。

- 支持单一币别，以及币别编码为 `All` 的多币别展示；账龄汇总在 `All` 模式下使用本位币余额。
- 支持包含未审核数据、收退款数据、期初余额明细和核销明细等选项。
- 支持按单据日期或到期日计算账龄，也支持按天或按月分段。
- 输出 Current、1–30、31–60、61–90、91–120、Over 120 六个账龄区间；未结余额为六个区间之和。
- 按天计算时，上述区间分别对应不超过 0 天、1–30 天、31–60 天、61–90 天、91–120 天、121 天及以上；按月计算时对应月差不超过 0、1、2、3、4、5 及以上。

**特定组织的负数应收规则：**当 SOA 创建组织的编码以 `1` 开头时，原始应收金额为负数且账龄达到 91 天及以上（按月模式为月差 4 及以上）的应收记录，会在生成期初余额、往来明细、合计、账龄和未结余额之前统一排除。核销明细按源单及收款计划行匹配排除，保留同单未过期的计划。判断负数使用应收单原始金额，而不是剩余余额；原始业务单据不会被修改。

### 2. 批量 SOA：按客户和币别生成对账单

实现文件：`BatchSOASGEditNew.cs`。

在批量生成界面选择多个客户、币别和查询选项后，程序预先读取往来数据，再逐个客户和币别调用本程序集中的 `SOASGBillEditNew.CreateObj`，生成并保存 `RTA_SOABILL` 单据。生成结果通过批次标记显示在界面列表中。

- 单张和批量 SOA 共用明细及账龄计算逻辑。
- 批量表单若没有账龄日期依据字段，默认按到期日计算。
- 生成条件为过滤后的应收、其他应收及按选项纳入的收退款记录净余额不为零；正数和负数净余额均生成，净额为零时不生成。
- 单币别按原币余额判断，`All` 按本位币余额判断；计算沿用账龄逐行截取两位小数的口径。混选 `All` 与具体币别时，各张 SOA 分别按自己的币别筛选。
- 批次标记用于筛选本次生成结果；当前按钮流程未调用已有的 `CheckExisting` 方法进行重复生成拦截。

### 3. 直接调拨：维护 IMEI 主档

实现文件：`AuditDTUpdateIMEISvc.cs`。

插件在操作事务执行后处理本单关联的序列号，主要覆盖以下业务：

| 单据／场景 | 处理内容 |
| --- | --- |
| `DTR-ST`、`SD-ST` | 重新计算符合条件的最新 DT，更新主档对应的客户、创建时间和单据日期 |
| 审核 | 将本单纳入候选；没有符合条件的候选时保留原主档值 |
| 反审核 | 排除本单，回退到其他符合条件的 DT；符合清理条件且无候选时清空相关值 |
| `SC-ST`，非反审核操作 | 更新主档的 `F_PARV_LatestSTTo` |
| 非反审核操作 | 根据本单更新主档的目标库存状态 `F_RTA_DESTSTOCKSTATUSID` |

Latest DT 候选要求调入、调出货主均为客户，单据已审核（审核操作另纳入本单），且创建时间晚于主档的 Latest SD 时间。主档还需具备有效的 Latest SD 客户和时间。候选按单据日期、创建时间、单据 ID 依次倒序取第一条；单据日期优先使用 `F_ZOZH_Date_i85`，为空时使用 `FDATE`。

Latest DT 对应写入字段为 `F_RTA_FIRSTDTTO`、`F_RTA_FirstDTToTime` 和 `F_RTA_LatestDTDocDate`。源码内包含固定单据类型 ID，迁移账套时需核对其映射。

`SD-ST` 仅在库存组织编码 `100`、`107`、`110` 范围内刷新 Latest DT，并对候选记录应用相同组织限制。

### 4. Sell-thru 补录与共享 Latest DT 刷新

- `STBackfillEditPlugin.cs`：按调入客户过滤可选仓库，客户变更时清空已选调入仓库。
- `STBackfillValidateSvc.cs`：在保存、提交、审核和批改等操作中执行自动填充与校验，按 S/N 和可选物料编码解析序列号、识别客户和关联单据，校验重复记录、客户分组及 Sell-thru 日期。包含 Correction 更正补录和组织 107 无 Latest SD 的特殊路径；部分规则在源码中仍标为待业务确认，应按对应需求完成验收。
- `STBackfillRefreshSvc.cs`：在审核、反审核、作废、反作废以及已审核单据保存后刷新 Latest DT。
- `LatestDTRefresher.cs`：从直接调拨和补录单中共同选择最新记录，更新主档，并在独立表 `ZOZH_T_SNLATESTDT` 维护来源类型、来源单号及 Reference No.。该类是共享服务，不单独注册为 BOS 插件。
- `AuditDTUpdateIMEISvcTest.cs`：标为 `TEST v2` 的实际操作服务插件，调用共享刷新逻辑，支持直接调拨审核、反审核和已审核单据保存。它不是自动化测试；与原版 `AuditDTUpdateIMEISvc` 是不同实现，部署时需明确选择，避免在同一操作上重复启用。

共享刷新中的直接调拨 Reference No. 表达式目前为 `NULL` 占位，需在目标字段确定后配置。最新源码允许没有 Latest SD 的序列号参与 DT 刷新，该扩展仍标有待业务确认，历史单据不会因上传代码而自动重算。

### 5. 串号查询扩展

`realmePHCorssQuery.cs` 基于金蝶 `SnCrossQuery` 增加 Latest DT 来源类型、来源单号、Reference No.、最新库存状态和状态来源。最新有效来源为补录单且填有库存状态时显示补录状态，否则使用原库存状态；Latest DT To 被清空后，补录来源展示随之失效。

## 仓库结构

```text
├── RTA.PH.realme.Plugin20261202jack.sln     # Visual Studio 解决方案
├── RTA.PH.realme.Plugin20261202jack.csproj  # .NET Framework 类库项目
├── SOASGBillEditNew.cs                     # 单张 SOA、明细查询与账龄计算
├── BatchSOASGEditNew.cs                    # 批量生成 SOA
├── AuditDTUpdateIMEISvc.cs                 # 直接调拨后更新序列号主档
├── AuditDTUpdateIMEISvcTest.cs             # TEST v2 操作插件，支持补录候选
├── LatestDTRefresher.cs                    # DT 与补录共用的 Latest DT 刷新
├── STBackfillEditPlugin.cs                # 补录表单仓库过滤
├── STBackfillValidateSvc.cs               # 补录自动填充与业务校验
├── STBackfillRefreshSvc.cs                # 补录操作后刷新主档
├── realmePHCorssQuery.cs                  # 串号报表来源和状态扩展
├── SOA.html                               # SOA 表结构及字段说明
├── Properties/AssemblyInfo.cs             # 程序集信息
├── tests/                                 # SOA 回归测试与验收说明
└── refs/                                  # 金蝶与业务插件引用 DLL
```

`SOA.html` 是字段结构参考文档，不是可导入的 BOS 表单安装包。

## 开发与编译

准备 Windows、支持该项目的 Visual Studio／MSBuild，以及 .NET Framework 4.8 开发工具和目标框架引用程序集。项目采用传统 `.csproj` 格式，新增 C# 文件需要加入 `<Compile Include="..." />`。

主要业务依赖如下，默认从 `refs/` 引用，需与目标金蝶环境兼容：

- `Kingdee.BOS.dll`
- `Kingdee.BOS.App.dll`
- `Kingdee.BOS.Contracts.dll`
- `Kingdee.BOS.Core.dll`
- `Kingdee.BOS.DataEntity.dll`
- `Kingdee.BOS.ServiceHelper.dll`
- `Kingdee.K3.SCM.App.Stock.Report.dll`
- `RTA.Common.dll`
- `RTA.realmePH.API.PlugInzqw261008.dll`

旧版业务程序集提供 `AbstractRTABillPlugIn` 基类，通过 `RealmePHLegacy` 引用别名使用；部署时仍需保留兼容的旧版依赖。

在 Visual Studio 中打开解决方案，选择 `Release / Any CPU` 后生成。也可在 Visual Studio Developer PowerShell 中进入项目目录执行：

```powershell
MSBuild.exe .\RTA.PH.realme.Plugin20261202jack.sln /t:Rebuild /p:Configuration=Release /p:Platform=AnyCPU /warnAsError
```

需要从其他目录引用原有依赖时，可覆盖项目属性，例如将下列占位路径替换为实际位置。新增的 `Kingdee.BOS.App`、`Kingdee.BOS.Contracts` 和 `Kingdee.K3.SCM.App.Stock.Report` 引用仍使用项目内 `refs/` 相对路径：

```powershell
MSBuild.exe .\RTA.PH.realme.Plugin20261202jack.csproj /t:Rebuild /p:Configuration=Release /p:KingdeeReferenceDir="D:\KingdeeRefs" /p:RealmePHPluginPath="D:\KingdeeRefs\RTA.realmePH.API.PlugInzqw261008.dll"
```

输出文件为 `bin/Release/RTA.PH.realme.Plugin20261202jack.dll`。原有业务 DLL 引用设为 `Private=False`，新增三个引用未显式设置此属性；部署时仍应核对目标运行环境的依赖版本。

## BOS 注册与使用

以下类型均来自程序集 `RTA.PH.realme.Plugin20261202jack`：

| 注册位置 | 插件完整类名 | 插件类型 |
| --- | --- | --- |
| 单张 SOA 表单 `RTA_SOABILL` | `RTA.realmePH.API.PlugIn.realmePH.SOASGBillEditNew` | 单据表单插件 |
| 批量 SOA 动态表单 | `RTA.realmePH.API.PlugIn.realmePH.BatchSOASGEditNew` | 动态表单插件 |
| 直接调拨单的审核、反审核等需要刷新主档的操作 | `RTA.PH.realme.PlugIn.AuditDTUpdateIMEISvc` | 操作服务插件 |
| 直接调拨单审核、反审核、保存；启用补录联动的 v2 方案 | `RTA.PH.realme.PlugIn.AuditDTUpdateIMEISvcTest` | 操作服务插件，与原版择一 |
| Sell-thru 补录单 `ZOZH_STBackfill` | `RTA.PH.realme.PlugIn.STBackfillEditPlugin` | 单据表单插件 |
| 补录单保存、提交、审核、批改 | `RTA.PH.realme.PlugIn.STBackfillValidateSvc` | 操作服务插件 |
| 补录单保存、审核、反审核、作废、反作废 | `RTA.PH.realme.PlugIn.STBackfillRefreshSvc` | 操作服务插件 |
| 扩展序列号串号查询报表 | `RTA.PH.realme.PlugIn.realmePHCorssQuery` | 报表取数插件 |

SOA 加载／生成按钮标识为 `F_RTA_Button`。批量表单还依赖客户、币别、日期选项及结果面板等自定义控件；仓库没有提供完整表单元数据包，需使用目标账套已有配置。

补录与串号扩展依赖 `ZOZH_T_STBACKFILL`、`ZOZH_T_STBACKFILLENTRY`、`ZOZH_T_SNLATESTDT` 及相应自定义字段、辅助资料和报表列。本仓库不包含这些对象的完整安装或迁移脚本，编译 DLL 不会自动创建它们。以实际执行 SQL 为准，来源信息写在独立表而非序列号主档新增列。

部署前核对目标账套表单、字段和依赖版本，备份现有 DLL 与插件注册配置，再按现场发布流程将程序集放入 K3Cloud 站点程序集目录（通常为 `WebSite\Bin`），完成相应 BOS 注册及生效操作。单张与批量 SOA 分别注册到各自表单；更新单张插件不会自动切换批量表单的插件绑定。

直接调拨插件将处理结果和异常写入日志。源码默认日志根目录为 `C:\Program Files (x86)\Kingdee\K3Cloud\WebSite`，文件位于 `App_Data\Log\yyyy-MM-dd\直接调拨单审核更新序列号主档.log`。若站点安装位置不同，需要调整该配置。异常会被捕获并记录，因此操作完成后仍需核对日志与主档结果。

## 验证建议

在项目目录运行现有 SOA 回归测试：

```powershell
.\tests\Run-SoaRegression.ps1
```

脚本会以警告视为错误的设置重新编译 Release，并运行九组 SOA 测试，不连接金蝶或保存业务单据。详细范围与现场验收步骤见 `tests/README.md`；这套测试不覆盖补录校验 SQL、主档实际更新或报表运行。

- 用相同客户、币别、日期和选项比较单张与批量 SOA 的明细、账龄与未结余额。
- 覆盖组织编码以 `1` 开头及其他组织、正负应收、90／91 天边界、按天／按月、单据日期／到期日和 `All` 币别。
- 验证批量生成条件及重复点击的结果，核对保存的 SOA 与批次列表。
- 用测试单据验证 DTR-ST／SD-ST 审核、反审核回退及无候选清理，并核对 SC-ST 和库存状态更新。

编译通过仅说明代码能够生成程序集；目标账套的依赖加载、插件绑定及实际业务结果需要在金蝶环境中单独验证。
