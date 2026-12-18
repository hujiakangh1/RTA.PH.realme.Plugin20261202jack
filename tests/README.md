# SOA expired negative AR regression checks

Run from the project directory in PowerShell:

```powershell
.\tests\Run-SoaRegression.ps1
```

Requires Visual Studio MSBuild, .NET Framework 4.8 and the existing `refs` DLLs.
The runner rebuilds Release with warnings as errors, compiles a small test
executable under `obj/SoaRegression`, and tests the actual plugin assembly.
It does not connect to Kingdee or save any business documents.

The nine groups cover:

- The two reported CMs (-1,820 and -4,600) disappearing from SOA details.
- Beginning balance, period credits/debits, running balance and aging using the
  same filtered source; original and base currency amounts.
- Organization prefix, original amount sign, day 90/91, month 3/4, document
  date versus due date, empty data and preserving the source table.
- Batch eligibility after an expired credit previously offset a positive AR.
- Optional writeoff details matching an expired AR by source bill and plan ID,
  retaining a valid plan on the same bill and other source document types.
- Positive and negative net balances generate; zero net balances do not,
  including when unsettled debit and credit items offset each other.
- Empty, fully settled and fully excluded customer data does not generate SOAs.
- Other AR, collections and refunds participate in the same net balance;
  unchecked collections/refunds neither trigger generation nor enter the SOA.
- The selected currency uses original-currency balances; All uses base-currency
  balances. Eligibility follows SOA aging's existing per-row two-decimal truncation.

`-Baseline` bypasses the new source/writeoff filters in the test fixture to
reproduce the old preparation flow; its failures are intentional. It does not
revert code or change a business record.

## Kingdee acceptance checks

Local tests exercise filtering, mapped detail data and aging. They do not load
live BOS metadata, execute the SQL, save batch documents or render the print
template. After deploying the rebuilt DLL with the existing dependencies and
plugin registrations, regenerate the SOAs; previously saved SOAs are not
automatically rewritten.

1. Use the reported customer's SOA ending 2026-11-30, with the same date basis
   as the original test. Confirm both CMs disappear, and their -6,420 no longer
   affects beginning balance, credit totals or running balance.
2. Compare single and batch generation using identical organization, customer,
   currency, begin/end dates, and aging settings. Include a customer whose
   expired negative AR previously offset a positive AR in batch eligibility.
3. Test beginning-balance details on/off, one currency/all currencies, and
   writeoff details on/off. Compare the generated document and printed SOA.
   If All and a specific currency can be selected together, verify each specific
   currency SOA only includes that currency and checks its original-currency net;
   the All SOA includes all currencies and checks the base-currency net.
4. Verify unexpired negative ARs, positive ARs, other receivables, collections,
   refunds and organizations whose codes do not start with 1 retain their
   existing expiration treatment. Day aging excludes from day 91; month aging
   retains the existing calendar-month threshold of 4 months.
5. With the supplied four missing customers and matching 2026-11-30 settings,
   check that remaining negative balances now qualify for batch generation.
   For the supplied AR-only report, retained original-currency balances are BSD
   -2,870,002; HJH -76,440; MGM -22; ROY -1,820 PHP. Any other included document
   types must also be reconciled against the final generated SOA balance.
6. Verify the finance-confirmed zero-net rule using open items +100 and -100:
   no SOA should be saved. Repeat across AR/other AR and AR/collections, and
   with all records settled or excluded. With Include Adv Collection unchecked,
   collection/refund rows must not enter the generated SOA.

The change only controls SOA generation. It does not delete, write off or
update the original AR documents.
