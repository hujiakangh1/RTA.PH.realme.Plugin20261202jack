using System;
using System.ComponentModel;
using Kingdee.BOS.Core.Bill.PlugIn;
using Kingdee.BOS.Core.DynamicForm.PlugIn.Args;
using Kingdee.BOS.Orm.DataEntity;
using Kingdee.BOS.Util;

namespace RTA.PH.realme.PlugIn
{
    [HotUpdate]
    [Description("Sell-thru 补录单 表单插件:调入仓库按调入客户过滤")]
    public class STBackfillEditPlugin : AbstractBillPlugIn
    {
        public override void BeforeF7Select(BeforeF7SelectEventArgs e)
        {
            base.BeforeF7Select(e);
            if (!"F_ZOZH_InStockId".Equals(e.FieldKey, StringComparison.OrdinalIgnoreCase)) return;

            DynamicObject cust = this.View.Model.GetValue("F_ZOZH_InCustId") as DynamicObject;
            if (cust == null)
            {
                this.View.ShowMessage("Select the Transfer-in Customer first.");
                e.Cancel = true;
                return;
            }
            // 仓库上的"客户"字段标识以仓库 BOS 为准;T_BD_STOCK 的列是 FCUSTOMERID
            string f = "FCUSTOMERID = " + Convert.ToString(cust["Id"]) + " AND FFORBIDSTATUS = 'A'";
            string old = e.ListFilterParameter.Filter;
            e.ListFilterParameter.Filter = string.IsNullOrWhiteSpace(old) ? f : "(" + old + ") AND " + f;
        }

        public override void DataChanged(DataChangedEventArgs e)
        {
            base.DataChanged(e);
            // 调入客户变了,清空已选的调入仓库,避免仓库与客户不一致
            if ("F_ZOZH_InCustId".Equals(e.Field.Key, StringComparison.OrdinalIgnoreCase))
            {
                int n = this.View.Model.GetEntryRowCount("FEntity");
                for (int i = 0; i < n; i++) this.View.Model.SetValue("F_ZOZH_InStockId", null, i);
                this.View.UpdateView("FEntity");
            }
        }
    }
}