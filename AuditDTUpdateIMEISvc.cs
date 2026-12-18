using System;
using System.ComponentModel;
using Kingdee.BOS.Core.DynamicForm.PlugIn;
using Kingdee.BOS.Core.DynamicForm.PlugIn.Args;
using Kingdee.BOS.Orm.DataEntity;
using Kingdee.BOS.ServiceHelper;
using Kingdee.BOS.Util;
using RTA.Common;

namespace RTA.PH.realme.PlugIn
{
    /// <summary>
    /// 直接调拨单 审核 / 反审核 后刷新序列号主档 Latest DT To / Latest DT Time / Latest DT Doc Date。
    ///
    /// 相对 RTA.PH.realme.PlugIn20261102w 版本的改动(BRD v2.6):
    ///  1. DTR-ST 和 SD-ST 都处理(FR-C04)。
    ///  2. Latest DT Doc Date = Sell-thru Date,为空时取单据日期(C.3.1)。
    ///  3. 不再"后审核的覆盖",而是按 IMEI 重新计算最新一条(C-R1、C-R2):
    ///     Sell-thru Date 最新者胜出,同日取创建时间晚的。
    ///     只认已审核、调入/调出货主都是客户、创建时间晚于 Latest SD 的单据(与原版条件一致)。
    ///  4. 反审核时重新计算(C-R4):其余单据里还有符合条件的就取它,一条都没有就把 Latest DT 清空。
    ///  5. 每张单单独 try/catch,一张出错不影响其他单。
    ///  6. (2026-12-07)SD-ST 只处理库存组织 100、107、110(BRD 范围)。组织 200、201 也使用 SD-ST,
    ///     但不在 BRD 范围内:这些单据审核/反审核时不碰 Latest DT,重算时也不把它们当作候选。
    ///     DTR-ST 保持原版行为(数据中只有 100、107 使用)。
    ///  SC-ST 更新 Latest Stocktake To、所有类型更新调入库存状态,两段逻辑保持原样,只在非反审核时执行。
    ///
    /// 注册:直接调拨单的 审核 和 反审核 操作;如对 Sell-thru Date 开放批改,批改操作也注册(DT-09)。
    /// 放在标准审核插件之后。新程序集上线后取消原 20261102w 那一行的启用。
    ///
    /// 第二阶段(补录单上线后):在 cand 里 UNION 已审核的补录单行,并写入来源类型、来源单号、Reference No.(附录 D.5、D.10)。
    /// </summary>
    [HotUpdate]
    [Description("直接调拨单审核/反审核更新序列号主档Latest DT (DTR-ST, SD-ST 仅 PH 组织)")]
    public class AuditDTUpdateIMEISvc : AbstractOperationServicePlugIn
    {
        private const string BillTypeDTR = "5d2c3461298602";   // Distributor Sales Stock Transfer, DTR-ST
        private const string BillTypeSD = "63089c42702e1d";    // Subdistri Sales Stock Transfer, SD-ST
        private const string LogName = "直接调拨单审核更新序列号主档.log";

        // SD-ST 只在这些库存组织处理(BRD 范围:realme PH)
        private static readonly string[] PhOrgNumbers = { "100", "107", "110" };

        private string logFile = "C:\\Program Files (x86)\\Kingdee\\K3Cloud\\WebSite";

        public override void OnPreparePropertys(PreparePropertysEventArgs e)
        {
            e.FieldKeys.Add("FBillTypeID");
            e.FieldKeys.Add("FStockOrgId");
        }

        public override void AfterExecuteOperationTransaction(AfterExecuteOperationTransaction e)
        {
            string op = (this.FormOperation != null && this.FormOperation.Operation != null)
                ? this.FormOperation.Operation : "";
            bool isAudit = op.Equals("Audit", StringComparison.OrdinalIgnoreCase);
            bool isUnAudit = op.Equals("UnAudit", StringComparison.OrdinalIgnoreCase);

            foreach (DynamicObject bill in e.DataEntitys)
            {
                string id = Convert.ToString(bill["Id"]);
                try
                {
                    DynamicObject billType = bill["BillTypeID"] as DynamicObject;
                    string number = billType == null ? "" : Convert.ToString(billType["Number"]);
                    DynamicObject org = bill["StockOrgId"] as DynamicObject;
                    string orgNo = org == null ? "" : Convert.ToString(org["Number"]);

                    // ---- 1. Latest DT:DTR-ST、SD-ST(仅 PH 组织),审核/反审核/批改都重新计算 ----
                    if (number == "SD-ST" && Array.IndexOf(PhOrgNumbers, orgNo) < 0)
                    {
                        Log(id + ":LatestDT:skip SD-ST org " + orgNo);
                    }
                    else if (number == "DTR-ST" || number == "SD-ST")
                    {
                        // 审核:把本单当作已审核(保险,事务提交后状态本来就是 C)
                        // 反审核:把本单排除(保险,事务提交后状态本来就不是 C)
                        string includeFid = isAudit ? id : "0";
                        string excludeFid = isUnAudit ? id : "0";
                        // 审核时,本单不符合条件就不动主档;反审核/批改时,没有任何符合条件的单据就清空
                        string allowClear = isAudit ? "0" : "1";

                        int n = DBServiceHelper.Execute(this.Context,
                            BuildLatestDtSql(id, includeFid, excludeFid, allowClear));
                        Log(id + ":LatestDT:" + op + ":" + n);
                    }

                    // ---- 2. 原有逻辑,保持不变,反审核时不执行 ----
                    if (!isUnAudit)
                    {
                        if (number == "SC-ST")
                        {
                            string sqlST = string.Format("/*dialect*/update a set a.F_PARV_LatestSTTo=b.FOWNERID from T_BD_SERIALMASTER a,( select t.FSERIALID,t1.FOWNERID from T_STK_STKTRANSFERINSERIAL t \r\n                        left join T_STK_STKTRANSFERINENTRY t1 on t.FENTRYID=t1.FENTRYID\r\n                        left join T_STK_STKTRANSFERIN t2 on t1.FID=t2.FID\r\n                        left join T_BD_STOCK t3 on t3.FStockid=t1.FDESTSTOCKID\r\n                        left join T_BD_CUSTOMER_L t4 on t4.FCUSTID=t3.FCUSTOMERID and FLOCALEID=1033\r\n                        left join T_BD_SERIALMASTER t5 on t5.FSERIALID=t.FSERIALID\r\n                        LEFT JOIN T_BAS_BillType t6 on t6.FBillTypeID=t2.FBillTypeID \r\n                        where t2.FID={0} and t6.FNumber='SC-ST' and t2.FOWNERTYPEINID='BD_Customer' ) b where a.FSERIALID=b.FSERIALID  \r\n                       ", id);
                            int n2 = DBServiceHelper.Execute(this.Context, sqlST);
                            Log(id + ":LatestSTTo:" + n2);
                        }

                        string sqlStatus = string.Format("/*dialect*/update a set a.F_RTA_DESTSTOCKSTATUSID=b.FSTOCKSTATUSID from T_BD_SERIALMASTER a,( select t.FSERIALID,t3.FSTOCKSTATUSID from T_STK_STKTRANSFERINSERIAL t \r\n                        left join T_STK_STKTRANSFERINENTRY t1 on t.FENTRYID=t1.FENTRYID\r\n                        left join T_BD_STOCKSTATUS_L t3 on t3.FSTOCKSTATUSID=t1.FDESTSTOCKSTATUSID and t3.FLocaleID=1033\r\n                        where t1.FID={0}) b where a.FSERIALID=b.FSERIALID \r\n                       ", id);
                        int n3 = DBServiceHelper.Execute(this.Context, sqlStatus);
                        Log(id + ":DestStockStatus:" + n3);
                    }
                }
                catch (Exception ex)
                {
                    Log(id + ":ERROR:" + op + ":" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 对本单上的 IMEI 重新计算最新 Sell-thru 记录并写回主档。
        /// 条件与原版一致:已审核、DTR-ST/SD-ST、调入调出货主均为客户、Latest SD To > 0、创建时间晚于 Latest SD 时间。
        /// SD-ST 只认库存组织 100、107、110。
        /// </summary>
        private static string BuildLatestDtSql(string fid, string includeFid, string excludeFid, string allowClear)
        {
            return string.Format(@"/*dialect*/
WITH imei AS (
    SELECT DISTINCT s.FSERIALID
    FROM T_STK_STKTRANSFERINSERIAL s
    INNER JOIN T_STK_STKTRANSFERINENTRY e ON e.FENTRYID = s.FENTRYID
    WHERE e.FID = {0}
),
cand AS (
    SELECT s.FSERIALID,
           e.FOWNERID,
           h.FCREATEDATE,
           ISNULL(h.F_ZOZH_Date_i85, h.FDATE) AS FDOCDATE,
           ROW_NUMBER() OVER (PARTITION BY s.FSERIALID
                              ORDER BY ISNULL(h.F_ZOZH_Date_i85, h.FDATE) DESC,
                                       h.FCREATEDATE DESC, h.FID DESC) AS RN
    FROM imei i
    INNER JOIN T_BD_SERIALMASTER m          ON m.FSERIALID = i.FSERIALID
    INNER JOIN T_STK_STKTRANSFERINSERIAL s  ON s.FSERIALID = i.FSERIALID
    INNER JOIN T_STK_STKTRANSFERINENTRY e   ON e.FENTRYID  = s.FENTRYID
    INNER JOIN T_STK_STKTRANSFERIN h        ON h.FID       = e.FID
    WHERE h.FBILLTYPEID IN ('{4}', '{5}')
      AND (h.FBILLTYPEID = '{4}'
           OR h.FSTOCKORGID IN (SELECT o.FORGID FROM T_ORG_ORGANIZATIONS o WHERE o.FNUMBER IN ('100', '107', '110')))
      AND (h.FDOCUMENTSTATUS = 'C' OR h.FID = {1})
      AND h.FID <> {2}
      AND h.FOWNERTYPEINID  = 'BD_Customer'
      AND h.FOWNERTYPEOUTID = 'BD_Customer'
      AND h.FCREATEDATE > m.F_RTA_LatestSDToTime
)
UPDATE m
SET m.F_RTA_FIRSTDTTO       = ISNULL(c.FOWNERID, 0),
    m.F_RTA_FirstDTToTime   = c.FCREATEDATE,
    m.F_RTA_LatestDTDocDate = c.FDOCDATE
FROM T_BD_SERIALMASTER m
INNER JOIN imei i ON i.FSERIALID = m.FSERIALID
LEFT JOIN cand c  ON c.FSERIALID = m.FSERIALID AND c.RN = 1
WHERE m.F_RTA_LatestSDTo > 0
  AND m.F_RTA_LatestSDToTime IS NOT NULL
  AND ({3} = 1 OR c.FSERIALID IS NOT NULL)",
                fid, includeFid, excludeFid, allowClear, BillTypeDTR, BillTypeSD);
        }

        private void Log(string message)
        {
            Tools.SaveLog(LogName, message,
                this.logFile + "\\App_Data\\Log\\" + DateTime.Now.ToString("yyyy-MM-dd"));
        }
    }
}
