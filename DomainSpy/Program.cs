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
// GPAL Bot of the Week - DomainSpy
//
// Reads the mail records of a list of domains: SPF, DMARC and DKIM. The list
// can be pasted, or loaded from a csv, tsv, txt or xlsx file through
// GPAL.Converter, and every url, email address and mailto link in it is cut
// down to its domain first. Each record is looked up over DNS over HTTPS
// through GPAL.RESTClient, asking Google and NextDNS, so a resolver that
// fails is asked again and two that disagree are reported. DKIM keys cannot be
// listed, so DomainSpy tries the key names on its DKIM Names tab, which are
// kept in domainspy.yaml beside the exe. One row per domain goes into the
// report, which GPAL.Converter saves as xlsx, csv, json, yaml, xml or html.
// =============================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GenerallyPositive;
using GenerallyPositive.GPALForm;
using static GenerallyPositive.Enums;

// -- One row of the report ----------------------------------------------------

class DomainReport
{
    public string Domain { get; set; } = string.Empty;
    // how the SPF record ends, such as -all or ~all, or no all, missing, invalid, domain not found or lookup failed
    public string Spf { get; set; } = string.Empty;
    // the DNS lookups the SPF record costs, every include followed; receivers allow 10
    public int SpfLookups { get; set; }
    public string SpfRecord { get; set; } = string.Empty;
    // the policy, reject, quarantine or none, with the subdomain policy when it differs
    public string Dmarc { get; set; } = string.Empty;
    public string DmarcRecord { get; set; } = string.Empty;
    // where aggregate reports go, the rua tag
    public string DmarcReports { get; set; } = string.Empty;
    // the key names a DKIM key was found under; or the same key or a revoked one for any name, revoked only, not found
    // under the names tried, not found under the names answered, no names to try, domain not found or lookup failed
    public string Dkim { get; set; } = string.Empty;
    // each key found, by name, with its type and size
    public string DkimKeys { get; set; } = string.Empty;
    // agree, or how many lookups the two resolvers answered differently, or only one or neither answered
    public string Resolvers { get; set; } = string.Empty;
    // what to fix, one after another
    public string Problems { get; set; } = string.Empty;
    // what is worth knowing but is not broken
    public string Notes { get; set; } = string.Empty;
    // what to do about each problem, and each note that has something to do, in the order they are listed
    public string Fixes { get; set; } = string.Empty;
}

// -- A checked domain: its row, the text shown when it is picked, and where it was in the list --

class CheckedDomain
{
    public int Index { get; set; }
    public DomainReport Report { get; set; }
    public string Detail { get; set; }
}

// -- Everything kept between runs ---------------------------------------------

class DomainSpySettings
{
    public List<string> DkimNames { get; set; } = new List<string>();
    public string ReportFormat { get; set; } = "xlsx";
    public string ReportFolder { get; set; } = string.Empty;
}

// -- A DNS over HTTPS answer, as Google and NextDNS both give it ---------------

class DohAnswer
{
    // 0 the name exists, 3 it does not, anything else the resolver could not tell. An error body has none, so it is null
    public int? Status { get; set; }
    public List<DohRecord> Answer { get; set; }
}

class DohRecord
{
    public string name { get; set; }
    // 16 is TXT; a CNAME the resolver followed on the way comes back as 5
    public int type { get; set; }
    public string data { get; set; }
}

// -- What the two resolvers made of one name ----------------------------------

class Lookup
{
    // at least one resolver answered
    public bool Answered { get; set; }
    // the name exists; false when the resolver answered that it does not
    public bool Exists { get; set; }
    public List<string> Texts { get; set; } = new List<string>();
    // a resolver that did not answer, or the two disagreeing; null when they agree
    public string Note { get; set; }
}

// -- Google and NextDNS, one pair for each worker -----------------------------
// A REST client keeps the call it is building until it is sent, so each worker has clients of its own. What one worker
// looks up, every worker can use, so a name such as _spf.google.com is asked once a run however many domains include it.

class Resolvers
{
    // every name asked this run, with what came back
    internal static readonly ConcurrentDictionary<string, Lookup> asked = new ConcurrentDictionary<string, Lookup>(StringComparer.OrdinalIgnoreCase);

    readonly IRESTClient google = GPAL.RESTClient
        .WithAPIBase("https://dns.google/", TimeSpan.FromSeconds(10))
        .ToGPALObject();

    // NextDNS with no profile, which filters nothing
    readonly IRESTClient nextDns = GPAL.RESTClient
        .WithAPIBase("https://dns.nextdns.io/", TimeSpan.FromSeconds(10))
        .ToGPALObject();

    // The TXT records at a name, from both resolvers
    public Lookup Txt(string name) => asked.GetOrAdd(name, Resolve);

    Lookup Resolve(string name)
    {
        // both at once, each on its own client, so a slow one costs its own wait and not the sum of both
        Task<DohAnswer> askingNextDns = Task.Run(() => Ask(nextDns, "dns-query", name));
        DohAnswer fromGoogle = Ask(google, "resolve", name);
        DohAnswer fromNextDns = askingNextDns.Result;
        Lookup lookup = new Lookup();

        // The TXT records in an answer, each as one string. NextDNS quotes each string of a record and splits a long
        // one into several, "v=spf1 ... " "~all", which join back with nothing between them
        List<string> Texts(DohAnswer answer)
        {
            string Joined(string data)
            {
                string retVal = data ?? string.Empty;

                if (true == retVal.StartsWith("\""))
                {
                    StringBuilder text = new StringBuilder();
                    bool quoted = false;

                    for (int at = 0; at < retVal.Length; at++)
                    {
                        char c = retVal[at];

                        if ('"' == c)
                            quoted = false == quoted;
                        else if (true == quoted && '\\' == c && at + 3 < retVal.Length && true == char.IsDigit(retVal[at + 1]) && true == char.IsDigit(retVal[at + 2]) && true == char.IsDigit(retVal[at + 3]))
                        {
                            // \DDD is a byte by its decimal value
                            text.Append((char)int.Parse(retVal.Substring(at + 1, 3), CultureInfo.InvariantCulture));
                            at += 3;
                        }
                        else if (true == quoted && '\\' == c && at + 1 < retVal.Length)
                            text.Append(retVal[++at]);
                        else if (true == quoted)
                            text.Append(c);
                    }

                    retVal = text.ToString();
                }

                return retVal;
            }

            return (answer?.Answer ?? new List<DohRecord>()).Where(record => 16 == record.type).Select(record => Joined(record.data)).ToList();
        }

        // the records a mail check reads: a version tag such as v=spf1, v=DMARC1 or v=DKIM1, or a DKIM key without one
        IEnumerable<string> Mail(List<string> texts) => texts.Where(text => true == text.TrimStart().StartsWith("v=", StringComparison.OrdinalIgnoreCase) || 0 <= text.IndexOf("p=", StringComparison.Ordinal));

        if (true == Usable(fromGoogle))
        {
            lookup.Answered = true;
            // either resolver saying the name exists is enough, so a stale cache never makes a domain not found
            lookup.Exists = 3 != fromGoogle.Status || (true == Usable(fromNextDns) && 3 != fromNextDns.Status);
            lookup.Texts = Texts(fromGoogle);

            if (false == Usable(fromNextDns))
                lookup.Note = $"NextDNS did not answer for [{name}], so Google's answer is used";
            // One resolver saying a name does not exist while the other has records for it is a stale cache, and the
            // records are used. Does not exist against no records is no record either way, and goes unremarked
            else if (fromGoogle.Status != fromNextDns.Status && 0 < (3 == fromGoogle.Status ? Texts(fromNextDns) : lookup.Texts).Count)
            {
                lookup.Texts = 3 == fromGoogle.Status ? Texts(fromNextDns) : lookup.Texts;
                lookup.Note = $"{(3 == fromGoogle.Status ? "Google" : "NextDNS")} says [{name}] does not exist and {(3 == fromGoogle.Status ? "NextDNS" : "Google")} answers for it, so the answer is used";
            }
            // No such name and a name with no TXT records both mean no record here, so only the records are compared,
            // and only the mail records: SPF, DMARC and DKIM. Another TXT record, such as a timestamp a site rewrites
            // every few minutes, can differ between two caches and says nothing about mail. When only NextDNS has mail
            // records, its are used, so a record one resolver has is never reported missing
            else if (false == new HashSet<string>(Mail(lookup.Texts)).SetEquals(Mail(Texts(fromNextDns))))
            {
                int googleCount = Mail(lookup.Texts).Count();

                if (0 == googleCount)
                {
                    lookup.Exists = true;
                    lookup.Texts = Texts(fromNextDns);
                }

                lookup.Note = $"Google and NextDNS answer differently for [{name}]: Google gives [{googleCount}] mail record(s), NextDNS [{Mail(Texts(fromNextDns)).Count()}]. {(0 == googleCount ? "NextDNS's" : "Google's")} are used";
            }
        }
        else if (true == Usable(fromNextDns))
        {
            lookup.Answered = true;
            lookup.Exists = 3 != fromNextDns.Status;
            lookup.Texts = Texts(fromNextDns);
            lookup.Note = $"Google did not answer for [{name}], so NextDNS's answer is used";
        }
        else
            lookup.Note = $"Neither Google nor NextDNS answered for [{name}]";

        return lookup;
    }

    // One resolver asked for the TXT records at one name. One that does not answer, or answers that it could not find
    // out, is asked once more, after the wait it asked for when it named one, up to 10 seconds. Parameters make a call a
    // POST, so the method is set back to GET, which puts them on the query string
    DohAnswer Ask(IRESTClient client, string endpoint, string name)
    {
        DohAnswer answer = client
            .WithEndpoint(endpoint)
            .WithParameters(new { name, type = "TXT" })
            .WithHttpMethod("GET")
            .Execute<DohAnswer>();

        if (false == Usable(answer))
        {
            Thread.Sleep(TimeSpan.FromSeconds(Math.Min(10, client.RetryAfterSeconds)));

            answer = client
                .WithEndpoint(endpoint)
                .WithParameters(new { name, type = "TXT" })
                .WithHttpMethod("GET")
                .Execute<DohAnswer>();
        }

        return answer;
    }

    // the name exists, or the resolver is sure it does not; SERVFAIL, a refusal or an error body is no answer
    static bool Usable(DohAnswer answer) => null != answer && (0 == answer.Status || 3 == answer.Status);
}

static class Program
{
    static readonly string settingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "domainspy.yaml");
    static readonly string reportsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");

    // the formats the report saves in, as the combo lists them
    static readonly string[] reportFormats = { "xlsx", "csv", "json", "yaml", "xml", "html" };

    // The key names the big senders publish under, to start with: Google Workspace, Microsoft 365, Mailchimp and
    // Mandrill, SendGrid, Fastmail, Proton, iCloud, Zoho, Mailjet, Campaign Monitor, Everlytic and the generic ones
    // hosts and control panels use
    static readonly string[] commonDkimNames =
    {
        "google", "selector1", "selector2", "k1", "k2", "k3", "mandrill", "s1", "s2", "fm1", "fm2", "fm3",
        "protonmail", "protonmail2", "protonmail3", "sig1", "zmail", "mailjet", "cm", "everlytic",
        "default", "dkim", "mail", "smtp"
    };

    // a domain once it is cleaned: letters, digits and hyphens between dots, ending in a top-level domain
    const string domainPattern = @"^(?=.{4,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{1,59})$";

    // a DKIM key name: letters, digits, dots, hyphens and underscores
    const string dkimNamePattern = @"^[a-z0-9_](?:[a-z0-9._-]{0,61}[a-z0-9_])?$";

    // the domains checked at once
    const int workers = 4;

    static DomainSpySettings settings { get; set; } = new DomainSpySettings();

    // every domain checked this run, in the order the rows were added
    static List<CheckedDomain> results { get; set; } = new List<CheckedDomain>();

    // Held by a worker while it adds an entry and its row, so entries and rows keep the same order. The form's thread
    // never takes it: adding a row waits for the form's thread, which must not be waiting on the worker
    static readonly object rowLock = new object();

    // set by Stop; each worker looks at it before its next domain and between DKIM names, and leaves out a domain it
    // cut short
    static volatile bool stopRequested;

    // -- Tabs -----------------------------------------------------------------

    static GPALTab checkTab = GPAL.Tab.WithName("checkTab").WithText("Check").ToGPALObject();
    static GPALTab namesTab = GPAL.Tab.WithName("namesTab").WithText("DKIM Names").ToGPALObject();
    static GPALTab howToTab = GPAL.Tab.WithName("howToTab").WithText("How To").ToGPALObject();

    // -- Check ----------------------------------------------------------------

    static GPALTextArea domainsArea = (GPALTextArea)GPAL.TextArea
        .WithHeight(55)
        .WithName("domains");

    static GPALFileSelector listSelector = (GPALFileSelector)GPAL.FileSelector
        .WithTitle("Load a list of domains, urls or email addresses")
        .WithFilter("Lists (*.csv;*.tsv;*.txt;*.xlsx)|*.csv;*.tsv;*.txt;*.xlsx|All files (*.*)|*.*")
        .WithCompact(true)
        .WithName("listFile")
        .WithCallback<EventHandler>(OnListChosen);

    static GPALButton checkBtn = GPAL.Button
        .WithName("check")
        .WithText("🔎 Check All")
        .WithCallback<EventHandler>((s, e) => checkBtn.Enabled = false)
        .WithCallbackOffUIThread<EventHandler>(OnCheck)
        .ToGPALObject();

    static GPALButton stopBtn = GPAL.Button
        .WithEnabled(false)
        .WithName("stop")
        .WithText("⏹ Stop")
        .WithCallback<EventHandler>(OnStop)
        .ToGPALObject();

    static GPALButton aboutBtn = GPAL.Button
        .WithName("about")
        .WithText("ℹ About")
        .WithCallback<EventHandler>(OnAbout)
        .ToGPALObject();

    // one row per domain, in the order they finish; pick one to read all of it below
    static GPALListView resultsList = (GPALListView)GPAL.ListView
        .WithColumns("Domain", "SPF", "Lookups", "DMARC", "DKIM", "Resolvers", "Problems")
        .WithColumnWidth(150, 80, 55, 90, 140, 70, -2)
        .WithView(ListViewMode.Details)
        .WithFullRowSelect(true)
        .WithHeight(105)
        .WithName("results")
        .WithCallback<EventHandler>(OnResultSelected);

    static GPALTextArea detailArea = (GPALTextArea)GPAL.TextArea
        .WithReadOnly(true)
        .WithHeight(300)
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

    // -- DKIM Names -----------------------------------------------------------

    static GPALListView namesList = (GPALListView)GPAL.ListView
        .WithColumns("Key name")
        .WithColumnWidth(-2)
        .WithView(ListViewMode.Details)
        .WithFullRowSelect(true)
        .WithHeight(400)
        .WithName("dkimNames")
        .WithCallback<EventHandler>(OnNameSelected);

    static GPALInput nameInput = GPAL.Input
        .WithPlaceholder("such as selector1 or google")
        .WithName("dkimName")
        .ToGPALObject();

    static GPALButton addNameBtn = GPAL.Button
        .WithName("addName")
        .WithText("➕ Add")
        .WithCallback<EventHandler>(OnAddName)
        .ToGPALObject();

    static GPALButton changeNameBtn = GPAL.Button
        .WithName("changeName")
        .WithText("✏ Change")
        .WithCallback<EventHandler>(OnChangeName)
        .ToGPALObject();

    static GPALButton removeNameBtn = GPAL.Button
        .WithName("removeName")
        .WithText("🗑 Remove")
        .WithCallback<EventHandler>(OnRemoveName)
        .ToGPALObject();

    static GPALStatusStrip statusBar = GPAL.StatusStrip
        .WithText("Ready")
        .WithName("status")
        .ToGPALObject();

    // -- How To ---------------------------------------------------------------

    // what the records are and how to use the form, so the bot explains itself
    static readonly string[] instructions =
    {
        "DomainSpy reads the records that decide whether mail sent as a domain is trusted, says what",
        "is wrong with them, and says how to fix it.",
        "",
        "What the three records do",
        "",
        "    SPF      A TXT record at the domain listing the servers allowed to send its mail. It",
        "             ends in an all for every other server: -all fails it, ~all marks it suspect.",
        "",
        "    DKIM     A public key at <name>._domainkey.<domain>. The service that sends the mail",
        "             signs each message, and the receiver checks the signature with the key.",
        "",
        "    DMARC    A TXT record at _dmarc.<domain> telling receivers what to do with mail that",
        "             passes neither SPF nor DKIM for the domain: none delivers it anyway,",
        "             quarantine puts it in spam, reject refuses it. rua= is where receivers",
        "             send reports of who sent mail as the domain.",
        "",
        "",
        "1.  Paste domains on the Check tab, as many to a line as you like, or load them from a",
        "    csv, tsv, txt or xlsx file. Urls and email addresses are cut down to their domain,",
        "    and each domain is checked once.",
        "",
        "2.  Press Check All. Four domains are checked at a time, and every lookup is asked of",
        "    both Google and NextDNS over DNS over HTTPS. Stop ends the run; a domain it cut",
        "    short is left out.",
        "",
        "3.  Pick a row to read all of it below the list: the records as published, then the",
        "    problems, each with a Fix under it, then the notes, then whether the two resolvers",
        "    agreed.",
        "",
        "    A problem is something broken, or something that leaves the domain open to being",
        "    forged. A note is worth knowing but is not broken; one with something to do has a",
        "    Fix too.",
        "",
        "4.  Lookups is what the SPF record costs in DNS lookups, every include followed.",
        "    Receivers allow 10, and past that SPF can fail for every message, so the fix for too",
        "    many lists what each part of the record costs.",
        "",
        "5.  DKIM keys cannot be listed, so DomainSpy asks for one under each name on the DKIM",
        "    Names tab. The list starts with the names the big mail services use. Add the names",
        "    your own services show in their DKIM settings. A change is saved at once to",
        "    domainspy.yaml beside DomainSpy.",
        "",
        "6.  Save Report writes one row per domain, with its records, problems, notes and fixes,",
        "    as xlsx, csv, json, yaml, xml or html, into the reports folder beside DomainSpy or",
        "    the folder you pick. The format and folder are remembered.",
        "",
        "",
        "The fixes are DNS changes, made wherever the domain's DNS is hosted, usually the",
        "registrar or a service such as Cloudflare. A change can take an hour or more to be seen",
        "everywhere, so press Check All again later to see it take."
    };

    static GPALTextArea instructionArea = (GPALTextArea)GPAL.TextArea
        .WithReadOnly(true)
        .WithHeight(600)
        .WithName("instructions");

    // -- About ----------------------------------------------------------------

    static GPALLabel aboutText = (GPALLabel)GPAL.LabelFor(
        "DomainSpy, a GPAL Bot of the Week.\n\n" +
        "Reads the SPF, DMARC and DKIM records of a list\n" +
        "of domains over DNS over HTTPS, says what is\n" +
        "wrong with them, and saves the report.\n\n" +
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
        // what goes wrong shows on the status bar
        GPAL.WithExceptionHandler((s, e) => SetStatus($"{e.Message} {e.ExceptionRaised?.Message}"));

        var form = GPAL.Form
            .WithTitle("DomainSpy  |  A GPAL Bot of the Week")
            .WithWidth(860)
            .WithHeight(850)
            .WithTop(10)

            .WithFormControl(checkTab)
            .WithFormControl(GPAL.LabelFor("Domains, urls or email addresses, as many to a line as you like:"))
            .WithFormControl(domainsArea)
            .WithFormControl(GPAL.LabelFor("Or load them from a csv, tsv, txt or xlsx file:"))
            .WithFormControl(listSelector)
            .WithFormControl(checkBtn)
            .WithFormControl(stopBtn)
            .WithFormControl(aboutBtn)
            .WithFormControl(GPAL.LabelFor("Pick a row to read all of it:"))
            .WithFormControl(resultsList)
            .WithFormControl(detailArea)
            .WithFormControl(GPAL.LabelFor("Save the report as:"))
            .WithFormControl(formatCombo)
            .WithFormControl(GPAL.LabelFor("into:"))
            .WithFormControl(reportFolderSelector)
            .WithFormControl(saveReportBtn)

            .WithFormControl(namesTab)
            .WithFormControl(GPAL.LabelFor(
                "DKIM keys cannot be listed, so DomainSpy looks for one under each of these names. Add the names your mail\n" +
                "services use. A change is saved at once to domainspy.yaml beside DomainSpy."))
            .WithFormControl(namesList)
            .WithFormControl(GPAL.LabelFor("Key name:"))
            .WithFormControl(nameInput)
            .WithFormControl(addNameBtn)
            .WithFormControl(changeNameBtn)
            .WithFormControl(removeNameBtn)

            .WithFormControl(howToTab)
            .WithFormControl(instructionArea)

            .WithFormControl(statusBar);

        LoadSettings();

        instructionArea.Text = string.Join(Environment.NewLine, instructions);

        form.ShowDialog();

        // a check still running stops with the form
        stopRequested = true;
    }

    // -- Settings load and save -----------------------------------------------

    static void LoadSettings()
    {
        // domainspy.yaml, or the common names the first time
        if (true == File.Exists(settingsFile))
        {
            DomainSpySettings loaded = new DomainSpySettings();

            GPAL.Converter
                .WithInput((GPALFile)settingsFile)
                .SaveTo(ref loaded);

            // an empty file loads as no settings at all, and a key left blank as null; both mean empty here
            loaded = loaded ?? new DomainSpySettings();
            loaded.DkimNames = (loaded.DkimNames ?? new List<string>()).Where(name => false == string.IsNullOrWhiteSpace(name)).ToList();
            loaded.ReportFormat = loaded.ReportFormat ?? string.Empty;
            loaded.ReportFolder = loaded.ReportFolder ?? string.Empty;

            settings = loaded;
        }
        else
            settings.DkimNames.AddRange(commonDkimNames);

        formatCombo.SelectedIndex = Math.Max(0, Array.IndexOf(reportFormats, settings.ReportFormat.ToLowerInvariant()));
        reportFolderSelector.SetPath(0 == settings.ReportFolder.Length ? reportsFolder : settings.ReportFolder);

        // nothing to change, only to show
        ChangeNames(() => { });

        SetStatus($"[{settings.DkimNames.Count}] DKIM names to try. Paste or load some domains, then Check All.");
    }

    static void SaveSettings()
    {
        // the names are changed on the form's thread and read by a check
        lock (settings.DkimNames)
            GPAL.Converter
                .WithInput(settings)
                .SaveTo((GPALFile)settingsFile);
    }

    // -- The list -------------------------------------------------------------

    // A list as a grid, every cell of it cleaned, the domains it holds written one to a line where they can be read and
    // changed before the check
    static void OnListChosen(object s, EventArgs e)
    {
        FileSelectorEventArgs chosen = (FileSelectorEventArgs)e;

        if (false == chosen.Cancelled && false == string.IsNullOrEmpty(chosen.SelectedPath))
        {
            IGPALGrid<string> grid = GPAL.Grid.ToGPALObject();

            // no header is declared, so a first line naming the columns is read as data, and cleaning drops it
            GPAL.Converter
                .WithInput((GPALFile)chosen.SelectedPath)
                .SaveTo(ref grid);

            // a file the converter cannot read leaves no grid, which is an empty list here
            List<string> domains = CleanList(null == grid ? new List<string>() : grid.SelectMany(row => row), out int skipped);

            domainsArea.Text = string.Join(Environment.NewLine, domains);

            SetStatus($"[{domains.Count}] domains from [{Path.GetFileName(chosen.SelectedPath)}]" + (0 < skipped ? $", [{skipped}] entries that are not domains left out." : "."));
        }
    }

    // Every url, email address, mailto link and domain in the entries, cut to the domain: no scheme, user, port, path or
    // query, lowercased, no www and no trailing dot, an international name in its xn-- form, each domain once in the
    // order first seen. What is left that is not a domain, such as a column name or a company name, is counted as
    // skipped
    static List<string> CleanList(IEnumerable<string> entries, out int skipped)
    {
        List<string> domains = new List<string>();
        HashSet<string> seen = new HashSet<string>();
        IdnMapping idn = new IdnMapping();
        int notDomains = 0;

        string Clean(string token)
        {
            string retVal = null;
            string text = token.Trim('"', '\'', '<', '>', '(', ')', '[', ']');

            if (true == text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                text = text.Substring("mailto:".Length);

            int scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (0 <= scheme)
                text = text.Substring(scheme + "://".Length);

            text = text.Split('/', '?', '#')[0];
            text = text.Substring(text.LastIndexOf('@') + 1);
            text = text.Split(':')[0].TrimEnd('.').ToLowerInvariant();

            if (true == text.StartsWith("www."))
                text = text.Substring("www.".Length);

            // an empty name or one IdnMapping cannot turn into letters and digits is not a domain
            try
            {
                string ascii = idn.GetAscii(text);

                if (true == Regex.IsMatch(ascii, domainPattern))
                    retVal = ascii;
            }
            catch (ArgumentException)
            {
            }

            return retVal;
        }

        foreach (string token in entries.SelectMany(entry => Regex.Split(entry ?? string.Empty, @"[\s,;|]+")).Where(token => 0 < token.Length))
        {
            string domain = Clean(token);

            if (null == domain)
                notDomains++;
            else if (true == seen.Add(domain))
                domains.Add(domain);
        }

        skipped = notDomains;

        return domains;
    }

    // -- Checking -------------------------------------------------------------

    // Four domains at a time, each worker with its own pair of resolvers. A row is added as each domain finishes; Stop
    // starts no more and cuts short the ones being checked, which are left out
    static void OnCheck(object s, EventArgs e)
    {
        stopRequested = false;
        stopBtn.Enabled = true;

        try
        {
            List<string> domains = CleanList(new[] { domainsArea.Text }, out int skipped);
            List<string> names;
            int done = 0;

            lock (settings.DkimNames)
                names = settings.DkimNames.ToList();

            lock (results)
                results.Clear();

            resultsList.ClearItems();
            detailArea.Text = string.Empty;
            Resolvers.asked.Clear();

            Parallel.For(0, domains.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, () => new Resolvers(), (index, loop, dns) =>
            {
                if (true == stopRequested)
                    loop.Stop();
                else
                {
                    CheckedDomain checkedDomain = CheckDomain(domains[index], dns, names);
                    DomainReport report = checkedDomain.Report;

                    checkedDomain.Index = index;

                    // A domain Stop cut short is left out, so no row reads not found for a name never tried. The entry
                    // goes in before its row, so a row picked always has its entry
                    if (false == stopRequested)
                    {
                        lock (rowLock)
                        {
                            lock (results)
                                results.Add(checkedDomain);

                            resultsList.AddItem(report.Domain, report.Spf, report.SpfLookups.ToString(), report.Dmarc, report.Dkim, report.Resolvers, report.Problems);

                            // counted with its row, so the count never runs backwards
                            SetStatus($"Checked [{Interlocked.Increment(ref done)}] of [{domains.Count}].");
                        }
                    }
                }

                return dns;
            }, dns => { });

            SetStatus((true == stopRequested ? $"Stopped after [{done}] of [{domains.Count}] domains." : $"Checked [{domains.Count}] domains.")
                + (0 < skipped ? $" [{skipped}] entries that are not domains were left out." : string.Empty)
                + (0 == domains.Count ? " Paste or load some domains first." : string.Empty));
        }
        finally
        {
            stopBtn.Enabled = false;
            checkBtn.Enabled = true;
        }
    }

    static void OnStop(object s, EventArgs e)
    {
        stopRequested = true;
        stopBtn.Enabled = false;
    }

    // One domain: its SPF record followed through every include, its DMARC record read tag by tag, and a DKIM key
    // looked for under each name. What is wrong goes in problems, what is worth knowing in notes, and anything the
    // resolvers did not agree on in the resolvers column
    static CheckedDomain CheckDomain(string domain, Resolvers dns, List<string> dkimNames)
    {
        DomainReport report = new DomainReport { Domain = domain };
        List<string> problems = new List<string>();
        List<string> notes = new List<string>();
        List<string> resolverNotes = new List<string>();
        List<string> keys = new List<string>();
        // what to do, by the problem or note it is for
        Dictionary<string, string> fixFor = new Dictionary<string, string>();
        StringBuilder detail = new StringBuilder();

        // a problem, with what to do about it
        void Problem(string what, string fix)
        {
            problems.Add(what);
            fixFor[what] = fix;
        }

        // a note that has something to do
        void Note(string what, string fix)
        {
            notes.Add(what);
            fixFor[what] = fix;
        }

        // a lookup, with anything the resolvers did not agree on kept for the report
        Lookup Txt(string name)
        {
            Lookup lookup = dns.Txt(name);

            if (null != lookup.Note && false == resolverNotes.Contains(lookup.Note))
                resolverNotes.Add(lookup.Note);

            return lookup;
        }

        // the records that start with a version tag, such as v=spf1, and nothing longer, such as v=spf10
        List<string> Tagged(Lookup lookup, string version) => lookup.Texts
            .Where(text => true == text.Trim().StartsWith(version, StringComparison.OrdinalIgnoreCase)
                && (version.Length == text.Trim().Length || true == char.IsWhiteSpace(text.Trim()[version.Length]) || ';' == text.Trim()[version.Length]))
            .ToList();

        // a DMARC or DKIM record's tags, such as p=reject; rua=..., by lowercase name
        Dictionary<string, string> Tags(string record)
        {
            Dictionary<string, string> tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (string pair in record.Split(';').Where(part => 0 < part.IndexOf('=')))
                tags[pair.Substring(0, pair.IndexOf('=')).Trim()] = pair.Substring(pair.IndexOf('=') + 1).Trim();

            return tags;
        }

        // -- SPF --

        // The lookups an SPF record costs, and how it ends. include, a, mx, ptr, exists and redirect each cost one, and
        // an include or redirect costs what its own record costs too, counted every time it is reached, as a receiver
        // counts them. Returns the all term that decides for senders not listed, taken from a redirect's record when
        // this one has no all of its own
        int lookups = 0;
        List<string> path = new List<string>();
        // what each part of the domain's own record costs, such as [include:example.com] costs [3], for the fix when
        // the record costs too much
        List<string> costs = new List<string>();

        string Follow(string record, string name)
        {
            string all = string.Empty;
            string redirect = null;

            path.Add(name);

            // the target of an include or redirect, followed and its lookups counted; returns the all it ends with
            string Into(string mechanism, string target)
            {
                string retVal = string.Empty;

                if (0 <= target.IndexOf('%'))
                    notes.Add($"{mechanism} [{target}] holds a macro, which only a receiver can fill in, so its lookups are not counted");
                else if (true == path.Contains(target, StringComparer.OrdinalIgnoreCase))
                    Problem($"{mechanism} [{target}] loops back to a record already being followed, which fails SPF for every message",
                        $"Take [{mechanism}{("redirect" == mechanism ? "=" : ":")}{target}] out of the SPF record at [{name}]. Everything that record lists is already counted, so nothing is lost");
                else
                {
                    Lookup lookup = Txt(target);
                    List<string> spf = true == lookup.Answered ? Tagged(lookup, "v=spf1") : new List<string>();

                    if (false == lookup.Answered)
                        notes.Add($"{mechanism} [{target}] could not be looked up, so its lookups are not counted");
                    else if (1 == spf.Count)
                        retVal = Follow(spf[0], target);
                    else
                        Problem($"{mechanism} [{target}] has {(0 == spf.Count ? "no SPF record" : $"[{spf.Count}] SPF records")}, which fails SPF for every message (permerror)",
                            0 == spf.Count
                                ? $"Take [{target}] out of the SPF record at [{name}] if it no longer sends your mail; if it does, ask whoever runs it for the include they publish now"
                                : $"Whoever runs [{target}] has to merge its SPF records into one; until then, take it out of the SPF record at [{name}]");
                }

                return retVal;
            }

            foreach (string term in record.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Skip(1))
            {
                string bare = 0 <= "+-~?".IndexOf(term[0]) ? term.Substring(1) : term;
                // the lookups counted before this term, for what it costs
                int before = lookups;
                string mechanism = Regex.Match(bare, "^[A-Za-z0-9._-]+").Value.ToLowerInvariant();
                string target = 0 < bare.IndexOfAny(new[] { ':', '=' }) ? bare.Substring(bare.IndexOfAny(new[] { ':', '=' }) + 1).TrimEnd('.') : string.Empty;
                // a modifier is name=value, and one SPF does not know is skipped by receivers too
                bool modifier = 0 < bare.IndexOf('=') && (0 > bare.IndexOf(':') || bare.IndexOf('=') < bare.IndexOf(':'));

                if ("all" == mechanism)
                    all = (term.Length == bare.Length ? "+" : term.Substring(0, 1)) + "all";
                else if ("include" == mechanism)
                {
                    lookups++;
                    Into("include", target.Split('/')[0]);
                }
                else if ("redirect" == mechanism)
                    redirect = target;
                else if ("a" == mechanism || "mx" == mechanism || "exists" == mechanism)
                    lookups++;
                else if ("ptr" == mechanism)
                {
                    lookups++;
                    Note($"[{name}] uses ptr, which SPF asks senders not to use; many receivers skip it",
                        $"Replace ptr in the SPF record at [{name}] with ip4: and ip6: entries for the servers it was meant to cover");
                }
                else if (false == modifier && "ip4" != mechanism && "ip6" != mechanism)
                    Problem($"[{name}] has [{term}], which is not an SPF mechanism, so receivers fail SPF for every message (permerror)",
                        $"Correct or remove [{term}] in the SPF record at [{name}]. The mechanisms are all, include, a, mx, ptr, ip4, ip6 and exists, each written as it is here, such as include:example.com");

                if (1 == path.Count && before < lookups)
                    costs.Add($"[{bare}] costs [{lookups - before}]");
            }

            // a redirect counts only when the record has no all of its own
            if (0 == all.Length && null != redirect)
            {
                int before = lookups;

                lookups++;
                all = Into("redirect", redirect);

                if (1 == path.Count)
                    costs.Add($"[redirect={redirect}] costs [{lookups - before}]");
            }

            path.RemoveAt(path.Count - 1);

            return all;
        }

        Lookup top = Txt(domain);

        if (false == top.Answered)
        {
            report.Spf = "lookup failed";
            report.Dmarc = "lookup failed";
            report.Dkim = "lookup failed";
        }
        else if (false == top.Exists)
        {
            report.Spf = "domain not found";
            report.Dmarc = "domain not found";
            report.Dkim = "domain not found";
            Problem($"[{domain}] does not exist in DNS",
                "Check the spelling. A domain that has expired or was never registered has no mail records to fix");
        }
        else
        {
            List<string> spf = Tagged(top, "v=spf1");

            if (0 == spf.Count)
            {
                report.Spf = "missing";
                Problem("No SPF record, so receivers cannot tell which servers may send for this domain",
                    $"Add a TXT record at [{domain}]: v=spf1, an include for each service that sends your mail, such as include:spf.protection.outlook.com for Microsoft 365 or include:_spf.google.com for Google Workspace, and ~all at the end. A domain that sends no mail publishes v=spf1 -all");
            }
            else if (1 < spf.Count)
            {
                report.Spf = "invalid";
                report.SpfRecord = string.Join(" | ", spf);
                Problem($"[{spf.Count}] SPF records; receivers fail SPF when there is more than one (permerror)",
                    $"Merge them into one TXT record at [{domain}]: one v=spf1, every entry from each, one all at the end. Then delete the others");
            }
            else
            {
                string all = Follow(spf[0], domain);

                report.SpfRecord = spf[0];
                report.SpfLookups = lookups;
                report.Spf = 0 == all.Length ? "no all" : all;

                if ("+all" == all)
                    Problem("+all lets every server on the internet send as this domain",
                        "Change +all to ~all, and let DMARC at quarantine or reject decide what happens to mail that fails. -all works too, but some receivers then refuse forwarded mail before DMARC can pass it on DKIM");
                else if ("?all" == all)
                    Problem("?all says nothing about servers not listed, so SPF protects nothing",
                        "Change ?all to ~all, and let DMARC at quarantine or reject decide what happens to mail that fails. -all works too, but some receivers then refuse forwarded mail before DMARC can pass it on DKIM");
                else if (0 == all.Length)
                    Problem("The SPF record has no all, so servers not listed are neither passed nor failed",
                        "End the record with ~all, and let DMARC at quarantine or reject decide what happens to mail that fails");
                else if ("~all" == all)
                    notes.Add("~all marks mail from servers not listed as suspect rather than failing it; DMARC at quarantine or reject decides what happens to it");

                if (10 < lookups)
                    Problem($"SPF costs [{lookups}] DNS lookups, every include followed; receivers allow 10 and fail SPF past that (permerror)",
                        $"Cut it to 10 or fewer. What each part of the record costs: {string.Join(", ", costs)}. Take out includes for services that no longer send your mail, and a and mx when your mail does not go out through the servers they name. An include that costs several can be replaced by the ip4: and ip6: addresses it lists, but those must then be kept up to date by hand");
            }

            // -- DMARC --

            // A subdomain with no record of its own takes its organization's, by that record's policy for subdomains.
            // Which parent is the organization takes a list of public suffixes, so each parent is tried in turn, down to
            // two labels. A suffix of two labels, such as co.uk, is reached that way, and read only when it publishes a
            // record, which a suffix rarely does
            string dmarcAt = domain;
            Lookup dmarcLookup = Txt("_dmarc." + dmarcAt);
            List<string> dmarc = true == dmarcLookup.Answered ? Tagged(dmarcLookup, "v=DMARC1") : new List<string>();

            while (true == dmarcLookup.Answered && 0 == dmarc.Count && 2 < dmarcAt.Split('.').Length)
            {
                dmarcAt = dmarcAt.Substring(dmarcAt.IndexOf('.') + 1);
                dmarcLookup = Txt("_dmarc." + dmarcAt);
                dmarc = true == dmarcLookup.Answered ? Tagged(dmarcLookup, "v=DMARC1") : new List<string>();
            }

            bool inherited = dmarcAt != domain;

            if (true == inherited && 0 < dmarc.Count)
                notes.Add($"No DMARC record at [_dmarc.{domain}], so receivers use the one at [_dmarc.{dmarcAt}] and its policy for subdomains");

            if (false == dmarcLookup.Answered)
                report.Dmarc = "lookup failed";
            else if (0 == dmarc.Count)
            {
                report.Dmarc = "missing";
                Problem("No DMARC record" + (true == inherited ? ", here or on a parent domain" : string.Empty) + ", so each receiver decides alone what to do with mail that fails SPF and DKIM",
                    $"Add a TXT record at [_dmarc.{domain}]: v=DMARC1; p=none; rua=mailto:<an address at this domain that you read>. Read the reports for a few weeks and fix any service that fails, then change p=none to p=quarantine, and later to p=reject");
            }
            else if (1 < dmarc.Count)
            {
                report.Dmarc = "invalid";
                report.DmarcRecord = string.Join(" | ", dmarc);
                Problem($"[{dmarc.Count}] DMARC records; receivers ignore DMARC when there is more than one",
                    $"Merge them into one TXT record at [_dmarc.{dmarcAt}] and delete the others");
            }
            else
            {
                Dictionary<string, string> tags = Tags(dmarc[0]);

                report.DmarcRecord = dmarc[0];
                report.DmarcReports = true == tags.ContainsKey("rua") ? tags["rua"] : string.Empty;

                if (false == tags.ContainsKey("p"))
                {
                    report.Dmarc = "invalid";
                    Problem("The DMARC record has no p= policy, so receivers ignore it",
                        $"Add p=none right after v=DMARC1; in the record at [_dmarc.{dmarcAt}], then move it to quarantine and reject as the reports allow");
                }
                else
                {
                    string policy = tags["p"].ToLowerInvariant();
                    string subdomains = true == tags.ContainsKey("sp") ? tags["sp"].ToLowerInvariant() : policy;
                    // the policy that applies to this domain: a parent's applies by its policy for subdomains
                    string applies = true == inherited ? subdomains : policy;

                    report.Dmarc = true == inherited
                        ? $"{applies}, from {dmarcAt}"
                        : policy + (subdomains != policy ? ", sp=" + subdomains : string.Empty);

                    if ("none" == applies)
                        Problem("The DMARC policy is none, which only asks for reports; mail that fails is still delivered",
                            true == inherited
                                ? $"Give [{domain}] its own DMARC record at [_dmarc.{domain}] with p=quarantine or p=reject, or change sp= in the record at [_dmarc.{dmarcAt}], once the reports show its mail passing"
                                : $"Once the reports show every service that sends your mail passing SPF or DKIM, change p=none to p=quarantine in the record at [_dmarc.{dmarcAt}], and later to p=reject");
                    else if ("reject" != applies && "quarantine" != applies)
                        Problem($"The DMARC policy [{applies}] is not one receivers know, so they ignore the record",
                            $"Set the policy in the record at [_dmarc.{dmarcAt}] to none, quarantine or reject");

                    if (false == inherited && "none" == subdomains && "none" != policy)
                        Problem("sp=none leaves every subdomain open while the domain itself is protected",
                            $"Take sp=none out of the record at [_dmarc.{dmarcAt}], so subdomains get the domain's policy, unless a subdomain still sends mail that fails");

                    if (true == tags.ContainsKey("pct") && "100" != tags["pct"])
                        Note($"pct=[{tags["pct"]}]: the policy applies to that percent of failing mail, the rest is treated one step lighter",
                            "Raise pct to 100, or take it out, once the reports show your mail passing");

                    if (0 == report.DmarcReports.Length)
                        Note("No rua=, so no aggregate reports are sent anywhere",
                            $"Add rua=mailto:<an address at this domain that you read> to the record at [_dmarc.{dmarcAt}], or the address a DMARC report service gives you, to see every server sending as this domain. An address at another domain gets no reports unless that domain publishes a record allowing it");
                }
            }

            // -- DKIM --

            List<string> found = new List<string>();
            List<string> revoked = new List<string>();
            List<string> unanswered = new List<string>();

            // The size of an RSA key in bits, from its modulus. The key is DER: a SubjectPublicKeyInfo, which wraps the
            // algorithm and a bit string holding the RSAPublicKey, or a bare RSAPublicKey. 0 when it cannot be read
            int Bits(string base64)
            {
                int bits = 0;

                try
                {
                    byte[] der = Convert.FromBase64String(Regex.Replace(base64, @"\s", string.Empty));
                    int at = 0;

                    // a DER length: one byte, or 0x8n and then n bytes of length, at most three here; -1 when it is not one
                    int Length()
                    {
                        int first = der[at++];
                        int length = first;

                        if (0 != (first & 0x80))
                        {
                            int count = first & 0x7F;

                            length = 0 < count && 4 > count ? 0 : -1;
                            for (; 0 <= length && 0 < count; count--)
                                length = (length << 8) | der[at++];
                        }

                        return length;
                    }

                    // the tag expected next, stepped past
                    bool Tag(int tag) => tag == der[at++];

                    // the outer SEQUENCE
                    bool readable = true == Tag(0x30) && 0 <= Length();

                    // a SubjectPublicKeyInfo: past the algorithm SEQUENCE, into the BIT STRING past its unused-bits byte,
                    // and into the RSAPublicKey SEQUENCE
                    if (true == readable && 0x30 == der[at])
                    {
                        at++;
                        int algorithm = Length();

                        at += Math.Max(0, algorithm);
                        readable = 0 <= algorithm && true == Tag(0x03) && 0 <= Length();
                        at++;
                        readable = true == readable && true == Tag(0x30) && 0 <= Length();
                    }

                    // the modulus INTEGER, without the zero byte that keeps it positive
                    int modulus = true == readable && true == Tag(0x02) ? Length() : -1;

                    if (0 < modulus && at + modulus <= der.Length)
                    {
                        while (0 < modulus && 0 == der[at])
                        {
                            at++;
                            modulus--;
                        }

                        bits = 8 * modulus;
                        for (int bit = 0x80; 0 < modulus && 0 < bit && 0 == (der[at] & bit); bit >>= 1)
                            bits--;
                    }
                }
                catch (FormatException)
                {
                    bits = 0;
                }
                catch (IndexOutOfRangeException)
                {
                    bits = 0;
                }

                return bits;
            }

            // A DKIM record: a p= tag, and v=DKIM1 when it names a version. A domain can answer every name with the same
            // record, which is how a DMARC record copied under *._domainkey reads like a key without the version test
            Dictionary<string, string> KeyIn(Lookup lookup) => lookup.Texts
                .Select(text => Tags(text))
                .FirstOrDefault(tags => true == tags.ContainsKey("p") && (false == tags.ContainsKey("v") || true == "DKIM1".Equals(tags["v"], StringComparison.OrdinalIgnoreCase)));

            // Keys of at least 1024 bits but under 2048, noted once the names are all read, so Microsoft 365's
            // selector1 and selector2 pair makes one note rather than two
            Dictionary<string, int> shortKeys = new Dictionary<string, int>();

            // the key, by the name it answered to, in the key list, and a weak one in problems or notes
            void Describe(string label, Dictionary<string, string> key)
            {
                string type = (true == key.ContainsKey("k") ? key["k"] : "rsa").ToLowerInvariant();
                int bits = "rsa" == type && 0 < key["p"].Length ? Bits(key["p"]) : 0;

                if (0 == key["p"].Length)
                    keys.Add($"{label}: revoked, p= is empty");
                else if ("rsa" != type)
                    keys.Add($"{label}: {type}");
                else if (0 == bits)
                    keys.Add($"{label}: rsa, key unreadable");
                else
                {
                    keys.Add($"{label}: rsa {bits}-bit");

                    if (1024 > bits)
                        Problem($"DKIM key [{label}] is [{bits}] bits; receivers may not trust a key under 1024",
                            $"Make a 2048-bit key in the DKIM settings of the service that signs with [{label}], publish the record it gives, and remove the short key once mail is signed with the new one");
                    else if (2048 > bits)
                        shortKeys[label] = bits;
                }
            }

            // A name no mail service uses. A key there means the domain answers every name with it, so a name that
            // answers with that same key says nothing about whether the name is in use
            Lookup probe = Txt($"domainspy-no-such-key._domainkey.{domain}");
            Dictionary<string, string> wildcard = true == probe.Answered ? KeyIn(probe) : null;

            if (null != wildcard)
                Describe("any name", wildcard);

            // Stop ends the names here; the domain is then left out of the report
            foreach (string name in dkimNames.TakeWhile(name => false == stopRequested))
            {
                Lookup lookup = Txt($"{name}._domainkey.{domain}");
                Dictionary<string, string> key = KeyIn(lookup);

                if (false == lookup.Answered)
                    unanswered.Add(name);
                else if (null != key && (null == wildcard || key["p"] != wildcard["p"]))
                {
                    // an empty p= is a key taken back, not a key
                    if (0 == key["p"].Length)
                        revoked.Add(name);
                    else
                        found.Add(name);

                    Describe(name, key);
                }
            }

            // 1024 bits is the least receivers must accept and 2048 the recommended size, so a key between them is a
            // note with an optional fix. Microsoft 365 turns DKIM on with no choice of size, and rotating is how its
            // keys get to 2048
            if (true == shortKeys.ContainsKey("selector1") && true == shortKeys.ContainsKey("selector2"))
            {
                Note($"DKIM keys [selector1] and [selector2], the pair Microsoft 365 signs with, are {(shortKeys["selector1"] == shortKeys["selector2"] ? $"[{shortKeys["selector1"]}] bits" : $"[{shortKeys["selector1"]}] and [{shortKeys["selector2"]}] bits")}, the least receivers accept; 2048 is recommended",
                    $"Optional. The Microsoft 365 portal turns DKIM on with no choice of key size; rotating raises it: Rotate-DkimSigningConfig -Identity {domain} -KeySize 2048 in Exchange Online PowerShell, then the same command again at least four days later, once the new key is in use, so both keys are 2048. For another service, make 2048-bit keys in its DKIM settings the next time keys are changed");
                shortKeys.Remove("selector1");
                shortKeys.Remove("selector2");
            }

            foreach (KeyValuePair<string, int> shortKey in shortKeys)
                Note($"DKIM key [{shortKey.Key}] is [{shortKey.Value}] bits, the least receivers accept; 2048 is recommended",
                    $"Optional. Make a 2048-bit key in the DKIM settings of the service that signs with [{shortKey.Key}] the next time keys are changed");

            report.Dkim = 0 < found.Count
                ? "found: " + string.Join(", ", found)
                : null != wildcard
                    ? (0 == wildcard["p"].Length ? "revoked for any name" : "same key for any name")
                    : 0 < revoked.Count
                        ? "revoked only"
                        : 0 == dkimNames.Count
                            ? "no names to try"
                            : dkimNames.Count == unanswered.Count
                                ? "lookup failed"
                                : 0 < unanswered.Count
                                    ? $"not found under the {dkimNames.Count - unanswered.Count} of {dkimNames.Count} names answered"
                                    : "not found under the names tried";
            report.DkimKeys = string.Join("; ", keys);

            // An empty key under every name, as example.com publishes, is how a domain that sends no mail says so
            if (null != wildcard && 0 == wildcard["p"].Length)
                notes.Add("Every DKIM name answers with a revoked key, its p= empty, which is how a domain that sends no mail says so");
            else if (null != wildcard)
                notes.Add("Every DKIM name answers with the same key, so which names the domain's mail services sign with cannot be told from DNS");
            else if (0 == found.Count && 0 < revoked.Count)
                Note($"Every DKIM key found is revoked, its p= empty: [{string.Join(", ", revoked)}]",
                    "If this domain sends mail, publish the records the DKIM settings of each service that sends it give, then turn DKIM on there");
            else if (0 == dkimNames.Count)
                Note("The DKIM Names tab is empty, so no DKIM key was looked for",
                    "Add the key names your mail services use on the DKIM Names tab");
            else if (0 == found.Count && unanswered.Count < dkimNames.Count)
                Note($"DKIM keys cannot be listed. None was found under the [{dkimNames.Count - unanswered.Count}] names answered, which is a reason to look, not proof there is none; add the names this domain's mail services use on the DKIM Names tab",
                    "Look in the DKIM settings of each service that sends your mail. Microsoft 365 signs as selector1 and selector2 and Google Workspace as google, which the DKIM Names tab starts with, so for those nothing found usually means DKIM is not set up: publish the records the service gives, then turn DKIM on there. Add any other service's names on the DKIM Names tab");

            if (0 < found.Count && null == wildcard && false == probe.Answered)
                notes.Add("The name that tests for a key every name answers with was not answered, so the keys found may be one key every name has");

            if (0 < unanswered.Count)
                notes.Add($"DKIM names not looked up, neither resolver answering: [{string.Join(", ", unanswered)}]");
        }

        report.Resolvers = 0 == resolverNotes.Count ? "agree" : $"[{resolverNotes.Count}] lookups to check";
        report.Problems = string.Join("; ", problems);
        report.Notes = string.Join("; ", notes.Concat(resolverNotes));
        // a fix can hold semicolons, as a DMARC record does, so fixes are kept apart by a bar
        report.Fixes = string.Join(" | ", problems.Concat(notes).Where(item => true == fixFor.ContainsKey(item)).Select(item => fixFor[item]).Distinct());

        detail.AppendLine($"{domain}");
        detail.AppendLine();
        detail.AppendLine($"SPF: {report.Spf}" + (0 < report.SpfLookups ? $", [{report.SpfLookups}] lookups" : string.Empty));
        if (0 < report.SpfRecord.Length)
            detail.AppendLine($"    {report.SpfRecord}");
        detail.AppendLine($"DMARC: {report.Dmarc}");
        if (0 < report.DmarcRecord.Length)
            detail.AppendLine($"    {report.DmarcRecord}");
        detail.AppendLine($"DKIM: {report.Dkim}");
        foreach (string key in keys)
            detail.AppendLine($"    {key}");
        detail.AppendLine();
        detail.AppendLine(0 == problems.Count ? "Problems: none" : "Problems:");
        foreach (string problem in problems)
        {
            detail.AppendLine($"  - {problem}");
            detail.AppendLine($"      Fix: {fixFor[problem]}");
        }
        if (0 < notes.Count)
            detail.AppendLine("Notes:");
        foreach (string note in notes)
        {
            detail.AppendLine($"  - {note}");
            if (true == fixFor.ContainsKey(note))
                detail.AppendLine($"      Fix: {fixFor[note]}");
        }
        detail.AppendLine(0 == resolverNotes.Count ? "Resolvers: Google and NextDNS agree on every lookup" : "Resolvers:");
        foreach (string note in resolverNotes)
            detail.AppendLine($"  - {note}");

        return new CheckedDomain { Report = report, Detail = detail.ToString() };
    }

    static void OnResultSelected(object s, EventArgs e)
    {
        int index = resultsList.SelectedIndex;

        lock (results)
            if (0 <= index && index < results.Count)
                detailArea.Text = results[index].Detail;
    }

    // -- The report -----------------------------------------------------------

    // One row per domain, in the order of the list, in the format picked, with the column names on the first line
    static void OnSaveReport(object s, EventArgs e)
    {
        List<DomainReport> rows;

        lock (results)
            rows = results.OrderBy(result => result.Index).Select(result => result.Report).ToList();

        if (0 < rows.Count)
        {
            string format = reportFormats[Math.Max(0, formatCombo.SelectedIndex)];
            string folder = true == string.IsNullOrWhiteSpace(reportFolderSelector.SelectedPath) ? reportsFolder : reportFolderSelector.SelectedPath.Trim();
            string path = Path.Combine(folder, $"domainspy-{DateTime.Now:yyyy-MM-dd_HHmmss}.{format}");

            Directory.CreateDirectory(folder);

            GPAL.Converter
                .WithInput(rows)
                .SaveTo((GPALFile)GPAL.File.WithFileName(path).WithFirstLineIsColumnNames(true));

            settings.ReportFormat = format;
            settings.ReportFolder = folder;
            SaveSettings();

            SetStatus(true == File.Exists(path)
                ? $"[{rows.Count}] domains saved to [{path}]."
                : $"The report was not written to [{path}].");
        }
        else
            SetStatus("Check some domains first.");
    }

    // -- DKIM Names -----------------------------------------------------------

    // Shows the names after a change and saves them. Every change goes through here under the names' lock, so a check
    // starting at the same moment takes them before or after it, never during
    static void ChangeNames(Action change)
    {
        lock (settings.DkimNames)
        {
            change();

            namesList.ClearItems();

            foreach (string name in settings.DkimNames)
                namesList.AddItem(name);
        }
    }

    static void OnNameSelected(object s, EventArgs e)
    {
        int index = namesList.SelectedIndex;

        if (0 <= index && index < settings.DkimNames.Count)
            nameInput.Text = settings.DkimNames[index];
    }

    // the name typed, lowercased, or null when it is not one a DKIM key can be published under
    static string NameFromField()
    {
        string name = (nameInput.Text ?? string.Empty).Trim().ToLowerInvariant();

        return true == Regex.IsMatch(name, dkimNamePattern) ? name : null;
    }

    static void OnAddName(object s, EventArgs e)
    {
        string name = NameFromField();

        if (null == name)
            SetStatus("A key name is letters, digits, dots, hyphens and underscores, such as selector1.");
        else if (true == settings.DkimNames.Contains(name))
            SetStatus($"[{name}] is on the list already.");
        else
        {
            ChangeNames(() => settings.DkimNames.Add(name));
            SaveSettings();

            SetStatus($"Added [{name}] and saved the list.");
        }
    }

    static void OnChangeName(object s, EventArgs e)
    {
        int index = namesList.SelectedIndex;
        string name = NameFromField();

        if (0 > index || index >= settings.DkimNames.Count)
            SetStatus("Pick the name to change first.");
        else if (null == name)
            SetStatus("A key name is letters, digits, dots, hyphens and underscores, such as selector1.");
        else if (true == settings.DkimNames.Contains(name))
            SetStatus($"[{name}] is on the list already.");
        else
        {
            string old = settings.DkimNames[index];

            ChangeNames(() => settings.DkimNames[index] = name);
            SaveSettings();

            SetStatus($"Changed [{old}] to [{name}] and saved the list.");
        }
    }

    static void OnRemoveName(object s, EventArgs e)
    {
        int index = namesList.SelectedIndex;

        if (0 <= index && index < settings.DkimNames.Count)
        {
            string name = settings.DkimNames[index];

            ChangeNames(() => settings.DkimNames.RemoveAt(index));
            SaveSettings();

            SetStatus($"Removed [{name}] and saved the list.");
        }
        else
            SetStatus("Pick the name to remove first.");
    }

    static void OnAbout(object s, EventArgs e)
    {
        GPAL.Form
            .WithTitle("About DomainSpy")
            .WithWidth(420)
            .WithFormControl(aboutText)
            .WithFormControl(GPAL.SpacerFor(12))
            .WithFormControl(moreBotsLink)
            .WithFormControl(GPAL.SpacerFor(12))
            .WithFormControl(aboutOkBtn)
            .ShowDialog();
    }

    static void SetStatus(string message) => statusBar.Text = message;
}
