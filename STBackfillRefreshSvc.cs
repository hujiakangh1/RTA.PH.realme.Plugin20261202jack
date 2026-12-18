using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Kingdee.BOS.Core.DynamicForm.PlugIn;
using Kingdee.BOS.Core.DynamicForm.PlugIn.Args;
using Kingdee.BOS.Orm.DataEntity;
using Kingdee.BOS.ServiceHelper;
using Kingdee.BOS.Util;
using RTA.Common;

namespace RTA.PH.realme.PlugIn
{
    /// <summary>
    /// Sell-thru 补录单(ZOZH_STBackfill)刷新序列号主档 Latest DT(FR-B08、C-R4、AC-B09)。
    ///
    /// 注册(操作服务插件):Save、Audit、UnAudit、Cancel、UnCancel(反作废;测试环境实际操作代码为 UnCancel,UndoCancel 也兼容)。
    ///   Save      :只处理已审核且未作废的单据(即批改 Sell-thru Date,批改走 Save),重算,允许清空。
    ///   Audit     :本单视为已审核,重算;没有候选不清空。
    ///   UnAudit   :排除本单,重算,允许清空。
    ///   Cancel    :只处理已审核单据,排除本单,重算,允许清空。
    ///   UnCancel  :只处理已审核单据,本单计入,重算。
    /// 状态从数据库读(事务已提交),不依赖实体属性名。
    /// 每张单单独 try/catch,出错只写日志,不影响操作结果。
    /// 日志:WebSite\App_Data\Log\<日期>\Sell-thru补录单更新序列号主档.log
    /// </summary>
    [HotUpdate]
    [Description("Sell-thru 补录单 保存(已审核)/审核/反审核/作废/反作废:刷新序列号主档 Latest DT")]
    public class STBackfillRefreshSvc : AbstractOperationServicePlugIn
    {
        private const string LogName = "Sell-thru补录单更新序列号主档.log";
        private string logFile = "C:\\Program Files (x86)\\Kingdee\\K3Cloud\\WebSite";

        public override void AfterExecuteOperationTransaction(AfterExecuteOperationTransaction e)
        {
            string op = (this.FormOperation != null && this.FormOperation.Operation != null)
                ? this.FormOperation.Operation : "";
            if (e.DataEntitys == null) return;

            List<long> ids = new List<long>();
            foreach (DynamicObject bill in e.DataEntitys)
            {
                long id;
                if (long.TryParse(Convert.ToString(bill["Id"]), out id) && id > 0) ids.Add(id);
            }
            if (ids.Count == 0) return;

            Dictionary<long, string[]> status = new Dictionary<long, string[]>();
            try
            {
                DynamicObjectCollection rs = DBServiceHelper.ExecuteDynamicObject(this.Context,
                    "/*dialect*/SELECT FID, FDOCUMENTSTATUS, FCANCELSTATUS FROM ZOZH_T_STBACKFILL WHERE FID IN ("
                    + string.Join(",", ids.Distinct()) + ")");
                foreach (DynamicObject r in rs)
                {
                    status[Convert.ToInt64(r["FID"])] = new string[]
                    {
                        Convert.ToString(r["FDOCUMENTSTATUS"]).Trim(),
                        Convert.ToString(r["FCANCELSTATUS"]).Trim()
                    };
                }
            }
            catch (Exception ex)
            {
                Log("ERROR:" + op + ":status:" + ex.Message);
                return;
            }

            foreach (long id in ids.Distinct())
            {
                try
                {
                    string[] st;
                    if (!status.TryGetValue(id, out st)) continue;
                    bool approved = st[0] == "C";
                    bool active = st[1] == "A";
                    int n;

                    if (op.Equals("Save", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!approved || !active) continue;
                        n = LatestDTRefresher.Refresh(this.Context, LatestDTSource.Backfill, id, true, false, true);
                    }
                    else if (op.Equals("Audit", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!active) continue;
                        n = LatestDTRefresher.Refresh(this.Context, LatestDTSource.Backfill, id, true, false, false);
                    }
                    else if (op.Equals("UnAudit", StringComparison.OrdinalIgnoreCase))
                    {
                        n = LatestDTRefresher.Refresh(this.Context, LatestDTSource.Backfill, id, false, true, true);
                    }
                    else if (op.Equals("Cancel", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!approved) continue;
                        n = LatestDTRefresher.Refresh(this.Context, LatestDTSource.Backfill, id, false, true, true);
                    }
                    else if (op.Equals("UnCancel", StringComparison.OrdinalIgnoreCase)
                          || op.Equals("UndoCancel", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!approved) continue;
                        n = LatestDTRefresher.Refresh(this.Context, LatestDTSource.Backfill, id, true, false, false);
                    }
                    else
                    {
                        continue;
                    }
                    Log(id + ":LatestDT:" + op + ":" + n);
                }
                catch (Exception ex)
                {
                    Log(id + ":ERROR:" + op + ":" + ex.Message);
                }
            }
        }

        private void Log(string message)
        {
            Tools.SaveLog(LogName, message,
                this.logFile + "\\App_Data\\Log\\" + DateTime.Now.ToString("yyyy-MM-dd"));
        }
    }
}
