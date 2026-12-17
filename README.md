# 菲律宾 realme 金蝶 BOS 业务插件

`RTA.PH.realme.Plugin20261202jack` 是面向菲律宾 realme 业务的金蝶云星空（K3Cloud）BOS 插件类库，主要用于生成客户对账单（SOA，Statement of Account）、计算应收账龄，以及在直接调拨操作后维护 IMEI／序列号主档信息。

项目使用 C# 和 .NET Framework 4.8，编译输出 DLL，由金蝶业务平台加载运行。运行时依赖目标账套的表单元数据、自定义字段和业务数据。

> 本说明对应仓库已提交的三个业务插件，代码基线为 `071b25e`。本地尚未提交的扩展文件和规则调整不属于该基线；实际部署功能需结合部署的 DLL 与 BOS 注册配置确认。

## 功能用途

### 1. 单张 SOA：查询客户往来与应收账龄

实现文件：`SOASGBillEditNew.cs`。

在 SOA 单据点击加载按钮后，根据客户、币别、起止日期和选项，读取应收单、其他应收单、收款单、退款单及核销记录，生成期初余额、往来明细和账龄汇总，供财务对账与查看客户未结余额。

- 支持单一币别，以及币别编码为 `All` 的多币别展示；账龄汇总在 `All` 模式下使用本位币余额。
- 支持包含未审核数据、收退款数据、期初余额明细和核销明细等选项。
- 支持按单据日期或到期日计算账龄，也支持按天或按月分段。
- 输出 Current、1–30、31–60、61–90、91–120、Over 120 六个账龄区间；未结余额为六个区间之和。
- 按天计算时，上述区间分别对应不超过 0 天、1–30 天、31–60 天、61–90 天、91–120 天、121 天及以上；按月计算时对应月差不超过 0、1、2、3、4、5 及以上。

**特定组织的负数应收规则：**当 SOA 创建组织的编码以 `1` 开头时，原始应收金额为负数且账龄达到 91 天及以上（按月模式为月差 4 及以上）的应收单，不计入账龄和未结余额。判断负数使用应收单原始金额，而不是剩余余额。该基线中的过滤位于账龄计算阶段，并不表示这些记录已经从 SOA 往来明细中删除。

### 2. 批量 SOA：按客户和币别生成对账单

实现文件：`BatchSOASGEditNew.cs`。

在批量生成界面选择多个客户、币别和查询选项后，程序预先读取往来数据，再逐个客户和币别调用本程序集中的 `SOASGBillEditNew.CreateObj`，生成并保存 `RTA_SOABILL` 单据。生成结果通过批次标记显示在界面列表中。

- 单张和批量 SOA 共用明细及账龄计算逻辑。
- 批量表单若没有账龄日期依据字段，默认按到期日计算。
- 当前基线的生成条件为：存在其他应收记录，或应收记录的 `FBalanceAmt` 合计大于零，或在包含收退款的选项下存在收款／退款记录。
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

## 仓库结构

```text
├── RTA.PH.realme.Plugin20261202jack.sln     # Visual Studio 解决方案
├── RTA.PH.realme.Plugin20261202jack.csproj  # .NET Framework 类库项目
├── SOASGBillEditNew.cs                     # 单张 SOA、明细查询与账龄计算
├── BatchSOASGEditNew.cs                    # 批量生成 SOA
├── AuditDTUpdateIMEISvc.cs                 # 直接调拨后更新序列号主档
├── SOA.html                               # SOA 表结构及字段说明
├── Properties/AssemblyInfo.cs             # 程序集信息
└── refs/                                  # 金蝶与业务插件引用 DLL
```

`SOA.html` 是字段结构参考文档，不是可导入的 BOS 表单安装包。

## 开发与编译

准备 Windows、支持该项目的 Visual Studio／MSBuild，以及 .NET Framework 4.8 开发工具和目标框架引用程序集。项目采用传统 `.csproj` 格式，新增 C# 文件需要加入 `<Compile Include="..." />`。

主要业务依赖如下，默认从 `refs/` 引用，需与目标金蝶环境兼容：

- `Kingdee.BOS.dll`
- `Kingdee.BOS.Core.dll`
- `Kingdee.BOS.DataEntity.dll`
- `Kingdee.BOS.ServiceHelper.dll`
- `RTA.Common.dll`
- `RTA.realmePH.API.PlugInzqw261008.dll`

旧版业务程序集提供 `AbstractRTABillPlugIn` 基类，通过 `RealmePHLegacy` 引用别名使用；部署时仍需保留兼容的旧版依赖。

在 Visual Studio 中打开解决方案，选择 `Release / Any CPU` 后生成。也可在 Visual Studio Developer PowerShell 中进入项目目录执行：

```powershell
MSBuild.exe .\RTA.PH.realme.Plugin20261202jack.sln /t:Rebuild /p:Configuration=Release /p:Platform=AnyCPU /warnAsError
```

需要从其他目录引用依赖时，可覆盖项目属性，例如将下列占位路径替换为实际位置：

```powershell
MSBuild.exe .\RTA.PH.realme.Plugin20261202jack.csproj /t:Rebuild /p:Configuration=Release /p:KingdeeReferenceDir="D:\KingdeeRefs" /p:RealmePHPluginPath="D:\KingdeeRefs\RTA.realmePH.API.PlugInzqw261008.dll"
```

输出文件为 `bin/Release/RTA.PH.realme.Plugin20261202jack.dll`。该代码基线的业务 DLL 引用设为 `Private=False`，因此需要由目标运行环境提供这些依赖。

## BOS 注册与使用

以下三个类型均来自程序集 `RTA.PH.realme.Plugin20261202jack`：

| 注册位置 | 插件完整类名 | 插件类型 |
| --- | --- | --- |
| 单张 SOA 表单 `RTA_SOABILL` | `RTA.realmePH.API.PlugIn.realmePH.SOASGBillEditNew` | 单据表单插件 |
| 批量 SOA 动态表单 | `RTA.realmePH.API.PlugIn.realmePH.BatchSOASGEditNew` | 动态表单插件 |
| 直接调拨单的审核、反审核等需要刷新主档的操作 | `RTA.PH.realme.PlugIn.AuditDTUpdateIMEISvc` | 操作服务插件 |

SOA 加载／生成按钮标识为 `F_RTA_Button`。批量表单还依赖客户、币别、日期选项及结果面板等自定义控件；仓库没有提供完整表单元数据包，需使用目标账套已有配置。

部署前核对目标账套表单、字段和依赖版本，备份现有 DLL 与插件注册配置，再按现场发布流程将程序集放入 K3Cloud 站点程序集目录（通常为 `WebSite\Bin`），完成相应 BOS 注册及生效操作。单张与批量 SOA 分别注册到各自表单；更新单张插件不会自动切换批量表单的插件绑定。

直接调拨插件将处理结果和异常写入日志。源码默认日志根目录为 `C:\Program Files (x86)\Kingdee\K3Cloud\WebSite`，文件位于 `App_Data\Log\yyyy-MM-dd\直接调拨单审核更新序列号主档.log`。若站点安装位置不同，需要调整该配置。异常会被捕获并记录，因此操作完成后仍需核对日志与主档结果。

## 验证建议

- 用相同客户、币别、日期和选项比较单张与批量 SOA 的明细、账龄与未结余额。
- 覆盖组织编码以 `1` 开头及其他组织、正负应收、90／91 天边界、按天／按月、单据日期／到期日和 `All` 币别。
- 验证批量生成条件及重复点击的结果，核对保存的 SOA 与批次列表。
- 用测试单据验证 DTR-ST／SD-ST 审核、反审核回退及无候选清理，并核对 SC-ST 和库存状态更新。

编译通过仅说明代码能够生成程序集；目标账套的依赖加载、插件绑定及实际业务结果需要在金蝶环境中单独验证。
