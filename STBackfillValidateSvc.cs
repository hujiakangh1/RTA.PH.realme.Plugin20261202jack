using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using Kingdee.BOS;
using Kingdee.BOS.Core;
using Kingdee.BOS.Core.DynamicForm.PlugIn;
using Kingdee.BOS.Core.DynamicForm.PlugIn.Args;
using Kingdee.BOS.Core.Metadata;
using Kingdee.BOS.Core.Metadata.EntityElement;
using Kingdee.BOS.Core.Metadata.FieldElement;
using Kingdee.BOS.Core.Validation;
using Kingdee.BOS.Orm.DataEntity;
using Kingdee.BOS.ServiceHelper;
using Kingdee.BOS.Util;

namespace RTA.PH.realme.PlugIn
{
    /// <summary>
    /// Sell-thru 补录单(ZOZH_STBackfill)服务端填充 + 校验 V-01 ~ V-06(BRD v2.9 Part B / 附录 D)。
    ///
    /// 注册(操作服务插件):保存、提交、审核、批改。
    ///   保存:按 S/N 解析序列号,自动填充 物料 / 调出客户 / 调出仓库 / Store / 关联单据,然后全量校验。
    ///   提交、审核:重新计算并全量校验;已保存的调出客户或关联单号与当前计算结果不一致时,要求重新保存。
    ///   批改(及其他操作):只校验 V-06(Sell-thru Date 上下限)。
    ///
    /// 相对附录 D 的 BOS 设计改动(2026-12-07 定):
    ///   分录新增 F_ZOZH_SNNo(文本 100,引入用,必录)和 F_ZOZH_MatNo(文本 80,可选,重复 S/N 时用物料编码区分);
    ///   F_ZOZH_SerialId 改为锁定,由本插件按 SN 解析填入(测试库有 2,152 个 S/N 编号挂在不同物料下)。
    ///   F_ZOZH_RelFormId 下拉枚举值:SC = Stocktake(SC-ST),MD = Miscellaneous Delivery。
    ///   以上文本字段必须是普通文本,不要用多语言文本。
    ///
    /// 匹配规则(已与数据核对):
    ///   S/N:按编号匹配,只取 F_RTA_LatestSDTo > 0 的记录,有物料编码时再按物料筛,剩 1 条才通过(O-08)。
    ///   持有客户:Latest SD 之后、该单据之前最后一张已审核 DTR-ST/SD-ST 的调入货主;没有则为 Latest SD 客户。
    ///   盘点路径:Latest SD 之后第一张已审核 SC-ST,且其调出货主 = 当时的持有客户。
    ///   杂出路径:没有盘点时,Latest SD 之后第一张已审核、类型不在排除清单(辅助资料 ZOZH_BFEXMD)的杂出单,不限组织。
    ///   杂出路径调出仓库:经 DT 到达取该 DT 调入仓库;否则取 Latest SD 的 F_RTA_CUSTOMERWAREHOUSE(仓库客户须等于持有客户);
    ///     否则持有客户在组织 100 下唯一的未禁用仓库;否则留空(仅记录)。
    ///   V-06 下限:经 DT 到达取该 DT 的 Sell-thru Date(空则单据日期);否则 Latest SD 的 Sell-in Date(空则单据日期);
    ///     找不到 Latest SD 单据时取 F_RTA_LatestSDToTime 的日期。
    ///   "晚于 Latest SD" 一律用单据创建时间 > F_RTA_LatestSDToTime,与 AuditDTUpdateIMEISvc 口径一致。
    ///   V-03 补充:持有客户如果是经 SD-ST 到达(即已是 Dealer,已有 Sell-thru),拒绝。
    ///   V-04 补充(2026-12-07):调出客户的主分组(FPRIMARYGROUP)必须是 CUS.DST 或 CUS.SDST,否则拒绝。
    ///     用于拦住"已经 DTR-ST 到 Dealer、再从 Dealer 仓库盘点"的情况。
    ///   V-05 补充(2026-12-07):调入客户的主分组必须是 CUS.DLR、Store Dealer 或 CUS.SDST。
    ///
    /// 2026-12-11 Correction Backfill(UAT-023,业务 Lance 确认;见 claude/CR_Correction_Backfill.md):
    ///   表头新增复选框 F_ZOZH_IsCorrection。勾选时,用于在 K3 内纠正一笔录错的 Sell-thru(原 DT / SC-ST / MD 不动):
    ///   调出客户 = Latest SD 客户(F_RTA_LatestSDTo),忽略 Latest SD 之后的 DTR-ST / SD-ST;
    ///   关联单据 = Latest SD 之后第一张已审核 SC-ST(不要求其调出货主等于持有客户),没有则第一张不在排除清单的杂出;
    ///   调出仓库 = Latest SD 的客户仓库(仓库客户须等于 Latest SD 客户),否则该客户在组织 100 下唯一的未禁用仓库;
    ///   V-06 下限 = Latest SD 的 Sell-in Date;上限 = 关联单据日期;
    ///   另加 V-06C:Sell-thru Date 不得早于 Latest SD 之后最晚一张 DTR-ST / SD-ST 的 Sell-thru Date,
    ///     否则 Latest DT 仍取那张 DT,纠正不生效(业务确认这种情况不应放行)。
    ///   不做:V-03 的"已有 SD-ST 到达""调出客户已有后续 Sell-thru"两项。
    ///   保留:V-01、V-02、V-03 重复 IMEI / 已有其他补录单、V-04(检查 Latest SD 客户分组)、V-05、V-06。
    ///   Latest DT 计算(LatestDTRefresher)不变:按 Sell-thru Date 最晚者优先。
    ///
    /// 2026-12-15 UAT-026(待编译、待测试):V-04 增加例外客户 StbMeta.OutCustNumbers。
    ///   Siklab(CUS.DLR.SIKLAB)有自己的库存组织 107,按 BRD V-02 / AC-B17 是 Distributor,但客户主分组是 CUS.DLR,
    ///   被 2026-12-07 加的分组规则误拦。名单内客户按编码视为 Distributor,不改客户主数据。
    ///
    /// 2026-12-15 UAT-026 组织 107 无 Latest SD(待业务确认、待编译、待测试;见 claude/CR_UAT026_Org107_NoSD.md):
    ///   SN 没有 Latest SD、且组织 107 有已审核 SC-ST(调出货主为客户)时允许普通补录(Correction 不适用)。
    ///   持有客户 = SC-ST 之前最后一张 DTR-ST / SD-ST 的调入货主,没有则为该 SC-ST 的调出货主。
    ///   持有客户与调入客户相同(按编码比较)时,说明货由 Siklab 直接卖给该客户,调出客户取 CUS.DLR.SIKLAB,调出仓库留空;
    ///   否则调出客户 = 持有客户,照常检查 V-04。V-06 只有上限(盘点日期),没有到达日期可作下限。
    ///   Latest DT 写入依赖 LatestDTRefresher 的同日修改,两个类必须一起部署。
    ///
    /// 2026-12-16 UAT-026 追加(待编译、待测试):组织 107 无 Latest SD 且没有盘点时,也接受组织 107 已审核、货主为客户的杂出单。
    ///   持有客户 = 杂出单之前最后一张 DTR-ST / SD-ST 的调入货主,没有则为杂出单分录货主(FOWNERID);其余规则与盘点路径相同。
    ///   只有排除类型杂出的仍报 V-02;货主是组织(不是客户)的杂出单仍报 V-01。DW-ST 不参与判断。
    ///
    /// 2026-12-16 V-06 上限放宽(业务 Lance 确认;待编译、待测试):Sell-thru Date 最多可比关联单据日期晚
    ///   StbMeta.RelDateToleranceDays(30)天,普通补录和 Correction 相同;同时不得晚于服务器当天日期。下限和 V-06C 不变。
    ///
    /// 2026-12-17 UAT-033(业务 Lance 确认;待编译、待测试):有 Latest SD、且 Latest SD 之后没有已审核 DTR-ST / SD-ST 的普通补录,
    ///   V-06 不再限制 Sell-thru Date 比关联单据晚多少天。仍不得晚于当天,下限不变。
    ///   Correction、已有 DT、组织 107 无 Latest SD 的仍限 RelDateToleranceDays 天。
    ///
    /// 2026-12-17 撤销 GIFT-ST 路径(GT):2026-12-16 曾为 UAT-030 gift 增加,业务 Lance 2026-12-17 决定 gift 先开杂出单再补录,
    ///   走现有杂出路径。GIFT-ST 不再作为 V-02 依据。F_ZOZH_RelFormId 的枚举 GT 可保留,不再写入。
    ///
    /// 2026-12-16 UAT-031 MR-ADJ(待业务确认、待编译、待测试):没有 Latest SD 时增加路径 MR = 组织 107 已审核、货主为客户的
    ///   其他入库单,单据类型仅 ADJ-MR(库存调整入库,物料编码转换)。优先级最低:有盘点用盘点,有未排除的杂出用杂出;
    ///   存在排除类型杂出时不取 MR。货主 = 调入客户时调出客户取 CUS.DLR.SIKLAB,其余规则同组织 107 无 Latest SD 的杂出路径。
    ///   Correction 不适用。F_ZOZH_RelFormId 下拉要加枚举 MR。
    /// </summary>
    [HotUpdate]
    [Description("Sell-thru 补录单 保存/提交/审核/批改:自动填充 + 校验 V-01~V-06(含 Correction)")]
    public class STBackfillValidateSvc : AbstractOperationServicePlugIn
    {
        public override void OnPreparePropertys(PreparePropertysEventArgs e)
        {
            foreach (string k in StbMeta.FieldKeys) e.FieldKeys.Add(k);
        }

        public override void OnAddValidators(AddValidatorsEventArgs e)
        {
            string op = (this.FormOperation != null && this.FormOperation.Operation != null)
                ? this.FormOperation.Operation : "";
            StbMode mode;
            if (op.Equals("Save", StringComparison.OrdinalIgnoreCase)) mode = StbMode.Save;
            else if (op.Equals("Submit", StringComparison.OrdinalIgnoreCase)
                  || op.Equals("Audit", StringComparison.OrdinalIgnoreCase)) mode = StbMode.Full;
            else mode = StbMode.DateOnly;

            STBackfillValidator v = new STBackfillValidator(mode);
            v.EntityKey = "FBillHead";
            v.AlwaysValidate = true;
            e.Validators.Add(v);
        }
    }

    public enum StbMode { Save, Full, DateOnly }

    internal static class StbMeta
    {
        public const string EntryKey = "FEntity";
        public const string BillTypeSD = "63089c42702e1d";
        public const string CorrectionKey = "F_ZOZH_IsCorrection";

        // V-06 上限容差:Sell-thru Date 最多可比关联的 SC-ST / 杂出单日期晚多少天。有 Latest SD、没有 DT 的普通补录不适用(UAT-033)。
        public const int RelDateToleranceDays = 30;

        // 按客户主分组判断(T_BD_CUSTOMER.FPRIMARYGROUP → T_BD_CUSTOMERGROUP.FNUMBER),精确匹配,不区分大小写。
        // V-04:调出客户必须是 Distributor 或 Sub-distributor。
        public static readonly string[] OutCustGroups = { "CUS.DST", "CUS.SDST" };

        // V-04 例外:有自己库存组织的 Distributor,主分组不是 CUS.DST / CUS.SDST,按客户编码放行(UAT-026)。
        public static readonly string[] OutCustNumbers = { "CUS.DLR.SIKLAB" };

        public static bool IsOutCustAllowed(string custNo, string grp)
        {
            return InGroup(OutCustGroups, grp) || InGroup(OutCustNumbers, custNo);
        }

        // V-05:调入客户允许的分组。依据 2026-04~07 实际 DTR-ST / SC-ST 的调入方分布:
        // Dealer、Store Dealer(DealerStorelist)、Sub-distributor(Distributor → Sub-distributor 的 Sell-thru)。
        // "Store Dealer" 为分组编码,以查询结果为准,不一致时改这里。
        public static readonly string[] InCustGroups = { "CUS.DLR", "Store Dealer", "CUS.SDST" };

        public static bool InGroup(string[] groups, string grp)
        {
            grp = (grp ?? "").Trim();
            return groups.Any(g => string.Equals(g, grp, StringComparison.OrdinalIgnoreCase));
        }

        public static readonly string[] FieldKeys =
        {
            "FDocumentStatus", "F_ZOZH_SellThruDate", "F_ZOZH_InCustId", CorrectionKey,
            "F_ZOZH_SNNo", "F_ZOZH_MatNo", "F_ZOZH_SerialId", "F_ZOZH_MaterialId",
            "F_ZOZH_OutCustId", "F_ZOZH_OutStockId", "F_ZOZH_StoreCustId", "F_ZOZH_InStockId",
            "F_ZOZH_StockStatusId", "F_ZOZH_RelFormId", "F_ZOZH_RelBillNo", "F_ZOZH_RelBillId"
        };

        // {0} = VALUES 行:(RK, N'SN', N'MATNO', CURFID, CORR, INCUST)。STB_match_preview.sql 未包含 Correction 和 UAT-026 规则。
        // 2026-12-10:改为分步写临时表。原 CTE 写法在大库上会重复扫描序列号表(实测 6 个 IMEI 超过 2 小时)。
        // 每张大表只按本批 IMEI 的 FSERIALID 取一次,后续计算都在临时表上做;判断逻辑不变。
        // 2026-12-11:CORR = 1(Correction)时按类注释的 Correction 规则计算。
        public const string MatchSql = @"/*dialect*/
SET NOCOUNT ON;
IF OBJECT_ID('tempdb..#stb_r') IS NOT NULL DROP TABLE #stb_r;
IF OBJECT_ID('tempdb..#stb_cand') IS NOT NULL DROP TABLE #stb_cand;
IF OBJECT_ID('tempdb..#stb_u') IS NOT NULL DROP TABLE #stb_u;
IF OBJECT_ID('tempdb..#stb_sd') IS NOT NULL DROP TABLE #stb_sd;
IF OBJECT_ID('tempdb..#stb_dts') IS NOT NULL DROP TABLE #stb_dts;
IF OBJECT_ID('tempdb..#stb_sc') IS NOT NULL DROP TABLE #stb_sc;
IF OBJECT_ID('tempdb..#stb_md') IS NOT NULL DROP TABLE #stb_md;
CREATE TABLE #stb_r (RK INT NOT NULL PRIMARY KEY, SN NVARCHAR(100) NOT NULL, MATNO NVARCHAR(80) NOT NULL, CURFID BIGINT NOT NULL, CORR INT NOT NULL, INCUST BIGINT NOT NULL);
INSERT INTO #stb_r (RK, SN, MATNO, CURFID, CORR, INCUST) VALUES {0};
SELECT r.RK, r.CURFID, r.CORR, r.INCUST, m.FSERIALID, m.FMATERIALID, m.F_RTA_LatestSDTo AS SDCUST, m.F_RTA_LatestSDToTime AS SDTIME, 0 AS NOSD
INTO #stb_cand
FROM #stb_r r INNER JOIN T_BD_SERIALMASTER m ON m.FNUMBER = r.SN
WHERE m.F_RTA_LatestSDTo > 0 AND m.F_RTA_LatestSDToTime IS NOT NULL
  AND (r.MATNO = N'' OR EXISTS (SELECT 1 FROM T_BD_MATERIAL mt WHERE mt.FMATERIALID = m.FMATERIALID AND mt.FNUMBER = r.MATNO));
INSERT INTO #stb_cand (RK, CURFID, CORR, INCUST, FSERIALID, FMATERIALID, SDCUST, SDTIME, NOSD)
SELECT r.RK, r.CURFID, r.CORR, r.INCUST, m.FSERIALID, m.FMATERIALID, 0, '19000101', 1
FROM #stb_r r INNER JOIN T_BD_SERIALMASTER m ON m.FNUMBER = r.SN
WHERE r.CORR = 0 AND ISNULL(m.F_RTA_LatestSDTo, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM #stb_cand c WHERE c.RK = r.RK)
  AND (r.MATNO = N'' OR EXISTS (SELECT 1 FROM T_BD_MATERIAL mt WHERE mt.FMATERIALID = m.FMATERIALID AND mt.FNUMBER = r.MATNO))
  AND (EXISTS (SELECT 1 FROM T_STK_STKTRANSFERINSERIAL s
              INNER JOIN T_STK_STKTRANSFERINENTRY e ON e.FENTRYID = s.FENTRYID
              INNER JOIN T_STK_STKTRANSFERIN h ON h.FID = e.FID
              INNER JOIN T_ORG_ORGANIZATIONS o ON o.FORGID = h.FSTOCKORGID
              WHERE s.FSERIALID = m.FSERIALID AND h.FBILLTYPEID = '5d2c34c2298725' AND h.FDOCUMENTSTATUS = 'C'
                AND h.FOWNERTYPEOUTID = 'BD_Customer' AND o.FNUMBER = '107')
       OR EXISTS (SELECT 1 FROM T_STK_MISDELIVERYSERIAL s
              INNER JOIN T_STK_MISDELIVERYENTRY e ON e.FENTRYID = s.FENTRYID
              INNER JOIN T_STK_MISDELIVERY h ON h.FID = e.FID
              INNER JOIN T_ORG_ORGANIZATIONS o ON o.FORGID = h.FSTOCKORGID
              WHERE s.FSERIALID = m.FSERIALID AND h.FDOCUMENTSTATUS = 'C'
                AND e.FOWNERTYPEID = 'BD_Customer' AND o.FNUMBER = '107')
       OR EXISTS (SELECT 1 FROM T_STK_MISCELLANEOUSSERIAL s
              INNER JOIN T_STK_MISCELLANEOUSENTRY e ON e.FENTRYID = s.FENTRYID
              INNER JOIN T_STK_MISCELLANEOUS h ON h.FID = e.FID
              INNER JOIN T_BAS_BILLTYPE bt ON bt.FBILLTYPEID = h.FBILLTYPEID
              INNER JOIN T_ORG_ORGANIZATIONS o ON o.FORGID = h.FSTOCKORGID
              WHERE s.FSERIALID = m.FSERIALID AND h.FDOCUMENTSTATUS = 'C' AND bt.FNUMBER = 'ADJ-MR'
                AND e.FOWNERTYPEID = 'BD_Customer' AND o.FNUMBER = '107'));
SELECT c.* INTO #stb_u FROM #stb_cand c
WHERE (SELECT COUNT(*) FROM #stb_cand c2 WHERE c2.RK = c.RK) = 1;
SELECT u.RK, x.SELLIN, x.CWH
INTO #stb_sd
FROM #stb_u u
OUTER APPLY (SELECT TOP 1 CAST(ISNULL(h.F_ZOZH_DATE_DW0, h.FDATE) AS DATE) AS SELLIN, h.F_RTA_CUSTOMERWAREHOUSE AS CWH
             FROM T_SAL_OUTSTOCKSERIAL s
             INNER JOIN T_SAL_OUTSTOCKENTRY e ON e.FENTRYID = s.FENTRYID
             INNER JOIN T_SAL_OUTSTOCK h ON h.FID = e.FID
             WHERE s.FSERIALID = u.FSERIALID AND h.FDOCUMENTSTATUS = 'C' AND h.FCUSTOMERID = u.SDCUST
             ORDER BY h.FCREATEDATE DESC, h.FID DESC) x;
SELECT u.RK, h.FID, h.FBILLNO, h.FBILLTYPEID AS BT, h.FCREATEDATE, h.FDOCUMENTSTATUS,
       h.FOWNERTYPEINID, h.FOWNERTYPEOUTID,
       CAST(ISNULL(h.F_ZOZH_Date_i85, h.FDATE) AS DATE) AS STDATE, CAST(h.FDATE AS DATE) AS FDATE,
       e.FOWNEROUTID AS OUTCUST, e.FOWNERID AS INCUST, e.FSRCSTOCKID AS OUTSTOCK, e.FDESTSTOCKID AS INSTOCK
INTO #stb_dts
FROM #stb_u u
INNER JOIN T_STK_STKTRANSFERINSERIAL s ON s.FSERIALID = u.FSERIALID
INNER JOIN T_STK_STKTRANSFERINENTRY e ON e.FENTRYID = s.FENTRYID
INNER JOIN T_STK_STKTRANSFERIN h ON h.FID = e.FID
WHERE h.FBILLTYPEID IN ('5d2c3461298602', '63089c42702e1d', '5d2c34c2298725')
  AND h.FDOCUMENTSTATUS = 'C' AND h.FCREATEDATE > u.SDTIME;
SELECT d.RK, d.FID, d.FBILLNO, d.FDATE, d.FCREATEDATE, d.OUTCUST, d.OUTSTOCK, d.INCUST AS STORE
INTO #stb_sc
FROM #stb_dts d
WHERE d.BT = '5d2c34c2298725' AND d.FOWNERTYPEOUTID = 'BD_Customer';
DELETE FROM #stb_dts
WHERE BT = '5d2c34c2298725' OR FOWNERTYPEINID <> 'BD_Customer' OR FOWNERTYPEOUTID <> 'BD_Customer';
SELECT u.RK, h.FID, h.FBILLNO, CAST(h.FDATE AS DATE) AS FDATE, h.FCREATEDATE, bt.FNUMBER AS BTNO,
       CASE WHEN EXISTS (SELECT 1 FROM T_BAS_ASSISTANTDATAENTRY ae INNER JOIN T_BAS_ASSISTANTDATA a ON a.FID = ae.FID
                         WHERE a.FNUMBER = 'ZOZH_BFEXMD' AND ae.FFORBIDSTATUS = 'A' AND ae.FNUMBER = bt.FNUMBER)
            THEN 1 ELSE 0 END AS EXCL,
       CASE WHEN e.FOWNERTYPEID = 'BD_Customer' THEN e.FOWNERID ELSE 0 END AS OWNCUST, 'MD' AS PTH
INTO #stb_md
FROM #stb_u u
INNER JOIN T_STK_MISDELIVERYSERIAL s ON s.FSERIALID = u.FSERIALID
INNER JOIN T_STK_MISDELIVERYENTRY e ON e.FENTRYID = s.FENTRYID
INNER JOIN T_STK_MISDELIVERY h ON h.FID = e.FID
INNER JOIN T_BAS_BILLTYPE bt ON bt.FBILLTYPEID = h.FBILLTYPEID
WHERE h.FDOCUMENTSTATUS = 'C' AND h.FCREATEDATE > u.SDTIME;

INSERT INTO #stb_md (RK, FID, FBILLNO, FDATE, FCREATEDATE, BTNO, EXCL, OWNCUST, PTH)
SELECT u.RK, h.FID, h.FBILLNO, CAST(h.FDATE AS DATE), h.FCREATEDATE, bt.FNUMBER, 0, e.FOWNERID, 'MR'
FROM #stb_u u
INNER JOIN T_STK_MISCELLANEOUSSERIAL s ON s.FSERIALID = u.FSERIALID
INNER JOIN T_STK_MISCELLANEOUSENTRY e ON e.FENTRYID = s.FENTRYID
INNER JOIN T_STK_MISCELLANEOUS h ON h.FID = e.FID
INNER JOIN T_BAS_BILLTYPE bt ON bt.FBILLTYPEID = h.FBILLTYPEID
INNER JOIN T_ORG_ORGANIZATIONS o ON o.FORGID = h.FSTOCKORGID
WHERE u.NOSD = 1 AND h.FDOCUMENTSTATUS = 'C' AND bt.FNUMBER = 'ADJ-MR'
  AND o.FNUMBER = '107' AND e.FOWNERTYPEID = 'BD_Customer'
  AND NOT EXISTS (SELECT 1 FROM #stb_md x WHERE x.RK = u.RK AND x.EXCL = 1);
WITH allm AS (SELECT r.RK, COUNT(m.FSERIALID) AS NALL FROM #stb_r r LEFT JOIN T_BD_SERIALMASTER m ON m.FNUMBER = r.SN GROUP BY r.RK),
ccnt AS (SELECT RK, COUNT(*) AS NC FROM #stb_cand GROUP BY RK),
sch AS (
    SELECT sc.RK, sc.FID, sc.FBILLNO, sc.FDATE, sc.FCREATEDATE, sc.OUTCUST, sc.OUTSTOCK, sc.STORE,
           ISNULL(d.INCUST, CASE WHEN u.NOSD = 1 THEN sc.OUTCUST ELSE u.SDCUST END) AS HOLDER, d.STDATE AS INSTDATE, d.FCREATEDATE AS INTIME,
           d.BT AS INBT, d.FBILLNO AS INBILLNO, u.CORR
    FROM #stb_sc sc INNER JOIN #stb_u u ON u.RK = sc.RK
    OUTER APPLY (SELECT TOP 1 dts.INCUST, dts.STDATE, dts.FCREATEDATE, dts.BT, dts.FBILLNO FROM #stb_dts dts
                 WHERE dts.RK = sc.RK AND dts.FCREATEDATE < sc.FCREATEDATE
                 ORDER BY dts.FCREATEDATE DESC, dts.FID DESC) d),
scm AS (SELECT * FROM (SELECT sch.*, ROW_NUMBER() OVER (PARTITION BY sch.RK ORDER BY sch.FCREATEDATE, sch.FID) AS RN
                       FROM sch WHERE sch.CORR = 1 OR sch.OUTCUST = sch.HOLDER) z WHERE z.RN = 1),
mdm AS (SELECT * FROM (SELECT md.*, ROW_NUMBER() OVER (PARTITION BY md.RK ORDER BY CASE WHEN md.PTH = 'MD' THEN 0 ELSE 1 END, md.FCREATEDATE, md.FID) AS RN
                       FROM #stb_md md WHERE md.EXCL = 0) z WHERE z.RN = 1),
mdx AS (SELECT RK, MIN(BTNO) AS EXBT FROM #stb_md WHERE EXCL = 1 GROUP BY RK),
mdh AS (
    SELECT mdm.RK, mdm.FID, mdm.FBILLNO, mdm.FDATE, mdm.PTH,
           ISNULL(d.INCUST, CASE WHEN u.NOSD = 1 THEN mdm.OWNCUST ELSE u.SDCUST END) AS HOLDER, d.STDATE AS INSTDATE, d.FCREATEDATE AS INTIME, d.INSTOCK,
           d.BT AS INBT, d.FBILLNO AS INBILLNO,
           CASE WHEN d.INCUST IS NULL THEN 0 ELSE 1 END AS VIADT
    FROM mdm INNER JOIN #stb_u u ON u.RK = mdm.RK
    OUTER APPLY (SELECT TOP 1 dts.INCUST, dts.STDATE, dts.FCREATEDATE, dts.INSTOCK, dts.BT, dts.FBILLNO FROM #stb_dts dts
                 WHERE dts.RK = mdm.RK AND dts.FCREATEDATE < mdm.FCREATEDATE
                 ORDER BY dts.FCREATEDATE DESC, dts.FID DESC) d),
res AS (
    SELECT u.RK, u.CURFID, u.CORR, u.FSERIALID, u.FMATERIALID, u.SDCUST, u.SDTIME,
           CASE WHEN scm.RK IS NOT NULL THEN 'SC' WHEN mdh.RK IS NOT NULL THEN mdh.PTH ELSE '' END AS PATH,
           CASE WHEN scm.RK IS NOT NULL THEN scm.FID ELSE mdh.FID END AS RELFID,
           CASE WHEN scm.RK IS NOT NULL THEN scm.FBILLNO ELSE mdh.FBILLNO END AS RELBILLNO,
           CASE WHEN scm.RK IS NOT NULL THEN scm.FDATE ELSE mdh.FDATE END AS RELDATE,
           CASE WHEN u.CORR = 1 THEN u.SDCUST
                WHEN nsd.SIKID IS NOT NULL THEN nsd.SIKID
                WHEN scm.RK IS NOT NULL THEN scm.HOLDER ELSE mdh.HOLDER END AS OUTCUST,
           CASE WHEN u.CORR = 1 THEN ISNULL(cwc.FSTOCKID, onec.ONLYSTOCK)
                WHEN nsd.SIKID IS NOT NULL THEN NULL
                WHEN scm.RK IS NOT NULL THEN scm.OUTSTOCK
                WHEN mdh.VIADT = 1 THEN mdh.INSTOCK
                WHEN cw.FSTOCKID IS NOT NULL THEN cw.FSTOCKID
                ELSE one.ONLYSTOCK END AS OUTSTOCK,
           scm.STORE,
           CASE WHEN u.CORR = 1 THEN COALESCE(sd.SELLIN, CAST(u.SDTIME AS DATE))
                WHEN scm.RK IS NOT NULL THEN COALESCE(scm.INSTDATE, sd.SELLIN, CAST(u.SDTIME AS DATE))
                ELSE COALESCE(mdh.INSTDATE, sd.SELLIN, CAST(u.SDTIME AS DATE)) END AS ARRDATE,
           CASE WHEN u.CORR = 1 THEN u.SDTIME
                WHEN scm.RK IS NOT NULL THEN ISNULL(scm.INTIME, u.SDTIME) ELSE ISNULL(mdh.INTIME, u.SDTIME) END AS ARRTIME,
           CASE WHEN u.CORR = 1 THEN NULL WHEN scm.RK IS NOT NULL THEN scm.INBT ELSE mdh.INBT END AS INBT,
           CASE WHEN u.CORR = 1 THEN NULL WHEN scm.RK IS NOT NULL THEN scm.INBILLNO ELSE mdh.INBILLNO END AS INBILLNO
    FROM #stb_u u
    LEFT JOIN scm ON scm.RK = u.RK
    LEFT JOIN mdh ON mdh.RK = u.RK
    LEFT JOIN #stb_sd sd ON sd.RK = u.RK
    OUTER APPLY (SELECT TOP 1 sk.FCUSTID AS SIKID
                 FROM T_BD_CUSTOMER sk INNER JOIN T_ORG_ORGANIZATIONS ko ON ko.FORGID = sk.FUSEORGID
                 WHERE u.NOSD = 1 AND sk.FNUMBER = 'CUS.DLR.SIKLAB'
                   AND ((scm.RK IS NOT NULL AND scm.INBT IS NULL) OR (scm.RK IS NULL AND mdh.RK IS NOT NULL AND mdh.INBT IS NULL))
                   AND EXISTS (SELECT 1 FROM T_BD_CUSTOMER a INNER JOIN T_BD_CUSTOMER b ON b.FNUMBER = a.FNUMBER
                               WHERE a.FCUSTID = CASE WHEN scm.RK IS NOT NULL THEN scm.HOLDER ELSE mdh.HOLDER END
                                 AND b.FCUSTID = CASE WHEN u.INCUST > 0 THEN u.INCUST ELSE scm.STORE END)
                 ORDER BY CASE WHEN ko.FNUMBER = '100' THEN 0 ELSE 1 END, sk.FCUSTID) nsd
    LEFT JOIN T_BD_STOCK cw ON u.CORR = 0 AND scm.RK IS NULL AND mdh.VIADT = 0 AND cw.FSTOCKID = sd.CWH AND cw.FCUSTOMERID = mdh.HOLDER
    LEFT JOIN T_BD_STOCK cwc ON u.CORR = 1 AND cwc.FSTOCKID = sd.CWH AND cwc.FCUSTOMERID = u.SDCUST
    OUTER APPLY (SELECT CASE WHEN COUNT(*) = 1 THEN MIN(st.FSTOCKID) END AS ONLYSTOCK
                 FROM T_BD_STOCK st INNER JOIN T_ORG_ORGANIZATIONS o ON o.FORGID = st.FUSEORGID
                 WHERE u.CORR = 0 AND o.FNUMBER = '100' AND st.FCUSTOMERID = mdh.HOLDER AND st.FFORBIDSTATUS = 'A') one
    OUTER APPLY (SELECT CASE WHEN COUNT(*) = 1 THEN MIN(st.FSTOCKID) END AS ONLYSTOCK
                 FROM T_BD_STOCK st INNER JOIN T_ORG_ORGANIZATIONS o ON o.FORGID = st.FUSEORGID
                 WHERE u.CORR = 1 AND o.FNUMBER = '100' AND st.FCUSTOMERID = u.SDCUST AND st.FFORBIDSTATUS = 'A') onec)
SELECT r.RK, a.NALL, ISNULL(n.NC, 0) AS NC, res.FSERIALID, res.FMATERIALID, res.PATH, res.RELFID, res.RELBILLNO,
       res.RELDATE, res.OUTCUST, res.OUTSTOCK, res.STORE, res.ARRDATE, res.INBT, res.INBILLNO, res.CORR,
       mdx.EXBT, dc.FBILLNO AS DTCONF, bc.FBILLNO AS BFCONF, oc.FNUMBER AS OUTCUSTNO, og.FNUMBER AS OUTGRPNO,
       ldt.FBILLNO AS LASTDTNO, ldt.STDATE AS LASTDTDATE
FROM #stb_r r
INNER JOIN allm a ON a.RK = r.RK
LEFT JOIN ccnt n ON n.RK = r.RK
LEFT JOIN res ON res.RK = r.RK
LEFT JOIN mdx ON mdx.RK = r.RK
LEFT JOIN T_BD_CUSTOMER oc ON oc.FCUSTID = res.OUTCUST
LEFT JOIN T_BD_CUSTOMERGROUP og ON og.FID = oc.FPRIMARYGROUP
OUTER APPLY (SELECT TOP 1 dts.FBILLNO FROM #stb_dts dts
             WHERE res.CORR = 0 AND dts.RK = r.RK AND dts.OUTCUST = res.OUTCUST AND dts.FCREATEDATE > res.ARRTIME
             ORDER BY dts.FCREATEDATE) dc
OUTER APPLY (SELECT TOP 1 bh.FBILLNO FROM ZOZH_T_STBACKFILLENTRY be
             INNER JOIN ZOZH_T_STBACKFILL bh ON bh.FID = be.FID
             WHERE be.F_ZOZH_SerialId = res.FSERIALID AND bh.FCANCELSTATUS = 'A'
               AND bh.FID <> r.CURFID AND bh.FCREATEDATE > res.SDTIME
             ORDER BY bh.FCREATEDATE) bc
OUTER APPLY (SELECT TOP 1 dts.FBILLNO, dts.STDATE FROM #stb_dts dts
             WHERE dts.RK = r.RK
             ORDER BY dts.STDATE DESC, dts.FCREATEDATE DESC, dts.FID DESC) ldt
ORDER BY r.RK;
DROP TABLE #stb_r;
DROP TABLE #stb_cand;
DROP TABLE #stb_u;
DROP TABLE #stb_sd;
DROP TABLE #stb_dts;
DROP TABLE #stb_sc;
DROP TABLE #stb_md;";
    }

    internal class RowRef
    {
        public int Rk;
        public ExtendedDataEntity De;
        public DynamicObject Row;
        public int RowIndex;
        public long Fid;
        public string Sn;
        public string MatNo;
        public bool Corr;
        public long InCust;       // 表头调入客户,未填为 0
        public DynamicObject Q;   // 匹配成功(V-01、V-02 通过)后才有值
    }

    public class STBackfillValidator : AbstractValidator
    {
        private const string Title = "Sell-thru Backfill";
        private const int ChunkSize = 500;
        private readonly StbMode mode;

        public STBackfillValidator(StbMode mode)
        {
            this.mode = mode;
        }

        public override void Validate(ExtendedDataEntity[] dataEntities, ValidateContext validateContext, Context ctx)
        {
            if (dataEntities == null || dataEntities.Length == 0) return;

            BusinessInfo bi = validateContext.BusinessInfo;
            EntryEntity entry = bi.GetEntryEntity(StbMeta.EntryKey);
            Field fSellThru = bi.GetField("F_ZOZH_SellThruDate");
            BaseDataField fInCust = (BaseDataField)bi.GetField("F_ZOZH_InCustId");
            Field fCorr = bi.GetField(StbMeta.CorrectionKey);   // 字段未建时为 null,视为普通补录
            Field fSn = bi.GetField("F_ZOZH_SNNo");
            Field fMat = bi.GetField("F_ZOZH_MatNo");
            BaseDataField fSerial = (BaseDataField)bi.GetField("F_ZOZH_SerialId");
            BaseDataField fMaterial = (BaseDataField)bi.GetField("F_ZOZH_MaterialId");
            BaseDataField fOutCust = (BaseDataField)bi.GetField("F_ZOZH_OutCustId");
            BaseDataField fOutStock = (BaseDataField)bi.GetField("F_ZOZH_OutStockId");
            BaseDataField fStore = (BaseDataField)bi.GetField("F_ZOZH_StoreCustId");
            BaseDataField fInStock = (BaseDataField)bi.GetField("F_ZOZH_InStockId");
            Field fRelForm = bi.GetField("F_ZOZH_RelFormId");
            Field fRelNo = bi.GetField("F_ZOZH_RelBillNo");
            Field fRelId = bi.GetField("F_ZOZH_RelBillId");

            // ---- 1. 收集分录行 ----
            List<RowRef> rows = new List<RowRef>();
            int rk = 0;
            foreach (ExtendedDataEntity de in dataEntities)
            {
                DynamicObject bill = de.DataEntity;
                bool corr = fCorr != null && ToBool(fCorr.DynamicProperty.GetValue(bill));
                DynamicObjectCollection ents = entry.DynamicProperty.GetValue(bill) as DynamicObjectCollection;
                if (ents == null || ents.Count == 0)
                {
                    AddErr(validateContext, de, 0, "F_ZOZH_SNNo", "V-01", "The document has no IMEI/SN row.");
                    continue;
                }
                long fid = ToLong(bill["Id"]);
                for (int i = 0; i < ents.Count; i++)
                {
                    DynamicObject row = ents[i];
                    string sn = Str(fSn.DynamicProperty.GetValue(row)).Trim();
                    if (sn.Length == 0)
                    {
                        DynamicObject so = fSerial.DynamicProperty.GetValue(row) as DynamicObject;
                        if (so != null) sn = Str(so["Number"]).Trim();
                    }
                    RowRef r = new RowRef();
                    r.Rk = ++rk;
                    r.De = de;
                    r.Row = row;
                    r.RowIndex = i;
                    r.Fid = fid;
                    r.Sn = sn;
                    r.MatNo = Str(fMat.DynamicProperty.GetValue(row)).Trim();
                    r.Corr = corr;
                    r.InCust = ToLong(fInCust.RefIDDynamicProperty.GetValue(bill));
                    rows.Add(r);
                }
            }

            // ---- 2. 一次性匹配(每 500 行一条 SQL)----
            Dictionary<int, DynamicObject> res = Match(ctx, rows.Where(x => x.Sn.Length > 0).ToList());

            // ---- 3. 保存时预加载要填充的基础资料 ----
            RefCache cache = null;
            if (mode == StbMode.Save)
            {
                cache = new RefCache(ctx);
                cache.Load(fSerial, res.Values, "FSERIALID");
                cache.Load(fMaterial, res.Values, "FMATERIALID");
                cache.Load(fOutCust, res.Values, "OUTCUST");
                cache.Load(fOutStock, res.Values, "OUTSTOCK");
                cache.Load(fStore, res.Values, "STORE");
                cache.Load(fInCust, res.Values, "STORE");
            }

            // ---- 4. 行级:V-01、V-02、V-03,保存时填充 ----
            Dictionary<long, RowRef> seen = new Dictionary<long, RowRef>();
            foreach (RowRef r in rows)
            {
                string tag = "IMEI/SN " + (r.Sn.Length == 0 ? "(blank)" : r.Sn) + ": ";
                if (r.Sn.Length == 0)
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-01", "IMEI/SN is required.");
                    continue;
                }
                DynamicObject q;
                if (!res.TryGetValue(r.Rk, out q))
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-01", tag + "could not be checked.");
                    continue;
                }

                int nall = ToInt(q["NALL"]);
                int nc = ToInt(q["NC"]);
                if (nall == 0)
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-01", tag + "not found in the S/N master.");
                    continue;
                }
                if (nc == 0)
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-01", tag + (r.MatNo.Length > 0
                        ? "no S/N record with material " + r.MatNo + " and a Sales Delivery."
                        : "has no Sales Delivery (Latest SD) in the S/N master and no approved Stocktake, Miscellaneous Delivery or Stock Adjustment receipt (ADJ-MR) owned by a customer in organization 107."));
                    continue;
                }
                if (nc > 1)
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-01", tag + "matches " + nc
                        + " S/N records with different materials. Fill in the Material number.");
                    continue;
                }

                long serialId = ToLong(q["FSERIALID"]);
                RowRef first;
                if (seen.TryGetValue(serialId, out first))
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-03", tag + "appears more than once in this import or document.");
                    continue;
                }
                seen[serialId] = r;

                string path = Str(q["PATH"]);

                if (mode == StbMode.Save)
                {
                    fSn.DynamicProperty.SetValue(r.Row, r.Sn);
                    cache.Set(fSerial, r.Row, q["FSERIALID"]);
                    cache.Set(fMaterial, r.Row, q["FMATERIALID"]);
                    cache.Set(fOutCust, r.Row, q["OUTCUST"]);
                    cache.Set(fOutStock, r.Row, q["OUTSTOCK"]);
                    cache.Set(fStore, r.Row, q["STORE"]);
                    fRelForm.DynamicProperty.SetValue(r.Row, path);
                    fRelNo.DynamicProperty.SetValue(r.Row, Str(q["RELBILLNO"]));
                    fRelId.DynamicProperty.SetValue(r.Row,
                        Convert.ChangeType(ToLong(q["RELFID"]), fRelId.DynamicProperty.PropertyType));

                    // V-05 默认值:表头调入客户为空时取第一行的 Store
                    if (r.RowIndex == 0 && ToLong(fInCust.RefIDDynamicProperty.GetValue(r.De.DataEntity)) == 0
                        && ToLong(q["STORE"]) > 0)
                    {
                        cache.Set(fInCust, r.De.DataEntity, q["STORE"]);
                    }
                }

                if (path.Length == 0)
                {
                    string exbt = Str(q["EXBT"]);
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-02", tag + (exbt.Length > 0
                        ? "the only document after the latest Sales Delivery is a Miscellaneous Delivery of excluded type " + exbt + "."
                        : "no Stocktake or Miscellaneous Delivery after the latest Sales Delivery. For a gift unit, create the Miscellaneous Delivery first. Otherwise record the Sell-thru with a DTR-ST / SD-ST."));
                    continue;
                }
                r.Q = q;

                if (mode == StbMode.DateOnly) continue;

                string outNo = Str(q["OUTCUSTNO"]);
                string outGrp = Str(q["OUTGRPNO"]);
                if (!StbMeta.IsOutCustAllowed(outNo, outGrp))
                {
                    string who = (outNo.Length == 0 ? "(blank)" : outNo) + " (group " + (outGrp.Length == 0 ? "none" : outGrp) + ")";
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_OutCustId", "V-04", r.Corr
                        ? tag + "the Latest Sales Delivery customer " + who + " is not a Distributor or Sub-distributor."
                        : tag + "the transfer-out customer " + who + " is not a Distributor or Sub-distributor."
                          + " The unit had already reached this customer before it left, so no Backfill applies."
                          + " If the Sell-thru to this customer was recorded by mistake, tick Correction.");
                }
                if (Str(q["INBT"]) == StbMeta.BillTypeSD)
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-03",
                        tag + "already sold to the dealer by SD-ST " + Str(q["INBILLNO"]) + ". No Backfill is needed.");
                }
                if (Str(q["DTCONF"]).Length > 0)
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-03",
                        tag + "a Sell-thru out of the transfer-out customer already exists (" + Str(q["DTCONF"]) + ").");
                }
                if (Str(q["BFCONF"]).Length > 0)
                {
                    AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SNNo", "V-03",
                        tag + "another Sell-thru Backfill exists (" + Str(q["BFCONF"]) + ").");
                }

                if (mode == StbMode.Full)
                {
                    long storedOut = ToLong(fOutCust.RefIDDynamicProperty.GetValue(r.Row));
                    string storedRel = Str(fRelNo.DynamicProperty.GetValue(r.Row));
                    if (storedOut != ToLong(q["OUTCUST"]) || storedRel != Str(q["RELBILLNO"]))
                    {
                        AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_RelBillNo", "V-04",
                            tag + "the related documents have changed since the record was saved (now "
                            + Str(q["RELBILLNO"]) + "). Save the document again.");
                    }
                }
            }

            // ---- 5. V-05 所需的客户、仓库状态 ----
            Dictionary<long, bool> custOk = new Dictionary<long, bool>();
            Dictionary<long, string> custNo = new Dictionary<long, string>();
            Dictionary<long, string> custGrp = new Dictionary<long, string>();
            Dictionary<long, long> stockCust = new Dictionary<long, long>();
            if (mode != StbMode.DateOnly)
            {
                List<long> custIds = dataEntities
                    .Select(d => ToLong(fInCust.RefIDDynamicProperty.GetValue(d.DataEntity)))
                    .Where(x => x > 0).Distinct().ToList();
                List<long> stockIds = rows
                    .Select(x => ToLong(fInStock.RefIDDynamicProperty.GetValue(x.Row)))
                    .Where(x => x > 0).Distinct().ToList();
                foreach (List<long> part in Split(custIds))
                {
                    DynamicObjectCollection cs = DBServiceHelper.ExecuteDynamicObject(ctx,
                        "/*dialect*/SELECT c.FCUSTID, c.FNUMBER, c.FDOCUMENTSTATUS, c.FFORBIDSTATUS, g.FNUMBER AS FGRPNO"
                        + " FROM T_BD_CUSTOMER c LEFT JOIN T_BD_CUSTOMERGROUP g ON g.FID = c.FPRIMARYGROUP WHERE c.FCUSTID IN ("
                        + string.Join(",", part) + ")");
                    foreach (DynamicObject c in cs)
                    {
                        long cid = ToLong(c["FCUSTID"]);
                        custOk[cid] = Str(c["FDOCUMENTSTATUS"]) == "C" && Str(c["FFORBIDSTATUS"]) == "A";
                        custNo[cid] = Str(c["FNUMBER"]);
                        custGrp[cid] = Str(c["FGRPNO"]);
                    }
                }
                foreach (List<long> part in Split(stockIds))
                {
                    DynamicObjectCollection ss = DBServiceHelper.ExecuteDynamicObject(ctx,
                        "/*dialect*/SELECT FSTOCKID, FCUSTOMERID FROM T_BD_STOCK WHERE FSTOCKID IN ("
                        + string.Join(",", part) + ")");
                    foreach (DynamicObject s in ss)
                        stockCust[ToLong(s["FSTOCKID"])] = ToLong(s["FCUSTOMERID"]);
                }
            }

            // ---- 6. 单据级:V-05、V-06 ----
            foreach (IGrouping<ExtendedDataEntity, RowRef> g in rows.GroupBy(x => x.De))
            {
                DynamicObject bill = g.Key.DataEntity;
                DateTime? st = ToDate(fSellThru.DynamicProperty.GetValue(bill));
                if (!st.HasValue)
                    AddErr(validateContext, g.Key, 0, "F_ZOZH_SellThruDate", "V-06", "Sell-thru Date is required.");
                else if (st.Value.Date > DateTime.Today)
                    AddErr(validateContext, g.Key, 0, "F_ZOZH_SellThruDate", "V-06",
                        "Sell-thru Date " + st.Value.ToString("yyyy-MM-dd") + " is in the future.");

                long inCust = ToLong(fInCust.RefIDDynamicProperty.GetValue(bill));
                if (mode != StbMode.DateOnly)
                {
                    bool ok;
                    if (inCust == 0)
                        AddErr(validateContext, g.Key, 0, "F_ZOZH_InCustId", "V-05", "Transfer-in customer is required.");
                    else if (!custOk.TryGetValue(inCust, out ok) || !ok)
                        AddErr(validateContext, g.Key, 0, "F_ZOZH_InCustId", "V-05", "Transfer-in customer is not an approved, active customer.");
                    else
                    {
                        string inNo = custNo.ContainsKey(inCust) ? custNo[inCust] : "";
                        string inGrp = custGrp.ContainsKey(inCust) ? custGrp[inCust] : "";
                        if (!StbMeta.InGroup(StbMeta.InCustGroups, inGrp))
                            AddErr(validateContext, g.Key, 0, "F_ZOZH_InCustId", "V-05", "Transfer-in customer " + inNo
                                + " (group " + (inGrp.Length == 0 ? "none" : inGrp) + ") must be a Dealer, a Store Dealer or a Sub-distributor.");
                    }
                }

                foreach (RowRef r in g)
                {
                    if (r.Q == null) continue;
                    string tag = "IMEI/SN " + r.Sn + ": ";

                    if (st.HasValue)
                    {
                        DateTime d = st.Value.Date;
                        DateTime? rel = ToDate(r.Q["RELDATE"]);
                        DateTime? arr = ToDate(r.Q["ARRDATE"]);
                        // UAT-033:有 Latest SD、没有 DT 的普通补录不限上限(无 Latest SD 时 ARRDATE 为 1900-01-01)
                        bool noLimit = !r.Corr && Str(r.Q["LASTDTNO"]).Length == 0
                            && arr.HasValue && arr.Value.Year > 1900;
                        if (!noLimit && rel.HasValue && d > rel.Value.Date.AddDays(StbMeta.RelDateToleranceDays))
                            AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SellThruDate", "V-06",
                                tag + "Sell-thru Date " + d.ToString("yyyy-MM-dd") + " is more than "
                                + StbMeta.RelDateToleranceDays + " days later than " + Str(r.Q["RELBILLNO"])
                                + " dated " + rel.Value.ToString("yyyy-MM-dd") + ".");
                        if (arr.HasValue && d < arr.Value.Date)
                            AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SellThruDate", "V-06",
                                tag + "Sell-thru Date " + d.ToString("yyyy-MM-dd") + " is earlier than "
                                + arr.Value.ToString("yyyy-MM-dd") + (r.Corr
                                    ? ", the date of the latest Sales Delivery."
                                    : ", the date the unit reached the transfer-out customer."));

                        // V-06C:Correction 必须晚于(或同日)现有最晚一张 DT 的 Sell-thru Date,否则 Latest DT 不会改成本单
                        DateTime? lastDt = ToDate(r.Q["LASTDTDATE"]);
                        if (r.Corr && lastDt.HasValue && d < lastDt.Value.Date)
                            AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_SellThruDate", "V-06",
                                tag + "Correction Sell-thru Date " + d.ToString("yyyy-MM-dd") + " is earlier than "
                                + Str(r.Q["LASTDTNO"]) + " dated " + lastDt.Value.ToString("yyyy-MM-dd")
                                + ". The Correction would not replace that Sell-thru.");
                    }

                    if (mode == StbMode.DateOnly || inCust == 0) continue;

                    if (inCust == ToLong(r.Q["OUTCUST"]))
                        AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_InCustId", "V-05",
                            tag + "the transfer-in customer is the same as the transfer-out customer.");

                    long inStock = ToLong(fInStock.RefIDDynamicProperty.GetValue(r.Row));
                    long owner;
                    if (inStock == 0)
                        AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_InStockId", "V-05", tag + "Transfer-in warehouse is required.");
                    else if (!stockCust.TryGetValue(inStock, out owner) || owner != inCust)
                        AddErr(validateContext, r.De, r.RowIndex, "F_ZOZH_InStockId", "V-05",
                            tag + "the transfer-in warehouse does not belong to the transfer-in customer.");
                }
            }
        }

        // ================= helpers =================

        private static Dictionary<int, DynamicObject> Match(Context ctx, List<RowRef> rows)
        {
            Dictionary<int, DynamicObject> d = new Dictionary<int, DynamicObject>();
            for (int i = 0; i < rows.Count; i += ChunkSize)
            {
                StringBuilder sb = new StringBuilder();
                foreach (RowRef r in rows.Skip(i).Take(ChunkSize))
                {
                    if (sb.Length > 0) sb.Append(",");
                    sb.AppendFormat("({0}, N'{1}', N'{2}', {3}, {4}, {5})", r.Rk, Esc(r.Sn), Esc(r.MatNo), r.Fid, r.Corr ? 1 : 0, r.InCust);
                }
                DynamicObjectCollection rs = DBServiceHelper.ExecuteDynamicObject(ctx,
                    string.Format(StbMeta.MatchSql, sb.ToString()));
                foreach (DynamicObject o in rs) d[ToInt(o["RK"])] = o;
            }
            return d;
        }

        private static IEnumerable<List<long>> Split(List<long> ids)
        {
            for (int i = 0; i < ids.Count; i += 1000) yield return ids.Skip(i).Take(1000).ToList();
        }

        private static void AddErr(ValidateContext vc, ExtendedDataEntity de, int rowIndex, string fieldKey, string code, string msg)
        {
            vc.AddError(de.DataEntity, new ValidationErrorInfo(fieldKey, Convert.ToString(de.DataEntity["Id"]),
                de.DataEntityIndex, rowIndex, "ZOZH_STB_" + code, code + " " + msg, Title));
        }

        private static string Esc(string s)
        {
            s = s ?? "";
            if (s.Length > 100) s = s.Substring(0, 100);
            return s.Replace("'", "''");
        }

        private static string Str(object o)
        {
            return (o == null || o is DBNull) ? "" : Convert.ToString(o);
        }

        private static bool ToBool(object o)
        {
            if (o == null || o is DBNull) return false;
            if (o is bool) return (bool)o;
            string s = Convert.ToString(o).Trim();
            return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        private static long ToLong(object o)
        {
            if (o == null || o is DBNull) return 0;
            DynamicObject d = o as DynamicObject;
            if (d != null) return ToLong(d["Id"]);
            long v;
            return long.TryParse(Convert.ToString(o), out v) ? v : 0;
        }

        private static int ToInt(object o)
        {
            return (int)ToLong(o);
        }

        private static DateTime? ToDate(object o)
        {
            if (o == null || o is DBNull) return null;
            DateTime dt;
            if (o is DateTime) dt = (DateTime)o;
            else if (!DateTime.TryParse(Convert.ToString(o), out dt)) return null;
            return dt == DateTime.MinValue ? (DateTime?)null : dt;
        }

        /// <summary>按字段批量加载基础资料对象,填充时同时设置 Id 和引用对象。</summary>
        private class RefCache
        {
            private readonly Context ctx;
            private readonly Dictionary<string, Dictionary<long, DynamicObject>> map =
                new Dictionary<string, Dictionary<long, DynamicObject>>();

            public RefCache(Context ctx)
            {
                this.ctx = ctx;
            }

            public void Load(BaseDataField f, IEnumerable<DynamicObject> qs, string col)
            {
                Dictionary<long, DynamicObject> d;
                if (!map.TryGetValue(f.Key, out d))
                {
                    d = new Dictionary<long, DynamicObject>();
                    map[f.Key] = d;
                }
                object[] ids = qs.Select(q => ToLong(q[col])).Where(x => x > 0 && !d.ContainsKey(x))
                    .Distinct().Cast<object>().ToArray();
                if (ids.Length == 0) return;
                DynamicObject[] objs = BusinessDataServiceHelper.LoadFromCache(ctx, ids, f.RefFormDynamicObjectType);
                foreach (DynamicObject o in objs) d[ToLong(o["Id"])] = o;
            }

            public void Set(BaseDataField f, DynamicObject target, object idObj)
            {
                long id = ToLong(idObj);
                DynamicObject refObj = null;
                Dictionary<long, DynamicObject> d;
                if (id > 0 && map.TryGetValue(f.Key, out d)) d.TryGetValue(id, out refObj);
                f.RefIDDynamicProperty.SetValue(target, Convert.ChangeType(id, f.RefIDDynamicProperty.PropertyType));
                f.DynamicProperty.SetValue(target, refObj);
            }
        }
    }
}