using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;

// Runs the real plugin's data preparation, detail generation and aging methods
// without connecting to a Kingdee database or saving a business document.
internal static class SoaExpiredReceivablesTests
{
    private static Type pluginType;
    private static bool baseline;
    private static int failures;
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly DateTime End = new DateTime(2026, 11, 30);

    private static void Equal(object expected, object actual, string message)
    {
        if (!object.Equals(expected, actual))
            throw new Exception(message + ": expected " + expected + ", got " + actual);
    }

    private static DataTable Source()
    {
        var t = new DataTable();
        foreach (string name in new[] { "FBillNo", "CURRFNUMBER", "SOFBillno", "FREMARK" })
            t.Columns.Add(name, typeof(string));
        foreach (string name in new[] { "FDATE", "FENDDATE" }) t.Columns.Add(name, typeof(DateTime));
        foreach (string name in new[] { "FALLAMOUNTFOR", "FALLAMOUNT", "FBalanceAmtFor", "FBalanceAmt" })
            t.Columns.Add(name, typeof(decimal));
        t.Columns.Add("FID", typeof(long));
        t.Columns.Add("FPlanId", typeof(long));
        return t;
    }

    private static void Row(DataTable t, string no, decimal amount, DateTime date,
        DateTime? due = null, decimal? balance = null, long id = 1, long plan = 1)
    {
        t.Rows.Add(no, "100", "", "", date, due ?? date, amount, amount * 2,
            balance ?? amount, (balance ?? amount) * 2, id, plan);
    }

    private static DataTable Filter(DataTable t, string org = "1001", bool month = false, bool docDate = true)
    {
        if (baseline) return t;
        var method = pluginType.GetMethod("FilterReceivablesForSoa", BindingFlags.Static | BindingFlags.NonPublic);
        if (method == null) throw new Exception("Missing SOA source filter");
        return (DataTable)method.Invoke(null, new object[] { t, month, docDate, End, org });
    }

    private static object Plugin()
    {
        object plugin = Activator.CreateInstance(pluginType);
        pluginType.GetField("DateFileId", PrivateInstance).SetValue(plugin, "FDATE");
        return plugin;
    }

    private static DataTable Combined(object plugin, DataTable source, string type = "AR Receivable")
    {
        var table = (DataTable)pluginType.GetMethod("BuildDataTable4All", PrivateInstance).Invoke(plugin, null);
        object[] args = { table, source, type };
        pluginType.GetMethod("AddDataTable", PrivateInstance).Invoke(plugin, args);
        return (DataTable)args[0];
    }

    private static DataTable Details(object plugin, DataTable table, string begin, bool before, decimal balance)
    {
        var method = pluginType.GetMethods().Single(m => m.Name == "AddRows" && m.GetParameters().Length == 7);
        method.Invoke(plugin, new object[] { table.DefaultView, begin, true, before, balance, true, null });
        return ((DataView)pluginType.GetField(before ? "dataView1" : "dataView2", PrivateInstance)
            .GetValue(plugin)).ToTable();
    }

    private static void ScreenshotExample()
    {
        var source = Source();
        Row(source, "AR-PRI-100-2511-000312", -1820m, new DateTime(2026, 2, 16));
        Row(source, "AR-PRI-100-2605-000211", -4600m, new DateTime(2026, 5, 28), id: 2);
        var plugin = Plugin();
        var data = Combined(plugin, Filter(source));
        Equal(0, Details(plugin, data, "2026-01-01", false, 0m).Rows.Count,
            "Expired screenshot CMs must not appear in statement details");
        Equal(2, source.Rows.Count, "Filtering must not modify caller's source rows");
    }

    private static void BeginningAndRunningBalances()
    {
        var source = Source();
        Row(source, "expired-before-period", -1820m, new DateTime(2026, 2, 16));
        Row(source, "positive-before-period", 10000m, new DateTime(2026, 6, 1));
        Row(source, "expired-in-period", -4600m, new DateTime(2026, 8, 1));
        Row(source, "valid-credit", -500m, new DateTime(2026, 11, 1));
        Row(source, "positive-in-period", 2000m, new DateTime(2026, 11, 2));
        var plugin = Plugin();
        var data = Combined(plugin, Filter(source));
        decimal beginning = Convert.ToDecimal(data.Compute("SUM(FBalanceAmt)", "FDATE < '2026-07-01'"));
        Equal(10000m, beginning, "Beginning balance excludes expired credits");
        Equal(20000m, Convert.ToDecimal(data.Compute("SUM(FBalanceAmtb)", "FDATE < '2026-07-01'")),
            "Base-currency beginning balance excludes expired credits");
        Equal(1, Details(plugin, data, "2026-07-01", true, 0m).Rows.Count, "Beginning detail rows");
        var details = Details(plugin, data, "2026-07-01", false, beginning);
        Equal(2, details.Rows.Count, "Period detail rows");
        Equal(9500m, Convert.ToDecimal(details.Rows[0]["BeginAmt"]), "First running balance");
        Equal(11500m, Convert.ToDecimal(details.Rows[1]["BeginAmt"]), "Final running balance");
        Equal(500m, Convert.ToDecimal(details.Compute("SUM(LenderAmt)", "")), "Credit total");
        Equal(2000m, Convert.ToDecimal(details.Compute("SUM(DebitAmt)", "")), "Debit total");
        object[] aging = { data.DefaultView, false, End, 0m, 0m, 0m, 0m, 0m, 0m, false, "1001" };
        pluginType.GetMethod("CalulateAging", PrivateInstance).Invoke(plugin, aging);
        Equal(11500m, aging.Skip(3).Take(6).Sum(v => (decimal)v), "Aging reconciles to final balance");
        aging = new object[] { data.DefaultView, false, End, 0m, 0m, 0m, 0m, 0m, 0m, true, "1001" };
        pluginType.GetMethod("CalulateAging", PrivateInstance).Invoke(plugin, aging);
        Equal(23000m, aging.Skip(3).Take(6).Sum(v => (decimal)v), "Base-currency aging");
    }

    private static void BoundariesAndScope()
    {
        var source = Source();
        Row(source, "day-90", -10m, End.AddDays(-90));
        Row(source, "day-91", -20m, End.AddDays(-91));
        Row(source, "old-positive", 30m, End.AddDays(-200));
        Row(source, "positive-original-negative-balance", 40m, End.AddDays(-200), balance: -5m);
        Row(source, "old-zero", 0m, End.AddDays(-200));
        var kept = Filter(source);
        Equal("day-90,old-positive,positive-original-negative-balance,old-zero",
            string.Join(",", kept.AsEnumerable().Select(r => (string)r["FBillNo"])), "Daily scope");
        Equal(5, Filter(source, "2001").Rows.Count, "Other organizations");
        Equal(5, Filter(source, null).Rows.Count, "Unknown organization");
        Equal(5, source.Rows.Count, "Source is unchanged");
        var months = Source();
        Row(months, "month-3", -10m, new DateTime(2026, 8, 1));
        Row(months, "month-4", -20m, new DateTime(2026, 7, 31));
        Equal("month-3", (string)Filter(months, month: true).Rows[0]["FBillNo"], "Monthly retained row");
        Equal(1, Filter(months, month: true).Rows.Count, "Monthly existing boundary");
        var dates = Source();
        Row(dates, "recent-due", -10m, End.AddDays(-150), End.AddDays(-30));
        Equal(0, Filter(dates, docDate: true).Rows.Count, "Document-date aging");
        Equal(1, Filter(dates, docDate: false).Rows.Count, "Due-date aging");
        Equal(0, Filter(Source()).Rows.Count, "Empty input");
    }

    private static void BatchEligibility()
    {
        var source = Source();
        Row(source, "expired-credit", -200m, End.AddDays(-150));
        Row(source, "positive", 100m, End.AddDays(-10));
        Equal(200m, Filter(source).AsEnumerable().Sum(r => r.Field<decimal>("FBalanceAmt")),
            "Batch eligibility must use positive balance after exclusion");
    }

    private static bool BatchDecision(DataTable ar, DataTable other = null, DataTable collections = null,
        DataTable refunds = null, bool includeCollections = true, bool allCurrencies = false)
    {
        var batchType = pluginType.Assembly.GetType("RTA.realmePH.API.PlugIn.realmePH.BatchSOASGEditNew", true);
        return (bool)batchType.GetMethod("ShouldGenerateSoa", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { Filter(ar), other ?? Source(), collections ?? Source(),
                refunds ?? Source(), includeCollections, allCurrencies });
    }

    private static DataTable Balances(params decimal[] amounts)
    {
        var t = Source();
        for (int i = 0; i < amounts.Length; i++)
            Row(t, "doc-" + i, amounts[i], End.AddDays(-19), id: i + 1);
        return t;
    }

    private static void NegativeCustomersGenerate()
    {
        // Retained PHP balances from the supplied missing-customer report.
        foreach (decimal amount in new[] { -2870002m, -76440m, -22m, -1820m })
            Equal(true, BatchDecision(Balances(amount)), "Unexpired negative customer " + amount);
        Equal(true, BatchDecision(Balances(100m)), "Positive balance still generates");
    }

    private static void ZeroNetCustomersDoNotGenerate()
    {
        Equal(false, BatchDecision(Balances(100m, -100m)), "Unsettled AR items with zero net balance");
        Equal(false, BatchDecision(Balances(100m), Balances(-100m)), "AR and other AR offset");
        Equal(false, BatchDecision(Balances(100m), collections: Balances(-100m)), "AR and collection offset");
        Equal(false, BatchDecision(Source(), collections: Balances(-100m), refunds: Balances(100m)),
            "Collection and refund offset");
    }

    private static void SettledAndExcludedCustomersDoNotGenerate()
    {
        Equal(false, BatchDecision(Source()), "No source rows");
        Equal(false, BatchDecision(Balances(0m), Balances(0m), Balances(0m), Balances(0m)),
            "All source rows settled");
        var expired = Source();
        Row(expired, "expired-only", -100m, End.AddDays(-91));
        Equal(false, BatchDecision(expired), "All AR excluded");
        Row(expired, "valid-negative", -22m, End.AddDays(-19));
        Equal(true, BatchDecision(expired), "Valid negative survives expiration filtering");
    }

    private static void CollectionOptionAndCurrencyBasis()
    {
        Equal(false, BatchDecision(Source(), collections: Balances(-100m), includeCollections: false),
            "Unchecked collections do not trigger generation");
        Equal(true, BatchDecision(Balances(100m), collections: Balances(-100m), includeCollections: false),
            "Unchecked collections do not offset AR");
        Equal(true, BatchDecision(Source(), collections: Balances(-100m)), "Collection-only negative balance");
        Equal(true, BatchDecision(Source(), refunds: Balances(100m)), "Refund-only balance");
        var differentFx = Balances(100m, -100m);
        differentFx.Rows[1]["FBalanceAmt"] = -190m;
        Equal(false, BatchDecision(differentFx), "Single currency follows original-currency zero net");
        Equal(true, BatchDecision(differentFx, allCurrencies: true), "All currencies follows base-currency net");
        Equal(false, BatchDecision(Balances(0.009m)), "Sub-cent balance truncates to zero as in SOA aging");
        Equal(false, BatchDecision(Balances(1.009m, -1.001m)), "Truncate per row before summing");
    }

    private static void WriteoffDetails()
    {
        var source = Source();
        Row(source, "same-bill-old-plan", -100m, End.AddDays(-150), id: 10, plan: 11);
        Row(source, "same-bill-valid-plan", -100m, End.AddDays(-150), End.AddDays(-30), id: 10, plan: 12);
        var logs = new DataTable();
        logs.Columns.Add("FSOURCEFROMID", typeof(string));
        logs.Columns.Add("FSRCBILLID", typeof(long));
        logs.Columns.Add("FSRCROWID", typeof(long));
        logs.Rows.Add("AR_receivable", 10L, 11L);
        logs.Rows.Add("AR_receivable", 10L, 12L);
        logs.Rows.Add("AR_RECEIVEBILL", 10L, 11L);
        if (!baseline)
            pluginType.GetMethod("FilterExpiredWriteoffDetails", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { logs, source, false, false, End, "1001" });
        Equal(2, logs.Rows.Count, "Expired AR cannot reappear through writeoff details");
        Equal(12L, logs.Rows[0]["FSRCROWID"], "Unexpired installment must remain");
        Equal("AR_RECEIVEBILL", logs.Rows[1]["FSOURCEFROMID"], "Other source types must remain");
    }

    public static int Main(string[] args)
    {
        string root = Path.GetFullPath(args[0]);
        baseline = args.Contains("--baseline");
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            string path = Path.Combine(root, "refs", new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        pluginType = Assembly.LoadFrom(Path.Combine(root, "bin", "Release", "RTA.PH.realme.Plugin20261202jack.dll"))
            .GetType("RTA.realmePH.API.PlugIn.realmePH.SOASGBillEditNew", true);
        foreach (Action test in new Action[] { ScreenshotExample, BeginningAndRunningBalances, BoundariesAndScope,
            BatchEligibility, WriteoffDetails, NegativeCustomersGenerate, ZeroNetCustomersDoNotGenerate,
            SettledAndExcludedCustomersDoNotGenerate, CollectionOptionAndCurrencyBasis })
        {
            try { test(); Console.WriteLine("PASS " + test.Method.Name); }
            catch (Exception ex) { failures++; Console.WriteLine("FAIL " + test.Method.Name + ": " + ex.GetBaseException().Message); }
        }
        Console.WriteLine("Failures: " + failures);
        return failures == 0 ? 0 : 1;
    }
}
