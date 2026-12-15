// =============================================================================
// GPAL - Generally Positive Automation Library
// Copyright © 2026 Software Decisions, Inc. All rights reserved.
//
// This file is part of GPAL.
// Licensed under the Apache License, Version 2.0
//
// Primary development, architecture, and vision by Michael B. Vederman,
// CEO of Software Decisions, Inc., Texas.
//
// Internal development maintained privately.
// Public releases appear on GitHub: https://github.com/SoftwareDecisionsInc/GPAL.
//
// See LICENSE for full terms.
// =============================================================================

// =============================================================================
// GPAL Bot of the Week - FilingWatcher
//
// Watches SEC EDGAR for new filings by the companies on its list: 8-K current
// reports with their items decoded, Form 4 insider trades read from the
// filing's own XML, 10-K and 10-Q reports, 13D and 13G stakes over 5% and S-1
// registrations, each form type a checkbox. Tickers become SEC company numbers
// through the SEC's own ticker list, and each company's filings come from
// data.sec.gov through GPAL.RESTClient. It can also watch every company's
// filings of the checked forms through EDGAR's latest filings feed.
//
// GPAL.Schedule runs the check on a cron, the form minimizes to the tray with
// GPAL.Tray, and WithRunAt has Windows start it at logon. A new filing shows as
// a balloon, and can be posted to a webhook with GPAL.Notify and mailed with
// GPAL.Mail. Every filing goes on the Filings tab, which GPAL.Converter saves
// as xlsx, csv, json, yaml, xml or html.
// =============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using GenerallyPositive;
using GenerallyPositive.GPALForm;
using static GenerallyPositive.Enums;

// -- One filing, as the Filings tab, the report and the history file keep it --

class Filing
{
    // when EDGAR accepted it, in the computer's own time
    public string Accepted { get; set; } = string.Empty;
    public string Ticker { get; set; } = string.Empty;
    public string Company { get; set; } = string.Empty;
    public string Cik { get; set; } = string.Empty;
    // the form as EDGAR names it, such as 8-K, 4, SCHEDULE 13D/A
    public string Form { get; set; } = string.Empty;
    // one line: the 8-K items, or who traded what in a Form 4
    public string Summary { get; set; } = string.Empty;
    // everything read from the filing, for the pane under the list and the mail
    public string Detail { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Accession { get; set; } = string.Empty;
    // yes when it was alerted; no when it came in with the first check of a company or the feed, which alerts nobody
    public string Alerted { get; set; } = string.Empty;
}

// -- The newest filing seen for one company, so the next check knows what is new --

class Watermark
{
    public string Cik { get; set; } = string.Empty;
    // EDGAR's acceptance time of the newest filing seen, as EDGAR writes it, which sorts as text
    public string Accepted { get; set; } = string.Empty;
    // every filing accepted at that same second, since two can be
    public List<string> Accessions { get; set; } = new List<string>();
}

// -- Everything kept between runs ---------------------------------------------

class FilingWatcherSettings
{
    // the name and email the SEC asks every program to send with each request
    public string Contact { get; set; } = string.Empty;
    public string Companies { get; set; } = string.Empty;
    public List<string> Forms { get; set; } = new List<string> { "8-K", "4" };
    // the 8-K items to alert on, such as 2.02, 5.02; empty for every item
    public string EightKItems { get; set; } = string.Empty;
    public bool OpenMarketOnly { get; set; }
    public bool EveryCompany { get; set; }
    public string Cron { get; set; } = "*/10 * * * 1-5";
    public string RunAt { get; set; } = "Never";
    public bool Balloon { get; set; } = true;
    public string WebhookVariable { get; set; } = string.Empty;
    public string SmtpHost { get; set; } = string.Empty;
    public string SmtpPort { get; set; } = "587";
    public string MailUser { get; set; } = string.Empty;
    public string PasswordVariable { get; set; } = string.Empty;
    public string MailTo { get; set; } = string.Empty;
    public List<Watermark> Watermarks { get; set; } = new List<Watermark>();
    // the forms whose feed has been read once; the first read only marks what is there as seen
    public List<string> FeedForms { get; set; } = new List<string>();
    // the filings the feed has shown, newest last, kept to the last few thousand
    public List<string> FeedSeen { get; set; } = new List<string>();
    public string ReportFormat { get; set; } = "xlsx";
    public string ReportFolder { get; set; } = string.Empty;
}

// -- What data.sec.gov answers for a company: its filings, one list per field, newest first --

class Submissions
{
    public string cik { get; set; }
    public string name { get; set; }
    public List<string> tickers { get; set; }
    public SubmissionFilings filings { get; set; }
}

class SubmissionFilings
{
    public RecentFilings recent { get; set; }
}

class RecentFilings
{
    public List<string> accessionNumber { get; set; } = new List<string>();
    public List<string> acceptanceDateTime { get; set; } = new List<string>();
    public List<string> form { get; set; } = new List<string>();
    // an 8-K's items, such as 2.02,9.01
    public List<string> items { get; set; } = new List<string>();
    // a Form 4's is the readable copy, such as xslF345X06/form4.xml; the XML itself is the same name without the folder
    public List<string> primaryDocument { get; set; } = new List<string>();
}

// -- One row of the SEC's ticker list -----------------------------------------

class TickerRow
{
    public long cik_str { get; set; }
    public string ticker { get; set; }
    public string title { get; set; }
}

// -- A filing's folder, for the XML of a Form 4 the feed found -----------------

class FilingIndex
{
    public FilingDirectory directory { get; set; }
}

class FilingDirectory
{
    public List<FilingFile> item { get; set; } = new List<FilingFile>();
}

class FilingFile
{
    public string name { get; set; }
}

// -- A form type FilingWatcher can watch, with the names EDGAR files it under --

class FormKind
{
    public string Key { get; set; }
    public string[] Names { get; set; }
    // what the latest filings feed is asked for
    public string[] FeedTypes { get; set; }
    public string Description { get; set; }
}

static class Program
{
    static readonly string settingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "filingwatcher.yaml");
    static readonly string historyFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "filingwatcher-history.json");
    static readonly string reportsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");

    // the formats the report saves in, as the combo lists them
    static readonly string[] reportFormats = { "xlsx", "csv", "json", "yaml", "xml", "html" };

    static readonly RunAt[] runAts = { RunAt.Never, RunAt.Logon, RunAt.WindowsStart };

    // The forms, in the order of their checkboxes. 13D and 13G were SC 13D and SC 13G until December 2024
    static readonly FormKind[] kinds =
    {
        new FormKind { Key = "8-K", Names = new[] { "8-K" }, FeedTypes = new[] { "8-K" }, Description = "Current report" },
        new FormKind { Key = "4", Names = new[] { "4" }, FeedTypes = new[] { "4" }, Description = "Insider trade" },
        new FormKind { Key = "10-K", Names = new[] { "10-K" }, FeedTypes = new[] { "10-K" }, Description = "Annual report" },
        new FormKind { Key = "10-Q", Names = new[] { "10-Q" }, FeedTypes = new[] { "10-Q" }, Description = "Quarterly report" },
        new FormKind { Key = "13D", Names = new[] { "SCHEDULE 13D", "SC 13D" }, FeedTypes = new[] { "SCHEDULE 13D" }, Description = "A holder of more than 5% who may seek to influence or control the company" },
        new FormKind { Key = "13G", Names = new[] { "SCHEDULE 13G", "SC 13G" }, FeedTypes = new[] { "SCHEDULE 13G" }, Description = "A passive holder of more than 5%" },
        new FormKind { Key = "S-1", Names = new[] { "S-1" }, FeedTypes = new[] { "S-1" }, Description = "Registration of new shares, often an IPO" },
    };

    // What each 8-K item reports, as the SEC numbers them
    static readonly Dictionary<string, string> eightKItems = new Dictionary<string, string>
    {
        ["1.01"] = "Entry into a material agreement",
        ["1.02"] = "End of a material agreement",
        ["1.03"] = "Bankruptcy or receivership",
        ["1.04"] = "Mine safety shutdown or violations",
        ["1.05"] = "Material cybersecurity incident",
        ["2.01"] = "Acquisition or sale of assets completed",
        ["2.02"] = "Results of operations (earnings)",
        ["2.03"] = "New debt or off-balance-sheet obligation",
        ["2.04"] = "Debt accelerated or increased",
        ["2.05"] = "Costs of exiting or disposing of a business",
        ["2.06"] = "Material impairment",
        ["3.01"] = "Delisting notice or listing transfer",
        ["3.02"] = "Unregistered sale of shares",
        ["3.03"] = "Change to shareholders' rights",
        ["4.01"] = "Change of auditor",
        ["4.02"] = "Earlier financial statements no longer to be relied on",
        ["5.01"] = "Change in control",
        ["5.02"] = "Director or officer leaves, joins or is paid differently",
        ["5.03"] = "Articles or bylaws amended, or fiscal year changed",
        ["5.04"] = "Trading suspended in the employee benefit plans",
        ["5.05"] = "Code of ethics changed or waived",
        ["5.06"] = "Shell company status changed",
        ["5.07"] = "Shareholder vote results",
        ["5.08"] = "Shareholder director nominations",
        ["6.01"] = "Asset-backed securities material",
        ["6.02"] = "Servicer or trustee changed",
        ["6.03"] = "Credit enhancement changed",
        ["6.04"] = "Required distribution missed",
        ["6.05"] = "Securities Act updating disclosure",
        ["7.01"] = "Regulation FD disclosure",
        ["8.01"] = "Other events",
        ["9.01"] = "Financial statements and exhibits",
    };

    // What each Form 4 transaction code means
    static readonly Dictionary<string, string> transactionCodes = new Dictionary<string, string>
    {
        ["P"] = "Open market purchase",
        ["S"] = "Open market sale",
        ["A"] = "Grant or award",
        ["D"] = "Returned to the company",
        ["F"] = "Shares withheld for tax or exercise price",
        ["I"] = "Discretionary trade",
        ["M"] = "Option exercised",
        ["C"] = "Conversion",
        ["E"] = "Short derivative expired",
        ["H"] = "Long derivative expired",
        ["O"] = "Out-of-the-money option exercised",
        ["X"] = "In-the-money option exercised",
        ["G"] = "Gift",
        ["L"] = "Small acquisition",
        ["W"] = "Will or inheritance",
        ["Z"] = "Voting trust",
        ["J"] = "Other",
        ["K"] = "Equity swap",
        ["U"] = "Shares tendered",
        ["V"] = "Reported early by choice",
    };

    // the filings the feed has shown that are kept, so a long list never grows without end
    const int feedSeenKept = 5000;

    // the most pages of 100 rows read from one feed in one check
    const int feedPages = 5;

    // the filings the history keeps, oldest dropped first
    const int historyKept = 2000;

    // a company seen for the first time brings in its filings of this many days, alerting nobody
    const int firstLookDays = 7;

    static FilingWatcherSettings settings { get; set; } = new FilingWatcherSettings();

    // every filing found, oldest first
    static List<Filing> history { get; set; } = new List<Filing>();

    // the filings as the list shows them, newest first, so a picked row finds its filing
    static List<Filing> shown { get; set; } = new List<Filing>();

    // ticker to company number and back, from the SEC's list, read again once a day
    static Dictionary<string, string> cikOfTicker { get; set; } = new Dictionary<string, string>();
    static Dictionary<string, string> tickerOfCik { get; set; } = new Dictionary<string, string>();
    static DateTime tickersRead { get; set; } = DateTime.MinValue;

    // one check at a time, whether the schedule, Check Now or the tray started it
    static readonly object checkGate = new object();

    // the mail object is told the Alerts tab's settings before each send
    static readonly object mailLock = new object();
    static IGPALMail mail;

    static IGPALSchedule schedule;

    // set by Stop; a check looks at it before each company
    static volatile bool stopRequested;

    // the filing the last balloon was about, opened when the balloon is clicked
    static string lastAlertUrl;

    // The SEC asks for no more than 10 requests a second; one every 150 ms stays well under it
    static readonly object paceGate = new object();
    static DateTime lastAsked = DateTime.MinValue;

    // www.sec.gov for files, the feed and the filings, and data.sec.gov by its full address for each company's list.
    // Only the check uses it, and one check runs at a time
    static readonly IRESTClient sec = GPAL.RESTClient
        .WithAPIBase("https://www.sec.gov/", TimeSpan.FromSeconds(30))
        .ToGPALObject();

    static dynamic form;

    // -- The tray icon ----------------------------------------------------------

    static GPALBarItem checkNowItem = (GPALBarItem)GPAL.BarItem
        .WithText("Check Now")
        .WithCallbackOffUIThread<EventHandler>((s, e) => CheckNow())
        .ToGPALObject();

    static GPALBarItem exitItem = (GPALBarItem)GPAL.BarItem
        .WithText("Exit")
        .WithCallback<EventHandler>((s, e) => Application.Exit())
        .ToGPALObject();

    static IGPALTray tray = GPAL.Tray
        .WithText("FilingWatcher")
        .WithItem(checkNowItem)
        .WithSeparator()
        .WithItem(exitItem)
        .WithCallback((s, e) => OpenUrl(lastAlertUrl))
        .ForEvent(ControlEventType.BalloonClick)
        .WithBalloonTitle("FilingWatcher")
        .ToGPALObject();

    // -- Tabs -----------------------------------------------------------------

    static GPALTab watchTab = GPAL.Tab.WithName("watchTab").WithText("Watch").ToGPALObject();
    static GPALTab filingsTab = GPAL.Tab.WithName("filingsTab").WithText("Filings").ToGPALObject();
    static GPALTab alertsTab = GPAL.Tab.WithName("alertsTab").WithText("Alerts").ToGPALObject();
    static GPALTab howToTab = GPAL.Tab.WithName("howToTab").WithText("How To").ToGPALObject();

    // -- Watch ----------------------------------------------------------------

    static GPALInput contactInput = GPAL.Input
        .WithPlaceholder("such as Jane Smith jane@example.com")
        .WithName("contact")
        .WithToolTip("The SEC asks every program that reads EDGAR to send a name and an email it can reach you at, and refuses requests without one")
        .ToGPALObject();

    static GPALTextArea companiesArea = (GPALTextArea)GPAL.TextArea
        .WithHeight(55)
        .WithName("companies");

    static GPALCheckbox form8KCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(true)
        .WithName("form8K")
        .WithText("8-K current report, its items decoded")
        .WithToolTip("Earnings, deals, officers leaving or joining, bankruptcy, a change of auditor: each item the 8-K reports, named")
        .ToGPALObject();

    static GPALCheckbox form4Check = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(true)
        .WithName("form4")
        .WithText("Form 4 insider trade: who, buy or sell, shares, price, holdings after")
        .WithToolTip("Read from the filing's own XML: each officer, director or 10% owner, every transaction with its code, and whether it was under a 10b5-1 plan")
        .ToGPALObject();

    static GPALCheckbox form10KCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(false)
        .WithName("form10K")
        .WithText("10-K annual report")
        .ToGPALObject();

    static GPALCheckbox form10QCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(false)
        .WithName("form10Q")
        .WithText("10-Q quarterly report")
        .ToGPALObject();

    static GPALCheckbox form13DCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(false)
        .WithName("form13D")
        .WithText("13D: a holder of more than 5% who may seek to influence or control")
        .ToGPALObject();

    static GPALCheckbox form13GCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(false)
        .WithName("form13G")
        .WithText("13G: a passive holder of more than 5%")
        .ToGPALObject();

    static GPALCheckbox formS1Check = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(false)
        .WithName("formS1")
        .WithText("S-1: registration of new shares, often an IPO")
        .ToGPALObject();

    static GPALInput itemsInput = GPAL.Input
        .WithPlaceholder("such as 1.01, 2.02, 5.02; empty for every item")
        .WithName("eightKItems")
        .WithToolTip("An 8-K is alerted only when it reports one of these items. The How To tab lists them all")
        .ToGPALObject();

    static GPALCheckbox openMarketCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(false)
        .WithName("openMarketOnly")
        .WithText("Form 4: only open market buys and sells (codes P and S)")
        .WithToolTip("Grants, option exercises, tax withholding and gifts are left out, so what is left is an insider choosing to trade")
        .ToGPALObject();

    static GPALCheckbox everyCompanyCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(false)
        .WithName("everyCompany")
        .WithText("Also every company: the checked forms from EDGAR's latest filings feed")
        .WithToolTip("Each check reads the feed of each checked form back to the last filing it saw, up to 500 rows, from every company. That can be many an hour, so the 8-K items and open market filters matter here")
        .ToGPALObject();

    static GPALInput cronInput = GPAL.Input
        .WithName("cron")
        .WithToolTip("Minute, hour, day of the month, month and day of the week, in this computer's time. */10 * * * 1-5 is every 10 minutes on weekdays")
        .ToGPALObject();

    static GPALButton startBtn = GPAL.Button
        .WithName("start")
        .WithText("▶ Start Watching")
        .WithCallback<EventHandler>(OnStart)
        .ToGPALObject();

    static GPALButton stopBtn = GPAL.Button
        .WithEnabled(false)
        .WithName("stop")
        .WithText("⏹ Stop")
        .WithCallback<EventHandler>(OnStop)
        .ToGPALObject();

    static GPALButton checkNowBtn = GPAL.Button
        .WithName("checkNow")
        .WithText("🔎 Check Now")
        .WithCallbackOffUIThread<EventHandler>((s, e) => CheckNow())
        .ToGPALObject();

    static GPALButton aboutBtn = GPAL.Button
        .WithName("about")
        .WithText("ℹ About")
        .WithCallback<EventHandler>(OnAbout)
        .ToGPALObject();

    static GPALComboBox runAtCombo = GPAL.ComboBox
        .WithItems("Never", "Logon", "WindowsStart")
        .WithSelectedIndex(0)
        .WithName("runAt")
        .WithToolTip("Logon: Windows starts FilingWatcher 30 seconds after you log on, in the tray, watching. WindowsStart: 30 seconds after the computer starts, unseen, so only the webhook and mail can alert; needs FilingWatcher run as administrator once. Never: removes it")
        .ToGPALObject();

    static GPALButton runAtBtn = GPAL.Button
        .WithName("setRunAt")
        .WithText("🖥 Set Start With Windows")
        .WithCallback<EventHandler>(OnSetRunAt)
        .ToGPALObject();

    // -- Filings --------------------------------------------------------------

    // every filing found, newest first; pick one to read all of it below, double-click to open it on sec.gov
    static GPALListView filingsList = (GPALListView)GPAL.ListView
        .WithColumns("Accepted", "Ticker", "Form", "Company", "What")
        .WithColumnWidth(110, 60, 90, 170, -2)
        .WithView(ListViewMode.Details)
        .WithFullRowSelect(true)
        .WithHeight(330)
        .WithName("filings")
        .WithCallback<EventHandler>(OnFilingSelected)
        .WithCallback<EventHandler>(OnFilingDoubleClick).ForEvent(ControlEventType.DoubleClick);

    static GPALTextArea detailArea = (GPALTextArea)GPAL.TextArea
        .WithReadOnly(true)
        .WithHeight(250)
        .WithName("detail");

    static GPALComboBox formatCombo = GPAL.ComboBox
        .WithItems("XLSX", "CSV", "JSON", "YAML", "XML", "HTML")
        .WithSelectedIndex(0)
        .WithName("reportFormat")
        .ToGPALObject();

    static GPALFileSelector reportFolderSelector = (GPALFileSelector)GPAL.FileSelector
        .WithSelectFolder(true)
        .WithCompact(true)
        .WithTitle("Where should the report be saved?")
        .WithName("reportFolder")
        .ToGPALObject();

    static GPALButton saveReportBtn = GPAL.Button
        .WithName("saveReport")
        .WithText("💾 Save Report")
        .WithCallback<EventHandler>(OnSaveReport)
        .ToGPALObject();

    // -- Alerts ---------------------------------------------------------------

    static GPALCheckbox balloonCheck = (GPALCheckbox)GPAL.Checkbox
        .WithChecked(true)
        .WithName("balloon")
        .WithText("Show a balloon from the tray icon; click it to open the newest filing it names")
        .ToGPALObject();

    static GPALInput webhookVariableInput = GPAL.Input
        .WithPlaceholder("such as GPAL_SLACK_WEBHOOK")
        .WithName("webhookVariable")
        .WithToolTip("The name of an environment variable holding a Slack, Teams, Discord, Google Chat, Telegram or ntfy webhook. The address itself is never saved or shown")
        .ToGPALObject();

    static GPALInput smtpHostInput = GPAL.Input
        .WithPlaceholder("such as smtp.gmail.com")
        .WithName("smtpHost")
        .ToGPALObject();

    static GPALInput smtpPortInput = GPAL.Input
        .WithName("smtpPort")
        .ToGPALObject();

    static GPALInput mailUserInput = GPAL.Input
        .WithPlaceholder("the account the mail is sent from")
        .WithName("mailUser")
        .ToGPALObject();

    static GPALInput passwordVariableInput = GPAL.Input
        .WithPlaceholder("such as FILINGWATCHER_MAIL_PASSWORD")
        .WithName("passwordVariable")
        .WithToolTip("The name of an environment variable holding the mail password, so it is never in the settings file and is there when Windows starts FilingWatcher by itself")
        .ToGPALObject();

    static GPALInput mailToInput = GPAL.Input
        .WithPlaceholder("where the alerts go")
        .WithName("mailTo")
        .ToGPALObject();

    static GPALButton testAlertBtn = GPAL.Button
        .WithName("testAlert")
        .WithText("📣 Send Test Alert")
        .WithCallbackOffUIThread<EventHandler>(OnTestAlert)
        .ToGPALObject();

    static GPALStatusStrip statusBar = GPAL.StatusStrip
        .WithText("Ready")
        .WithName("status")
        .ToGPALObject();

    // -- How To ---------------------------------------------------------------

    // what the forms are and how to use the bot, so it explains itself
    static readonly string[] instructions =
    {
        "FilingWatcher watches SEC EDGAR for new filings by the companies you name, and tells you",
        "the moment one comes in, with what it says.",
        "",
        "What the forms are",
        "",
        "    8-K      A current report, filed within four business days of something that matters:",
        "             earnings, a deal, an officer leaving, a bankruptcy. Each thing is an item,",
        "             numbered; FilingWatcher names every item the 8-K reports.",
        "",
        "    Form 4   An insider trade. Officers, directors and holders of more than 10% file one",
        "             within two business days of buying or selling. FilingWatcher reads the",
        "             filing's XML: who, their title, each transaction, shares, price and what",
        "             they hold after, and whether it was under a 10b5-1 plan set up in advance.",
        "",
        "    10-K     The annual report.         10-Q   The quarterly report.",
        "    13D      A holder of more than 5% who may seek to influence or control the company.",
        "    13G      A passive holder of more than 5%.",
        "    S-1      A registration of new shares, often an IPO.",
        "",
        "    An amended filing has /A after the form, such as 8-K/A, and is watched with the form.",
        "",
        "",
        "1.  Fill in Contact with your name and an email. The SEC asks every program that reads",
        "    EDGAR for one, and refuses requests without it.",
        "",
        "2.  Name the companies, by ticker such as AAPL or by SEC company number (CIK), as many",
        "    to a line as you like. Tickers are looked up in the SEC's own list.",
        "",
        "3.  Check the forms to watch. For 8-Ks you can list the items that matter to you; only",
        "    those 8-Ks alert. For Form 4s you can keep only open market buys and sells.",
        "",
        "4.  The Check every box is a cron: minute, hour, day of the month, month and day of the",
        "    week, in this computer's time. */10 * * * 1-5 checks every 10 minutes on weekdays.",
        "    */5 6-22 * * 1-5 checks every 5 minutes from 6 in the morning to 10 at night.",
        "",
        "5.  Press Start Watching. The first check of a company alerts nobody: it brings in the",
        "    last seven days of its filings so the Filings tab has something on it, and from",
        "    then on each new filing alerts. Check Now checks at once, watching or not.",
        "",
        "6.  Also every company adds EDGAR's latest filings feed for each checked form, from",
        "    every company, read back to the last filing it saw, up to 500 rows a check. A Form 4",
        "    has a row for the insider and one for the company, so 500 rows are about 250",
        "    filings. That can be many an hour, so use the 8-K items and the open market filter",
        "    with it. Its first check also alerts nobody.",
        "",
        "7.  Minimize FilingWatcher and it goes to the tray. Double-click the icon to bring it",
        "    back; right-click it to check now or exit.",
        "",
        "8.  Start with Windows: Logon starts FilingWatcher in the tray when you log on, and it",
        "    starts watching by itself. WindowsStart runs it unseen when the computer starts, with",
        "    nobody logged on, so only the webhook and mail can alert; setting it needs",
        "    FilingWatcher run as administrator once. Never removes either.",
        "",
        "9.  The Alerts tab: a balloon from the tray icon, a webhook (Slack, Teams, Discord,",
        "    Google Chat, Telegram, ntfy) and mail. The webhook and the mail password are read",
        "    from environment variables you name, so neither is ever saved or shown. Each check",
        "    sends one alert for everything it found. Send Test Alert tries them all.",
        "",
        "10. The Filings tab lists every filing found, newest first. Pick one to read all of it;",
        "    double-click it to open it on sec.gov. Save Report writes the list as xlsx, csv,",
        "    json, yaml, xml or html.",
        "",
        "",
        "The 8-K items",
        "",
    };

    static GPALTextArea instructionArea = (GPALTextArea)GPAL.TextArea
        .WithReadOnly(true)
        .WithHeight(680)
        .WithName("instructions");

    // -- About ----------------------------------------------------------------

    static GPALLabel aboutText = (GPALLabel)GPAL.LabelFor(
        "FilingWatcher, a GPAL Bot of the Week.\n\n" +
        "Watches SEC EDGAR for 8-Ks, insider trades, annual\n" +
        "and quarterly reports, 5% stakes and IPO filings\n" +
        "from the companies you name, and alerts you\n" +
        "from the tray, a webhook or mail.\n\n" +
        "Built with GPAL - Generally Positive Automation Library.")
        .WithTextAlignment(ContentAlignment.TopCenter);

    static GPALLinkLabel moreBotsLink = (GPALLinkLabel)GPAL.LinkLabel
        .WithUrl("https://gpal.sditx.com/docs/botw")
        .WithText("More Bots of the Week, with their source and walkthroughs")
        .WithTextAlignment(ContentAlignment.MiddleCenter);

    // the default button closes the dialog
    static GPALButton aboutOkBtn = GPAL.Button
        .Default
        .WithName("aboutOk")
        .WithText("OK")
        .WithWidth(50)
        .ToGPALObject();

    // -- Entry point ----------------------------------------------------------

    [STAThread]
    static void Main()
    {
        // one mail object for the life of the program, told what the Alerts tab says before each send
        mail = GPAL.Mail.ToGPALObject();

        // What goes wrong shows on the status bar, since the watch runs with nobody looking at it. An error with no
        // exception, such as a webhook refusing a post or Windows refusing the start task, comes on the information
        // channel, so that channel is listened to for errors only
        GPAL.WithInformationHandlerEvents(GPALEventType.ERROR)
            .WithInformationHandler(OnProblem)
            .WithExceptionHandler(OnProblem);

        form = GPAL.Form
            .WithTitle("FilingWatcher  |  A GPAL Bot of the Week")
            .WithWidth(760)
            .WithHeight(800)
            .WithTop(10)
            .WithMinimizeToTray(tray)

            .WithFormControl(watchTab)
            .WithFormControl(GPAL.LabelFor("Contact, your name and email, which the SEC asks for with every request:"))
            .WithFormControl(contactInput)
            .WithFormControl(GPAL.LabelFor("Companies, by ticker or SEC company number (CIK), as many to a line as you like:"))
            .WithFormControl(companiesArea)
            .WithFormControl(GPAL.LabelFor("Forms to watch:"))
            .WithFormControl(form8KCheck)
            .WithFormControl(form4Check)
            .WithFormControl(form10KCheck)
            .WithFormControl(form10QCheck)
            .WithFormControl(form13DCheck)
            .WithFormControl(form13GCheck)
            .WithFormControl(formS1Check)
            .WithFormControl(GPAL.LabelFor("Only these 8-K items:"))
            .WithFormControl(itemsInput)
            .WithFormControl(openMarketCheck)
            .WithFormControl(everyCompanyCheck)
            .WithFormControl(GPAL.LabelFor("Check every (a cron, in this computer's time):"))
            .WithFormControl(cronInput)
            .WithFormControl(startBtn)
            .WithFormControl(stopBtn)
            .WithFormControl(checkNowBtn)
            .WithFormControl(aboutBtn)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(GPAL.LabelFor($"Start with Windows (this run was started by [{GPAL.StartedAt}]; Never means by hand):"))
            .WithFormControl(runAtCombo)
            .WithFormControl(runAtBtn)

            .WithFormControl(filingsTab)
            .WithFormControl(GPAL.LabelFor("Every filing found, newest first. Pick one to read all of it; double-click it to open it on sec.gov:"))
            .WithFormControl(filingsList)
            .WithFormControl(detailArea)
            .WithFormControl(GPAL.LabelFor("Save the list as:"))
            .WithFormControl(formatCombo)
            .WithFormControl(GPAL.LabelFor("into:"))
            .WithFormControl(reportFolderSelector)
            .WithFormControl(saveReportBtn)

            .WithFormControl(alertsTab)
            .WithFormControl(balloonCheck)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(GPAL.LabelFor("Webhook: the environment variable that holds its address:"))
            .WithFormControl(webhookVariableInput)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(GPAL.LabelFor("Mail: SMTP server and port:"))
            .WithFormControl(smtpHostInput)
            .WithFormControl(smtpPortInput)
            .WithFormControl(GPAL.LabelFor("Account:"))
            .WithFormControl(mailUserInput)
            .WithFormControl(GPAL.LabelFor("The environment variable that holds its password:"))
            .WithFormControl(passwordVariableInput)
            .WithFormControl(GPAL.LabelFor("Send alerts to:"))
            .WithFormControl(mailToInput)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(testAlertBtn)

            .WithFormControl(howToTab)
            .WithFormControl(instructionArea)

            .WithFormControl(statusBar)
            .ToGPALObject();

        LoadSettings();

        instructionArea.Text = string.Join(Environment.NewLine, instructions.Concat(eightKItems.Select(item => $"    {item.Key}   {item.Value}")));

        // Started by Windows, it watches by itself. The first check waits for the first time the cron names, since the
        // form is not up yet
        if (RunAt.Never != GPAL.StartedAt)
            StartWatching(false);

        form.ShowDialog();

        // a check still running stops with the form
        stopRequested = true;
        schedule?.Stop();
    }

    // -- Settings load and save -----------------------------------------------

    static void LoadSettings()
    {
        if (true == File.Exists(settingsFile))
        {
            FilingWatcherSettings loaded = new FilingWatcherSettings();

            GPAL.Converter
                .WithInput((GPALFile)settingsFile)
                .SaveTo(ref loaded);

            // an empty file loads as no settings at all, and a key left blank as null; both mean empty here
            loaded = loaded ?? new FilingWatcherSettings();
            loaded.Contact = loaded.Contact ?? string.Empty;
            loaded.Companies = loaded.Companies ?? string.Empty;
            loaded.Forms = loaded.Forms ?? new List<string>();
            loaded.EightKItems = loaded.EightKItems ?? string.Empty;
            loaded.Cron = loaded.Cron ?? string.Empty;
            loaded.RunAt = loaded.RunAt ?? string.Empty;
            loaded.WebhookVariable = loaded.WebhookVariable ?? string.Empty;
            loaded.SmtpHost = loaded.SmtpHost ?? string.Empty;
            loaded.SmtpPort = loaded.SmtpPort ?? string.Empty;
            loaded.MailUser = loaded.MailUser ?? string.Empty;
            loaded.PasswordVariable = loaded.PasswordVariable ?? string.Empty;
            loaded.MailTo = loaded.MailTo ?? string.Empty;
            loaded.Watermarks = (loaded.Watermarks ?? new List<Watermark>()).Where(mark => null != mark && false == string.IsNullOrEmpty(mark.Cik)).ToList();
            loaded.Watermarks.ForEach(mark => mark.Accessions = mark.Accessions ?? new List<string>());
            loaded.FeedForms = loaded.FeedForms ?? new List<string>();
            loaded.FeedSeen = loaded.FeedSeen ?? new List<string>();
            loaded.ReportFormat = loaded.ReportFormat ?? string.Empty;
            loaded.ReportFolder = loaded.ReportFolder ?? string.Empty;

            settings = loaded;
        }

        if (true == File.Exists(historyFile))
        {
            List<Filing> loaded = new List<Filing>();

            GPAL.Converter
                .WithInput((GPALFile)historyFile)
                .SaveTo(ref loaded);

            history = (loaded ?? new List<Filing>()).Where(filing => null != filing).ToList();
        }

        contactInput.Text = settings.Contact;
        // the settings file keeps line breaks as a bare \n, which a text box shows as one line
        companiesArea.Text = settings.Companies.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        form8KCheck.Checked = settings.Forms.Contains("8-K");
        form4Check.Checked = settings.Forms.Contains("4");
        form10KCheck.Checked = settings.Forms.Contains("10-K");
        form10QCheck.Checked = settings.Forms.Contains("10-Q");
        form13DCheck.Checked = settings.Forms.Contains("13D");
        form13GCheck.Checked = settings.Forms.Contains("13G");
        formS1Check.Checked = settings.Forms.Contains("S-1");
        itemsInput.Text = settings.EightKItems;
        openMarketCheck.Checked = settings.OpenMarketOnly;
        everyCompanyCheck.Checked = settings.EveryCompany;
        cronInput.Text = 0 == settings.Cron.Length ? "*/10 * * * 1-5" : settings.Cron;
        runAtCombo.SelectedIndex = Math.Max(0, Array.FindIndex(runAts, runAt => runAt.ToString() == settings.RunAt));
        balloonCheck.Checked = settings.Balloon;
        webhookVariableInput.Text = settings.WebhookVariable;
        smtpHostInput.Text = settings.SmtpHost;
        smtpPortInput.Text = 0 == settings.SmtpPort.Length ? "587" : settings.SmtpPort;
        mailUserInput.Text = settings.MailUser;
        passwordVariableInput.Text = settings.PasswordVariable;
        mailToInput.Text = settings.MailTo;
        formatCombo.SelectedIndex = Math.Max(0, Array.IndexOf(reportFormats, settings.ReportFormat.ToLowerInvariant()));
        reportFolderSelector.SetPath(0 == settings.ReportFolder.Length ? reportsFolder : settings.ReportFolder);

        ShowFilings();

        SetStatus(0 == history.Count
            ? "Fill in Contact and the companies, check the forms, then Start Watching."
            : $"[{history.Count}] filings from earlier runs on the Filings tab. Start Watching to carry on.");
    }

    // What the form says, into the settings, saved. The check reads the settings, never the form. The form is read
    // before the lock is taken: reading a control from a worker waits for the form's thread, which may be waiting on
    // the lock
    static void ReadForm()
    {
        GPALCheckbox[] formChecks = FormChecks();
        FilingWatcherSettings typed = new FilingWatcherSettings
        {
            Contact = TextOf(contactInput),
            Companies = companiesArea.Text ?? string.Empty,
            Forms = kinds.Where((kind, index) => true == formChecks[index].Checked).Select(kind => kind.Key).ToList(),
            EightKItems = TextOf(itemsInput),
            OpenMarketOnly = openMarketCheck.Checked,
            EveryCompany = everyCompanyCheck.Checked,
            Cron = TextOf(cronInput),
            Balloon = balloonCheck.Checked,
            WebhookVariable = TextOf(webhookVariableInput),
            SmtpHost = TextOf(smtpHostInput),
            SmtpPort = TextOf(smtpPortInput),
            MailUser = TextOf(mailUserInput),
            PasswordVariable = TextOf(passwordVariableInput),
            MailTo = TextOf(mailToInput),
        };

        lock (settings)
        {
            settings.Contact = typed.Contact;
            settings.Companies = typed.Companies;
            settings.Forms = typed.Forms;
            settings.EightKItems = typed.EightKItems;
            settings.OpenMarketOnly = typed.OpenMarketOnly;
            settings.EveryCompany = typed.EveryCompany;
            settings.Cron = typed.Cron;
            settings.Balloon = typed.Balloon;
            settings.WebhookVariable = typed.WebhookVariable;
            settings.SmtpHost = typed.SmtpHost;
            settings.SmtpPort = typed.SmtpPort;
            settings.MailUser = typed.MailUser;
            settings.PasswordVariable = typed.PasswordVariable;
            settings.MailTo = typed.MailTo;
        }

        SaveSettings();
    }

    // the checkboxes in the order of the forms
    static GPALCheckbox[] FormChecks() => new[] { form8KCheck, form4Check, form10KCheck, form10QCheck, form13DCheck, form13GCheck, formS1Check };

    static void SaveSettings()
    {
        lock (settings)
            GPAL.Converter
                .WithInput(settings)
                .SaveTo((GPALFile)settingsFile);
    }

    static void SaveHistory()
    {
        lock (history)
            GPAL.Converter
                .WithInput(history)
                .SaveTo((GPALFile)historyFile);
    }

    // -- Watching -------------------------------------------------------------

    static void OnStart(object s, EventArgs e)
    {
        ReadForm();
        StartWatching(true);
    }

    // The schedule on the cron, started; with checkNow it checks at once too. A cron the schedule cannot read leaves it
    // stopped with no next run, which the status bar says
    static void StartWatching(bool checkNow)
    {
        string problem = Unready();

        if (null != problem)
            SetStatus(problem);
        else
        {
            schedule?.Stop();

            schedule = GPAL.Schedule
                .WithCron(settings.Cron)
                .WithRunAtStart(checkNow)
                .WithCallback((s, e) => RunCheck())
                .ToGPALObject();

            schedule.Start();

            if (null == schedule.NextRun)
                SetStatus($"Check every [{settings.Cron}] is not a cron FilingWatcher can use. Five fields: minute, hour, day of the month, month, day of the week, such as */10 * * * 1-5.");
            else
            {
                startBtn.Enabled = false;
                stopBtn.Enabled = true;

                if (false == checkNow)
                    SetStatus($"Watching. The first check is at [{schedule.NextRun:ddd HH:mm}].");
            }
        }
    }

    static void OnStop(object s, EventArgs e)
    {
        stopRequested = true;
        schedule?.Stop();
        startBtn.Enabled = true;
        stopBtn.Enabled = false;

        SetStatus("Stopped watching. A check already running ends before its next filing.");
    }

    static void CheckNow()
    {
        ReadForm();

        string problem = Unready();

        if (null != problem)
            SetStatus(problem);
        else
            RunCheck();
    }

    // what is missing before a check can run, or null
    static string Unready()
    {
        string retVal = null;

        lock (settings)
        {
            if (false == Regex.IsMatch(settings.Contact, @"\S+\s+\S*@\S+\.\S+|\S+@\S+\.\S+\s+\S+"))
                retVal = "Fill in Contact with your name and an email, such as Jane Smith jane@example.com. The SEC refuses requests without one.";
            else if (0 == settings.Forms.Count)
                retVal = "Check at least one form to watch.";
            else if (0 == Regex.Split(settings.Companies, @"[\s,;|]+").Count(token => 0 < token.Length) && false == settings.EveryCompany)
                retVal = "Name at least one company, by ticker or CIK, or check Also every company.";
        }

        return retVal;
    }

    // One check: each company's filings, then the feed when asked, then one alert for everything new. The schedule,
    // Check Now and the tray all come here, and a check started while one runs is skipped
    static void RunCheck()
    {
        if (false == Monitor.TryEnter(checkGate))
            SetStatus("A check is already running.");
        else
        {
            try
            {
                stopRequested = false;

                FilingWatcherSettings plan;
                List<string> unknown = new List<string>();
                List<string> problems = new List<string>();
                List<Filing> found = new List<Filing>();
                HashSet<string> known;

                lock (settings)
                    plan = new FilingWatcherSettings
                    {
                        Contact = settings.Contact,
                        Companies = settings.Companies,
                        Forms = settings.Forms.ToList(),
                        EightKItems = settings.EightKItems,
                        OpenMarketOnly = settings.OpenMarketOnly,
                        EveryCompany = settings.EveryCompany,
                    };

                lock (history)
                    known = new HashSet<string>(history.Select(filing => filing.Accession));

                SetStatus($"Checking at [{DateTime.Now:HH:mm:ss}].");

                List<string> ciks = Companies(plan, unknown, problems);

                // A company taken off the list starts afresh if it is put back. When a ticker could not be found, as when
                // the ticker list could not be read, nothing is dropped, so its company does not lose what it saw
                if (0 == unknown.Count)
                    lock (settings)
                        settings.Watermarks.RemoveAll(mark => false == ciks.Contains(mark.Cik));

                foreach (string cik in ciks.TakeWhile(cik => false == stopRequested && false == Refused(problems)))
                    CheckCompany(cik, plan, known, found, problems);

                // A feed not read by this check is forgotten, so turning it back on later starts with a quiet first look
                // rather than alerting everything it held since
                lock (settings)
                    settings.FeedForms.RemoveAll(form => false == plan.EveryCompany || false == plan.Forms.Contains(form));

                if (true == plan.EveryCompany && false == stopRequested && false == Refused(problems))
                    CheckFeeds(plan, known, new HashSet<string>(ciks), found, problems);

                List<Filing> alerted = found.Where(filing => "yes" == filing.Alerted).ToList();

                if (0 < found.Count)
                {
                    lock (history)
                    {
                        history.AddRange(found.OrderBy(filing => filing.Accepted, StringComparer.Ordinal));
                        history.RemoveRange(0, Math.Max(0, history.Count - historyKept));
                    }

                    SaveHistory();
                    ShowFilings();
                }

                SaveSettings();

                if (0 < alerted.Count)
                    Alert(alerted, problems);

                string next = null == schedule?.NextRun ? string.Empty : $" Next check at [{schedule.NextRun:ddd HH:mm}].";

                SetStatus((true == stopRequested ? "Stopped partway. " : string.Empty)
                    + $"Checked [{ciks.Count}] companies{(true == plan.EveryCompany ? " and the latest filings feed" : string.Empty)} at [{DateTime.Now:HH:mm:ss}]: [{alerted.Count}] new filings alerted"
                    + (alerted.Count < found.Count ? $", [{found.Count - alerted.Count}] brought in by a first look" : string.Empty) + "."
                    + (0 < unknown.Count ? $" Not in the SEC's ticker list: [{string.Join(", ", unknown)}]." : string.Empty)
                    + (0 < problems.Count ? " " + string.Join(" ", problems.Distinct()) : string.Empty)
                    + next);

                tray.WithText($"FilingWatcher: [{ciks.Count}] companies, last check [{DateTime.Now:HH:mm}]");
            }
            finally
            {
                Monitor.Exit(checkGate);
            }
        }
    }

    // -- Asking the SEC -------------------------------------------------------

    static void Pace()
    {
        lock (paceGate)
        {
            TimeSpan wait = lastAsked.AddMilliseconds(150) - DateTime.UtcNow;

            if (TimeSpan.Zero < wait)
                Thread.Sleep(wait);

            lastAsked = DateTime.UtcNow;
        }
    }

    // A JSON answer, read into T; default when there is none. The client keeps every answer it is given until told to
    // clear them, and this one runs for weeks, so each call clears what the last one kept
    static T AskJson<T>(string endpoint, string contact)
    {
        Pace();

        return sec
            .WithEndpoint(endpoint)
            .WithHeader("User-Agent", contact)
            .WithHeader("Accept", "*/*")
            .ClearResults()
            .Execute<T>();
    }

    // An answer as text, such as a Form 4's XML or the feed
    static string AskText(string endpoint, object parameters, string contact)
    {
        Pace();

        return null == parameters
            ? sec
                .WithEndpoint(endpoint)
                .WithHeader("User-Agent", contact)
                .WithHeader("Accept", "*/*")
                .ClearResults()
                .Execute()
            // parameters make a call a POST, so the method is set back to GET, which puts them on the query string
            : sec
                .WithEndpoint(endpoint)
                .WithParameters(parameters)
                .WithHttpMethod("GET")
                .WithHeader("User-Agent", contact)
                .WithHeader("Accept", "*/*")
                .ClearResults()
                .Execute();
    }

    // The SEC answers 403 to a request with no contact and to one past its rate, and 429 to some; the check stops then.
    // A call that got no answer at all leaves the status code of the call before it, so answered says whether this one
    // was answered; a JSON call cannot tell, and passes true
    static void NoteRefusal(List<string> problems, bool answered)
    {
        if (true == answered && (403 == sec.StatusCode || 429 == sec.StatusCode))
            problems.Add($"{refusedText} [{sec.StatusCode}], so the check stopped. It asks for a real name and email in Contact and no more than 10 requests a second; it lifts a block after about 10 minutes.");
    }

    const string refusedText = "The SEC refused the request";

    static bool Refused(List<string> problems) => problems.Any(problem => true == problem.StartsWith(refusedText));

    // -- Companies ------------------------------------------------------------

    // Each company on the list as its ten-digit CIK, once, in the order named. Tickers are looked up in the SEC's list,
    // read once a day; a share class written with a dot, such as BRK.B, is found as BRK-B
    static List<string> Companies(FilingWatcherSettings plan, List<string> unknown, List<string> problems)
    {
        List<string> ciks = new List<string>();
        List<string> tokens = Regex.Split(plan.Companies.ToUpperInvariant(), @"[\s,;|]+").Where(token => 0 < token.Length).ToList();

        if (true == tokens.Any(token => false == token.All(char.IsDigit)) && TimeSpan.FromDays(1) < DateTime.Now - tickersRead)
            ReadTickers(plan.Contact, problems);

        foreach (string token in tokens)
        {
            string cik = null;

            if (true == token.All(char.IsDigit) && 10 >= token.Length)
                cik = long.Parse(token, CultureInfo.InvariantCulture).ToString("D10", CultureInfo.InvariantCulture);
            else if (true == cikOfTicker.ContainsKey(token.Replace('.', '-')))
                cik = cikOfTicker[token.Replace('.', '-')];
            else
                unknown.Add(token);

            if (null != cik && false == ciks.Contains(cik))
                ciks.Add(cik);
        }

        return ciks;
    }

    static void ReadTickers(string contact, List<string> problems)
    {
        Dictionary<string, TickerRow> rows = AskJson<Dictionary<string, TickerRow>>("files/company_tickers.json", contact);

        if (null == rows || 0 == rows.Count)
        {
            NoteRefusal(problems, true);
            problems.Add("The SEC's ticker list could not be read, so only companies named by CIK are checked.");
        }
        else
        {
            Dictionary<string, string> byTicker = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> byCik = new Dictionary<string, string>();

            foreach (TickerRow row in rows.Values.Where(row => false == string.IsNullOrEmpty(row?.ticker)))
            {
                string cik = row.cik_str.ToString("D10", CultureInfo.InvariantCulture);

                byTicker[row.ticker] = cik;

                // the first ticker listed for a company is its main one
                if (false == byCik.ContainsKey(cik))
                    byCik[cik] = row.ticker;
            }

            cikOfTicker = byTicker;
            tickerOfCik = byCik;
            tickersRead = DateTime.Now;
        }
    }

    // One company's filings, newest first, up to what the last check saw. The first time a company is checked its last
    // seven days of filings come in without an alert, and what it saw is remembered for next time
    static void CheckCompany(string cik, FilingWatcherSettings plan, HashSet<string> known, List<Filing> found, List<string> problems)
    {
        Submissions submissions = AskJson<Submissions>($"https://data.sec.gov/submissions/CIK{cik}.json", plan.Contact);
        RecentFilings recent = submissions?.filings?.recent;

        if (null == recent || null == recent.accessionNumber || null == recent.acceptanceDateTime || null == recent.form)
        {
            NoteRefusal(problems, true);
            problems.Add($"Company [{cik}] could not be read [{sec.StatusCode}].");
        }
        else
        {
            Watermark mark;

            lock (settings)
                mark = settings.Watermarks.FirstOrDefault(watermark => cik == watermark.Cik);

            bool first = null == mark;
            string firstLookFrom = DateTime.UtcNow.AddDays(-firstLookDays).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            // EDGAR does not always list filings in the order it accepted them: a big 10-K accepted at 16:05:00 can show
            // up after a Form 4 accepted at 16:05:30. So every filing accepted within a day of the newest seen is
            // remembered, and any of those not yet seen is new
            string lookBackFrom = true == first ? firstLookFrom : LookBack(mark.Accepted);
            string ticker = submissions.tickers?.FirstOrDefault() ?? (true == tickerOfCik.ContainsKey(cik) ? tickerOfCik[cik] : string.Empty);
            int count = Math.Min(recent.accessionNumber.Count, Math.Min(recent.acceptanceDateTime.Count, recent.form.Count));
            string newest = true == first ? string.Empty : mark.Accepted;
            // a Form 4 whose XML got no answer is left unseen, so the next check reads it again
            HashSet<string> retry = new HashSet<string>();

            for (int at = 0; at < count && false == stopRequested && false == Refused(problems); at++)
            {
                string accession = recent.accessionNumber[at];
                string accepted = recent.acceptanceDateTime[at] ?? string.Empty;
                bool isNew = 0 <= string.CompareOrdinal(accepted, lookBackFrom) && (true == first || false == mark.Accessions.Contains(accession));
                FormKind kind = KindOf(recent.form[at]);

                if (0 < string.CompareOrdinal(accepted, newest))
                    newest = accepted;

                if (true == isNew && null != kind && true == plan.Forms.Contains(kind.Key) && false == known.Contains(accession))
                {
                    Filing filing = Describe(kind, recent.form[at], cik, ticker, submissions.name ?? cik, accession, Local(accepted),
                        Split(At(recent.items, at)), At(recent.primaryDocument, at), plan, problems, retry);

                    if (null != filing)
                    {
                        filing.Alerted = true == first ? "no" : "yes";
                        found.Add(filing);
                        known.Add(accession);
                    }
                }
            }

            // What this check saw, for the next one: every filing within a day of the newest, less those to read again.
            // A check Stop or a refusal cut short keeps the old mark, so nothing is skipped
            if (false == stopRequested && false == Refused(problems) && 0 < newest.Length)
            {
                string keepFrom = LookBack(newest);

                lock (settings)
                {
                    settings.Watermarks.RemoveAll(watermark => cik == watermark.Cik);
                    settings.Watermarks.Add(new Watermark
                    {
                        Cik = cik,
                        Accepted = newest,
                        Accessions = Enumerable.Range(0, count)
                            .Where(at => 0 <= string.CompareOrdinal(recent.acceptanceDateTime[at] ?? string.Empty, keepFrom) && false == retry.Contains(recent.accessionNumber[at]))
                            .Select(at => recent.accessionNumber[at])
                            .ToList(),
                    });
                }
            }
        }
    }

    // a day before an acceptance time, written the way EDGAR writes them, so the two compare as text
    static string LookBack(string accepted) => true == DateTime.TryParse(accepted, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime utc)
        ? utc.AddDays(-1).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
        : accepted;

    // -- Every company --------------------------------------------------------

    // EDGAR's latest filings feed for each checked form, 100 rows a page. A filing has a row for each party to it, such
    // as the insider and the company for a Form 4, so each is taken once, by the company it is about. Pages are read
    // until one holds a filing already seen, up to feedPages, so a busy hour is not cut at 100 rows. A company on the
    // list is left to its own check. The first read of a form's feed only marks what is there
    static void CheckFeeds(FilingWatcherSettings plan, HashSet<string> known, HashSet<string> watched, List<Filing> found, List<string> problems)
    {
        XNamespace atom = "http://www.w3.org/2005/Atom";
        HashSet<string> seen;
        // every filing in a feed this check, so what is still in a feed is never trimmed from the seen list
        List<string> inFeed = new List<string>();
        HashSet<string> retry = new HashSet<string>();

        lock (settings)
            seen = new HashSet<string>(settings.FeedSeen);

        foreach (FormKind kind in kinds.Where(kind => true == plan.Forms.Contains(kind.Key)))
        {
            bool first;

            lock (settings)
                first = false == settings.FeedForms.Contains(kind.Key);

            foreach (string feedType in kind.FeedTypes.TakeWhile(feedType => false == stopRequested && false == Refused(problems)))
            {
                // by filing, the entry about the company: Filer, Issuer or Subject, over Reporting or Filed by
                Dictionary<string, XElement> entries = new Dictionary<string, XElement>();
                bool readAll = false;
                bool readOne = false;
                // read back to a filing already seen, or the first read's one page, or to the end of the feed
                bool complete = false;
                bool failed = false;

                for (int page = 0; page < feedPages && false == readAll && false == stopRequested && false == Refused(problems); page++)
                {
                    string text = AskText("cgi-bin/browse-edgar", new { action = "getcurrent", type = feedType, owner = "include", start = 100 * page, count = 100, output = "atom" }, plan.Contact);
                    XDocument feed = null;

                    try
                    {
                        feed = true == string.IsNullOrWhiteSpace(text) ? null : XDocument.Parse(text);
                    }
                    catch (XmlException)
                    {
                        feed = null;
                    }

                    if (null == feed?.Root)
                    {
                        NoteRefusal(problems, false == string.IsNullOrWhiteSpace(text));
                        problems.Add($"The latest filings feed for [{feedType}] could not be read{(false == string.IsNullOrWhiteSpace(text) ? $" [{sec.StatusCode}]" : ", no answer")}.");
                        readAll = true;
                        failed = true;
                    }
                    else
                    {
                        List<XElement> rows = feed.Root.Elements(atom + "entry").ToList();

                        readOne = true;

                        foreach (XElement entry in rows)
                        {
                            string accession = Regex.Match(entry.Element(atom + "id")?.Value ?? string.Empty, @"accession-number=(\S+)").Groups[1].Value;
                            string role = Regex.Match(entry.Element(atom + "title")?.Value ?? string.Empty, @"\(([^()]+)\)\s*$").Groups[1].Value;

                            if (0 < accession.Length && (false == entries.ContainsKey(accession) || ("Reporting" != role && "Filed by" != role)))
                                entries[accession] = entry;

                            // a filing already seen means everything after it was seen too; the first read needs one page
                            if (true == seen.Contains(accession) || true == first)
                                complete = true;
                        }

                        complete = true == complete || 0 == rows.Count;
                        readAll = complete;
                    }
                }

                inFeed.AddRange(entries.Keys);

                // Five pages with no filing seen means more came in than a check reads; those past the last page are
                // not read. They are still marked seen, or every check would read the same five pages again
                if (true == readOne && false == complete && false == failed && false == stopRequested && false == Refused(problems))
                    problems.Add($"More [{feedType}] filings came in since the last check than the [{feedPages * 100}] feed rows a check reads, so the oldest of them were not read. Check more often to catch them all.");

                if (true == readOne)
                {
                    foreach (KeyValuePair<string, XElement> pair in entries.Where(pair => false == seen.Contains(pair.Key)).TakeWhile(pair => false == stopRequested && false == Refused(problems)))
                    {
                        Match title = Regex.Match(pair.Value.Element(atom + "title")?.Value ?? string.Empty, @"^(?<form>.+?) - (?<company>.+) \((?<cik>\d{10})\) \([^()]+\)\s*$");
                        string form = pair.Value.Element(atom + "category")?.Attribute("term")?.Value ?? title.Groups["form"].Value;
                        string cik = title.Groups["cik"].Value;

                        if (false == first && true == title.Success && kind == KindOf(form) && false == watched.Contains(cik) && false == known.Contains(pair.Key))
                        {
                            string summary = pair.Value.Element(atom + "summary")?.Value ?? string.Empty;
                            string accepted = true == DateTimeOffset.TryParse(pair.Value.Element(atom + "updated")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset updated)
                                ? updated.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                                : string.Empty;
                            List<string> items = Regex.Matches(summary, @"Item (\d+\.\d+)").Cast<Match>().Select(match => match.Groups[1].Value).Distinct().ToList();

                            Filing filing = Describe(kind, form, cik, true == tickerOfCik.ContainsKey(cik) ? tickerOfCik[cik] : string.Empty,
                                title.Groups["company"].Value, pair.Key, accepted, items, null, plan, problems, retry);

                            if (null != filing)
                            {
                                filing.Alerted = "yes";
                                found.Add(filing);
                                known.Add(pair.Key);
                            }
                        }

                        // Stop or a refusal partway leaves the rest unseen, and a Form 4 with no answer is read again. A page
                        // after the first that failed leaves the whole feed unseen, so the next check reads past these to
                        // what that page held; the history keeps anything alerted from alerting twice
                        if (false == retry.Contains(pair.Key) && false == Refused(problems) && false == failed)
                            seen.Add(pair.Key);
                    }

                    if (true == first)
                        lock (settings)
                            if (false == settings.FeedForms.Contains(kind.Key))
                                settings.FeedForms.Add(kind.Key);
                }
            }
        }

        // What is seen, newest last. A filing still in a feed moves to the end, so the trim drops only filings no feed
        // shows any more, and a slow form is never pushed out by a fast one
        lock (settings)
        {
            HashSet<string> current = new HashSet<string>(inFeed.Where(accession => true == seen.Contains(accession)));

            settings.FeedSeen.RemoveAll(accession => true == current.Contains(accession));
            settings.FeedSeen.AddRange(seen.Where(accession => false == current.Contains(accession)).Except(settings.FeedSeen));
            settings.FeedSeen.AddRange(current);
            settings.FeedSeen.RemoveRange(0, Math.Max(0, settings.FeedSeen.Count - feedSeenKept));
        }
    }

    // -- Reading a filing -----------------------------------------------------

    // The filing as a row, or null when the 8-K items or the open market filter leave it out, or when a Form 4's XML
    // got no answer, which adds it to retry
    static Filing Describe(FormKind kind, string form, string cik, string ticker, string company, string accession, string accepted,
        List<string> items, string primaryDocument, FilingWatcherSettings plan, List<string> problems, HashSet<string> retry)
    {
        Filing retVal = new Filing
        {
            Accepted = accepted,
            Ticker = ticker ?? string.Empty,
            Company = company,
            Cik = cik,
            Form = form,
            Accession = accession,
        };
        string folder = $"Archives/edgar/data/{long.Parse(cik, CultureInfo.InvariantCulture)}/{accession.Replace("-", string.Empty)}/";
        bool amended = true == form.EndsWith("/A", StringComparison.OrdinalIgnoreCase);
        StringBuilder detail = new StringBuilder();

        retVal.Url = true == string.IsNullOrEmpty(primaryDocument)
            ? $"https://www.sec.gov/{folder}{accession}-index.htm"
            : $"https://www.sec.gov/{folder}{primaryDocument}";

        detail.AppendLine($"{company}{(0 < retVal.Ticker.Length ? $" ({retVal.Ticker})" : string.Empty)}, CIK {cik}");
        detail.AppendLine($"{form}{(true == amended ? ", amended" : string.Empty)}: {kind.Description}, accepted {accepted}");
        detail.AppendLine();

        if ("8-K" == kind.Key)
        {
            HashSet<string> wanted = new HashSet<string>(Regex.Matches(plan.EightKItems, @"\d+\.\d+").Cast<Match>().Select(match => match.Value));

            if (0 < wanted.Count && false == items.Any(item => true == wanted.Contains(item)))
                retVal = null;
            else
            {
                retVal.Summary = 0 == items.Count
                    ? "No items listed"
                    : string.Join("; ", items.Select(item => $"{item} {ItemName(item)}"));

                detail.AppendLine("Items:");
                foreach (string item in items)
                    detail.AppendLine($"    {item}  {ItemName(item)}");
            }
        }
        else if ("4" == kind.Key)
        {
            // The readable copy sits in a folder named for its stylesheet; the XML is the same name at the top. A filing
            // from the feed names no document, so its folder is listed to find the XML
            string xmlName = true == string.IsNullOrEmpty(primaryDocument)
                ? AskJson<FilingIndex>(folder + "index.json", plan.Contact)?.directory?.item?
                    .Select(file => file?.name ?? string.Empty)
                    .FirstOrDefault(name => true == name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                : Regex.Replace(primaryDocument, "^xsl[^/]*/", string.Empty);
            string xml = true == string.IsNullOrEmpty(xmlName) ? null : AskText(folder + xmlName, null, plan.Contact);
            XDocument document = null;

            try
            {
                document = true == string.IsNullOrWhiteSpace(xml) ? null : XDocument.Parse(xml);
            }
            catch (XmlException)
            {
                document = null;
            }

            if (true == string.IsNullOrWhiteSpace(xml))
            {
                // no answer, or no XML found in the folder: read again at the next check. The folder's list is JSON, and a
                // JSON call cannot tell a refusal from no answer, so a missing list is checked for a refusal
                NoteRefusal(problems, true == string.IsNullOrEmpty(xmlName));
                retry.Add(accession);
                retVal = null;
            }
            else if (null == document?.Root || "ownershipDocument" != document.Root.Name.LocalName)
            {
                // an answer that is not a Form 4, which a refusal also is
                NoteRefusal(problems, true);

                if (true == Refused(problems))
                {
                    retry.Add(accession);
                    retVal = null;
                }
                else
                {
                    retVal.Summary = "Form 4; its XML could not be read, so open it on sec.gov";
                    detail.AppendLine(retVal.Summary);
                }
            }
            else if (false == ReadForm4(document.Root, plan.OpenMarketOnly, retVal, detail))
                retVal = null;
        }
        else
        {
            retVal.Summary = kind.Description + (true == amended ? ", amended" : string.Empty);
            detail.AppendLine(retVal.Summary);
        }

        if (null != retVal)
        {
            detail.AppendLine();
            detail.AppendLine(retVal.Url);
            retVal.Detail = detail.ToString();
        }

        return retVal;
    }

    // A Form 4's XML: the people reporting, each transaction, and a one-line summary of the open market buys and sells.
    // False when the open market filter is on and the form has neither
    static bool ReadForm4(XElement root, bool openMarketOnly, Filing filing, StringBuilder detail)
    {
        // a value by its path under an element, such as transactionAmounts/transactionShares/value; empty when not there
        string Value(XElement element, string path)
        {
            XElement at = element;

            foreach (string part in path.Split('/'))
                at = at?.Elements().FirstOrDefault(child => part == child.Name.LocalName);

            return at?.Value.Trim() ?? string.Empty;
        }

        bool Flag(XElement element, string path) => "1" == Value(element, path) || "true" == Value(element, path).ToLowerInvariant();

        decimal? Number(string text) => true == decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal number) ? number : (decimal?)null;

        IEnumerable<XElement> All(XElement element, string name) => element.Descendants().Where(child => name == child.Name.LocalName);

        List<string> people = new List<string>();
        bool plan = Flag(root, "aff10b5One");
        decimal boughtShares = 0, boughtValue = 0, soldShares = 0, soldValue = 0;
        decimal? holdsAfter = null;
        List<string> codes = new List<string>();
        List<string> lines = new List<string>();

        foreach (XElement owner in All(root, "reportingOwner"))
        {
            List<string> roles = new List<string>();

            if (true == Flag(owner, "reportingOwnerRelationship/isDirector"))
                roles.Add("Director");
            if (true == Flag(owner, "reportingOwnerRelationship/isOfficer"))
                roles.Add(0 < Value(owner, "reportingOwnerRelationship/officerTitle").Length ? Value(owner, "reportingOwnerRelationship/officerTitle") : "Officer");
            if (true == Flag(owner, "reportingOwnerRelationship/isTenPercentOwner"))
                roles.Add("10% owner");
            if (true == Flag(owner, "reportingOwnerRelationship/isOther"))
                roles.Add(0 < Value(owner, "reportingOwnerRelationship/otherText").Length ? Value(owner, "reportingOwnerRelationship/otherText") : "Other");

            people.Add(Value(owner, "reportingOwnerId/rptOwnerName") + (0 < roles.Count ? $" ({string.Join(", ", roles)})" : string.Empty));
        }

        foreach (XElement trade in All(root, "nonDerivativeTransaction").Concat(All(root, "derivativeTransaction")))
        {
            bool derivative = "derivativeTransaction" == trade.Name.LocalName;
            string code = Value(trade, "transactionCoding/transactionCode").ToUpperInvariant();
            decimal? shares = Number(Value(trade, "transactionAmounts/transactionShares/value"));
            decimal? price = Number(Value(trade, "transactionAmounts/transactionPricePerShare/value"));
            decimal? after = Number(Value(trade, "postTransactionAmounts/sharesOwnedFollowingTransaction/value"));
            string acquired = "A" == Value(trade, "transactionAmounts/transactionAcquiredDisposedCode/value") ? "acquired" : "disposed";
            string owned = "I" == Value(trade, "ownershipNature/directOrIndirectOwnership/value")
                ? "indirect" + (0 < Value(trade, "ownershipNature/natureOfOwnership/value").Length ? $", {Value(trade, "ownershipNature/natureOfOwnership/value")}" : string.Empty)
                : "direct";

            if (false == codes.Contains(code))
                codes.Add(code);

            if (false == derivative && null != shares && "P" == code)
            {
                boughtShares += shares.Value;
                boughtValue += shares.Value * (price ?? 0);
                holdsAfter = after ?? holdsAfter;
            }
            else if (false == derivative && null != shares && "S" == code)
            {
                soldShares += shares.Value;
                soldValue += shares.Value * (price ?? 0);
                holdsAfter = after ?? holdsAfter;
            }

            lines.Add($"    {Value(trade, "transactionDate/value")}  {code}  {CodeName(code)}: {Shares(shares)} {Value(trade, "securityTitle/value")}"
                + (null != price && 0 < price.Value ? $" at {Money(price.Value)} = {Money(shares.GetValueOrDefault() * price.Value)}" : string.Empty)
                + $", {acquired}; {Shares(after)} after, {owned}{(true == derivative ? "; derivative" : string.Empty)}");
        }

        bool keep = false == openMarketOnly || 0 < boughtShares || 0 < soldShares;

        if (true == keep)
        {
            List<string> parts = new List<string>();
            string who = 0 == people.Count ? "Someone" : people[0] + (1 < people.Count ? $" and {people.Count - 1} more" : string.Empty);

            if (0 < boughtShares)
                parts.Add($"bought {Shares(boughtShares)} shares" + (0 < boughtValue ? $" for {Money(boughtValue)}, {Money(boughtValue / boughtShares)} average" : string.Empty));
            if (0 < soldShares)
                parts.Add($"sold {Shares(soldShares)} shares" + (0 < soldValue ? $" for {Money(soldValue)}, {Money(soldValue / soldShares)} average" : string.Empty));
            if (0 == parts.Count)
                parts.Add(0 == codes.Count ? "reported holdings only" : string.Join(", ", codes.Select(code => $"{CodeName(code).ToLowerInvariant()} ({code})")));

            filing.Summary = $"{who} {string.Join(" and ", parts)}"
                + (null != holdsAfter ? $"; holds {Shares(holdsAfter)} after" : string.Empty)
                + (true == plan ? ", under a 10b5-1 plan" : string.Empty);

            detail.AppendLine("Reported by:");
            foreach (string person in people)
                detail.AppendLine($"    {person}");
            if (true == plan)
                detail.AppendLine("Under a 10b5-1 trading plan set up in advance");
            detail.AppendLine();
            detail.AppendLine(0 == lines.Count ? "No transactions, holdings only" : "Transactions:");
            foreach (string line in lines)
                detail.AppendLine(line);
        }

        return keep;
    }

    static FormKind KindOf(string form)
    {
        string bare = Regex.Replace((form ?? string.Empty).Trim().ToUpperInvariant(), "/A$", string.Empty);

        return kinds.FirstOrDefault(kind => true == kind.Names.Contains(bare));
    }

    static string ItemName(string item) => true == eightKItems.ContainsKey(item) ? eightKItems[item] : "Item not in the SEC's list";

    static string CodeName(string code) => true == transactionCodes.ContainsKey(code) ? transactionCodes[code] : "Code not in the SEC's list";

    static string At(List<string> values, int at) => null != values && at < values.Count ? values[at] ?? string.Empty : string.Empty;

    static List<string> Split(string items) => items.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(item => item.Trim()).ToList();

    // EDGAR's acceptance time, such as 2026-11-27T18:06:41.000Z, in this computer's time
    static string Local(string accepted) => true == DateTime.TryParse(accepted, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime utc)
        ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : accepted;

    static string Shares(decimal? shares) => null == shares ? "?" : shares.Value.ToString("#,0.##", CultureInfo.InvariantCulture);

    static string Money(decimal value) => 1_000_000_000m <= value ? string.Format(CultureInfo.InvariantCulture, "${0:0.##}B", value / 1_000_000_000m)
        : 1_000_000m <= value ? string.Format(CultureInfo.InvariantCulture, "${0:0.##}M", value / 1_000_000m)
        : 10_000m <= value ? string.Format(CultureInfo.InvariantCulture, "${0:0.#}K", value / 1_000m)
        : string.Format(CultureInfo.InvariantCulture, "${0:#,0.##}", value);

    // -- Alerts ---------------------------------------------------------------

    // one line for a filing, as a balloon, a webhook and a mail subject show it
    static string Headline(Filing filing) => $"{(0 < filing.Ticker.Length ? filing.Ticker : filing.Company)} {filing.Form}: {filing.Summary}";

    // Everything one check found, as one balloon, one webhook post and one mail; what could not go out is a problem
    static void Alert(List<Filing> alerted, List<string> problems)
    {
        string headline = 1 == alerted.Count
            ? Headline(alerted[0])
            : $"{alerted.Count} new filings: " + string.Join("; ", alerted.Take(3).Select(filing => $"{(0 < filing.Ticker.Length ? filing.Ticker : filing.Company)} {filing.Form}")) + (3 < alerted.Count ? " and more" : string.Empty);
        string list = string.Join(Environment.NewLine, alerted.Take(20).Select(filing => $"{Headline(filing)}{Environment.NewLine}{filing.Url}"))
            + (20 < alerted.Count ? $"{Environment.NewLine}and {alerted.Count - 20} more on the Filings tab" : string.Empty);

        // a click on the balloon opens the newest filing; Accepted is yyyy-MM-dd HH:mm, which sorts as text
        lastAlertUrl = alerted.OrderByDescending(filing => filing.Accepted, StringComparer.Ordinal).First().Url;

        Send(headline, list, string.Join(Environment.NewLine + Environment.NewLine, alerted.Select(filing => filing.Detail)), problems);
    }

    // The balloon, the webhook and the mail, each when the Alerts tab sets it up. Returns what it went out by; what
    // could not go out is added to failed
    static List<string> Send(string headline, string list, string body, List<string> failed)
    {
        FilingWatcherSettings alerts;
        List<string> sent = new List<string>();

        lock (settings)
            alerts = new FilingWatcherSettings
            {
                Balloon = settings.Balloon,
                WebhookVariable = settings.WebhookVariable,
                SmtpHost = settings.SmtpHost,
                SmtpPort = settings.SmtpPort,
                MailUser = settings.MailUser,
                PasswordVariable = settings.PasswordVariable,
                MailTo = settings.MailTo,
            };

        if (true == alerts.Balloon)
        {
            // Windows shows about 200 characters of a balloon
            tray.ShowBalloon(200 < headline.Length ? headline.Substring(0, 197) + "..." : headline);
            sent.Add("balloon");
        }

        // the webhook is read from the environment each time, so it is never in the settings file or on the screen
        if (0 < alerts.WebhookVariable.Length)
        {
            if (true == string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(alerts.WebhookVariable)))
                failed.Add($"Environment variable [{alerts.WebhookVariable}] is empty, so no webhook post was sent. Set it, then start FilingWatcher again so it sees it.");
            else
            {
                int before = problemsHere;
                // Discord takes 2000 characters and Telegram 4096, so the post is the first lines, cut under 1900
                string post = $"FilingWatcher: {list}";

                GPAL.Notify
                    .WithWebhook(GPAL.CredentialsFor(CredentialServiceType.StaticKey).WithKeyFromEnv(alerts.WebhookVariable).ToGPALObject())
                    .Send(1900 < post.Length ? post.Substring(0, 0 < post.LastIndexOf(Environment.NewLine, 1850, StringComparison.Ordinal) ? post.LastIndexOf(Environment.NewLine, 1850, StringComparison.Ordinal) : 1850) + Environment.NewLine + "and more on the Filings tab" : post);

                if (before == problemsHere)
                    sent.Add("webhook");
                else
                    failed.Add($"The webhook post was refused: {lastProblemHere}");
            }
        }

        if (0 < alerts.SmtpHost.Length && 0 < alerts.MailTo.Length)
        {
            string password = 0 == alerts.PasswordVariable.Length ? string.Empty : Environment.GetEnvironmentVariable(alerts.PasswordVariable) ?? string.Empty;

            lock (mailLock)
            {
                mail.WithSMTPServerName(alerts.SmtpHost)
                    .WithSMTPPortNum(true == int.TryParse(alerts.SmtpPort, out int port) ? port : 587)
                    .WithUserName(alerts.MailUser)
                    .WithPassword(password);

                // Clear empties the envelope and keeps the server, so each send starts on a blank message
                mail.Clear()
                    .WithFromEmailAddress(true == alerts.MailUser.Contains("@") ? alerts.MailUser : alerts.MailTo)
                    .WithToEmailAddress(alerts.MailTo)
                    .WithSubject("FilingWatcher: " + headline)
                    .WithBody(list + Environment.NewLine + Environment.NewLine + body)
                    .Send();

                if (null == mail.Sent)
                    failed.Add($"The alert mail was not sent. [{mail.LastError?.Failure}]: {mail.LastError?.Message}");
                else
                    sent.Add("mail");
            }
        }

        GPAL.PublishSimpleEvent(GPALEventType.INFO, $"Alert [{headline}] sent by [{string.Join(", ", sent)}]");

        return sent;
    }

    static void OnTestAlert(object s, EventArgs e)
    {
        ReadForm();

        lastAlertUrl = "https://www.sec.gov/cgi-bin/browse-edgar?action=getcurrent";

        List<string> failed = new List<string>();
        List<string> sent = Send("Test alert: this is how a new filing reaches you",
            "FilingWatcher test alert. A new filing comes like this, with a line for each and its link." + Environment.NewLine + lastAlertUrl,
            "Sent by Send Test Alert on the Alerts tab.", failed);

        SetStatus((0 == sent.Count ? "No test alert went out." : $"Test alert sent at [{DateTime.Now:HH:mm:ss}] by [{string.Join(", ", sent)}].")
            + (0 < failed.Count ? " " + string.Join(" ", failed) : string.Empty)
            + (0 == sent.Count && 0 == failed.Count ? " Nothing is set up: check the balloon box, name a webhook variable, or fill in the mail." : string.Empty));
    }

    // -- Filings --------------------------------------------------------------

    // The list, newest first. No lock is held while the rows go in: adding a row from a worker waits for the form's
    // thread, which must not be waiting on the lock
    static void ShowFilings()
    {
        List<Filing> rows;

        lock (history)
            rows = Enumerable.Reverse(history).ToList();

        // swapped in first: the rows go in in order, so row i is always rows[i], even while the rest are still going in
        shown = rows;

        filingsList.ClearItems();

        foreach (Filing filing in rows)
            filingsList.AddItem(filing.Accepted, filing.Ticker, filing.Form, filing.Company, filing.Summary);
    }

    static Filing Picked()
    {
        int index = filingsList.SelectedIndex;
        List<Filing> rows = shown;

        return 0 <= index && index < rows.Count ? rows[index] : null;
    }

    static void OnFilingSelected(object s, EventArgs e)
    {
        Filing filing = Picked();

        if (null != filing)
            detailArea.Text = filing.Detail.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
    }

    static void OnFilingDoubleClick(object s, EventArgs e) => OpenUrl(Picked()?.Url);

    // a filing on sec.gov, in the default browser
    static void OpenUrl(string url)
    {
        if (false == string.IsNullOrEmpty(url))
            GPAL.Launcher
                .WithExecutable("explorer.exe")
                .WithArgument(url)
                .Launch();
    }

    // Every filing, newest first, in the format picked, with the column names on the first line
    static void OnSaveReport(object s, EventArgs e)
    {
        List<Filing> rows;

        lock (history)
            rows = Enumerable.Reverse(history).ToList();

        if (0 < rows.Count)
        {
            string format = reportFormats[Math.Max(0, formatCombo.SelectedIndex)];
            string folder = true == string.IsNullOrWhiteSpace(reportFolderSelector.SelectedPath) ? reportsFolder : reportFolderSelector.SelectedPath.Trim();
            string path = Path.Combine(folder, $"filingwatcher-{DateTime.Now:yyyy-MM-dd_HHmmss}.{format}");

            Directory.CreateDirectory(folder);

            GPAL.Converter
                .WithInput(rows)
                .SaveTo((GPALFile)GPAL.File.WithFileName(path).WithFirstLineIsColumnNames(true));

            lock (settings)
            {
                settings.ReportFormat = format;
                settings.ReportFolder = folder;
            }
            SaveSettings();

            SetStatus(true == File.Exists(path)
                ? $"[{rows.Count}] filings saved to [{path}]."
                : $"The report was not written to [{path}].");
        }
        else
            SetStatus("No filings yet. Start Watching or Check Now first.");
    }

    // -- Start with Windows ---------------------------------------------------

    static void OnSetRunAt(object s, EventArgs e)
    {
        RunAt runAt = runAts[Math.Max(0, runAtCombo.SelectedIndex)];

        lock (settings)
            settings.RunAt = runAt.ToString();
        SaveSettings();

        // said first, so a refusal from Windows, which WithRunAt reports as an error and OnProblem shows, is what the
        // status bar is left showing
        SetStatus(RunAt.Never == runAt
            ? "Asked Windows not to start FilingWatcher by itself."
            : $"Asked Windows to start FilingWatcher at [{runAt}]; it starts watching by itself. Task Scheduler lists the task as GPAL FilingWatcher and your user name.");

        form.WithRunAt(runAt);
    }

    static void OnAbout(object s, EventArgs e)
    {
        GPAL.Form
            .WithTitle("About FilingWatcher")
            .WithWidth(420)
            .WithFormControl(aboutText)
            .WithFormControl(GPAL.SpacerFor(12))
            .WithFormControl(moreBotsLink)
            .WithFormControl(GPAL.SpacerFor(12))
            .WithFormControl(aboutOkBtn)
            .ShowDialog();
    }

    // Counted on each thread, so a send can tell whether the service refused it while it was being sent. GPAL.Notify
    // posts and reports a refusal on the thread that called it, so a problem on another thread is never counted here
    [ThreadStatic]
    static int problemsHere;

    // the last problem on this thread, for the message about a refused send
    [ThreadStatic]
    static string lastProblemHere;

    static void OnProblem(object s, GPAL.GPALEventArgs e)
    {
        problemsHere++;
        lastProblemHere = $"{e.Message} {e.ExceptionRaised?.Message}".Trim();
        SetStatus(lastProblemHere);
    }

    static string TextOf(GPALInput input) => (input.Text ?? string.Empty).Trim();

    static void SetStatus(string message) => statusBar.Text = message;
}
