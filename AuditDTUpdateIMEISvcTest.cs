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
    /// 直接调拨单 审核 / 反审核 / 保存(批改)后刷新序列号主档 Latest DT。
    ///
    /// v2(2026-12-09,第二阶段):
    ///  - Latest DT 改为调用共享逻辑 LatestDTRefresher:候选记录同时包含已审核的 Sell-thru 补录单(C-R3),
    ///    并写入来源类型、来源单号、Reference No.(DHR-B05、FR-C07、FR-C09)。
    ///  - 新增 Save:只对已审核的 DTR-ST / SD-ST(SD-ST 仅组织 100、107、110)重算,覆盖批改 Sell-thru Date(DT-09、FR-C05)。
    ///    批改对已审核单据走 Save(2026-12-09 在补录单上实测)。Save 时不执行 SC-ST 和调入库存状态两段。
    ///  - 其余行为与 v1(2026-12-07 部署版)相同:
    ///    审核:本单视为已审核,没有候选不清空;反审核:排除本单,允许清空;
    ///    SD-ST 只处理组织 100、107、110;SC-ST 更新 Latest Stocktake To、所有类型更新调入库存状态,仅在审核时执行。
    ///
    /// 注册:直接调拨单的 审核、反审核、保存。放在标准插件之后。
    /// 前提:序列号主档已扩展 F_ZOZH_LatestDTSrcType、F_ZOZH_LatestDTSrcBillNo、F_ZOZH_LatestDTRefNo,
    ///       补录单表 ZOZH_T_STBACKFILL / ZOZH_T_STBACKFILLENTRY 已存在;否则 Latest DT 更新会失败(写日志)。
    /// </summary>
    [HotUpdate]
    [Description("TEST v2 直接调拨单审核/反审核/保存(批改)更新序列号主档Latest DT (含补录单)")]
    public class AuditDTUpdateIMEISvcTest : AbstractOperationServicePlugIn
    {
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
            bool isSave = op.Equals("Save", StringComparison.OrdinalIgnoreCase);
            if (!isAudit && !isUnAudit && !isSave) return;

            foreach (DynamicObject bill in e.DataEntitys)
            {
                string id = Convert.ToString(bill["Id"]);
                try
                {
                    long fid;
                    if (!long.TryParse(id, out fid) || fid <= 0) continue;

                    DynamicObject billType = bill["BillTypeID"] as DynamicObject;
                    string number = billType == null ? "" : Convert.ToString(billType["Number"]);
                    DynamicObject org = bill["StockOrgId"] as DynamicObject;
                    string orgNo = org == null ? "" : Convert.ToString(org["Number"]);

                    bool isSellThru = number == "DTR-ST" || number == "SD-ST";
                    bool inScope = isSellThru && !(number == "SD-ST" && Array.IndexOf(PhOrgNumbers, orgNo) < 0);

                    // ---- 保存:只处理已审核的 DTR-ST / SD-ST(批改 Sell-thru Date)----
                    if (isSave)
                    {
                        if (!inScope) continue;
                        if (ReadStatus(fid) != "C") continue;
                        int ns = LatestDTRefresher.Refresh(this.Context, LatestDTSource.DT, fid, true, false, true);
                        Log(id + ":LatestDT:Save:" + ns);
                        continue;
                    }

                    // ---- 1. Latest DT:审核 / 反审核 ----
                    if (number == "SD-ST" && !inScope)
                    {
                        Log(id + ":LatestDT:skip SD-ST org " + orgNo);
                    }
                    else if (inScope)
                    {
                        int n = LatestDTRefresher.Refresh(this.Context, LatestDTSource.DT, fid,
                            isAudit, isUnAudit, !isAudit);
                        Log(id + ":LatestDT:" + op + ":" + n);
                    }

                    // ---- 2. 原有逻辑,保持不变,只在审核时执行 ----
                    if (isAudit)
                    {
                        if (number == "SC-ST")
                        {
                            string sqlST = string.Format(@"/*dialect*/
UPDATE a SET a.F_PARV_LatestSTTo = b.FOWNERID
FROM T_BD_SERIALMASTER a,
     (SELECT t.FSERIALID, t1.FOWNERID
      FROM T_STK_STKTRANSFERINSERIAL t
      LEFT JOIN T_STK_STKTRANSFERINENTRY t1 ON t.FENTRYID = t1.FENTRYID
      LEFT JOIN T_STK_STKTRANSFERIN t2 ON t1.FID = t2.FID
      LEFT JOIN T_BAS_BillType t6 ON t6.FBillTypeID = t2.FBillTypeID
      WHERE t2.FID = {0} AND t6.FNumber = 'SC-ST' AND t2.FOWNERTYPEINID = 'BD_Customer') b
WHERE a.FSERIALID = b.FSERIALID", id);
                            int n2 = DBServiceHelper.Execute(this.Context, sqlST);
                            Log(id + ":LatestSTTo:" + n2);
                        }

                        string sqlStatus = string.Format(@"/*dialect*/
UPDATE a SET a.F_RTA_DESTSTOCKSTATUSID = b.FSTOCKSTATUSID
FROM T_BD_SERIALMASTER a,
     (SELECT t.FSERIALID, t3.FSTOCKSTATUSID
      FROM T_STK_STKTRANSFERINSERIAL t
      LEFT JOIN T_STK_STKTRANSFERINENTRY t1 ON t.FENTRYID = t1.FENTRYID
      LEFT JOIN T_BD_STOCKSTATUS_L t3 ON t3.FSTOCKSTATUSID = t1.FDESTSTOCKSTATUSID AND t3.FLocaleID = 1033
      WHERE t1.FID = {0}) b
WHERE a.FSERIALID = b.FSERIALID", id);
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

        private string ReadStatus(long fid)
        {
            DynamicObjectCollection rs = DBServiceHelper.ExecuteDynamicObject(this.Context,
                "/*dialect*/SELECT FDOCUMENTSTATUS FROM T_STK_STKTRANSFERIN WHERE FID = " + fid);
            return rs.Count == 0 ? "" : Convert.ToString(rs[0]["FDOCUMENTSTATUS"]).Trim();
        }

        private void Log(string message)
        {
            Tools.SaveLog(LogName, message,
                this.logFile + "\\App_Data\\Log\\" + DateTime.Now.ToString("yyyy-MM-dd"));
        }
    }
}