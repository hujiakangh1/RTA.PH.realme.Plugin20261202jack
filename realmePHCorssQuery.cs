using System;
using System.ComponentModel;
using System.Data;
using Kingdee.BOS.App;
using Kingdee.BOS.App.Data;
using Kingdee.BOS.Contracts;
using Kingdee.BOS.Core.Report;
using Kingdee.BOS.Util;
using Kingdee.K3.SCM.App.Stock.Report;

namespace RTA.PH.realme.PlugIn
{
    /// <summary>
    /// 序列号串号查询([扩展]序列号串号查询)取数插件。
    /// 基于 RTA.PH.realme.PlugIn1219wmx 中的 realmePHCorssQuery(反编译源码),原有列和逻辑不变。
    ///
    /// 2026-12-09 新增 5 列(BRD v3.0 C.4、D.10;FR-C06、FR-C07、FR-C09):
    ///   F_ZOZH_LatestDTRefNo     Reference No.            独立表 ZOZH_T_SNLATESTDT(序列号主档不加列,2026-12-10 业务要求)
    ///   F_ZOZH_LatestDTSrcType   Latest DT Source Type    同上(DT / BACKFILL)
    ///   F_ZOZH_LatestDTSrcBillNo Latest DT Source Doc No. 同上
    ///   以上三列在 Latest DT To 为 0(新的销售出库已清空)时显示为空。
    ///   F_ZOZH_LatestInvStatus   Latest Inventory Status  最新 Sell-thru 是已审核未作废的补录单、且该 IMEI 行填了库存状态时取该状态,
    ///                                                     否则取报表原有的库存状态(FSTOCKSTATUSNAME,来自即时库存)
    ///   F_ZOZH_StatusSource      Status Source            Backfill / Inventory
    /// 补录单只在 Latest DT To 不为 0 时使用:新的销售出库清空 Latest DT To 后,补录单状态随之失效(C.4)。
    ///
    /// 报表元数据字段标识、过滤界面显示隐藏列标识必须与上面 5 个列名完全一致。
    /// 前提:表 ZOZH_T_SNLATESTDT、ZOZH_T_STBACKFILL、ZOZH_T_STBACKFILLENTRY 已存在,否则报表报"对象名无效"。
    /// </summary>
    [HotUpdate]
    [Description("序列号串号查询(含 Latest DT 来源、Latest Inventory Status)")]
    public class realmePHCorssQuery : SnCrossQuery
    {
        private string[] customTempTables;

        public override void BuilderReportSqlAndTempTable(IRptParams filter, string tableName)
        {
            IDBService service = ServiceHelper.GetService<IDBService>();
            this.customTempTables = service.CreateTemporaryTableName(base.Context, 1);
            string text = this.customTempTables[0];
            base.BuilderReportSqlAndTempTable(filter, text);

            // {0} 结果临时表 {1} 标准插件生成的临时表 {2} 用户语言
            string sql = string.Format(@"/*dialect*/
select t1.*,t6.FNUMBER F_RTA_SALES,t6L.FNAME F_RTA_SalesName,t2.F_RTA_SALEDATETIME
,t7.FNumber F_RTA_STOCKNUMBER,t7L.FNAME F_RTA_StockNo,t2.F_OLO_ISDEMO,t2.FDOCREATEDATE,t2.LASTUPDATETIME FLASTUPDATETIME,t2.FDOBillNo,t2.F_RTA_RESIGNTIME as F_RTA_REGTIME
,t2.FAreaNumber as FAREA,t2.FRSMNumber as FAREAGROUPING,t2.FCUSTOMERNUMBER,t8R.FName as FCUSTOMERRegion,
t7.FSTOCKTYPE,t8L.FSHORTNAME AS FCUSSHORTNAME,
t8.FREMARK1,t8.FREMARK2,t8.FREMARK3,t8.FREMARK4,case when t9.FSERIALID is null then '0' else '1' end as FGiftType,t12.FName as FInitialSource,t14.FORDERNO
,t16.FSHORTNAME as F_RTA_LatestSDTo,t15.FSHORTNAME as F_RTA_FIRSTDTTO,t19.FNAME FMATERIALGROUP,t2.FISECOMM,t20.FName as FTransInStockStatus,t2.F_RTA_LatestDTDocDate,t21.FSHORTNAME as F_PARV_LatestSTTo
,t2.FARBillNo,t2.FCMRemarks,t2.FCMSeq
,case when t2.F_RTA_FIRSTDTTO > 0 then ISNULL(sl.F_ZOZH_LatestDTRefNo, '') else '' end as F_ZOZH_LatestDTRefNo
,case when t2.F_RTA_FIRSTDTTO > 0 then ISNULL(sl.F_ZOZH_LatestDTSrcType, '') else '' end as F_ZOZH_LatestDTSrcType
,case when t2.F_RTA_FIRSTDTTO > 0 then ISNULL(sl.F_ZOZH_LatestDTSrcBillNo, '') else '' end as F_ZOZH_LatestDTSrcBillNo
,case when be.FENTRYID is not null then ISNULL(bfsL.FNAME, bfsE.FNAME) else t1.FSTOCKSTATUSNAME end as F_ZOZH_LatestInvStatus
,case when be.FENTRYID is not null then 'Backfill' else 'Inventory' end as F_ZOZH_StatusSource
Into {0}
from {1} t1
LEFT JOIN V_OLO_IMEIINFOQUERY_2 t2 ON t1.FSerialID = t2.FSerialID
LEFT JOIN RTA_t_IMEIDETAIL t8  with (nolock) ON t1.FSERIALNO = t8.FBILLNO
LEFT JOIN T_HR_EMPINFO t6  with (nolock) ON t2.F_RTA_SALES=t6.FID
LEFT JOIN T_HR_EMPINFO_L t6L  with (nolock) ON t6.FID=t6L.FID And t6L.FLOCALEID={2}
LEFT JOIN T_BD_STOCK t7  with (nolock) ON t2.FSTOCKID = t7.FSTOCKID
LEFT JOIN T_BD_STOCK_L t7L  with (nolock) ON t2.FSTOCKID = t7L.FSTOCKID And t7L.FLOCALEID={2}
LEFT JOIN T_BD_CUSTOMER_L t8L  with (nolock) ON t7.FCUSTOMERID = t8L.FCUSTID AND t8L.FLOCALEID = 1033
LEFT JOIN T_BD_Department_L t8R  with (nolock) ON t7.F_RTA_CustomerRegion = t8R.FDeptID AND t8R.FLOCALEID = 1033
LEFT JOIN V_OLO_GiftIMEI t9 ON t9.FSERIALID=t1.FSerialID
left join (select min(FBillId) FBillId,t.FSERIALID from T_BD_SERIALBILLTRACE t  with (nolock) where FBILLFORMID = 'SAL_OUTSTOCK' group by t.FSERIALID) t10 on t10.FSERIALID=t1.FSerialID
left join T_SAL_OUTSTOCK t11  with (nolock) on t10.FBillId=t11.FID
left join T_BD_CUSTOMER_L t12  with (nolock) on t12.FCUSTID=t11.FCUSTOMERID AND t12.FLOCALEID = 1033
left join (select max(FBILLTRACEID) FBILLTRACEID,t.FSERIALID from T_BD_SERIALBILLTRACE t  with (nolock) where FBILLFORMID = 'SAL_OUTSTOCK' group by t.FSERIALID) t13 on t13.FSERIALID=t1.FSerialID
left join T_BD_SERIALBILLTRACE_E t14  with (nolock) on t14.FBILLTRACEID=t13.FBILLTRACEID and t14.FORDERTYPE='SAL_SaleOrder'
left join t_bd_customer_l t15  with (nolock) on t15.fcustid=t2.F_RTA_FIRSTDTTO and t15.flocaleid=1033
left join t_bd_customer_l t16  with (nolock) on t16.fcustid=t2.F_RTA_LatestSDTo and t16.flocaleid=1033
left join T_BD_MATERIAL t17  with (nolock) on t17.FMaterialID=t1.FMaterial
left join T_BD_MATERIALGROUP t18 with (nolock) on t17.FMATERIALGROUP=t18.FID
left join T_BD_MATERIALGROUP_L t19 with (nolock) on t19.FID=t18.FID and t19.FLOCALEID={2}
left join T_BD_STOCKSTATUS_L t20 with (nolock) on t20.FSTOCKSTATUSID=t2.F_RTA_DESTSTOCKSTATUSID and t20.FLOCALEID={2}
left join t_bd_customer_l t21  with (nolock) on t21.fcustid=t2.F_PARV_LatestSTTo and t21.flocaleid=1033
left join ZOZH_T_SNLATESTDT sl with (nolock) on sl.FSERIALID = t1.FSerialID
left join ZOZH_T_STBACKFILL bh with (nolock) on sl.F_ZOZH_LatestDTSrcType = 'BACKFILL' and t2.F_RTA_FIRSTDTTO > 0
    and bh.FBILLNO = sl.F_ZOZH_LatestDTSrcBillNo and bh.FDOCUMENTSTATUS = 'C' and bh.FCANCELSTATUS = 'A'
left join ZOZH_T_STBACKFILLENTRY be with (nolock) on be.FID = bh.FID and be.F_ZOZH_SerialId = t1.FSerialID and be.F_ZOZH_StockStatusId > 0
left join T_BD_STOCKSTATUS_L bfsL with (nolock) on bfsL.FSTOCKSTATUSID = be.F_ZOZH_StockStatusId and bfsL.FLOCALEID = {2}
left join T_BD_STOCKSTATUS_L bfsE with (nolock) on bfsE.FSTOCKSTATUSID = be.F_ZOZH_StockStatusId and bfsE.FLOCALEID = 1033
", tableName, text, base.Context.UserLocale.LCID);
            DBUtils.Execute(base.Context, sql);
        }

        public override void CloseReport()
        {
            if (!this.customTempTables.IsNullOrEmptyOrWhiteSpace())
            {
                IDBService service = ServiceHelper.GetService<IDBService>();
                service.DeleteTemporaryTableName(base.Context, this.customTempTables);
                base.CloseReport();
            }
        }

        protected override DataTable GetReportData(string tablename, IRptParams filter)
        {
            DataTable dataTable = Kingdee.BOS.ServiceHelper.DBServiceHelper.ExecuteDataSet(base.Context, string.Format(@"SELECT T1.* FROM ( SELECT ROW_NUMBER() OVER(ORDER BY FSEQ ) AS FIDENTITYID,FSEQ,
FSERIALNO,
FISINUSE,
FINMATERIAL,
FINCUST,
FINSTOCK,
FINA,
FINB,
FINC,
FIND,
FINE,
FMATERIAL,
FMATERIALNUMBER,
FMATERIALNAME,
FMODEL,
FAUXPROPID,
FAUXPROP,
FLOT,
FORG,
FORGNAME,
FSTATE,
FSTOCKSTATUS,
FSTOCKSTATUSNAME,
FCUST,
FCUSTNAME,
FSUPPLY,
FSUPPLYNAME,
FDEPT,
FDEPTNAME,
FSTOCK,
FSTOCKNAME,
FSTOCKLOC,
FPRODUCTDATE,
FINSTOCKDATE,
FGTSTARTDATE,
FGTENDDATE,FFORMID,FSERIALID,FAREA, FAREAGROUPING ,FCUSTOMERNUMBER,FCUSTOMERRegion
,F_RTA_SALES, F_RTA_SalesName,F_RTA_SALEDATETIME,F_RTA_STOCKNUMBER,F_RTA_StockNo,F_OLO_ISDEMO,FDOCREATEDATE,FLASTUPDATETIME,FDOBillNo,F_RTA_REGTIME
,FSTOCKTYPE,FCUSSHORTNAME,
FREMARK1,FREMARK2,FREMARK3,FREMARK4,FGiftType,FInitialSource,FORDERNO,F_RTA_LatestSDTo,F_RTA_FIRSTDTTO,FMATERIALGROUP,FISECOMM,FTransInStockStatus,F_RTA_LatestDTDocDate,F_PARV_LatestSTTo,FARBillNo,FCMRemarks,FCMSeq
,F_ZOZH_LatestDTRefNo,F_ZOZH_LatestDTSrcType,F_ZOZH_LatestDTSrcBillNo,F_ZOZH_LatestInvStatus,F_ZOZH_StatusSource
FROM {0} ) T1 WHERE T1.FIDENTITYID >= {1} {2} ",
                tablename, filter.StartRow,
                (filter.EndRow == -1) ? "" : (" AND T1.FIDENTITYID <= " + filter.EndRow.ToString()))).Tables[0];

            for (int i = 0; i < dataTable.Rows.Count; i++)
            {
                if (dataTable.Rows[i]["FAUXPROPID"] != DBNull.Value && Convert.ToInt64(dataTable.Rows[i]["FAUXPROPID"]) > 0L)
                {
                    dataTable.Rows[i]["FAUXPROP"] = RptCommon.GetAuxPropExtValues(base.Context, this.flexMetadata, this.iserver,
                        ref this.auxPropValues, ref this.auxPropDatas, Convert.ToInt64(dataTable.Rows[i]["FAUXPROPID"]));
                }
                if (dataTable.Rows[i]["FSTOCKLOC"] != DBNull.Value && Convert.ToInt64(dataTable.Rows[i]["FSTOCKLOC"]) >= 0L)
                {
                    dataTable.Rows[i]["FSTOCKLOC"] = RptCommon.GetStockLocExtValues(base.Context, this.flexStockLocMetadata, this.iserver,
                        ref this.stockLocValues, ref this.stockLocDatas, Convert.ToInt64(dataTable.Rows[i]["FSTOCKLOC"]));
                }
            }
            return dataTable;
        }
    }
}
