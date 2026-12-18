using System;
using System.ComponentModel;
using System.Data;
using System.Linq;
using Kingdee.BOS.Core.DynamicForm.PlugIn;
using Kingdee.BOS.Core.DynamicForm.PlugIn.Args;
using Kingdee.BOS.Core.Metadata;
using Kingdee.BOS.Orm.DataEntity;
using Kingdee.BOS.ServiceHelper;
using Kingdee.BOS.Util;
using RTA.Common;

namespace RTA.realmePH.API.PlugIn.realmePH
{
    [Description("SOA单据批量生成SG_New")]
    [HotUpdate]
    public class BatchSOASGEditNew : AbstractDynamicFormPlugIn
    {
        private string pageId = Guid.NewGuid().ToString();

        internal static bool ShouldGenerateSoa(DataTable receivables, DataTable otherReceivables,
            DataTable collections, DataTable refunds, bool includeCollectionsAndRefunds, bool allCurrencies)
        {
            var rows = receivables.AsEnumerable().Concat(otherReceivables.AsEnumerable());
            if (includeCollectionsAndRefunds)
            {
                rows = rows.Concat(collections.AsEnumerable()).Concat(refunds.AsEnumerable());
            }

            // Match SOA aging: selected-currency amounts, or base amounts for All,
            // mapped through double and truncated per row before calculating the net.
            string balanceField = allCurrencies ? "FBalanceAmt" : "FBalanceAmtFor";
            var calculator = new SOASGBillEditNew();
            decimal netBalance = rows.Sum(row => calculator.setDecimal(Convert.ToDouble(row[balanceField]).ToString()));
            return netBalance != 0m;
        }

        public override void ButtonClick(ButtonClickEventArgs e)
        {
            base.ButtonClick(e);
            if (!string.Equals(e.Key, "F_RTA_Button", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string batchGuid = DateTime.Now.ToString("yyyy.MM.dd.HH.mm.ss.fff");
            var selectedCustomers = (DynamicObjectCollection)Model.GetValue("F_RTA_Customs");
            var selectedCurrencies = (DynamicObjectCollection)Model.GetValue("F_RTA_Currencys");
            string customerIds = string.Join(",", selectedCustomers.Select(customer => customer["F_RTA_Customs_Id"]).Concat(new object[] { -1 }));
            string currencyIds = string.Join(",", selectedCurrencies.Select(currency => currency["F_RTA_Currencys_Id"]).Concat(new object[] { -1 }));
            bool allCurrencies = selectedCurrencies.Any(currency =>
                string.Equals(Convert.ToString(((DynamicObject)currency["F_RTA_Currencys"])["Number"]), "All", StringComparison.Ordinal));

            string beginDate = Model.GetValue("F_RTA_DateFrom").ToString();
            string endDate = Model.GetValue("F_RTA_DateTo").ToString();
            bool includeUnaudit = (bool)Model.GetValue("F_RTA_IncludeUnaudit");
            bool includeCollectionsAndRefunds = (bool)Model.GetValue("F_RTA_IACCheckBox");
            bool showBeginningBalanceDetails = (bool)Model.GetValue("F_RTA_BBIDCheckBox");
            bool showWriteoffDetails = (bool)Model.GetValue("F_RTA_IWDCheckBox");
            bool agingByMonth = (bool)Model.GetValue("F_RTA_MonthOrDays");
            // If the batch form has no date-basis option, use the SOA due-date default.
            bool agingByDocumentDate = View.BusinessInfo.GetField("F_RTA_DocOrDueDate") != null
                && Convert.ToBoolean(Model.GetValue("F_RTA_DocOrDueDate"));

            DynamicObject[] customers = Tools.GetItemArray(Context, "BD_Customer", "FCUSTID in (" + customerIds + ")", "");
            DynamicObject[] currencies = Tools.GetItemArray(Context, "BD_Currency", "FCURRENCYID in (" + currencyIds + ")", "");
            string queryCurrencies = allCurrencies ? string.Empty : currencyIds;
            DataTable otherReceivables = SOASGBillEditNew.GetOtherReceivableDataBySql(endDate, includeUnaudit, customerIds, queryCurrencies, Context);
            DataTable receivables = SOASGBillEditNew.GetReceivableDataSql(endDate, includeUnaudit, customerIds, queryCurrencies, Context);
            DataTable collections = SOASGBillEditNew.GetReceiveDataSql(endDate, includeUnaudit, customerIds, queryCurrencies, Context);
            DataTable refunds = SOASGBillEditNew.GetRefundDataSql(endDate, includeUnaudit, customerIds, queryCurrencies, Context);
            long orgId = Context.CurrentOrganizationInfo.ID;
            string createOrgNumber = OrganizationServiceHelper.GetOrgNumberById(Context, orgId);

            foreach (DynamicObject customer in customers)
            {
                foreach (DynamicObject currency in currencies)
                {
                    bool statementAllCurrencies = string.Equals(Convert.ToString(currency["Number"]), "All", StringComparison.Ordinal);
                    string rowFilter = "FContactUnitID=" + customer["Id"];
                    if (!statementAllCurrencies)
                    {
                        rowFilter += " AND FCURRENCYID=" + currency["Id"];
                    }

                    otherReceivables.DefaultView.RowFilter = rowFilter;
                    receivables.DefaultView.RowFilter = rowFilter;
                    collections.DefaultView.RowFilter = rowFilter;
                    refunds.DefaultView.RowFilter = rowFilter;
                    DataTable customerOtherReceivables = otherReceivables.DefaultView.ToTable();
                    DataTable customerReceivables = receivables.DefaultView.ToTable();
                    DataTable customerCollections = includeCollectionsAndRefunds
                        ? collections.DefaultView.ToTable() : collections.Clone();
                    DataTable customerRefunds = includeCollectionsAndRefunds
                        ? refunds.DefaultView.ToTable() : refunds.Clone();

                    DataTable statementReceivables = SOASGBillEditNew.FilterReceivablesForSoa(
                        customerReceivables, agingByMonth, agingByDocumentDate, DateTime.Parse(endDate).Date, createOrgNumber);

                    bool shouldGenerate = ShouldGenerateSoa(statementReceivables, customerOtherReceivables,
                        customerCollections, customerRefunds, includeCollectionsAndRefunds, statementAllCurrencies);
                    if (shouldGenerate)
                    {
                        var metadata = (FormMetadata)MetaDataServiceHelper.Load(Context, "RTA_SOABILL", true);
                        var soa = new DynamicObject(metadata.BusinessInfo.GetDynamicObjectType());
                        soa["F_RTA_IACCheckBox"] = includeCollectionsAndRefunds;
                        soa["F_RTA_BBIDCheckBox"] = showBeginningBalanceDetails;
                        soa["F_RTA_IWDCheckBox"] = showWriteoffDetails;
                        soa["F_RTA_IncludeUnaudit"] = includeUnaudit;
                        soa["F_RTA_DocOrDueDate"] = agingByDocumentDate;
                        soa["F_RTA_EndDate"] = DateTime.Parse(endDate);
                        soa["F_RTA_BeginDate"] = DateTime.Parse(beginDate);
                        soa["F_RTA_Custom_Id"] = customer["Id"];
                        soa["F_RTA_Custom"] = customer;
                        soa["F_RTA_Curr_Id"] = currency["Id"];
                        soa["F_RTA_Curr"] = currency;
                        soa["F_RTA_Batchguid"] = batchGuid;
                        soa["DocumentStatus"] = "C";
                        soa["FCreateOrgId_Id"] = orgId;
                        soa["FUseOrgId_Id"] = orgId;
                        soa["FCreateDate"] = DateTime.Now;
                        soa["F_RTA_MonthOrDays"] = agingByMonth;
                        soa["F_RTA_IsShowCurr"] = statementAllCurrencies;

                        var billPlugin = new SOASGBillEditNew { OrgId = orgId.ToString() };
                        decimal outstandingBalance = 0m;
                        billPlugin.CreateObj(soa, Context, ref outstandingBalance, customerReceivables,
                            customerOtherReceivables, customerCollections, customerRefunds);

                        string saveError = Tools.SaveData(soa, Context, "RTA_SOABILL", 0);
                        if (!ObjectUtils.IsNullOrEmptyOrWhiteSpace(saveError))
                        {
                            throw new Exception(saveError);
                        }
                    }

                    View.InvokeFieldUpdateService("F_RTA_Custom", 0);
                }
            }

            string batchFilter = "F_RTA_Batchguid='" + batchGuid + "'";
            DBServiceHelper.Execute(Context, "/*dialect*/Update RTA_t_SOABILL SET F_RTA_BATCHGUID=F_RTA_BATCHGUID WHERE " + batchFilter);
            pageId = Tools.ListFromPanel(View, "RTA_SOABILL", "F_RTA_Panel", pageId, batchFilter);
        }
    }
}
