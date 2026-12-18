extern alias RealmePHLegacy;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Linq;
using System.Text;
using Kingdee.BOS;
using Kingdee.BOS.Core.DynamicForm.PlugIn.Args;
using Kingdee.BOS.Core.DynamicForm.PlugIn.ControlModel;
using Kingdee.BOS.Core.Metadata;
using Kingdee.BOS.Orm.DataEntity;
using Kingdee.BOS.ServiceHelper;
using Kingdee.BOS.Util;
using AbstractRTABillPlugIn = RealmePHLegacy::RTA.realmePH.API.PlugIn.realmePH.AbstractRTABillPlugIn;

namespace RTA.realmePH.API.PlugIn.realmePH
{
	// Token: 0x0200006E RID: 110
	[Description("SOA单据加载SGNew")]
	[HotUpdate]
	public class SOASGBillEditNew : AbstractRTABillPlugIn
	{
		// Token: 0x060004EA RID: 1258 RVA: 0x0003BBC0 File Offset: 0x00039DC0
		public override void AfterBindData(EventArgs e)
		{
			base.AfterBindData(e);
			bool flag = base.View.OpenParameter.Status == 0;
			if (flag)
			{
			}
			this.OrgId = base.Context.CurrentOrganizationInfo.ID.ToString();
			EntryGrid control = base.View.GetControl<EntryGrid>("FEntity");
			control.SetCustomPropertyValue("AllowSorting", false);
		}

		// Token: 0x060004EB RID: 1259 RVA: 0x0003BC30 File Offset: 0x00039E30
		public override void AfterButtonClick(AfterButtonClickEventArgs e)
		{
			base.AfterButtonClick(e);
			bool flag = e.Key.ToUpper() == "F_RTA_BUTTON";
			if (flag)
			{
				this.Model.DeleteEntryData("FEntity");
				base.View.UpdateView("FEntity");
				DynamicObject dataObject = this.Model.DataObject;
				decimal num = 0m;
				this.CreateObj(dataObject, base.Context, ref num, null, null, null, null);
				base.View.UpdateView("F_RTA_OutStandBalance");
				base.View.UpdateView("F_RTA_Current");
				base.View.UpdateView("F_RTA_130");
				base.View.UpdateView("F_RTA_3160");
				base.View.UpdateView("F_RTA_6190");
				base.View.UpdateView("F_RTA_91120");
				base.View.UpdateView("F_RTA_Over120");
				base.View.UpdateView("FEntity");
			}
		}

		private static string GetCreateOrgNumber(DynamicObject soaObject, Context ctx)
		{
			object createOrgId = DynamicObjectUtils.Contains(soaObject, "FCreateOrgId") ? soaObject["FCreateOrgId"] : null;
			if (createOrgId is DynamicObject createOrg)
			{
				createOrgId = createOrg["Id"];
			}
			if ((createOrgId == null || createOrgId == DBNull.Value) && DynamicObjectUtils.Contains(soaObject, "FCreateOrgId_Id"))
			{
				createOrgId = soaObject["FCreateOrgId_Id"];
			}

			long id = createOrgId == DBNull.Value ? 0 : Convert.ToInt64(createOrgId);
			return id > 0 ? OrganizationServiceHelper.GetOrgNumberById(ctx, id) : null;
		}

		private static bool IsExpiredNegativeReceivable(object originalAmount, DateTime agingDate,
			bool agingByMonth, DateTime endDate, string createOrgNumber)
		{
			if (createOrgNumber?.StartsWith("1", StringComparison.Ordinal) != true
				|| originalAmount == null || originalAmount == DBNull.Value
				|| Convert.ToDecimal(originalAmount) >= 0m)
			{
				return false;
			}

			int age = agingByMonth ? GetMonthDifference(endDate, agingDate) : endDate.Subtract(agingDate).Days;
			return age >= (agingByMonth ? 4 : 91);
		}

		internal static DataTable FilterReceivablesForSoa(DataTable receivables, bool agingByMonth,
			bool agingByDocumentDate, DateTime endDate, string createOrgNumber)
		{
			if (createOrgNumber?.StartsWith("1", StringComparison.Ordinal) != true)
			{
				return receivables;
			}

			// Work on a copy: batch generation reuses the source data for other customers.
			DataTable result = receivables.Clone();
			string dateField = agingByDocumentDate ? "FDATE" : "FENDDATE";
			foreach (DataRow row in receivables.Rows)
			{
				if (!IsExpiredNegativeReceivable(row["FALLAMOUNTFOR"], Convert.ToDateTime(row[dateField]),
					agingByMonth, endDate, createOrgNumber))
				{
					result.ImportRow(row);
				}
			}
			return result;
		}

		private static void FilterExpiredWriteoffDetails(DataTable writeoffs, DataTable receivables,
			bool agingByMonth, bool agingByDocumentDate, DateTime endDate, string createOrgNumber)
		{
			if (createOrgNumber?.StartsWith("1", StringComparison.Ordinal) != true)
			{
				return;
			}

			string dateField = agingByDocumentDate ? "FDATE" : "FENDDATE";
			var expiredPlans = new HashSet<Tuple<long, long>>();
			foreach (DataRow row in receivables.Rows)
			{
				if (IsExpiredNegativeReceivable(row["FALLAMOUNTFOR"], Convert.ToDateTime(row[dateField]),
					agingByMonth, endDate, createOrgNumber))
				{
					expiredPlans.Add(Tuple.Create(Convert.ToInt64(row["FID"]), Convert.ToInt64(row["FPlanId"])));
				}
			}
			// Match the source installment, so an unexpired plan on the same bill remains visible.
			for (int i = writeoffs.Rows.Count - 1; i >= 0; i--)
			{
				DataRow row = writeoffs.Rows[i];
				if (string.Equals(Convert.ToString(row["FSOURCEFROMID"]), "AR_receivable", StringComparison.OrdinalIgnoreCase)
					&& expiredPlans.Contains(Tuple.Create(Convert.ToInt64(row["FSRCBILLID"]), Convert.ToInt64(row["FSRCROWID"]))))
				{
					writeoffs.Rows.RemoveAt(i);
				}
			}
		}

		// Token: 0x060004EC RID: 1260 RVA: 0x0003BD38 File Offset: 0x00039F38
		public void CreateObj(DynamicObject SOAObject, Context ctx, ref decimal outStandBalance, DataTable ReceivableDt = null, DataTable OtherRecdt = null, DataTable ReceiveDt = null, DataTable RefundDt = null)
		{
			string createOrgNumber = GetCreateOrgNumber(SOAObject, ctx);
			this.SEQ = 0;
			DateTime dateTime = (DateTime)SOAObject["FCreateDate"];
			dateTime = new DateTime(dateTime.Year, dateTime.Month, dateTime.Day);
			bool flag = (bool)SOAObject["F_RTA_IncludeUnaudit"];
			bool flag2 = (bool)SOAObject["F_RTA_IACCheckBox"];
			bool flag3 = (bool)SOAObject["F_RTA_BBIDCheckBox"];
			bool flag4 = (bool)SOAObject["F_RTA_IWDCheckBox"];
			bool flag5 = (bool)SOAObject["F_RTA_MonthOrDays"];
			this.DateFileId = (((bool)SOAObject["F_RTA_DocOrDueDate"]) ? "FDATE" : "FENDDATE");
			this.thisEntry = SOAObject["FEntity"] as DynamicObjectCollection;
			this.thisEntry.Clear();
			string text = Convert.ToDateTime(SOAObject["F_RTA_EndDate"]).ToString("yyyy-MM-dd");
			string text2 = Convert.ToDateTime(SOAObject["F_RTA_BeginDate"]).ToString("yyyy-MM-dd");
			string text3 = (SOAObject["F_RTA_Custom"] as DynamicObject)["Id"].ToString();
			string text4 = "";
			string text5 = "";
			bool flag6 = true;
			bool flag7 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(SOAObject["F_RTA_Curr"] as DynamicObject) && (SOAObject["F_RTA_Curr"] as DynamicObject)["Number"].ToString() != "All";
			if (flag7)
			{
				text4 = (SOAObject["F_RTA_Curr"] as DynamicObject)["Id"].ToString();
				text5 = string.Format(" and FCurrencyID='{0}' ", text4);
				flag6 = false;
			}
			string text6 = string.Format("/*dialect*/SELECT E.FCurrencyID CURRFNUMBER,FSRCBILLNO,FSRCDATE,FSOURCEFROMID,E.FSRCBILLID,E.FSRCROWID,FENDDATE,FCURWRITTENOFFAMOUNTFOR,FCURWRITTENOFFAMOUNT,wr.FREMARK,rcl.FNAME as REName, e.FID, eH.FREPORTDATE from T_AR_RECMacthLogENTRY  e\r\n                                    left join T_AR_RECMACTHLOGENTRY_T t on t.FENTRYID=e.FENTRYID\r\n\t\t\t\t\t\t\t\t\tleft join ({5}) wr on wr.BillType=FSOURCEFROMID and wr.fbillno=FSRCBILLNO\r\n\t\t\t\t\t\t\t\t\tleft join T_BD_RECCONDITION_L rcl on rcl.fid=wr.FPAYCONDITON and rcl.FLOCALEID={0}\r\n                                    left join T_AR_RECMACTHLOG eH ON e.FID=eH.FID\r\n                                    where FCONTACTUNITTYPE='BD_Customer' and FCONTACTUNIT={1} {2} and eH.FREPORTDATE >= '{3}' and eH.FREPORTDATE<= '{4}' ", new object[]
			{
				ctx.UserLocale.LCID,
				text3,
				text5,
				text2,
				Convert.ToDateTime(text).ToString("yyyy-MM-dd 23:59:59"),
				SOASGBillEditNew.V_WithRECMacthLog()
			});
			decimal num = 0m;
			decimal num2 = 0m;
			bool flag8 = OtherRecdt == null;
			if (flag8)
			{
				OtherRecdt = SOASGBillEditNew.GetOtherReceivableDataBySql(text, flag, text3, text4, ctx);
			}
			bool flag9 = ReceivableDt == null;
			if (flag9)
			{
				ReceivableDt = SOASGBillEditNew.GetReceivableDataSql(text, flag, text3, text4, ctx);
			}
			bool flag10 = !flag2;
			if (flag10)
			{
				text3 = "-1";
			}
			bool flag11 = ReceiveDt == null;
			if (flag11)
			{
				ReceiveDt = SOASGBillEditNew.GetReceiveDataSql(text, flag, text3, text4, ctx);
			}
			bool flag12 = RefundDt == null;
			if (flag12)
			{
				RefundDt = SOASGBillEditNew.GetRefundDataSql(text, flag, text3, text4, ctx);
			}
			DataTable dataTable = this.BuildDataTable4All();
			// Filter before B/F, detail rows and totals, so every SOA section uses the same scope.
			DataTable statementReceivables = FilterReceivablesForSoa(ReceivableDt, flag5,
				this.DateFileId == "FDATE", Convert.ToDateTime(text), createOrgNumber);
			this.AddDataTable(ref dataTable, statementReceivables, ARRec);
			this.AddDataTable(ref dataTable, OtherRecdt, "Other Receivable");
			this.AddDataTable(ref dataTable, ReceiveDt, "Collection Note");
			this.AddDataTable(ref dataTable, RefundDt, "Refund Note");
			DataView dataView = new DataView(dataTable);
			dataView.Sort = "FDate ASC, FBillNo ASC";
			decimal.TryParse(dataTable.Compute("sum(FBalanceAmt)", "FDate<'" + text2 + "'").ToString(), out num);
			decimal.TryParse(dataTable.Compute("sum(FBalanceAmtb)", "FDate<'" + text2 + "'").ToString(), out num2);
			decimal num3 = num;
			decimal num4 = num2;
			this.AddRows(dataView, text2, flag3, true, 0m, flag6, ctx);
			DynamicObject dynamicObject = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
			dynamicObject["F_RTA_InvNo"] = "B/F";
			dynamicObject["F_RTA_REName"] = "Beginning Balance";
			dynamicObject["F_RTA_Balance"] = num3;
			dynamicObject["F_RTA_BalanceCurr"] = num4;
			this.SEQ++;
			dynamicObject["SEQ"] = this.SEQ;
			this.thisEntry.Add(dynamicObject);
			this.AddRows(dataView, text2, flag3, false, num3, flag6, ctx);
			decimal num5 = 0m;
			decimal num6 = 0m;
			decimal num7 = 0m;
			decimal num8 = 0m;
			decimal num9 = 0m;
			decimal num10 = 0m;
			this.CalulateAging(dataView, flag5, Convert.ToDateTime(text), ref num5, ref num6, ref num7, ref num8, ref num9, ref num10, flag6, createOrgNumber);
			SOAObject["F_RTA_Current"] = num5;
			SOAObject["F_RTA_130"] = num6;
			SOAObject["F_RTA_3160"] = num7;
			SOAObject["F_RTA_6190"] = num8;
			SOAObject["F_RTA_91120"] = num9;
			SOAObject["F_RTA_Over120"] = num10;
			bool flag13 = DynamicObjectUtils.Contains(SOAObject, "F_RTA_Over90");
			if (flag13)
			{
				SOAObject["F_RTA_Over90"] = num9 + num10;
			}
			outStandBalance = num5 + num6 + num7 + num8 + num9 + num10;
			SOAObject["F_RTA_OutStandBalance"] = outStandBalance;
			bool flag14 = flag6;
			if (flag14)
			{
				this.AddRowsGroupSub(ctx);
			}
			bool flag15 = flag4;
			if (flag15)
			{
				DynamicObject dynamicObject2 = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
				dynamicObject2["F_RTA_InvNo"] = "Writeoff Details";
				this.SEQ++;
				dynamicObject2["SEQ"] = this.SEQ;
				this.thisEntry.Add(dynamicObject2);
				DataTable dataTable2 = DBServiceHelper.ExecuteDataSet(ctx, text6).Tables[0];
				FilterExpiredWriteoffDetails(dataTable2, ReceivableDt, flag5,
					this.DateFileId == "FDATE", Convert.ToDateTime(text), createOrgNumber);
				bool flag16 = flag6;
				if (flag16)
				{
					var enumerable = from p in dataTable2.AsEnumerable()
						where !ObjectUtils.IsNullOrEmptyOrWhiteSpace(p["CURRFNUMBER"].ToString())
						group p by new
						{
							CURRFNUMBER = p["CURRFNUMBER"]
						} into p
						select new { p.Key.CURRFNUMBER };
					bool flag17 = enumerable.Any();
					if (flag17)
					{
						using (var enumerator = enumerable.GetEnumerator())
						{
							while (enumerator.MoveNext())
							{
								var item = enumerator.Current;
								EnumerableRowCollection<DataRow> enumerableRowCollection = from p in dataTable2.AsEnumerable()
									where p["CURRFNUMBER"].ToString() == item.CURRFNUMBER.ToString()
									select p;
								decimal num11 = 0m;
								decimal num12 = 0m;
								decimal num13 = 0m;
								decimal num14 = 0m;
								foreach (DataRow dataRow in enumerableRowCollection)
								{
									DynamicObject dynamicObject3 = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
									dynamicObject3["F_RTA_Currency_Id"] = dataRow["CURRFNUMBER"];
									DynamicObject[] array = BusinessDataServiceHelper.Load(ctx, new object[] { dataRow["CURRFNUMBER"] }, (MetaDataServiceHelper.Load(ctx, "BD_Currency", true) as FormMetadata).BusinessInfo.GetDynamicObjectType());
									dynamicObject3["F_RTA_Currency"] = array[0];
									dynamicObject3["F_RTA_Date"] = dataRow["FREPORTDATE"];
									dynamicObject3["F_RTA_InvNo"] = dataRow["FSRCBILLNO"];
									dynamicObject3["F_RTA_Remark"] = dataRow["FREMARK"];
									dynamicObject3["F_RTA_REName"] = "Write-off SN:" + Convert.ToString(dataRow["FID"]);
									string text7 = dataRow["FSOURCEFROMID"].ToString();
									string text8 = text7;
									if (!(text8 == "AR_receivable") && !(text8 == "AR_OtherRecAble"))
									{
										if (text8 == "AR_RECEIVEBILL" || text8 == "AR_REFUNDBILL")
										{
											dynamicObject3["F_RTA_Credit"] = dataRow["FCURWRITTENOFFAMOUNTFOR"];
											dynamicObject3["F_RTA_CreditCurr"] = dataRow["FCURWRITTENOFFAMOUNT"];
											num11 += Convert.ToDecimal(dataRow["FCURWRITTENOFFAMOUNTFOR"]);
											num12 += Convert.ToDecimal(dataRow["FCURWRITTENOFFAMOUNT"]);
										}
									}
									else
									{
										dynamicObject3["F_RTA_Debit"] = dataRow["FCURWRITTENOFFAMOUNTFOR"];
										dynamicObject3["F_RTA_DebitCurr"] = dataRow["FCURWRITTENOFFAMOUNT"];
										dynamicObject3["F_RTA_DueDate"] = dataRow["FENDDATE"];
										num13 += Convert.ToDecimal(dataRow["FCURWRITTENOFFAMOUNTFOR"]);
										num14 += Convert.ToDecimal(dataRow["FCURWRITTENOFFAMOUNT"]);
									}
									this.SEQ++;
									dynamicObject3["SEQ"] = this.SEQ;
									this.thisEntry.Add(dynamicObject3);
								}
								DynamicObject dynamicObject4 = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
								dynamicObject4["F_RTA_InvNo"] = "小计";
								dynamicObject4["F_RTA_Debit"] = num13;
								dynamicObject4["F_RTA_Credit"] = num11;
								dynamicObject4["F_RTA_DebitCurr"] = num14;
								dynamicObject4["F_RTA_CreditCurr"] = num12;
								this.SEQ++;
								dynamicObject4["SEQ"] = this.SEQ;
								this.thisEntry.Add(dynamicObject4);
							}
						}
					}
				}
				else
				{
					foreach (object obj in dataTable2.Rows)
					{
						DataRow dataRow2 = (DataRow)obj;
						DynamicObject dynamicObject5 = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
						dynamicObject5["F_RTA_Currency_Id"] = dataRow2["CURRFNUMBER"];
						DynamicObject[] array2 = BusinessDataServiceHelper.Load(ctx, new object[] { dataRow2["CURRFNUMBER"] }, (MetaDataServiceHelper.Load(ctx, "BD_Currency", true) as FormMetadata).BusinessInfo.GetDynamicObjectType());
						dynamicObject5["F_RTA_Currency"] = array2[0];
						dynamicObject5["F_RTA_Date"] = dataRow2["FREPORTDATE"];
						dynamicObject5["F_RTA_InvNo"] = dataRow2["FSRCBILLNO"];
						dynamicObject5["F_RTA_Remark"] = dataRow2["FREMARK"];
						dynamicObject5["F_RTA_REName"] = "Write-off SN:" + Convert.ToString(dataRow2["FID"]);
						string text9 = dataRow2["FSOURCEFROMID"].ToString();
						string text10 = text9;
						if (!(text10 == "AR_receivable") && !(text10 == "AR_OtherRecAble"))
						{
							if (text10 == "AR_RECEIVEBILL" || text10 == "AR_REFUNDBILL")
							{
								dynamicObject5["F_RTA_Credit"] = dataRow2["FCURWRITTENOFFAMOUNTFOR"];
								dynamicObject5["F_RTA_CreditCurr"] = dataRow2["FCURWRITTENOFFAMOUNT"];
							}
						}
						else
						{
							dynamicObject5["F_RTA_Debit"] = dataRow2["FCURWRITTENOFFAMOUNTFOR"];
							dynamicObject5["F_RTA_DebitCurr"] = dataRow2["FCURWRITTENOFFAMOUNT"];
							dynamicObject5["F_RTA_DueDate"] = dataRow2["FENDDATE"];
						}
						this.SEQ++;
						dynamicObject5["SEQ"] = this.SEQ;
						this.thisEntry.Add(dynamicObject5);
					}
				}
			}
			this.AddRowsGroupSum(ctx, flag6);
		}

		// Token: 0x060004ED RID: 1261 RVA: 0x0003C9FC File Offset: 0x0003ABFC
		private void CalulateAging(DataView dvData, bool bAgingByMonth, DateTime endDate, ref decimal current, ref decimal current1to30, ref decimal current31to60, ref decimal current61to90, ref decimal current91to120, ref decimal currentOver120, bool isShowSub, string createOrgNumber)
		{
			foreach (object obj in dvData)
			{
				DataRowView dataRowView = (DataRowView)obj;
				DateTime agingDate = Convert.ToDateTime(dataRowView[this.DateFileId]);
				int age = bAgingByMonth
					? GetMonthDifference(endDate, agingDate)
					: endDate.Subtract(agingDate).Days;
				if (string.Equals(dataRowView["REName"] as string, ARRec, StringComparison.Ordinal)
					&& IsExpiredNegativeReceivable(dataRowView["F_RTA_AMOUNTFOR"], agingDate,
						bAgingByMonth, endDate, createOrgNumber))
				{
					continue;
				}

				if (bAgingByMonth)
				{
					int monthDifference = age;
					bool flag = monthDifference <= 0;
					if (flag)
					{
						current += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
					}
					else
					{
						bool flag2 = monthDifference == 1;
						if (flag2)
						{
							current1to30 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
						}
						else
						{
							bool flag3 = monthDifference == 2;
							if (flag3)
							{
								current31to60 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
							}
							else
							{
								bool flag4 = monthDifference == 3;
								if (flag4)
								{
									current61to90 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
								}
								else
								{
									bool flag5 = monthDifference == 4;
									if (flag5)
									{
										current91to120 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
									}
									else
									{
										bool flag6 = monthDifference >= 5;
										if (flag6)
										{
											currentOver120 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
										}
									}
								}
							}
						}
					}
				}
				else
				{
					int days = age;
					bool flag7 = days <= 0;
					if (flag7)
					{
						current += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
					}
					else
					{
						bool flag8 = days >= 1 && days <= 30;
						if (flag8)
						{
							current1to30 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
						}
						else
						{
							bool flag9 = days >= 31 && days <= 60;
							if (flag9)
							{
								current31to60 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
							}
							else
							{
								bool flag10 = days >= 61 && days <= 90;
								if (flag10)
								{
									current61to90 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
								}
								else
								{
									bool flag11 = days >= 91 && days <= 120;
									if (flag11)
									{
										current91to120 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
									}
									else
									{
										bool flag12 = days >= 121;
										if (flag12)
										{
											currentOver120 += ((!isShowSub) ? Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmt"].ToString())) : Convert.ToDecimal(this.setDecimal(dataRowView["FBalanceAmtb"].ToString())));
										}
									}
								}
							}
						}
					}
				}
			}
		}

		// Token: 0x060004EE RID: 1262 RVA: 0x0003CF68 File Offset: 0x0003B168
		public decimal setDecimal(string strNumber)
		{
			decimal num = decimal.Parse(strNumber);
			return Math.Truncate(num * 100m) / 100m;
		}

		// Token: 0x060004EF RID: 1263 RVA: 0x0003CFA4 File Offset: 0x0003B1A4
		private DataTable BuildDataTable4All()
		{
			DataTable dataTable = new DataTable();
			DataColumn dataColumn = new DataColumn("FBillNo", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("SOFBillno", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("CURRFNUMBER", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FDATE", Type.GetType("System.DateTime"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FENDDATE", Type.GetType("System.DateTime"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FREMARK", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("REName", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FBalanceAmt", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FBalanceAmtb", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("F_RTA_AMOUNTFOR", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("F_RTA_AMOUNT_D", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			return dataTable;
		}

		// Token: 0x060004F0 RID: 1264 RVA: 0x0003D134 File Offset: 0x0003B334
		private void AddDataTable(ref DataTable dtAll, DataTable dt, string DocType)
		{
			foreach (object obj in dt.Rows)
			{
				DataRow dataRow = (DataRow)obj;
				DataRow dataRow2 = dtAll.NewRow();
				dataRow2["CURRFNUMBER"] = dataRow["CURRFNUMBER"];
				dataRow2["SOFBillno"] = dataRow["SOFBillno"];
				dataRow2["FDATE"] = dataRow["FDATE"];
				dataRow2["FENDDATE"] = dataRow["FENDDATE"];
				dataRow2["FBillNo"] = dataRow["FBillNo"];
				dataRow2["FREMARK"] = dataRow["FREMARK"];
				dataRow2["REName"] = DocType;
				dataRow2["FBalanceAmt"] = dataRow["FBalanceAmtFor"];
				dataRow2["FBalanceAmtb"] = dataRow["FBalanceAmt"];
				dataRow2["F_RTA_AMOUNTFOR"] = dataRow["FALLAMOUNTFOR"];
				dataRow2["F_RTA_AMOUNT_D"] = dataRow["FALLAMOUNT"];
				dtAll.Rows.Add(dataRow2);
			}
		}

		// Token: 0x060004F1 RID: 1265 RVA: 0x0003D2A8 File Offset: 0x0003B4A8
		public void AddRows(DataTable AddDt, string BeginDate, bool FirstShowdetail)
		{
			foreach (object obj in AddDt.Rows)
			{
				DataRow dataRow = (DataRow)obj;
				bool flag = !FirstShowdetail && Convert.ToDateTime(dataRow["FDATE"]) < Convert.ToDateTime(BeginDate);
				if (!flag)
				{
					bool flag2 = Convert.ToDecimal(dataRow["FBalanceAmt"]) == 0m;
					if (!flag2)
					{
						DynamicObject dynamicObject = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
						dynamicObject["F_RTA_Date"] = dataRow["FDATE"];
						dynamicObject["F_RTA_DueDate"] = dataRow["FENDDATE"];
						dynamicObject["F_RTA_InvNo"] = dataRow["FBillNo"];
						dynamicObject["SOFBillno"] = dataRow["SOFBillno"];
						dynamicObject["F_RTA_Remark"] = dataRow["FREMARK"];
						dynamicObject["F_RTA_REName"] = dataRow["REName"];
						dynamicObject["F_RTA_AMOUNT_D"] = dataRow["F_RTA_AMOUNT_D"];
						dynamicObject["F_RTA_AMOUNTFOR"] = dataRow["F_RTA_AMOUNTFOR"];
						decimal num = Convert.ToDecimal(dataRow["FBalanceAmt"]);
						bool flag3 = num > 0m;
						if (flag3)
						{
							dynamicObject["F_RTA_Debit"] = dataRow["FBalanceAmt"];
						}
						else
						{
							dynamicObject["F_RTA_Credit"] = dataRow["FBalanceAmt"];
						}
						this.SEQ++;
						dynamicObject["SEQ"] = this.SEQ;
						this.thisEntry.Add(dynamicObject);
					}
				}
			}
		}

		// Token: 0x060004F2 RID: 1266 RVA: 0x0003D4B8 File Offset: 0x0003B6B8
		private DataTable BuildDataTable4AllNew()
		{
			DataTable dataTable = new DataTable();
			DataColumn dataColumn = new DataColumn("FBillNo", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("SOFBillno", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("CURRFNUMBER", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FDATE", Type.GetType("System.DateTime"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FENDDATE", Type.GetType("System.DateTime"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("FREMARK", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("REName", Type.GetType("System.String"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("DebitAmt", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("DebitAmtb", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("LenderAmt", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("LenderAmtb", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("BeginAmt", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("BeginAmtb", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("F_RTA_AMOUNTFOR", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			dataColumn = new DataColumn("F_RTA_AMOUNT_D", Type.GetType("System.Double"));
			dataTable.Columns.Add(dataColumn);
			return dataTable;
		}

		// Token: 0x060004F3 RID: 1267 RVA: 0x0003D6D0 File Offset: 0x0003B8D0
		public void AddRowsGroupSub(Context ctx)
		{
			DataTable dataTable = this.dataView1.ToTable();
			DataTable dataTable2 = this.dataView2.ToTable();
			dataTable.Merge(dataTable2);
			DataView defaultView = dataTable.DefaultView;
			var enumerable = from DataRowView p in defaultView
				where !ObjectUtils.IsNullOrEmptyOrWhiteSpace(p["CURRFNUMBER"].ToString())
				group p by new
				{
					CURRFNUMBER = p["CURRFNUMBER"]
				} into p
				select new { p.Key.CURRFNUMBER };
			bool flag = enumerable.Any();
			if (flag)
			{
				using (var enumerator = enumerable.GetEnumerator())
				{
					while (enumerator.MoveNext())
					{
						var item = enumerator.Current;
						IEnumerable<DataRowView> enumerable2 = from DataRowView p in defaultView
							where p["CURRFNUMBER"].ToString() == item.CURRFNUMBER.ToString()
							select p;
						decimal num = 0m;
						decimal num2 = 0m;
						decimal num3 = 0m;
						decimal num4 = 0m;
						decimal num5 = 0m;
						decimal num6 = 0m;
						decimal num7 = 0m;
						decimal num8 = 0m;
						foreach (DataRowView dataRowView in enumerable2)
						{
							DynamicObject dynamicObject = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
							dynamicObject["F_RTA_Currency_Id"] = dataRowView["CURRFNUMBER"];
							DynamicObject[] array = BusinessDataServiceHelper.Load(ctx, new object[] { dataRowView["CURRFNUMBER"] }, (MetaDataServiceHelper.Load(ctx, "BD_Currency", true) as FormMetadata).BusinessInfo.GetDynamicObjectType());
							dynamicObject["F_RTA_Currency"] = array[0];
							dynamicObject["F_RTA_Date"] = dataRowView["FDATE"];
							dynamicObject["F_RTA_DueDate"] = dataRowView["FENDDATE"];
							dynamicObject["F_RTA_InvNo"] = dataRowView["FBillNo"];
							dynamicObject["SOFBillno"] = dataRowView["SOFBillno"];
							dynamicObject["F_RTA_Remark"] = dataRowView["FREMARK"];
							dynamicObject["F_RTA_REName"] = dataRowView["REName"];
							bool flag2 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["LenderAmt"]);
							if (flag2)
							{
								dynamicObject["F_RTA_Credit"] = dataRowView["LenderAmt"];
								num += Convert.ToDecimal(dataRowView["LenderAmt"]);
							}
							bool flag3 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["DebitAmt"]);
							if (flag3)
							{
								dynamicObject["F_RTA_Debit"] = dataRowView["DebitAmt"];
								num3 += Convert.ToDecimal(dataRowView["DebitAmt"]);
							}
							bool flag4 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["BeginAmt"]);
							if (flag4)
							{
								dynamicObject["F_RTA_Balance"] = dataRowView["BeginAmt"];
								num5 += Convert.ToDecimal(dataRowView["BeginAmt"]);
							}
							bool flag5 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["LenderAmtb"]);
							if (flag5)
							{
								dynamicObject["F_RTA_CreditCurr"] = dataRowView["LenderAmtb"];
								num2 += Convert.ToDecimal(dataRowView["LenderAmtb"]);
							}
							bool flag6 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["DebitAmtb"]);
							if (flag6)
							{
								dynamicObject["F_RTA_DebitCurr"] = dataRowView["DebitAmtb"];
								num4 += Convert.ToDecimal(dataRowView["DebitAmtb"]);
							}
							bool flag7 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["BeginAmtb"]);
							if (flag7)
							{
								dynamicObject["F_RTA_BalanceCurr"] = dataRowView["BeginAmtb"];
								num6 += Convert.ToDecimal(dataRowView["BeginAmtb"]);
							}
							bool flag8 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["F_RTA_AMOUNTFOR"]);
							if (flag8)
							{
								dynamicObject["F_RTA_AMOUNTFOR"] = dataRowView["F_RTA_AMOUNTFOR"];
								num7 += Convert.ToDecimal(dataRowView["F_RTA_AMOUNTFOR"]);
							}
							bool flag9 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dataRowView["F_RTA_AMOUNT_D"]);
							if (flag9)
							{
								dynamicObject["F_RTA_BalanceCurr"] = dataRowView["F_RTA_AMOUNT_D"];
								num8 += Convert.ToDecimal(dataRowView["F_RTA_AMOUNT_D"]);
							}
							this.SEQ++;
							dynamicObject["SEQ"] = this.SEQ;
							this.thisEntry.Add(dynamicObject);
						}
						DynamicObject dynamicObject2 = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
						bool flag10 = ctx.LogLocale.LCID.ToString() != "2052";
						if (flag10)
						{
							dynamicObject2["F_RTA_InvNo"] = "Subtotal";
						}
						else
						{
							dynamicObject2["F_RTA_InvNo"] = "小计";
						}
						dynamicObject2["F_RTA_Debit"] = num3;
						dynamicObject2["F_RTA_Credit"] = num;
						dynamicObject2["F_RTA_DebitCurr"] = num4;
						dynamicObject2["F_RTA_CreditCurr"] = num2;
						dynamicObject2["F_RTA_BalanceCurr"] = this.setDecimal(num4.ToString()) - this.setDecimal(num2.ToString());
						dynamicObject2["F_RTA_AMOUNTFOR"] = num7;
						dynamicObject2["F_RTA_AMOUNT_D"] = num8;
						this.SEQ++;
						dynamicObject2["SEQ"] = this.SEQ;
						this.thisEntry.Add(dynamicObject2);
					}
				}
			}
		}

		// Token: 0x060004F4 RID: 1268 RVA: 0x0003DD80 File Offset: 0x0003BF80
		public void AddRowsGroupSum(Context ctx, bool isShowSub)
		{
			DynamicObjectCollection dynamicObjectCollection = this.thisEntry;
			IEnumerable<DynamicObject> enumerable = dynamicObjectCollection.Where<DynamicObject>((DynamicObject s) => s["F_RTA_InvNo"].ToString() != "小计" && s["F_RTA_InvNo"].ToString() != "Subtotal");
			decimal num = 0m;
			decimal num2 = 0m;
			decimal num3 = 0m;
			decimal num4 = 0m;
			decimal num5 = 0m;
			decimal num6 = 0m;
			decimal num7 = 0m;
			decimal num8 = 0m;
			foreach (DynamicObject dynamicObject in enumerable)
			{
				bool flag = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_Credit"]);
				if (flag)
				{
					num += Convert.ToDecimal(dynamicObject["F_RTA_Credit"]);
				}
				bool flag2 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_Debit"]);
				if (flag2)
				{
					num2 += Convert.ToDecimal(dynamicObject["F_RTA_Debit"]);
				}
				bool flag3 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_Balance"]);
				if (flag3)
				{
					num3 += Convert.ToDecimal(dynamicObject["F_RTA_Balance"]);
				}
				bool flag4 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_CreditCurr"]);
				if (flag4)
				{
					num4 += Convert.ToDecimal(dynamicObject["F_RTA_CreditCurr"]);
				}
				bool flag5 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_DebitCurr"]);
				if (flag5)
				{
					num5 += Convert.ToDecimal(dynamicObject["F_RTA_DebitCurr"]);
				}
				bool flag6 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_BalanceCurr"]);
				if (flag6)
				{
					num6 += Convert.ToDecimal(dynamicObject["F_RTA_BalanceCurr"]);
				}
				bool flag7 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_AMOUNTFOR"]);
				if (flag7)
				{
					num7 += Convert.ToDecimal(dynamicObject["F_RTA_AMOUNTFOR"]);
				}
				bool flag8 = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(dynamicObject["F_RTA_AMOUNT_D"]);
				if (flag8)
				{
					num8 += Convert.ToDecimal(dynamicObject["F_RTA_AMOUNT_D"]);
				}
			}
			DynamicObject dynamicObject2 = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
			bool flag9 = ctx.LogLocale.LCID.ToString() != "2052";
			if (flag9)
			{
				dynamicObject2["F_RTA_InvNo"] = "Total";
			}
			else
			{
				dynamicObject2["F_RTA_InvNo"] = "合计";
			}
			dynamicObject2["F_RTA_Debit"] = num2;
			dynamicObject2["F_RTA_Credit"] = num;
			bool flag10 = !isShowSub;
			if (flag10)
			{
				dynamicObject2["F_RTA_Balance"] = num2 - num;
			}
			dynamicObject2["F_RTA_DebitCurr"] = num5;
			dynamicObject2["F_RTA_CreditCurr"] = num4;
			dynamicObject2["F_RTA_BalanceCurr"] = this.setDecimal(num5.ToString()) - this.setDecimal(num4.ToString());
			dynamicObject2["F_RTA_AMOUNTFOR"] = num7;
			dynamicObject2["F_RTA_AMOUNT_D"] = num8;
			this.SEQ++;
			dynamicObject2["SEQ"] = this.SEQ;
			this.thisEntry.Add(dynamicObject2);
		}

		// Token: 0x060004F5 RID: 1269 RVA: 0x0003E158 File Offset: 0x0003C358
		public void AddRows(DataView AddDt, string BeginDate, bool FirstShowdetail, bool BefBF, decimal balBegin, bool isShowSub, Context ctx)
		{
			decimal num = balBegin;
			decimal num2 = balBegin;
			if (isShowSub)
			{
				DataTable dataTable = this.BuildDataTable4AllNew();
				foreach (object obj in AddDt)
				{
					DataRowView dataRowView = (DataRowView)obj;
					bool flag = !FirstShowdetail && Convert.ToDateTime(dataRowView["FDATE"]) < Convert.ToDateTime(BeginDate);
					if (!flag)
					{
						bool flag2 = Convert.ToDouble(dataRowView["FBalanceAmt"]) == 0.0;
						if (!flag2)
						{
							bool flag3 = BefBF && Convert.ToDateTime(dataRowView["FDATE"]) >= Convert.ToDateTime(BeginDate);
							if (!flag3)
							{
								bool flag4 = !BefBF && Convert.ToDateTime(dataRowView["FDATE"]) < Convert.ToDateTime(BeginDate);
								if (!flag4)
								{
									DataRow dataRow = dataTable.NewRow();
									dataRow["CURRFNUMBER"] = dataRowView["CURRFNUMBER"];
									dataRow["FDATE"] = dataRowView["FDATE"];
									dataRow["FENDDATE"] = dataRowView["FENDDATE"];
									dataRow["FBillNo"] = dataRowView["FBillNo"];
									dataRow["SOFBillno"] = dataRowView["SOFBillno"];
									dataRow["FREMARK"] = dataRowView["FREMARK"];
									dataRow["REName"] = dataRowView["REName"].ToString();
									dataRow["F_RTA_AMOUNTFOR"] = dataRowView["F_RTA_AMOUNTFOR"];
									dataRow["F_RTA_AMOUNT_D"] = dataRowView["F_RTA_AMOUNT_D"].ToString();
									decimal num3 = Convert.ToDecimal(dataRowView["FBalanceAmt"]);
									decimal num4 = Convert.ToDecimal(dataRowView["FBalanceAmtb"]);
									bool flag5 = dataRowView["REName"].ToString() == "AR Receivable" || dataRowView["REName"].ToString() == "Other Receivable";
									if (flag5)
									{
										bool flag6 = num3 < 0m;
										if (flag6)
										{
											dataRow["LenderAmt"] = -1m * num3;
											dataRow["LenderAmtb"] = -1m * num4;
										}
										else
										{
											dataRow["DebitAmt"] = num3;
											dataRow["DebitAmtb"] = num4;
										}
									}
									else
									{
										dataRow["LenderAmt"] = -1m * num3;
										dataRow["LenderAmtb"] = -1m * num4;
									}
									num += num3;
									num2 = this.setDecimal(num2.ToString()) + this.setDecimal(num4.ToString());
									dataRow["BeginAmt"] = num;
									dataRow["BeginAmtb"] = num2;
									dataTable.Rows.Add(dataRow);
								}
							}
						}
					}
				}
				if (BefBF)
				{
					this.dataView1 = dataTable.DefaultView;
				}
				else
				{
					this.dataView2 = dataTable.DefaultView;
				}
			}
			else
			{
				foreach (object obj2 in AddDt)
				{
					DataRowView dataRowView2 = (DataRowView)obj2;
					bool flag7 = !FirstShowdetail && Convert.ToDateTime(dataRowView2["FDATE"]) < Convert.ToDateTime(BeginDate);
					if (!flag7)
					{
						bool flag8 = Convert.ToDouble(dataRowView2["FBalanceAmt"]) == 0.0;
						if (!flag8)
						{
							bool flag9 = BefBF && Convert.ToDateTime(dataRowView2["FDATE"]) >= Convert.ToDateTime(BeginDate);
							if (!flag9)
							{
								bool flag10 = !BefBF && Convert.ToDateTime(dataRowView2["FDATE"]) < Convert.ToDateTime(BeginDate);
								if (!flag10)
								{
									DynamicObject dynamicObject = new DynamicObject(this.thisEntry.DynamicCollectionItemPropertyType);
									dynamicObject["F_RTA_Currency_Id"] = dataRowView2["CURRFNUMBER"];
									DynamicObject[] array = BusinessDataServiceHelper.Load(ctx, new object[] { dataRowView2["CURRFNUMBER"] }, (MetaDataServiceHelper.Load(ctx, "BD_Currency", true) as FormMetadata).BusinessInfo.GetDynamicObjectType());
									dynamicObject["F_RTA_Currency"] = array[0];
									dynamicObject["F_RTA_Date"] = dataRowView2["FDATE"];
									dynamicObject["F_RTA_DueDate"] = dataRowView2["FENDDATE"];
									dynamicObject["F_RTA_InvNo"] = dataRowView2["FBillNo"];
									dynamicObject["SOFBillno"] = dataRowView2["SOFBillno"];
									dynamicObject["F_RTA_Remark"] = dataRowView2["FREMARK"];
									dynamicObject["F_RTA_REName"] = dataRowView2["REName"];
									dynamicObject["F_RTA_AMOUNTFOR"] = dataRowView2["F_RTA_AMOUNTFOR"];
									dynamicObject["F_RTA_AMOUNT_D"] = dataRowView2["F_RTA_AMOUNT_D"].ToString();
									decimal num5 = Convert.ToDecimal(dataRowView2["FBalanceAmt"]);
									decimal num6 = Convert.ToDecimal(dataRowView2["FBalanceAmtb"]);
									bool flag11 = dataRowView2["REName"].ToString() == "AR Receivable" || dataRowView2["REName"].ToString() == "Other Receivable";
									if (flag11)
									{
										bool flag12 = num5 < 0m;
										if (flag12)
										{
											dynamicObject["F_RTA_Credit"] = -1m * num5;
											dynamicObject["F_RTA_CreditCurr"] = -1m * num6;
										}
										else
										{
											dynamicObject["F_RTA_Debit"] = num5;
											dynamicObject["F_RTA_DebitCurr"] = num6;
										}
									}
									else
									{
										dynamicObject["F_RTA_Credit"] = -1m * num5;
										dynamicObject["F_RTA_CreditCurr"] = -1m * num6;
									}
									num += num5;
									num2 += num6;
									dynamicObject["F_RTA_Balance"] = num;
									dynamicObject["F_RTA_BalanceCurr"] = this.setDecimal(num2.ToString());
									this.SEQ++;
									dynamicObject["SEQ"] = this.SEQ;
									this.thisEntry.Add(dynamicObject);
								}
							}
						}
					}
				}
			}
		}

		// Token: 0x060004F6 RID: 1270 RVA: 0x0003E928 File Offset: 0x0003CB28
		public static DataTable GetOtherReceivableDataBySql(string EndDate, bool UnAuditflag, string Customs, string Currs, Context ctx)
		{
			int lcid = ctx.UserLocale.LCID;
			StringBuilder stringBuilder = new StringBuilder();
			string text = Convert.ToDateTime(EndDate).ToString("yyyy-MM-dd 23:59:59");
			stringBuilder.AppendLine("select 0 FALLAMOUNTFOR,0 FALLAMOUNT,' ' as  SOFBillno,g.FCurrencyID CURRFNUMBER,a.FID,a.FBillNo,a.FDate,a.FREMARK,T_BD_RECCONDITION_L.Fname as REName,a.FENDDATE as FEndDate,'AR_OtherRecAble' as FFORMID,");
			stringBuilder.AppendLine("a.FContactUnitType as FContactUnitType,");
			stringBuilder.AppendLine("contacttype.FNumber as FContactUnitNumber,");
			stringBuilder.AppendLine(" ContactType_l.fname AS FContactUnit,");
			stringBuilder.AppendLine("' ' as FSaleDeptName,");
			stringBuilder.AppendLine("FCurrencyID.FCURRENCYID,FCurrencyID.fname as FCurrencyName,");
			stringBuilder.AppendLine("FBillTypeID.Fname as FBillTypeName,");
			stringBuilder.AppendLine("' ' as FSaleGroupName,");
			stringBuilder.AppendLine("' ' as FSalerName,");
			stringBuilder.AppendLine("FSettleOrgID.FName as FSettleOrgName,");
			stringBuilder.AppendLine("FPayOrgID.FName as FPayOrgName,");
			stringBuilder.AppendLine("' ' as FSaleOrgName,");
			stringBuilder.AppendLine("BAL.FDATAVALUE as FDATAVALUE,");
			if (UnAuditflag)
			{
				stringBuilder.AppendLine("(a.FAMOUNTFOR -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(REC.FRelateAmount,0) - ISNULL(REFUND.FRelateAmount,0)) as FNotWrittenOffAmountFor,");
				stringBuilder.AppendLine("(a.FAMOUNT - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate - ISNULL(REC.FRelateAmount,0) * a.FEXCHANGERATE - ISNULL(REFUND.FRelateAmount,0) * a.FEXCHANGERATE) as FNotWrittenOffAmount,");
			}
			else
			{
				stringBuilder.AppendLine("(a.FAMOUNTFOR -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0)) as FNotWrittenOffAmountFor,");
				stringBuilder.AppendLine("(a.FAMOUNT - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate ) as FNotWrittenOffAmount,");
			}
			stringBuilder.AppendLine("isnull(g.FAmountDigits,2) as FDigitsFor,");
			stringBuilder.AppendLine("isnull(t0.FAmountDigits,2) as FDigits,");
			stringBuilder.AppendLine("t1.FName as FMasterCurrencyName,");
			if (UnAuditflag)
			{
				stringBuilder.AppendLine("(a.FAMOUNTFOR -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(REC.FRelateAmount,0) - ISNULL(REFUND.FRelateAmount,0)) as FBalanceAmtFor,");
				stringBuilder.AppendLine("(a.FAMOUNT - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate - ISNULL(REC.FRelateAmount,0) * a.FEXCHANGERATE - ISNULL(REFUND.FRelateAmount,0) * a.FEXCHANGERATE) as FBalanceAmt,");
			}
			else
			{
				stringBuilder.AppendLine("(a.FAMOUNTFOR -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0)) as FBalanceAmtFor,");
				stringBuilder.AppendLine("(a.FAMOUNT - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * a.FExchangeRate ) as FBalanceAmt,");
			}
			stringBuilder.AppendLine("2 as FOrderBy, 0 as FPlanId, a.FContactUnit as FContactUnitId ");
			stringBuilder.AppendLine(string.Format("from {0} a", "T_AR_OTHERRECABLE"));
			stringBuilder.AppendLine(string.Format("left join {0} contacttype on a.FContactUnit = contacttype.fitemid and contacttype.fformid = a.FContactUnitType", "V_FIN_CONTACTTYPE"));
			stringBuilder.AppendLine(string.Format("left join {0} as contacttype_l on contacttype.fitemid = contacttype_l.fitemid  and contacttype_l.Flocaleid = {1}", "V_FIN_CONTACTTYPE_l", lcid));
			stringBuilder.AppendLine(SOASGBillEditNew.FilterCustType("contacttype", ctx));
			stringBuilder.AppendLine(string.Format("left join {0} e on a.FDEPARTMENTID = e.FDeptID", "t_Bd_Department"));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleDeptID on a.FDEPARTMENTID = FSaleDeptID.FDeptID and FSaleDeptID.Flocaleid = {1}", "t_Bd_Department_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} T_BD_RECCONDITION_L on a.FPAYCONDITON = T_BD_RECCONDITION_L.Fid and T_BD_RECCONDITION_L.Flocaleid = {1}", "T_BD_RECCONDITION_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} g on a.FCurrencyID = g.FCurrencyID", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format("left join {0} FCurrencyID on a.FCurrencyID = FCurrencyID.FCurrencyID and FCurrencyID.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FBillTypeID on a.FBillTypeID = FBillTypeID.Fbilltypeid and FBillTypeID.FlocaleID = {1}", "t_bas_billtype_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSettleOrgID_M on a.FSettleOrgID = FSettleOrgID_M.FOrgID", "T_ORG_Organizations"));
			stringBuilder.AppendLine(string.Format("left join {0} FSettleOrgID on a.FSettleOrgID = FSettleOrgID.FOrgID and FSettleOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FPayOrgID on a.FPayOrgID = FPayOrgID.FOrgID and FPayOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} t0 on a.FMAINBOOKSTDCURRID = t0.FCurrencyID ", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format("left join {0} t1 on a.FMAINBOOKSTDCURRID = t1.FCurrencyID and t1.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine("left join");
			stringBuilder.AppendLine(string.Format("(select LogEntry.FSourceFromid,FSrcBillId,FSrcRowId, \r\n                                isnull(sum(LogEntry.FCURWRITTENOFFAMOUNTFOR),0) as FCURWRITTENOFFAMOUNTFOR \r\n                                from T_AR_RECMacthLog PayLog\r\n                                inner join T_AR_RECMacthLogENTRY LogEntry on PayLog.Fid = LogEntry.Fid\r\n                                where PayLog.FReportDate <= {0} And LogEntry.FSrcDate <= {0} and LogEntry.FSourceFromid = 'AR_OtherRecAble'\r\n                                group by LogEntry.FSourceFromid,FSrcBillId,FSrcRowId) ARmatchRecord", "{ts'" + text + "'}"));
			stringBuilder.AppendLine(" on a.FId = ARmatchRecord.FSrcBillId");
			stringBuilder.AppendLine("left join");
			stringBuilder.AppendLine(string.Format("(select LogEntry.FSourceFromid,FSrcBillId,FSrcRowId, \r\n                                isnull(sum(LogEntry.FCURWRITTENOFFAMOUNTFOR),0) as FCURWRITTENOFFAMOUNTFOR \r\n                                from T_AP_PAYMatchLog PayLog\r\n                                inner join T_AP_PAYMatchLogENTRY LogEntry on PayLog.Fid = LogEntry.Fid\r\n                                where PayLog.FReportDate <= {0} And LogEntry.FSrcDate <= {0} and LogEntry.FSourceFromid = 'AR_OtherRecAble'\r\n                                group by LogEntry.FSourceFromid,FSrcBillId,FSrcRowId) APmatchRecord", "{ts'" + text + "'}"));
			stringBuilder.AppendLine(" on a.FId = APmatchRecord.FSrcBillId ");
			if (UnAuditflag)
			{
				stringBuilder.AppendFormat("LEFT JOIN (", new object[0]);
				stringBuilder.AppendFormat("select LK.FSBILLID,SUM(LK.FREALRECAMOUNT) AS FRelateAmount from t_ar_receivebillsrcentry_lk LK\r\n                                INNER JOIN t_ar_receivebillsrcentry SE on LK.Fentryid = SE.Fentryid\r\n                                inner join t_ar_receivebill P on SE.FID = P.FID\r\n                                where P.FCANCELSTATUS = 'A' AND  P.FDATE <= {0} and (P.FAPPROVEDATE is null or P.FAPPROVEDATE > {0}) \r\n                                and LK.FSTABLENAME = 'T_AR_OtherRecAble'\r\n                                group by LK.FSBILLID", "{ts'" + text + "'}");
				stringBuilder.Append(") as REC on a.FID = REC.FSBILLID ");
				stringBuilder.AppendFormat("LEFT JOIN (", new object[0]);
				stringBuilder.AppendFormat("select LK.FSBILLID,SUM(0 - LK.FREALREFUNDAMOUNT_S) AS FRelateAmount from t_ar_refundbillsrcentry_lk LK\r\n                                INNER JOIN t_ar_refundbillsrcentry SE on LK.Fentryid = SE.Fentryid\r\n                                inner join t_ar_refundbill R on SE.FID = R.FID\r\n                                where R.FCANCELSTATUS = 'A' AND  R.FDate <= {0} and (R.FAPPROVEDATE is null or R.FAPPROVEDATE > {0})\r\n                                and LK.FSTABLENAME = 'T_AR_OtherRecAble'\r\n                                group by LK.FSBILLID", "{ts'" + text + "'}");
				stringBuilder.Append(") as REFUND on a.FID = REFUND.FSBILLID ");
			}
			stringBuilder.AppendLine(SOASGBillEditNew.GetSqlWhere(ctx.CurrentOrganizationInfo.ID, UnAuditflag, false, true));
			bool flag = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(Currs);
			if (flag)
			{
				Currs = string.Format(" and a.FCURRENCYID in ({0}) ", Currs);
			}
			stringBuilder.AppendFormat(" and a.FContactUnit in ({0}) {1} and a.FDate<={2}", Customs, Currs, "{ts'" + text + "'}");
			return DBServiceHelper.ExecuteDataSet(ctx, stringBuilder.ToString()).Tables[0];
		}

		// Token: 0x060004F7 RID: 1271 RVA: 0x0003ED84 File Offset: 0x0003CF84
		public static DataTable GetReceivableDataSql(string EndDate, bool UnAuditflag, string Customs, string Currs, Context ctx)
		{
			string text = Convert.ToDateTime(EndDate).ToString("yyyy-MM-dd 23:59:59");
			int lcid = ctx.UserLocale.LCID;
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.AppendLine("/*dialect*/select DISTINCT a.FALLAMOUNTFOR FALLAMOUNTFOR,fin.FALLAMOUNT FALLAMOUNT,STUFF(\r\n    (\n        SELECT DISTINCT ',' + src.FSOURCEBILLNO\n        FROM T_AR_RECEIVABLEENTRY src\n        WHERE src.FID = a.FID\n        FOR XML PATH(''), TYPE\n    ).value('.', 'nvarchar(max)'),\n    1, 1, ''\n) AS sofbillno,g.FCurrencyID CURRFNUMBER,a.FID,a.FBillNo,a.FDate,b.FEndDate,a.FREMARK,T_BD_RECCONDITION_L.Fname as REName, 'AR_receivable' as FFORMID,");
			stringBuilder.AppendLine(" 'BD_Customer' as FContactUnitType,");
			stringBuilder.AppendLine("ContactType.FNumber as FContactUnitNumber,");
			stringBuilder.AppendLine("FCustomerID.FName as FContactUnit,");
			stringBuilder.AppendLine("ISNULL(FSaleDeptID.FName,' ') as FSaleDeptName,");
			stringBuilder.AppendLine("FCurrencyID.FCURRENCYID,FCurrencyID.fname as FCurrencyName,");
			stringBuilder.AppendLine("FBillTypeID.Fname as FBillTypeName,");
			stringBuilder.AppendLine("ISNULL(FSaleGroupID.FName,' ') as FSaleGroupName,");
			stringBuilder.AppendLine("ISNULL(FSalerID.FName,' ') as FSalerName,");
			stringBuilder.AppendLine("FSettleOrgID.FName as FSettleOrgName,");
			stringBuilder.AppendLine("FPayOrgID.FName as FPayOrgName,");
			stringBuilder.AppendLine("ISNULL(FSaleOrgID.FName,' ') as FSaleOrgName,");
			stringBuilder.AppendLine("BAL.FDATAVALUE as FDATAVALUE,");
			if (UnAuditflag)
			{
				stringBuilder.AppendLine("(b.FPayAmountFor -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(REC.FRelateAmount,0) - ISNULL(REFUND.FRelateAmount,0)) as FNotWrittenOffAmountFor,");
				stringBuilder.AppendLine("(b.FPayAmount - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate - ISNULL(REC.FRelateAmount,0) * fin.FEXCHANGERATE - ISNULL(REFUND.FRelateAmount,0) * fin.FEXCHANGERATE) as FNotWrittenOffAmount,");
			}
			else
			{
				stringBuilder.AppendLine("(b.FPayAmountFor -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0)) as FNotWrittenOffAmountFor,");
				stringBuilder.AppendLine("(b.FPayAmount - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate ) as FNotWrittenOffAmount,");
			}
			stringBuilder.AppendLine("isnull(g.FAmountDigits,2) as FDigitsFor,");
			stringBuilder.AppendLine("isnull(t0.FAmountDigits,2) as FDigits,");
			stringBuilder.AppendLine("t1.FName as FMasterCurrencyName,");
			if (UnAuditflag)
			{
				stringBuilder.AppendLine("(b.FPayAmountFor -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(REC.FRelateAmount,0) - ISNULL(REFUND.FRelateAmount,0)) as FBalanceAmtFor,");
				stringBuilder.AppendLine("(b.FPayAmount - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate - ISNULL(REC.FRelateAmount,0) * fin.FEXCHANGERATE - ISNULL(REFUND.FRelateAmount,0) * fin.FEXCHANGERATE) as FBalanceAmt,");
			}
			else
			{
				stringBuilder.AppendLine("(b.FPayAmountFor -ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0)) as FBalanceAmtFor,");
				stringBuilder.AppendLine("(b.FPayAmount - ISNULL(APmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate - ISNULL(ARmatchRecord.FCURWRITTENOFFAMOUNTFOR,0) * fin.FExchangeRate ) as FBalanceAmt,");
			}
			stringBuilder.AppendLine("1 as FOrderBy,b.FENTRYID as FPlanId, a.FCustomerID as FContactUnitId ");
			stringBuilder.AppendLine(string.Format("from {0} a", "T_AR_RECEIVABLE"));
			stringBuilder.AppendLine(string.Format("inner join {0} fin on a.FID = fin.FID", "T_AR_RECEIVABLEFIN"));
			stringBuilder.AppendLine(string.Format("inner join {0} b on a.FID = b.FID", "T_AR_RECEIVABLEPLAN"));
			stringBuilder.AppendLine(string.Format("inner join {0} tentry on tentry.FID=a.FID", "T_AR_RECEIVABLEENTRY"));
			stringBuilder.AppendLine(string.Format("left join {0} ContactType on a.FCustomerID = ContactType.fitemid and ContactType.fformid = 'BD_Customer'", "V_FIN_CONTACTTYPE"));
			stringBuilder.AppendLine(string.Format("left join {0} as FCustomerID on ContactType.fitemid = FCustomerID.fitemid and FCustomerID.Flocaleid = {1}", "V_FIN_CONTACTTYPE_l", lcid));
			stringBuilder.AppendLine(SOASGBillEditNew.FilterCustType("ContactType", ctx));
			stringBuilder.AppendLine(string.Format("left join {0} e on a.FSaleDeptID = e.FDeptID", "t_Bd_Department"));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleDeptID on a.FSaleDeptID = FSaleDeptID.FDeptID and FSaleDeptID.Flocaleid = {1}", "t_Bd_Department_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} g on a.FCurrencyID = g.FCurrencyID", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format("left join {0} FCurrencyID on a.FCurrencyID = FCurrencyID.FCurrencyID and FCurrencyID.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FBillTypeID on a.FBillTypeID = FBillTypeID.Fbilltypeid and FBillTypeID.FlocaleID = {1}", "t_bas_billtype_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleGroupID on a.FSaleGroupID = FSaleGroupID.FEntryID and FSaleGroupID.Flocaleid = {1}", "V_BD_OPERATORGROUP_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSalerID on a.FSaleerID = FSalerID.FID and FSalerID.Flocaleid = {1}", "V_BD_SALESMAN_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSettleOrgID_M on a.FSettleOrgID = FSettleOrgID_M.FOrgID ", "T_ORG_Organizations"));
			stringBuilder.AppendLine(string.Format(" left join {0} FSettleOrgID on a.FSettleOrgID = FSettleOrgID.FOrgID and FSettleOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FPayOrgID on a.FPayOrgID = FPayOrgID.FOrgID and FPayOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleOrgID on a.FSaleOrgID = FSaleOrgID.FOrgID and FSaleOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} T_BD_RECCONDITION_L on a.FPAYCONDITON = T_BD_RECCONDITION_L.fid and T_BD_RECCONDITION_L.Flocaleid = {1}", "T_BD_RECCONDITION_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} t0 on fin.FMainBookStdCurrID = t0.FCurrencyID ", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format("left join {0} t1 on fin.FMainBookStdCurrID = t1.FCurrencyID and t1.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine("left join");
			stringBuilder.AppendLine(string.Format("(select LogEntry.FSourceFromid,FSrcBillId,FSrcRowId, \r\n                                isnull(sum(LogEntry.FCURWRITTENOFFAMOUNTFOR),0) as FCURWRITTENOFFAMOUNTFOR \r\n                                from T_AR_RECMacthLog PayLog\r\n                                inner join T_AR_RECMacthLogENTRY LogEntry on PayLog.Fid = LogEntry.Fid\r\n                                where PayLog.FReportDate <= {0} And LogEntry.FSrcDate <={0} and LogEntry.FSourceFromid = 'AR_receivable'\r\n                                group by LogEntry.FSourceFromid,FSrcBillId,FSrcRowId) ARmatchRecord", "{ts'" + text + "'}"));
			stringBuilder.AppendLine(" on a.FId = ARmatchRecord.FSrcBillId and b.FEntryId = ARmatchRecord.FSrcRowId");
			stringBuilder.AppendFormat("LEFT JOIN (", new object[0]);
			stringBuilder.AppendLine(string.Format(" select LogEntry.FSourceFromid,FSrcBillId,FSrcRowId, \r\n                                isnull(sum(LogEntry.FCURWRITTENOFFAMOUNTFOR),0) as FCURWRITTENOFFAMOUNTFOR \r\n                                from T_AP_PAYMatchLog PayLog\r\n                                inner join T_AP_PAYMatchLogEntry LogEntry on PayLog.Fid = LogEntry.Fid\r\n                                where PayLog.FReportDate <= {0} and LogEntry.FSrcDate<={0} And LogEntry.FSourceFromid = 'AR_receivable'\r\n                                group by LogEntry.FSourceFromid,FSrcBillId,FSrcRowId) APmatchRecord", "{ts'" + text + "'}"));
			stringBuilder.AppendLine(" on a.FId = APmatchRecord.FSrcBillId and b.FEntryId = APmatchRecord.FSrcRowId");
			if (UnAuditflag)
			{
				stringBuilder.AppendFormat("LEFT JOIN (", new object[0]);
				stringBuilder.AppendFormat("select LK.FSID,SUM(LK.FREALRECAMOUNT) AS FRelateAmount from t_ar_receivebillsrcentry_lk LK\r\n                                INNER JOIN t_ar_receivebillsrcentry SE on LK.Fentryid = SE.Fentryid\r\n                                inner join t_ar_receivebill P on SE.FID = P.FID\r\n                                where P.FCANCELSTATUS = 'A' AND  P.FDOCUMENTSTATUS<>'C' AND P.FDOCUMENTSTATUS<>'Z' AND P.FDATE <= {0} And ((P.FAPPROVEDATE is NULL ) Or (P.FAPPROVEDATE > {0}))\r\n                                And LK.FSTABLENAME = 't_AR_receivablePlan'\r\n                                group by LK.FSID", "{ts'" + text + "'}");
				stringBuilder.Append(") as REC on b.FENTRYID = REC.FSID ");
				stringBuilder.AppendFormat("LEFT JOIN (", new object[0]);
				stringBuilder.AppendFormat("select LK.FSID,SUM(0 - LK.FREALREFUNDAMOUNT_S) AS FRelateAmount from t_ar_refundbillsrcentry_lk LK\r\n                                INNER JOIN t_ar_refundbillsrcentry SE on LK.Fentryid = SE.Fentryid\r\n                                inner join t_ar_refundbill R on SE.FID = R.FID\r\n                                where R.FCANCELSTATUS = 'A' AND  R.FDOCUMENTSTATUS<>'C' AND R.FDOCUMENTSTATUS<>'Z' AND R.FDATE <= {0} And ((R.FAPPROVEDATE is NULL ) Or (R.FAPPROVEDATE > {0}))\r\n                                And LK.FSTABLENAME = 't_AR_receivablePlan'\r\n                                group by LK.FSID", "{ts'" + text + "'}");
				stringBuilder.Append(") as REFUND on b.FENTRYID = REFUND.FSID ");
			}
			stringBuilder.AppendLine(SOASGBillEditNew.GetSqlWhere(ctx.CurrentOrganizationInfo.ID, UnAuditflag, true, true));
			bool flag = !string.IsNullOrWhiteSpace(Currs);
			if (flag)
			{
				Currs = string.Format("and a.FCURRENCYID in ({0})", Currs);
			}
			stringBuilder.AppendFormat(" and a.FCustomerID in ({0}) {1} and a.FDate<={2}", Customs, Currs, "{ts'" + text + "'}");
			return DBServiceHelper.ExecuteDataSet(ctx, stringBuilder.ToString()).Tables[0];
		}

		// Token: 0x060004F8 RID: 1272 RVA: 0x0003F27C File Offset: 0x0003D47C
		public static DataTable GetReceiveDataSql(string EndDate, bool UnAuditflag, string Customs, string Currs, Context ctx)
		{
			string text = "{ts'" + Convert.ToDateTime(EndDate).ToString("yyyy-MM-dd 23:59:59") + "'}";
			int lcid = ctx.UserLocale.LCID;
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.AppendLine("select 0 FALLAMOUNTFOR,0 FALLAMOUNT,' ' as  SOFBillno,g.FCurrencyID CURRFNUMBER,a.FID,a.FBillNo,a.FDate,a.FDate as FEndDate,'' FREMARK,'' REName,'AR_RECEIVEBILL' as FFORMID,");
			stringBuilder.AppendLine("a.FContactUnitType as FContactUnitType,");
			stringBuilder.AppendLine("ContactType.FNumber as FContactUnitNumber,");
			stringBuilder.AppendLine(" ContactType_l.fname AS FContactUnit,");
			stringBuilder.AppendLine("ISNULL(FSaleDeptID.FName,' ') as FSaleDeptName,");
			stringBuilder.AppendLine("FCurrencyID.FCURRENCYID,FCurrencyID.fname as FCurrencyName,");
			stringBuilder.AppendLine("FBillTypeID.Fname as FBillTypeName,");
			stringBuilder.AppendLine("ISNULL(FSaleGroupID.FName,' ') as FSaleGroupName,");
			stringBuilder.AppendLine("ISNULL(FSalerID.FName,' ') as FSalerName,");
			stringBuilder.AppendLine("FSettleOrgID.FName as FSettleOrgName,");
			stringBuilder.AppendLine("FPayOrgID.FName as FPayOrgName,");
			stringBuilder.AppendLine("ISNULL(FSaleOrgID.FName,' ') as FSaleOrgName,");
			stringBuilder.AppendLine("BAL.FDATAVALUE as FDATAVALUE,");
			stringBuilder.AppendLine("-1 *  (ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) as FNotWrittenOffAmountFor,");
			stringBuilder.AppendLine("-1 * a.FSETTLERATE * (ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) as FNotWrittenOffAmount,");
			stringBuilder.AppendLine("isnull(g.FAmountDigits,2) as FDigitsFor,");
			stringBuilder.AppendLine("isnull(t0.FAmountDigits,2) as FDigits,");
			stringBuilder.AppendLine("t1.FName as FMasterCurrencyName,");
			stringBuilder.AppendLine("-1 *  (ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) as FBalanceAmtFor,");
			stringBuilder.AppendLine("-1 * a.FSETTLERATE * (ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) as FBalanceAmt,");
			stringBuilder.AppendLine("3 as FOrderBy,0 as FPlanId, a.FContactUnit as FContactUnitId ");
			stringBuilder.AppendLine(string.Format(" from {0} a", "T_AR_RECEIVEBILL"));
			stringBuilder.AppendLine("inner join");
			stringBuilder.AppendLine(string.Format("(select FID, sum(FRECTOTALAMOUNTFOR - FWRITTENOFFAMOUNTFOR) as FNotWrittenOffAmountFor \r\n                            from {0}\r\n                            where FPURPOSEID in (select fid from T_CN_RECPAYPURPOSE where FFINMANEGEMENT = '{1}')\r\n                            group by FID) ENTRY on a.FID = ENTRY.FID", "T_AR_RECEIVEBILLENTRY", 1));
			stringBuilder.Append("LEFT JOIN V_FIN_CONTACTTYPE ContactType ON a.FContactUnitType = ContactType.fformid and a.FContactUnit = ContactType.fitemid ");
			stringBuilder.AppendFormat("LEFT JOIN V_FIN_CONTACTTYPE_l ContactType_l ON ContactType.fitemid = ContactType_l.fitemid  and ContactType_l.FLOCALEID = {0} ", lcid);
			stringBuilder.AppendLine(SOASGBillEditNew.FilterCustType("ContactType", ctx));
			stringBuilder.AppendLine(string.Format("left join {0} e on a.FSaleDeptID = e.FDeptID", "t_Bd_Department"));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleDeptID on a.FSaleDeptID = FSaleDeptID.FDeptID and FSaleDeptID.Flocaleid = {1}", "t_Bd_Department_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} g on a.FSETTLECUR = g.FCurrencyID", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format("left join {0} FCurrencyID on a.FSETTLECUR = FCurrencyID.FCurrencyID and FCurrencyID.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FBillTypeID on a.FBillTypeID = FBillTypeID.Fbilltypeid and FBillTypeID.FlocaleID = {1}", "t_bas_billtype_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleGroupID on a.FSaleGroupID = FSaleGroupID.FEntryID and FSaleGroupID.Flocaleid = {1}", "V_BD_OPERATORGROUP_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSalerID on a.FSaleerID = FSalerID.FID and FSalerID.Flocaleid = {1}", "V_BD_SALESMAN_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSettleOrgID_M on a.FSettleOrgID = FSettleOrgID_M.FOrgID", "T_ORG_Organizations"));
			stringBuilder.AppendLine(string.Format("left join {0} FSettleOrgID on a.FSettleOrgID = FSettleOrgID.FOrgID and FSettleOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FPayOrgID on a.FPayOrgID = FPayOrgID.FOrgID and FPayOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format(" left join {0} FSaleOrgID on a.FSaleOrgID = FSaleOrgID.FOrgID and FSaleOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format(" left join {0} t0 on a.FMAINBOOKCURID = t0.FCurrencyID ", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format(" left join {0} t1 on a.FMAINBOOKCURID = t1.FCurrencyID and t1.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine(string.Format(" inner join {0} bas on a.Fpayorgid = bas.Forgid", "T_BAS_SYSTEMPROFILE"));
			stringBuilder.AppendLine(" and bas.Fcategory = 'AR' AND FKEY = 'ARStartDate' and ");
			stringBuilder.AppendLine(" ((a.fdate >= TO_DATE(FVALUE,'yyyy-MM-dd HH24:mi:ss') and a.FISINIT = '0') ");
			stringBuilder.AppendLine(" or (a.fdate <= TO_DATE(FVALUE, 'yyyy-MM-dd HH24:mi:ss') and a.FISINIT = '1'))");
			stringBuilder.AppendLine("left join");
			stringBuilder.AppendLine(string.Format("(select LogEntry.FSourceFromid,FSrcBillId, \r\n                                isnull(sum(LogEntry.FCURWRITTENOFFAMOUNTFOR),0) as FCURWRITTENOFFAMOUNTFOR \r\n                                from T_AR_RECMacthLog PayLog\r\n                                inner join T_AR_RECMacthLogENTRY LogEntry on PayLog.Fid = LogEntry.Fid\r\n                                where PayLog.FReportDate > {0} and LogEntry.FSourceFromid = 'AR_RECEIVEBILL'\r\n                                group by LogEntry.FSourceFromid,FSrcBillId) t2", text));
			stringBuilder.AppendLine(" on a.FId = t2.FSrcBillId");
			stringBuilder.AppendLine(" left join (");
			stringBuilder.AppendLine("select b.fid, sum(lk.FRealRecAmount) as FRelateAmount \r\n                                from t_ar_receivebillsrcentry_lk lk\r\n                                inner join t_ar_receivebillsrcentry src on lk.fentryid = src.fentryid\r\n                                inner join t_ar_receivebill b on src.fid = b.fid\r\n                                where b.fdocumentstatus in ('A','B','D') AND b.FCANCELSTATUS = 'A'\r\n                                group by b.fid) SLK");
			stringBuilder.AppendLine(" on a.FId = SLK.fid");
			stringBuilder.AppendLine(SOASGBillEditNew.GetSqlWhere(ctx.CurrentOrganizationInfo.ID, UnAuditflag, false, true));
			bool flag = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(Currs);
			if (flag)
			{
				Currs = string.Format("and a.FCURRENCYID in ({0})", Currs);
			}
			stringBuilder.AppendFormat(" and a.FContactUnit in ({0}) {1} and a.FDate<={2}", Customs, Currs, text);
			return DBServiceHelper.ExecuteDataSet(ctx, stringBuilder.ToString()).Tables[0];
		}

		// Token: 0x060004F9 RID: 1273 RVA: 0x0003F670 File Offset: 0x0003D870
		public static DataTable GetRefundDataSql(string EndDate, bool UnAuditflag, string Customs, string Currs, Context ctx)
		{
			string text = "{ts'" + Convert.ToDateTime(EndDate).ToString("yyyy-MM-dd 23:59:59") + "'}";
			int lcid = ctx.UserLocale.LCID;
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.AppendLine("select 0 FALLAMOUNTFOR,0 FALLAMOUNT,' ' as  SOFBillno,g.FCurrencyID CURRFNUMBER,a.FID,a.FBillNo,a.FDate,a.FDate as FEndDate,'' FREMARK,'' REName,'AR_REFUNDBILL' as FFORMID,");
			stringBuilder.AppendLine("a.FContactUnitType as FContactUnitType,");
			stringBuilder.AppendLine("ContactType.FNumber as FContactUnitNumber,");
			stringBuilder.AppendLine(" ContactType_l.fname AS FContactUnit,");
			stringBuilder.AppendLine("ISNULL(FSaleDeptID.FName,' ') as FSaleDeptName,");
			stringBuilder.AppendLine("FCurrencyID.FCURRENCYID,FCurrencyID.fname as FCurrencyName,");
			stringBuilder.AppendLine("FBillTypeID.Fname as FBillTypeName,");
			stringBuilder.AppendLine("ISNULL(FSaleGroupID.FName,' ') as FSaleGroupName,");
			stringBuilder.AppendLine("ISNULL(FSalerID.FName,' ') as FSalerName,");
			stringBuilder.AppendLine("FSettleOrgID.FName as FSettleOrgName,");
			stringBuilder.AppendLine("FPayOrgID.FName as FPayOrgName,");
			stringBuilder.AppendLine("ISNULL(FSaleOrgID.FName,' ') as FSaleOrgName,");
			stringBuilder.AppendLine("BAL.FDATAVALUE as FDATAVALUE,");
			stringBuilder.AppendLine("(ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) as FNotWrittenOffAmountFor,");
			stringBuilder.AppendLine("(ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) * a.FSETTLERATE as FNotWrittenOffAmount,");
			stringBuilder.AppendLine("isnull(g.FAmountDigits,2) as FDigitsFor,");
			stringBuilder.AppendLine("isnull(t0.FAmountDigits,2) as FDigits,");
			stringBuilder.AppendLine("t1.FName as FMasterCurrencyName,");
			stringBuilder.AppendLine("(ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) as FBalanceAmtFor,");
			stringBuilder.AppendLine("(ISNULL(ENTRY.FNotWrittenOffAmountFor,0) + ISNULL(t2.FCURWRITTENOFFAMOUNTFOR,0) - ISNULL(SLK.FRelateAmount,0)) * a.FSETTLERATE as FBalanceAmt,");
			stringBuilder.AppendLine("4 as FOrderBy, 0 as FPlanId, a.FContactUnit as FContactUnitId ");
			stringBuilder.AppendLine(string.Format("from {0} a", "T_AR_REFUNDBILL"));
			stringBuilder.AppendLine("inner join");
			stringBuilder.AppendLine(string.Format("(select FID, sum(FREFUNDAMOUNTFOR - FWRITTENOFFAMOUNTFOR) as FNotWrittenOffAmountFor \r\n                            from {0}\r\n                            where  FPURPOSEID in (select fid from T_CN_RECPAYPURPOSE where FFINMANEGEMENT = '{1}')\r\n                            group by FID) ENTRY on a.FID = ENTRY.FID", "T_AR_REFUNDBILLENTRY", 1));
			stringBuilder.Append("LEFT JOIN V_FIN_CONTACTTYPE ContactType ON a.FContactUnitType = ContactType.fformid and a.FContactUnit = ContactType.fitemid ");
			stringBuilder.AppendFormat("LEFT JOIN V_FIN_CONTACTTYPE_l ContactType_l ON ContactType.fitemid = ContactType_l.fitemid  and ContactType_l.FLOCALEID = {0} ", lcid);
			stringBuilder.AppendLine(SOASGBillEditNew.FilterCustType("ContactType", ctx));
			stringBuilder.AppendLine(string.Format("left join {0} e on a.FSaleDeptID = e.FDeptID", "t_Bd_Department"));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleDeptID on a.FSaleDeptID = FSaleDeptID.FDeptID and FSaleDeptID.Flocaleid = {1}", "t_Bd_Department_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} g on a.FSETTLECUR = g.FCurrencyID", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format("left join {0} FCurrencyID on a.FSETTLECUR = FCurrencyID.FCurrencyID and FCurrencyID.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FBillTypeID on a.FBillTypeID = FBillTypeID.Fbilltypeid and FBillTypeID.FlocaleID = {1}", "t_bas_billtype_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleGroupID on a.FSaleGroupID = FSaleGroupID.FEntryID and FSaleGroupID.Flocaleid = {1}", "V_BD_OPERATORGROUP_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSalerID on a.FSaleerID = FSalerID.FID and FSalerID.Flocaleid = {1}", "V_BD_SALESMAN_L", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSettleOrgID_M on a.FSettleOrgID = FSettleOrgID_M.FOrgID", "T_ORG_Organizations"));
			stringBuilder.AppendLine(string.Format("left join {0} FSettleOrgID on a.FSettleOrgID = FSettleOrgID.FOrgID and FSettleOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FPayOrgID on a.FPayOrgID = FPayOrgID.FOrgID and FPayOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} FSaleOrgID on a.FSaleOrgID = FSaleOrgID.FOrgID and FSaleOrgID.Flocaleid = {1}", "T_ORG_Organizations_l", lcid));
			stringBuilder.AppendLine(string.Format("left join {0} t0 on a.FMAINBOOKCURRID = t0.FCurrencyID ", "t_bd_currency"));
			stringBuilder.AppendLine(string.Format("left join {0} t1 on a.FMAINBOOKCURRID = t1.FCurrencyID and t1.Flocaleid = {1}", "t_bd_currency_l", lcid));
			stringBuilder.AppendLine(string.Format(" inner join {0} bas on a.Fpayorgid = bas.Forgid", "T_BAS_SYSTEMPROFILE"));
			stringBuilder.AppendLine(" and bas.Fcategory = 'AR' AND FKEY = 'ARStartDate' and ");
			stringBuilder.AppendLine(" ((a.fdate >= TO_DATE(FVALUE,'yyyy-MM-dd HH24:mi:ss') and a.FISINIT = '0') ");
			stringBuilder.AppendLine(" or (a.fdate <= TO_DATE(FVALUE, 'yyyy-MM-dd HH24:mi:ss') and a.FISINIT = '1'))");
			stringBuilder.AppendLine("left join");
			stringBuilder.AppendLine(string.Format("(select LogEntry.FSourceFromid,FSrcBillId, \r\n                                isnull(sum(LogEntry.FCURWRITTENOFFAMOUNTFOR),0) as FCURWRITTENOFFAMOUNTFOR \r\n                                from T_AP_PAYMatchLog PayLog\r\n                                inner join T_AR_RECMacthLogENTRY LogEntry on PayLog.Fid = LogEntry.Fid\r\n                                where PayLog.FReportDate > {0} and LogEntry.FSourceFromid = 'AP_REFUNDBILL'\r\n                                group by LogEntry.FSourceFromid,FSrcBillId) t2", text));
			stringBuilder.AppendLine(" on a.FId = t2.FSrcBillId");
			stringBuilder.AppendLine(" left join (");
			stringBuilder.AppendLine("select b.fid, sum(FRealRefundAmount_S) as FRelateAmount \r\n                                from t_ar_refundbillsrcentry_lk lk\r\n                                inner join t_ar_refundbillsrcentry src on lk.fentryid = src.fentryid\r\n                                inner join t_ar_refundbill b on src.fid = b.fid\r\n                                where b.fdocumentstatus in ('A','B','D') and b.FCANCELSTATUS = 'A'\r\n                                group by b.fid) SLK");
			stringBuilder.AppendLine(" on a.FId = SLK.fid");
			stringBuilder.AppendLine(SOASGBillEditNew.GetSqlWhere(ctx.CurrentOrganizationInfo.ID, UnAuditflag, false, true));
			bool flag = !ObjectUtils.IsNullOrEmptyOrWhiteSpace(Currs);
			if (flag)
			{
				Currs = string.Format("and a.FCURRENCYID in ({0})", Currs);
			}
			stringBuilder.AppendFormat(" and a.FContactUnit in ({0}) {1}  and a.FDate<={2}", Customs, Currs, text);
			return DBServiceHelper.ExecuteDataSet(ctx, stringBuilder.ToString()).Tables[0];
		}

		// Token: 0x060004FA RID: 1274 RVA: 0x0003FA64 File Offset: 0x0003DC64
		public static int GetMonthDifference(DateTime startDate, DateTime endDate)
		{
			return 12 * (startDate.Year - endDate.Year) + startDate.Month - endDate.Month;
		}

		// Token: 0x060004FB RID: 1275 RVA: 0x0003FA9C File Offset: 0x0003DC9C
		private static string FilterCustType(string contact, Context ctx)
		{
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.AppendFormat(" LEFT JOIN T_BD_CUSTOMER BC1 ON {0}.FITEMID=BC1.FCUSTID ", contact);
			stringBuilder.AppendFormat("LEFT JOIN T_BD_CUSTOMER_L BC1L ON BC1L.FCUSTID=BC1.FCUSTID AND BC1L.FLOCALEID={0} ", ctx.UserLocale.LCID);
			stringBuilder.AppendFormat("LEFT JOIN T_BAS_ASSISTANTDATAENTRY BA ON BA.FENTRYID=BC1.FCUSTTYPEID ", new object[0]);
			stringBuilder.AppendFormat(" LEFT JOIN T_BAS_ASSISTANTDATAENTRY_L BAL ON BA.FENTRYID=BAL.FENTRYID AND BAL.FLOCALEID={0} ", ctx.UserLocale.LCID);
			return stringBuilder.ToString();
		}

		// Token: 0x060004FC RID: 1276 RVA: 0x0003FB14 File Offset: 0x0003DD14
		private static string GetSqlWhere(long OrgId, bool UnAuditflag, bool isPayable = true, bool needFilterAccountSystem = true)
		{
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append(" where a.fcancelstatus = 'A'");
			string text = OrgId.ToString();
			stringBuilder.AppendFormat(" and FSettleOrgID_M.FOrgID in ({0})", text);
			string text2 = "";
			string text3 = "";
			if (isPayable)
			{
				bool flag = !string.IsNullOrWhiteSpace(text2);
				if (flag)
				{
					stringBuilder.AppendFormat(" and ContactType.FNumber >= '{0}'", text2.Replace("'", "''"));
				}
				bool flag2 = !string.IsNullOrWhiteSpace(text3);
				if (flag2)
				{
					stringBuilder.AppendFormat(" and ContactType.FNumber <= '{0}'", text3.Replace("'", "''"));
				}
			}
			else
			{
				stringBuilder.AppendFormat(" and FCONTACTUNITTYPE = 'BD_Customer' ", Array.Empty<object>());
				bool flag3 = !string.IsNullOrWhiteSpace(text2);
				if (flag3)
				{
					stringBuilder.AppendFormat(" and ContactType.FNumber >= '{0}'", text2.Replace("'", "''"));
				}
				bool flag4 = !string.IsNullOrWhiteSpace(text3);
				if (flag4)
				{
					stringBuilder.AppendFormat(" and ContactType.FNumber <= '{0}'", text3.Replace("'", "''"));
				}
			}
			DynamicObject dynamicObject = null;
			bool flag5 = dynamicObject != null && dynamicObject["Id"] != null;
			if (flag5)
			{
				stringBuilder.AppendFormat(" and a.FCurrencyID = {0}", dynamicObject["Id"]);
			}
			stringBuilder.Append(" AND (1=1 ");
			stringBuilder.Append(")");
			bool flag6 = !UnAuditflag;
			if (flag6)
			{
				stringBuilder.Append(" and a.FDocumentStatus = 'C'");
			}
			else
			{
				stringBuilder.Append(" and a.FDocumentStatus <> 'Z'");
			}
			return stringBuilder.ToString();
		}

		// Token: 0x060004FD RID: 1277 RVA: 0x0003FCAC File Offset: 0x0003DEAC
		public static bool CheckExisting(Context ctx, string custIds, DateTime dtTo, string currIds)
		{
			string text = string.Format("Select 1 From RTA_t_SOABILL WHERE F_RTA_EndDate='{0}' AND F_RTA_CUSTOM IN ({1}) AND F_RTA_CURR IN ({2})", dtTo.ToString("yyyy-MM-dd"), custIds, currIds);
			DynamicObjectCollection dynamicObjectCollection = DBServiceHelper.ExecuteDynamicObject(ctx, text, null, null, CommandType.Text, Array.Empty<SqlParam>());
			return dynamicObjectCollection.Count > 0;
		}

		// Token: 0x060004FE RID: 1278 RVA: 0x0003FCF4 File Offset: 0x0003DEF4
		public static string V_WithRECMacthLog()
		{
			return "select 'AR_receivable' as BillType,FBILLNO,FREMARK,FPAYCONDITON from t_AR_receivable\r\n                    union all\r\n                    select 'AR_OtherRecAble' as BillType,FBILLNO,FREMARK,FPAYCONDITON from T_AR_OtherRecAble\r\n                    union all\r\n                    select 'AR_RECEIVEBILL' as BillType,FBILLNO,FREMARK ,0 FPAYCONDITON from T_AR_RECEIVEBILL\r\n                    union all\r\n                    select 'AR_REFUNDBILL' as BillType,FBILLNO,FREMARK,0 FPAYCONDITON from T_AR_REFUNDBILL";
		}

		// Token: 0x0400020A RID: 522
		private DynamicObjectCollection thisEntry = null;

		// Token: 0x0400020B RID: 523
		private string DateFileId = string.Empty;

		// Token: 0x0400020C RID: 524
		public string OrgId = "";

		// Token: 0x0400020D RID: 525
		private const string ARRec = "AR Receivable";

		// Token: 0x0400020E RID: 526
		private const string AROTHRec = "Other Receivable";

		// Token: 0x0400020F RID: 527
		private const string CLCTNote = "Collection Note";

		// Token: 0x04000210 RID: 528
		private const string REFNote = "Refund Note";

		// Token: 0x04000211 RID: 529
		private int SEQ;

		// Token: 0x04000212 RID: 530
		private DataView dataView1;

		// Token: 0x04000213 RID: 531
		private DataView dataView2;
	}
}
