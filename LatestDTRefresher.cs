using System;
using Kingdee.BOS;
using Kingdee.BOS.Orm.DataEntity;
using Kingdee.BOS.ServiceHelper;

namespace RTA.PH.realme.PlugIn
{
    public enum LatestDTSource { DT, Backfill }

    /// <summary>
    /// 序列号主档 Latest DT 共享刷新逻辑(BRD v3.0 C.3.3)。
    /// 直接调拨单插件 AuditDTUpdateIMEISvc 和补录单插件 STBackfillRefreshSvc 都调用这里,规则只有一份。
    ///
    /// 对来源单据上的每个 IMEI,在下面两类记录中选最新一条(C-R1 ~ C-R3):
    ///   DT:已审核 DTR-ST / SD-ST(SD-ST 仅组织 100、107、110),调入调出货主都是客户,创建时间晚于 Latest SD。
    ///       Sell-thru Date 为空取单据日期;Latest DT To = 分录调入货主。
    ///   BACKFILL:已审核、未作废的 Sell-thru 补录单行,创建时间晚于 Latest SD;Latest DT To = 表头调入客户。
    /// 排序:Sell-thru Date(按日)降序 → 创建时间降序 → FID 降序。
    ///
    /// 写入(2026-12-10 起,序列号主档不再加列):
    ///   序列号主档原有列:F_RTA_FIRSTDTTO、F_RTA_FirstDTToTime、F_RTA_LatestDTDocDate。
    ///   独立表 ZOZH_T_SNLATESTDT(每个序列号一行):F_ZOZH_LatestDTSrcType(DT / BACKFILL)、
    ///   F_ZOZH_LatestDTSrcBillNo、F_ZOZH_LatestDTRefNo。没有最新记录时删除该序列号的行。
    /// 不写 F_RTA_DESTSTOCKSTATUSID(C-R5)。
    ///
    /// 2026-12-15 UAT-026(待编译、待测试):没有 Latest SD 的序列号,只在来源是补录单、或已有已审核未作废补录单时处理,
    ///   此时不限创建时间下限。其他没有 Latest SD 的序列号仍然跳过,与原来一致。
    ///
    /// 2026-12-17(待业务确认、待编译、待测试):没有 Latest SD 的序列号,直接调拨单 DTR-ST / SD-ST 审核、反审核、批改时也处理,
    ///   不再要求已有补录单。候选条件不变(已审核、调入调出货主都是客户、SD-ST 仅组织 100、107、110)。
    ///   样例:TLPM001001S3W00757CG、TLPM001001S3W00758DH(DT-107-2612-000032)。历史单据不会自动重算。
    ///
    /// includeSelf:把来源单据当作已审核(审核时用)。
    /// excludeSelf:把来源单据排除(反审核、作废时用)。
    /// allowClear :没有任何候选记录时,是否把 Latest DT 清空。审核时为 false(本单不符合条件就不动)。
    /// 返回处理的序列号个数。主档和独立表在同一个事务里更新。
    /// </summary>
    public static class LatestDTRefresher
    {
        public const string BillTypeDTR = "5d2c3461298602";   // DTR-ST
        public const string BillTypeSD = "63089c42702e1d";    // SD-ST

        // 直接调拨单的 Reference No.(DT-10)字段建好后,改成 "h.<字段名>",例如 "h.F_ZOZH_RefNo"。
        public const string DtRefNoExpr = "CAST(NULL AS NVARCHAR(40))";

        public static int Refresh(Context ctx, LatestDTSource src, long fid, bool includeSelf, bool excludeSelf, bool allowClear)
        {
            if (fid <= 0) return 0;

            string imeiSql = src == LatestDTSource.DT
                ? "SELECT DISTINCT s.FSERIALID FROM T_STK_STKTRANSFERINSERIAL s"
                  + " INNER JOIN T_STK_STKTRANSFERINENTRY e ON e.FENTRYID = s.FENTRYID WHERE e.FID = " + fid
                : "SELECT DISTINCT be.F_ZOZH_SerialId AS FSERIALID FROM ZOZH_T_STBACKFILLENTRY be"
                  + " WHERE be.FID = " + fid + " AND be.F_ZOZH_SerialId > 0";

            long dtInc = (src == LatestDTSource.DT && includeSelf) ? fid : 0;
            long dtExc = (src == LatestDTSource.DT && excludeSelf) ? fid : 0;
            long bfInc = (src == LatestDTSource.Backfill && includeSelf) ? fid : 0;
            long bfExc = (src == LatestDTSource.Backfill && excludeSelf) ? fid : 0;

            string sql = string.Format(Template, imeiSql, dtInc, dtExc, bfInc, bfExc,
                allowClear ? 1 : 0, BillTypeDTR, BillTypeSD, DtRefNoExpr);
            DynamicObjectCollection rs = DBServiceHelper.ExecuteDynamicObject(ctx, sql);
            return rs.Count == 0 ? 0 : Convert.ToInt32(rs[0]["N"]);
        }

        // {0} imei 子查询 {1} DT 视为已审核 FID {2} DT 排除 FID {3} 补录单视为已审核 FID {4} 补录单排除 FID
        // {5} allowClear {6} DTR-ST {7} SD-ST {8} DT Reference No. 表达式
        private const string Template = @"/*dialect*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID('tempdb..#ldt_imei') IS NOT NULL DROP TABLE #ldt_imei;
IF OBJECT_ID('tempdb..#ldt_res') IS NOT NULL DROP TABLE #ldt_res;
SELECT DISTINCT x.FSERIALID INTO #ldt_imei FROM ({0}) x;
WITH cand AS (
    SELECT s.FSERIALID, e.FOWNERID AS TOCUST, h.FCREATEDATE,
           ISNULL(h.F_ZOZH_Date_i85, h.FDATE) AS DOCDATE,
           CAST('DT' AS NVARCHAR(10)) AS SRCTYPE, h.FBILLNO AS SRCBILLNO, {8} AS REFNO, h.FID
    FROM #ldt_imei i
    INNER JOIN T_BD_SERIALMASTER m         ON m.FSERIALID = i.FSERIALID
    INNER JOIN T_STK_STKTRANSFERINSERIAL s ON s.FSERIALID = i.FSERIALID
    INNER JOIN T_STK_STKTRANSFERINENTRY e  ON e.FENTRYID  = s.FENTRYID
    INNER JOIN T_STK_STKTRANSFERIN h       ON h.FID       = e.FID
    WHERE h.FBILLTYPEID IN ('{6}', '{7}')
      AND (h.FBILLTYPEID = '{6}'
           OR h.FSTOCKORGID IN (SELECT o.FORGID FROM T_ORG_ORGANIZATIONS o WHERE o.FNUMBER IN ('100', '107', '110')))
      AND (h.FDOCUMENTSTATUS = 'C' OR h.FID = {1})
      AND h.FID <> {2}
      AND h.FOWNERTYPEINID  = 'BD_Customer'
      AND h.FOWNERTYPEOUTID = 'BD_Customer'
      AND h.FCREATEDATE > CASE WHEN ISNULL(m.F_RTA_LatestSDTo, 0) = 0 THEN '19000101' ELSE m.F_RTA_LatestSDToTime END
    UNION ALL
    SELECT be.F_ZOZH_SerialId, bh.F_ZOZH_InCustId, bh.FCREATEDATE,
           bh.F_ZOZH_SellThruDate,
           CAST('BACKFILL' AS NVARCHAR(10)), bh.FBILLNO, bh.F_ZOZH_RefNo, bh.FID
    FROM #ldt_imei i
    INNER JOIN T_BD_SERIALMASTER m       ON m.FSERIALID = i.FSERIALID
    INNER JOIN ZOZH_T_STBACKFILLENTRY be ON be.F_ZOZH_SerialId = i.FSERIALID
    INNER JOIN ZOZH_T_STBACKFILL bh      ON bh.FID = be.FID
    WHERE (bh.FDOCUMENTSTATUS = 'C' OR bh.FID = {3})
      AND bh.FID <> {4}
      AND bh.FCANCELSTATUS = 'A'
      AND bh.F_ZOZH_SellThruDate IS NOT NULL
      AND bh.F_ZOZH_InCustId > 0
      AND bh.FCREATEDATE > CASE WHEN ISNULL(m.F_RTA_LatestSDTo, 0) = 0 THEN '19000101' ELSE m.F_RTA_LatestSDToTime END
),
ranked AS (
    SELECT c.*, ROW_NUMBER() OVER (PARTITION BY c.FSERIALID
                                   ORDER BY CAST(c.DOCDATE AS DATE) DESC, c.FCREATEDATE DESC, c.FID DESC) AS RN
    FROM cand c
)
SELECT i.FSERIALID, r.TOCUST, r.FCREATEDATE, r.DOCDATE, r.SRCTYPE, r.SRCBILLNO, r.REFNO,
       CASE WHEN r.FSERIALID IS NULL THEN 0 ELSE 1 END AS HASREC
INTO #ldt_res
FROM #ldt_imei i
INNER JOIN T_BD_SERIALMASTER m ON m.FSERIALID = i.FSERIALID
LEFT JOIN ranked r ON r.FSERIALID = i.FSERIALID AND r.RN = 1
WHERE (ISNULL(m.F_RTA_LatestSDTo, 0) = 0 OR m.F_RTA_LatestSDToTime IS NOT NULL)
  AND ({5} = 1 OR r.FSERIALID IS NOT NULL);
BEGIN TRAN;
UPDATE m
SET m.F_RTA_FIRSTDTTO       = ISNULL(x.TOCUST, 0),
    m.F_RTA_FirstDTToTime   = x.FCREATEDATE,
    m.F_RTA_LatestDTDocDate = x.DOCDATE
FROM T_BD_SERIALMASTER m
INNER JOIN #ldt_res x ON x.FSERIALID = m.FSERIALID;
DELETE t FROM ZOZH_T_SNLATESTDT t INNER JOIN #ldt_res x ON x.FSERIALID = t.FSERIALID;
INSERT INTO ZOZH_T_SNLATESTDT (FSERIALID, F_ZOZH_LatestDTSrcType, F_ZOZH_LatestDTSrcBillNo, F_ZOZH_LatestDTRefNo, FMODIFYDATE)
SELECT x.FSERIALID, x.SRCTYPE, ISNULL(x.SRCBILLNO, ''), ISNULL(x.REFNO, ''), GETDATE()
FROM #ldt_res x WHERE x.HASREC = 1;
COMMIT TRAN;
SELECT COUNT(*) AS N FROM #ldt_res;
DROP TABLE #ldt_imei;
DROP TABLE #ldt_res;";
    }
}