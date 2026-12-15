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
// GPAL Bot of the Week - PriceWatcher
//
// Watches the prices of the products you pick, at whatever store sells them.
// Open Browser starts a browser that GPAL drives; you shop your way to the
// product, then press Watch This Page. PriceWatcher reads the price the store
// publishes for search engines, schema.org product data or price tags, and when
// a store publishes none it finds the price you type on the page with a GPAL
// XPath selector and remembers where it is.
//
// GPAL.Schedule checks every few hours or at a time each day, in a browser on a
// hidden desktop with the same profile, so the sign-ins and the store location
// you chose carry over and nothing opens on your screen. The form minimizes to
// the tray with GPAL.Tray, and WithRunAt has Windows start it at logon. A price
// that drops, reaches your target or comes back in stock shows as a balloon, and
// can be posted to a webhook with GPAL.Notify and mailed with GPAL.Mail. Every
// item goes on the Items tab, which GPAL.Converter saves as xlsx, csv, json,
// yaml, xml or html.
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
using GenerallyPositive;
using GenerallyPositive.Browser;
using GenerallyPositive.GPALForm;
using static GenerallyPositive.Enums;

// -- One item, as the Items tab, the report and the items file keep it --------

class ItemRow
{
    public string Name { get; set; } = string.Empty;
    public string Store { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    // the price as last read, a plain number such as 24.99
    public string Price { get; set; } = string.Empty;
    // the price before the last change, empty until it changes
    public string Was { get; set; } = string.Empty;
    public string Lowest { get; set; } = string.Empty;
    // alert when the price is at or under this; empty for no target
    public string Target { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    // as the store's data says, such as InStock or OutOfStock; empty when it does not say
    public string Stock { get; set; } = string.Empty;
    // Watching, Down, Up, Out of stock, Price not found, Blocked or Unreachable
    public string Status { get; set; } = string.Empty;
    // one line: the price and how it moved, or what went wrong
    public string Summary { get; set; } = string.Empty;
    // where the price is read from: the store's product data, its price tags, or where you showed it
    public string Source { get; set; } = string.Empty;
    // where you showed the price: the CSS selector GPAL gave the element, and which of its matches it is
    public string Css { get; set; } = string.Empty;
    public string CssIndex { get; set; } = string.Empty;
    // digits after the point, for a page that writes the cents small with no point between, such as $49 with 99 raised
    public string Decimals { get; set; } = string.Empty;
    public string Added { get; set; } = string.Empty;
    public string Checked { get; set; } = string.Empty;
    // when the price last changed
    public string Changed { get; set; } = string.Empty;
    // each price it has had, newest first, as the date and the price
    public string History { get; set; } = string.Empty;

    public ItemRow Copy() => (ItemRow)MemberwiseClone();
}

// -- What the page script read ------------------------------------------------

class PageRead
{
    public string Name { get; set; }
    public string Price { get; set; }
    public string Currency { get; set; }
    public string Stock { get; set; }
    public string Source { get; set; }
    // the words of a "are you a person" page, empty when the page is the store's own
    public string Blocked { get; set; }
    // the price in the biggest type near the top of the page and in the window's width, not struck through and not
    // in a link, watched when the store publishes no price. One written in parts with no point, such as $49 and a
    // raised 99, is not offered, since its text reads as $4999 and its dollars alone lack the cents
    public string Guess { get; set; }
    public string Site { get; set; }
    // the address of the page the script ran on, which is the page in the browser even while a new one is loading
    public string Href { get; set; }
}

// -- Where a price you showed was found on the page ---------------------------

class Spot
{
    public string Css { get; set; }
    public int Index { get; set; }
    public int Decimals { get; set; }
    public string Text { get; set; }
}

// -- Everything kept between runs ---------------------------------------------

class PriceWatcherSettings
{
    public string Every { get; set; } = "Every 6 hours";
    // the time for Every day at, or the cron for A cron
    public string At { get; set; } = "8:00";
    public string RunAt { get; set; } = "Never";
    public bool AlertOnRise { get; set; } = false;
    public bool Balloon { get; set; } = true;
    public string WebhookVariable { get; set; } = string.Empty;
    public string SmtpHost { get; set; } = string.Empty;
    public string SmtpPort { get; set; } = "587";
    public string MailUser { get; set; } = string.Empty;
    public string PasswordVariable { get; set; } = string.Empty;
    public string MailTo { get; set; } = string.Empty;
    public string ReportFormat { get; set; } = "xlsx";
    public string ReportFolder { get; set; } = string.Empty;
}

static class Program
{
    static readonly string settingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pricewatcher.yaml");
    static readonly string itemsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pricewatcher-items.json");
    static readonly string reportsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");

    // The browser's profile, beside the exe: the stores' sign-ins, cookies and chosen locations, shared by the browser
    // you shop in and the one the checks use
    static readonly string profileFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "browser-profile");

    // where Open Browser starts when no address is given
    const string startPage = "https://www.google.com";

    // the formats the report saves in, as the combo lists them
    static readonly string[] reportFormats = { "xlsx", "csv", "json", "yaml", "xml", "html" };

    static readonly RunAt[] runAts = { RunAt.Never, RunAt.Logon };

    // How often to check, as the combo lists it, and the hours between checks for each; 0 is a check by a cron
    const string dailyAt = "Every day at";
    const string byCron = "A cron";
    static readonly string[] everies = { "Every hour", "Every 2 hours", "Every 3 hours", "Every 4 hours", "Every 6 hours", "Every 12 hours", dailyAt, byCron };
    static readonly int[] hoursOf = { 1, 2, 3, 4, 6, 12, 0, 0 };

    // The statuses. The last three are problems: the price kept is the last one read
    const string watching = "Watching";
    const string down = "Down";
    const string up = "Up";
    const string outOfStock = "Out of stock";
    const string notFound = "Price not found";
    const string blocked = "Blocked";
    const string unreachable = "Unreachable";
    static readonly string[] problems = { notFound, blocked, unreachable };

    // Reads the product the page shows, as nine fields split by tabs: name, price, currency, stock, where the price
    // came from, the words of a robot check, the biggest price near the top, the store's name and the page's own
    // address. The price comes from schema.org product data first, then the price meta tags and microdata
    const string readScript = @"
var out = { name: '', price: '', currency: '', stock: '', source: '', blocked: '', guess: '', site: '' };
function first(v) { return Array.isArray(v) ? v[0] : v; }
function empty(v) { return undefined === v || null === v || '' === v; }
function priceOf(o) {
  if (!o || 'object' !== typeof o) return null;
  var p = o.price;
  var spec = first(o.priceSpecification);
  if (empty(p)) p = o.lowPrice;
  if (empty(p) && spec) p = spec.price;
  if (empty(p)) return o.offers ? priceOf(first(o.offers)) : null;
  return { price: String(p), currency: String(o.priceCurrency || (spec && spec.priceCurrency) || ''), stock: String(o.availability || '').split('/').pop() };
}
function visit(node, depth) {
  if (out.price || !node || 'object' !== typeof node || 12 < depth) return;
  if (Array.isArray(node)) { for (var i = 0; i < node.length; i++) visit(node[i], depth + 1); return; }
  var type = [].concat(node['@type'] || []).join(' ');
  if (/Product/i.test(type) && !out.name && node.name) out.name = String(node.name);
  if (/Product/i.test(type) && node.offers) {
    var offers = [].concat(node.offers);
    for (var j = 0; j < offers.length && !out.price; j++) {
      var found = priceOf(offers[j]);
      if (found) { out.price = found.price; out.currency = found.currency; out.stock = found.stock; if (node.name) out.name = String(node.name); out.source = 'the store\'s product data'; }
    }
  }
  for (var k in node) if (node[k] && 'object' === typeof node[k]) visit(node[k], depth + 1);
}
var scripts = document.getElementsByTagName('script');
for (var b = 0; b < scripts.length; b++) {
  if ('application/ld+json' !== (scripts[b].getAttribute('type') || '').toLowerCase()) continue;
  try { visit(JSON.parse(scripts[b].textContent), 0); } catch (e) { }
}
function meta(names) {
  var tags = document.getElementsByTagName('meta');
  for (var n = 0; n < names.length; n++)
    for (var t = 0; t < tags.length; t++)
      if ((names[n] === tags[t].getAttribute('property') || names[n] === tags[t].getAttribute('name')) && tags[t].content) return tags[t].content;
  return '';
}
if (!out.price) {
  var amount = meta(['product:price:amount', 'og:price:amount']);
  var item = document.querySelector('[itemprop=price]');
  var itemCurrency = document.querySelector('[itemprop=priceCurrency]');
  if (amount) { out.price = amount; out.currency = meta(['product:price:currency', 'og:price:currency']); out.source = 'the store\'s price tags'; }
  else if (item) { out.price = item.getAttribute('content') || item.textContent.trim(); out.currency = itemCurrency ? (itemCurrency.getAttribute('content') || itemCurrency.textContent.trim()) : ''; out.source = 'the store\'s price tags'; }
}
if (!out.name) out.name = meta(['og:title']) || document.title;
out.site = meta(['og:site_name']);
var seen = document.title + ' ' + (document.body ? document.body.innerText.slice(0, 3000) : '');
var wall = seen.match(/robot or human|press (and|&) hold|are you a (human|robot)|access denied|enter the characters you see|verify you are (a )?human|pardon our interruption|just a moment\.\.\.|unusual traffic|checking your browser/i);
out.blocked = wall ? wall[0] : '';
var size = 0;
var all = document.body ? document.body.getElementsByTagName('*') : [];
for (var g = 0; g < all.length; g++) {
  var el = all[g];
  var text = (el.textContent || '').replace(/\s+/g, '');
  if (12 < text.length || !/^\$(\d{1,3}(,\d{3})+|\d+)(\.\d{2})?$/.test(text) || /^(SCRIPT|STYLE|NOSCRIPT|OPTION)$/.test(el.tagName)) continue;
  if (-1 === text.indexOf('.') && 0 < el.children.length) continue;
  if (-1 === text.indexOf('.') && el.nextElementSibling && /^\d{2}$/.test(el.nextElementSibling.textContent.replace(/\s+/g, ''))) continue;
  var inner = true;
  for (var c = 0; c < el.children.length; c++) if (el.children[c].textContent.replace(/\s+/g, '') === text) inner = false;
  if (!inner) continue;
  var box = el.getBoundingClientRect();
  var style = getComputedStyle(el);
  if (0 === box.width || 0 === box.height || 'hidden' === style.visibility || 1600 < box.top + window.scrollY || 0 > box.right || window.innerWidth < box.left) continue;
  if (/line-through/.test(style.textDecorationLine) || el.closest('s, del, strike, a')) continue;
  var px = parseFloat(style.fontSize) || 0;
  if (px > size) { size = px; out.guess = text; }
}
return [out.name, out.price, out.currency, out.stock, out.source, out.blocked, out.guess, out.site, location.href].map(function (v) { return String(v).replace(/[\t\r\n]+/g, ' ').trim(); }).join('\t');
";

    static PriceWatcherSettings settings { get; set; } = new PriceWatcherSettings();

    // every item watched, in the order added
    static List<ItemRow> items { get; set; } = new List<ItemRow>();

    // the items as the list shows them, so a picked row finds its item
    static List<ItemRow> shown { get; set; } = new List<ItemRow>();

    // One browser at a time: a check, Open Browser, Watch This Page and Close Browser each take it, since the browser
    // you shop in and the checks share one profile
    static readonly object browserGate = new object();

    // the browser you shop in, from Open Browser until Close Browser
    static IBrowser shopping;

    // the address of the item Show Price Again opened, so the item it adds replaces that one
    static volatile string reshowing;

    // the mail object is told the Alerts tab's settings before each send
    static readonly object mailLock = new object();
    static IGPALMail mail;

    static IGPALSchedule schedule;

    // set by Start Watching, cleared by Stop; read by the checks on their own threads
    static volatile bool scheduleRunning;

    // how often the running schedule checks, as the Items tab says it; kept from Start, since the form can change after
    static string watchingHow = string.Empty;

    // set by Stop; a check looks at it before each item
    static volatile bool stopRequested;

    // the item the last balloon was about, opened when the balloon is clicked
    static string lastAlertUrl;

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
        .WithText("PriceWatcher")
        .WithItem(checkNowItem)
        .WithSeparator()
        .WithItem(exitItem)
        .WithCallback((s, e) => OpenUrl(lastAlertUrl))
        .ForEvent(ControlEventType.BalloonClick)
        .WithBalloonTitle("PriceWatcher")
        .ToGPALObject();

    // -- Tabs -----------------------------------------------------------------

    static GPALTab watchTab = GPAL.Tab.WithName("watchTab").WithText("Watch").ToGPALObject();
    static GPALTab itemsTab = GPAL.Tab.WithName("itemsTab").WithText("Items").ToGPALObject();
    static GPALTab alertsTab = GPAL.Tab.WithName("alertsTab").WithText("Alerts").ToGPALObject();
    static GPALTab howToTab = GPAL.Tab.WithName("howToTab").WithText("How To").ToGPALObject();

    // -- Watch: adding an item ------------------------------------------------

    static GPALInput urlInput = GPAL.Input
        .WithPlaceholder("Paste a product's address, or leave this empty and search for it in the browser")
        .WithName("url")
        .ToGPALObject();

    static GPALButton openBrowserBtn = GPAL.Button
        .WithName("openBrowser")
        .WithText("🌐 Open Browser")
        .WithCallbackOffUIThread<EventHandler>((s, e) => OpenBrowser(TextOf(urlInput), null))
        .ToGPALObject();

    static GPALInput priceInput = GPAL.Input
        .WithPlaceholder("Only when asked: the price as the page shows it, such as $24.99")
        .WithName("price")
        .WithToolTip("Leave this empty and PriceWatcher reads the price the store publishes. Type the price you see when the store publishes none, or when the one it publishes is not the one you pay, such as a member price")
        .ToGPALObject();

    static GPALInput targetInput = GPAL.Input
        .WithPlaceholder("Optional: alert when the price is at or under this")
        .WithName("target")
        .ToGPALObject();

    static GPALButton watchBtn = GPAL.Button
        .WithName("watchPage")
        .WithText("👁 Watch This Page")
        .WithCallbackOffUIThread<EventHandler>(OnWatch)
        .ToGPALObject();

    // how many items are on the list, under Watch This Page
    static GPALLabel watchCountLabel = (GPALLabel)GPAL.LabelFor("No items yet. Watch This Page adds the product the browser shows.");

    // the browser a check has open, so Exit can close it if the check does not end
    static IBrowser checkBrowser;

    // the last message in full, which the status bar cuts at the window's edge
    static GPALTextArea messageArea = (GPALTextArea)GPAL.TextArea
        .WithReadOnly(true)
        .WithHeight(64)
        .WithName("message");

    static GPALButton closeBrowserBtn = GPAL.Button
        .WithName("closeBrowser")
        .WithText("✖ Close Browser")
        .WithCallbackOffUIThread<EventHandler>(OnCloseBrowser)
        .ToGPALObject();

    // -- Watch: checking ------------------------------------------------------

    static GPALComboBox everyCombo = GPAL.ComboBox
        .WithItems(everies)
        .WithSelectedIndex(4)
        .WithName("every")
        .WithCallback<EventHandler>(OnEveryChanged)
        .ToGPALObject();

    // greyed out for the every-so-many-hours choices, which do not use it
    static GPALInput atInput = GPAL.Input
        .WithEnabled(false)
        .WithName("at")
        .WithToolTip("For Every day at: the time, in this computer's time, such as 8:00 or 18:30. For A cron: minute, hour, day of the month, month and day of the week, such as 0 8,20 * * *. The other choices do not use it")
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
        .WithItems("Never", "Logon")
        .WithSelectedIndex(0)
        .WithName("runAt")
        .WithToolTip("Logon: Windows starts PriceWatcher 30 seconds after you log on, in the tray, watching. Never: removes it")
        .ToGPALObject();

    static GPALButton runAtBtn = GPAL.Button
        .WithName("setRunAt")
        .WithText("🖥 Set Start With Windows")
        .WithCallback<EventHandler>(OnSetRunAt)
        .ToGPALObject();

    // -- Items ----------------------------------------------------------------

    // whether the schedule is running, how often, and when the next check is
    static GPALLabel watchStateLabel = (GPALLabel)GPAL.LabelFor("Not watching. Start Watching is on the Watch tab.");

    static GPALButton checkNowItemsBtn = GPAL.Button
        .WithName("checkNowItems")
        .WithText("🔎 Check Now")
        .WithCallbackOffUIThread<EventHandler>((s, e) => CheckNow())
        .ToGPALObject();

    // every item, in the order added; pick one to read all of it below, double-click to open it in PriceWatcher's
    // browser, as Show Price Again does
    static GPALListView itemsList = (GPALListView)GPAL.ListView
        .WithColumns("Item", "Store", "Price", "Was", "Lowest", "Status")
        .WithColumnWidth(260, 100, 75, 75, 75, -2)
        .WithView(ListViewMode.Details)
        .WithFullRowSelect(true)
        .WithHeight(150)
        .WithName("items")
        .WithCallback<EventHandler>(OnItemSelected)
        .WithCallbackOffUIThread<EventHandler>(OnShowAgain).ForEvent(ControlEventType.DoubleClick);

    static GPALTextArea detailArea = (GPALTextArea)GPAL.TextArea
        .WithReadOnly(true)
        .WithName("detail");

    static GPALInput itemTargetInput = GPAL.Input
        .WithPlaceholder("empty for no target")
        .WithName("itemTarget")
        .ToGPALObject();

    static GPALButton setTargetBtn = GPAL.Button
        .WithName("setTarget")
        .WithText("🎯 Set Target")
        .WithCallback<EventHandler>(OnSetTarget)
        .ToGPALObject();

    static GPALButton showAgainBtn = GPAL.Button
        .WithName("showAgain")
        .WithText("🔁 Show Price Again")
        .WithCallbackOffUIThread<EventHandler>(OnShowAgain)
        .ToGPALObject();

    static GPALButton removeBtn = GPAL.Button
        .WithName("remove")
        .WithText("🗑 Remove")
        .WithCallback<EventHandler>(OnRemove)
        .ToGPALObject();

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
        .WithText("Show a balloon from the tray icon; click it to open the item it names first")
        .ToGPALObject();

    static GPALCheckbox alertOnRiseCheck = (GPALCheckbox)GPAL.Checkbox
        .WithName("alertOnRise")
        .WithText("Alert when a price goes up too, not only when it drops")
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
        .WithPlaceholder("such as PRICEWATCHER_MAIL_PASSWORD")
        .WithName("passwordVariable")
        .WithToolTip("The name of an environment variable holding the mail password, so it is never in the settings file and is there when Windows starts PriceWatcher by itself")
        .ToGPALObject();

    static GPALInput mailToInput = GPAL.Input
        .WithPlaceholder("where the alerts go")
        .WithName("mailTo")
        .ToGPALObject();

    // An environment variable set from here: the name, and its value, shown as dots
    static GPALInput envNameInput = GPAL.Input
        .WithPlaceholder("such as GPAL_SLACK_WEBHOOK")
        .WithName("envName")
        .ToGPALObject();

    static GPALInput envValueInput = (GPALInput)GPAL.Input
        .IsPassword
        .WithPlaceholder("the webhook address or the password")
        .WithName("envValue");

    static GPALButton setEnvBtn = GPAL.Button
        .WithName("setEnv")
        .WithText("🔑 Set Environment Variable")
        .WithCallbackOffUIThread<EventHandler>(OnSetEnvironmentVariable)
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

    // how to use the bot and what the statuses mean, so it explains itself
    static readonly string[] instructions =
    {
        "PriceWatcher watches the prices of the products you pick, at whatever store sells them,",
        "and tells you when one drops, reaches the price you want, or comes back in stock.",
        "",
        "Adding an item",
        "",
        "1.  Press Open Browser. A browser opens that PriceWatcher drives. Paste a product's",
        "    address in the box first to start there, or leave it empty and search for the",
        "    product the way you always do.",
        "",
        "2.  Get the page to show the price you would pay: pick the size or color, choose",
        "    your store or delivery address, and sign in if the store shows members their own",
        "    prices. The browser keeps these for the checks, in the browser-profile folder",
        "    beside PriceWatcher.",
        "",
        "3.  Press Watch This Page and the product goes on the list. Many stores publish each",
        "    product's price for search engines, and PriceWatcher reads that. When a store",
        "    publishes none, PriceWatcher watches the price in the biggest type near the top of",
        "    the page, where it shows. Under the button it says how many items are on the",
        "    list, and the box below says what was added, or updated when the page was on",
        "    the list already.",
        "",
        "    When the price it took is not the one you pay, such as a member or sale price,",
        "    type the price you see and press Watch This Page again. It finds what you typed",
        "    on the page, remembers where it is, and updates the item.",
        "",
        "4.  Alert at or under is optional: a price you would buy at. An item alerts once",
        "    when its price comes down to it from above.",
        "",
        "5.  Go to the next product and do it again, then press Close Browser. The checks",
        "    are skipped while the browser is open, since they use the same profile.",
        "",
        "",
        "Checking",
        "",
        "6.  Check: every 1 to 12 hours, every day at a time you give, such as 8:00, or by a",
        "    cron. Prices seldom move by the hour, and fewer visits keep a store from taking",
        "    PriceWatcher for a robot, so every 6 hours is plenty.",
        "",
        "7.  Press Start Watching. With PriceWatcher's browser open, it asks you to finish in",
        "    it and closes it, since each check opens it out of sight with the same sign-ins.",
        "    Then it goes to the tray, checks at once and then on the schedule. Check Now",
        "    checks at once, watching or not. Each check opens the browser on a hidden",
        "    desktop, reads every item and closes it, so nothing opens on your screen.",
        "",
        "8.  Minimize PriceWatcher and it goes to the tray. Double-click the icon to bring it",
        "    back; right-click it to check now or exit. Start with Windows: Logon starts",
        "    PriceWatcher in the tray when you log on, and it starts watching by itself.",
        "",
        "",
        "What the statuses mean",
        "",
        "    Watching          The price is the one it had when you added it.",
        "    Down, Up          The price moved, from the Was column to the Price column.",
        "    Out of stock      The store's data says so. The price is still read.",
        "    Price not found   The page no longer has the price where it was. The store may",
        "                      have changed its page: pick the item and press Show Price Again.",
        "    Blocked           The store showed a page asking whether you are a person. Pick",
        "                      the item, press Show Price Again and answer it in the browser.",
        "    Unreachable       The page did not load.",
        "",
        "    The Price column keeps the last price read while an item has a problem.",
        "",
        "",
        "Alerts",
        "",
        "    A price that drops, reaches your target, goes out of stock or comes back in",
        "    stock alerts, and so does an item that starts to have a problem. Alert when a",
        "    price goes up too adds rises. The Alerts tab sends them as a balloon from the",
        "    tray icon, to a webhook (Slack, Teams, Discord, Google Chat, Telegram, ntfy) and",
        "    by mail. The webhook and the mail password are read from environment variables",
        "    you name, so neither is ever saved or shown. Send Test Alert tries them all.",
        "",
        "    Set Environment Variable, at the bottom of the Alerts tab, puts a name and value",
        "    in your Windows user environment variables, where Windows keeps them for every",
        "    program you start, and PriceWatcher uses it at once. PriceWatcher does not save",
        "    the value. Set a name with the value empty to remove it.",
        "",
        "",
        "The Items tab",
        "",
        "    Every item with its price, the price before the last change and the lowest it",
        "    has been. Pick one to read all of it, with every price it has had. Double-click",
        "    it, or press Show Price Again, to open it in PriceWatcher's browser, where Watch",
        "    This Page updates it. Set Target changes its alert price, Remove",
        "    stops watching it, and Save Report writes the list as xlsx, csv, json, yaml,",
        "    xml or html.",
        "",
        "",
        "Be a good guest",
        "",
        "    A store's terms may not allow automated visits. Some, Amazon among them, say so,",
        "    and some ask whether you are a person when they see a browser driven by a",
        "    program. Watch the items you mean to buy, check them a few times a day, and",
        "    read the store's terms.",
    };

    static GPALTextArea instructionArea = (GPALTextArea)GPAL.TextArea
        .WithReadOnly(true)
        .WithName("instructions");

    // -- About ----------------------------------------------------------------

    static GPALLabel aboutText = (GPALLabel)GPAL.LabelFor(
        "PriceWatcher, a GPAL Bot of the Week.\n\n" +
        "Watches the prices of the products you pick, at\n" +
        "whatever store sells them, and alerts you from\n" +
        "the tray, a webhook or mail when one drops.\n\n" +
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

    // -- Layout ---------------------------------------------------------------

    // Each band is a splitter of fixed height with its halves side by side. A splitter given no height takes the tab's
    // spare height, so the bands would spread apart

    // a band of one button a side, and a band of a label over a box a side
    const int ButtonRowHeight = 27;
    const int LabeledBoxHeight = 45;

    // open and close the browser you shop in
    static GPALSplitter browserPane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(openBrowserBtn)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(closeBrowserBtn)
        .WithHeight(ButtonRowHeight)
        .WithName("browserPane")
        .ToGPALObject();

    // the price you see on the left, the price you want on the right
    static GPALSplitter pricePane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(GPAL.LabelFor("The price you see (only when asked):"))
        .WithFormControl(priceInput)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(GPAL.LabelFor("Alert at or under (optional):"))
        .WithFormControl(targetInput)
        .WithHeight(LabeledBoxHeight)
        .WithName("pricePane")
        .ToGPALObject();

    // how often on the left, the time or cron on the right
    static GPALSplitter schedulePane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(GPAL.LabelFor("Check:"))
        .WithFormControl(everyCombo)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(GPAL.LabelFor("At (a time, or a cron):"))
        .WithFormControl(atInput)
        .WithHeight(LabeledBoxHeight)
        .WithName("schedulePane")
        .ToGPALObject();

    // starting and checking on the left, stopping and About on the right
    static GPALSplitter watchingPane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(startBtn)
        .WithFormControl(checkNowBtn)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(stopBtn)
        .WithFormControl(aboutBtn)
        .WithHeight(2 * ButtonRowHeight)
        .WithName("watchingPane")
        .ToGPALObject();

    // the start choice on the left, the button that sets it on the right
    static GPALSplitter runAtPane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(runAtCombo)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(runAtBtn)
        .WithHeight(ButtonRowHeight)
        .WithName("runAtPane")
        .ToGPALObject();

    // the schedule on the left, Check Now on the right
    static GPALSplitter watchStatePane = (GPALSplitter)GPAL.Splitter.HSplit(0.7)
        .WithFormControl(watchStateLabel)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(checkNowItemsBtn)
        .WithHeight(ButtonRowHeight)
        .WithName("watchStatePane")
        .ToGPALObject();

    // the picked item's alert price on the left, the button that sets it on the right
    static GPALSplitter targetPane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(itemTargetInput)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(setTargetBtn)
        .WithHeight(ButtonRowHeight)
        .WithName("targetPane")
        .ToGPALObject();

    // what can be done to the picked item
    static GPALSplitter itemPane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(showAgainBtn)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(removeBtn)
        .WithHeight(ButtonRowHeight)
        .WithName("itemPane")
        .ToGPALObject();

    // the report's format on the left, its folder on the right
    static GPALSplitter reportPane = (GPALSplitter)GPAL.Splitter.HSplit(0.3)
        .WithFormControl(GPAL.LabelFor("Save the list as:"))
        .WithFormControl(formatCombo)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(GPAL.LabelFor("into:"))
        .WithFormControl(reportFolderSelector)
        .WithHeight(LabeledBoxHeight)
        .WithName("reportPane")
        .ToGPALObject();

    // the variable's name on the left, its value on the right
    static GPALSplitter envPane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(GPAL.LabelFor("Name:"))
        .WithFormControl(envNameInput)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(GPAL.LabelFor("Value:"))
        .WithFormControl(envValueInput)
        .WithHeight(LabeledBoxHeight)
        .WithName("envPane")
        .ToGPALObject();

    // the mail server on the left, its port on the right
    static GPALSplitter serverPane = (GPALSplitter)GPAL.Splitter.HSplit(0.7)
        .WithFormControl(GPAL.LabelFor("Mail: SMTP server:"))
        .WithFormControl(smtpHostInput)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(GPAL.LabelFor("Port:"))
        .WithFormControl(smtpPortInput)
        .WithHeight(LabeledBoxHeight)
        .WithName("serverPane")
        .ToGPALObject();

    // who the mail is from on the left, who it goes to on the right
    static GPALSplitter mailPane = (GPALSplitter)GPAL.Splitter.HSplit(0.5)
        .WithFormControl(GPAL.LabelFor("Account:"))
        .WithFormControl(mailUserInput)
        .WithFormControl(GPAL.SplitRight)
        .WithFormControl(GPAL.LabelFor("Send alerts to:"))
        .WithFormControl(mailToInput)
        .WithHeight(LabeledBoxHeight)
        .WithName("mailPane")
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
            .WithTitle("PriceWatcher  |  A GPAL Bot of the Week")
            .WithWidth(780)
            .WithHeight(680)
            .WithTop(10)
            .WithMinimizeToTray(tray)

            .WithFormControl(watchTab)
            .WithFormControl(GPAL.LabelFor("Add an item: open the browser, go to the product, then Watch This Page."))
            .WithFormControl(GPAL.LabelFor("Product address (optional):"))
            .WithFormControl(urlInput)
            .WithFormControl(browserPane)
            .WithFormControl(pricePane)
            .WithFormControl(watchBtn)
            .WithFormControl(watchCountLabel)
            .WithFormControl(messageArea)
            .WithFormControl(GPAL.SpacerFor(12))
            .WithFormControl(schedulePane)
            .WithFormControl(watchingPane)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(GPAL.LabelFor($"Start with Windows (this run was started by [{GPAL.StartedAt}]; Never means by hand):"))
            .WithFormControl(runAtPane)

            .WithFormControl(itemsTab)
            .WithFormControl(watchStatePane)
            .WithFormControl(GPAL.LabelFor("Every item. Pick one to read all of it; double-click it to open it in PriceWatcher's browser:"))
            .WithFormControl(itemsList)
            .WithFormControl(detailArea)
            .WithFormControl(GPAL.LabelFor("Alert at or under:"))
            .WithFormControl(targetPane)
            .WithFormControl(itemPane)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(reportPane)
            .WithFormControl(saveReportBtn)

            .WithFormControl(alertsTab)
            .WithFormControl(balloonCheck)
            .WithFormControl(alertOnRiseCheck)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(GPAL.LabelFor("Webhook: the environment variable that holds its address:"))
            .WithFormControl(webhookVariableInput)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(serverPane)
            .WithFormControl(mailPane)
            .WithFormControl(GPAL.LabelFor("The environment variable that holds the mail password:"))
            .WithFormControl(passwordVariableInput)
            .WithFormControl(GPAL.SpacerFor(8))
            .WithFormControl(testAlertBtn)
            .WithFormControl(GPAL.SpacerFor(16))
            .WithFormControl(GPAL.LabelFor("Set an environment variable, such as the webhook address or the mail password:"))
            .WithFormControl(envPane)
            .WithFormControl(setEnvBtn)
            .WithFormControl(GPAL.LabelFor("PriceWatcher does not save the value. Set puts it only in your Windows user environment"))
            .WithFormControl(GPAL.LabelFor("variables, where Windows keeps it. To remove one, Set its name with the value empty."))

            .WithFormControl(howToTab)
            .WithFormControl(instructionArea)

            .WithFormControl(statusBar)
            .ToGPALObject();

        LoadSettings();

        instructionArea.Text = string.Join(Environment.NewLine, instructions);

        // Started by Windows, it watches by itself. The first check waits for the first time the schedule names, since
        // the form is not up yet
        if (RunAt.Never != GPAL.StartedAt)
            StartWatching(false);

        form.ShowDialog();

        // A check still running stops with the form, and both browsers close with it. A check or Watch This Page
        // that does not let go of the browser within 30 seconds is not waited for, so Exit never leaves a browser open
        stopRequested = true;
        schedule?.Stop();

        bool held = Monitor.TryEnter(browserGate, 30_000);

        try
        {
            shopping?.Close();
            shopping = null;
            checkBrowser?.Close();
            checkBrowser = null;
        }
        finally
        {
            if (true == held)
                Monitor.Exit(browserGate);
        }
    }

    // -- Settings load and save -----------------------------------------------

    static void LoadSettings()
    {
        if (true == File.Exists(settingsFile))
        {
            PriceWatcherSettings loaded = new PriceWatcherSettings();

            GPAL.Converter
                .WithInput((GPALFile)settingsFile)
                .SaveTo(ref loaded);

            // an empty file loads as no settings at all, and a key left blank as null; both mean empty here
            loaded = loaded ?? new PriceWatcherSettings();
            loaded.Every = loaded.Every ?? string.Empty;
            loaded.At = loaded.At ?? string.Empty;
            loaded.RunAt = loaded.RunAt ?? string.Empty;
            loaded.WebhookVariable = loaded.WebhookVariable ?? string.Empty;
            loaded.SmtpHost = loaded.SmtpHost ?? string.Empty;
            loaded.SmtpPort = loaded.SmtpPort ?? string.Empty;
            loaded.MailUser = loaded.MailUser ?? string.Empty;
            loaded.PasswordVariable = loaded.PasswordVariable ?? string.Empty;
            loaded.MailTo = loaded.MailTo ?? string.Empty;
            loaded.ReportFormat = loaded.ReportFormat ?? string.Empty;
            loaded.ReportFolder = loaded.ReportFolder ?? string.Empty;

            settings = loaded;
        }

        if (true == File.Exists(itemsFile))
        {
            List<ItemRow> loaded = new List<ItemRow>();

            GPAL.Converter
                .WithInput((GPALFile)itemsFile)
                .SaveTo(ref loaded);

            // a field left blank loads as null, which means empty here; an item with no address is dropped, and an
            // address listed twice is kept once
            items = (loaded ?? new List<ItemRow>())
                .Where(row => false == string.IsNullOrEmpty(row?.Url))
                .Select(NullsToEmpty)
                .GroupBy(row => row.Url)
                .Select(group => group.First())
                .ToList();
        }

        everyCombo.SelectedIndex = 0 > Array.IndexOf(everies, settings.Every) ? 4 : Array.IndexOf(everies, settings.Every);
        atInput.Text = 0 == settings.At.Length ? "8:00" : settings.At;
        // the saved choice may be set before the form is up, when no change event reaches OnEveryChanged
        OnEveryChanged(null, EventArgs.Empty);
        runAtCombo.SelectedIndex = Math.Max(0, Array.FindIndex(runAts, runAt => runAt.ToString() == settings.RunAt));
        alertOnRiseCheck.Checked = settings.AlertOnRise;
        balloonCheck.Checked = settings.Balloon;
        webhookVariableInput.Text = settings.WebhookVariable;
        smtpHostInput.Text = settings.SmtpHost;
        smtpPortInput.Text = 0 == settings.SmtpPort.Length ? "587" : settings.SmtpPort;
        mailUserInput.Text = settings.MailUser;
        passwordVariableInput.Text = settings.PasswordVariable;
        mailToInput.Text = settings.MailTo;
        formatCombo.SelectedIndex = Math.Max(0, Array.IndexOf(reportFormats, settings.ReportFormat.ToLowerInvariant()));
        reportFolderSelector.SetPath(0 == settings.ReportFolder.Length ? reportsFolder : settings.ReportFolder);

        ShowItems();

        SetStatus(0 == items.Count
            ? "Add an item: Open Browser, go to the product, then Watch This Page."
            : $"[{items.Count}] items on the Items tab. Start Watching to carry on.");
    }

    // an item as read from the file, with every field that came back null made empty
    static ItemRow NullsToEmpty(ItemRow row)
    {
        ItemRow retVal = row.Copy();

        foreach (System.Reflection.PropertyInfo property in typeof(ItemRow).GetProperties().Where(property => typeof(string) == property.PropertyType))
            property.SetValue(retVal, property.GetValue(retVal) ?? string.Empty);

        return retVal;
    }

    // What the form says, into the settings, saved. The checks read the settings, never the form. The form is read
    // before the lock is taken: reading a control from a worker waits for the form's thread, which may be waiting on
    // the lock
    static void ReadForm()
    {
        PriceWatcherSettings typed = new PriceWatcherSettings
        {
            Every = everies[Math.Max(0, everyCombo.SelectedIndex)],
            At = TextOf(atInput),
            AlertOnRise = alertOnRiseCheck.Checked,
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
            settings.Every = typed.Every;
            settings.At = typed.At;
            settings.AlertOnRise = typed.AlertOnRise;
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

    static void SaveSettings()
    {
        lock (settings)
            GPAL.Converter
                .WithInput(settings)
                .SaveTo((GPALFile)settingsFile);
    }

    static void SaveItems()
    {
        lock (items)
            GPAL.Converter
                .WithInput(items)
                .SaveTo((GPALFile)itemsFile);
    }

    // -- Adding an item -------------------------------------------------------

    // The browser you shop in, opened at the address given, or the start page; open already, it goes there. Reshow is
    // the address of the item Show Price Again opened, or null from Open Browser
    static void OpenBrowser(string address, string reshow)
    {
        if (false == Monitor.TryEnter(browserGate))
            SetStatus("A check is running. Open Browser works when it ends.");
        else
        {
            try
            {
                string url = 0 == address.Length ? startPage
                    : true == address.Contains("://") ? address
                    : "https://" + address;

                // a browser whose window you closed is let go, and a new one opens
                if (null != shopping && false == shopping.IsAlive)
                {
                    shopping.Close();
                    shopping = null;
                }

                if (null == shopping)
                    shopping = GPAL.Browser
                        .WithBrowserType(BrowserType.Chrome)
                        .WithAutomationEngine(AutomationEngine.PuppeteerPort)
                        .WithUseStealth(StealthType.PatchDriver | StealthType.GoogleReferrer)
                        .WithProfileDataDirectory(profileFolder)
                        .WithWaitOnDocumentReady(20_000)
                        .WithWindowSize(new Rectangle(60, 40, 1280, 960))
                        .ToGPALObject();

                shopping.GoTo(url);

                // set only once the item's page is open, and cleared by Open Browser; WatchItem checks the page is still that product
                reshowing = reshow;

                SetStatus(null == reshow
                    ? "Go to the product in the browser: search, pick the size or color, sign in if the store needs it. Then press Watch This Page."
                    : "The item is open in the browser. Answer anything the store asks, then on the Watch tab press Watch This Page, with the price you see typed in if asked.");
            }
            finally
            {
                Monitor.Exit(browserGate);
            }
        }
    }

    static void OnCloseBrowser(object s, EventArgs e)
    {
        if (false == Monitor.TryEnter(browserGate))
            SetStatus("A check is running. Close Browser works when it ends.");
        else
        {
            try
            {
                shopping?.Close();
                shopping = null;
                reshowing = null;

                SetStatus("Browser closed. The checks open their own, out of sight, with the same sign-ins.");
            }
            finally
            {
                Monitor.Exit(browserGate);
            }
        }
    }

    static void OnWatch(object s, EventArgs e)
    {
        string typed = TextOf(priceInput);
        string target = TextOf(targetInput);

        // said at once, so the press is seen while the page is read
        SetStatus("Reading the page...");

        if (false == Monitor.TryEnter(browserGate))
            SetStatus("A check is running. Watch This Page works when it ends.");
        else
        {
            try
            {
                if (null == shopping || false == shopping.IsAlive)
                    SetStatus("Open Browser first, and go to the product.");
                else if (0 < typed.Length && null == PriceOf(typed, 0))
                    SetStatus($"The price you see, [{typed}], is not a price. Type it as the page shows it, such as $24.99, or leave it empty.");
                else if (0 < target.Length && null == PriceOf(target, 0))
                    SetStatus($"Alert at or under [{target}] is not a price. Give one such as 20 or 19.99, or leave it empty.");
                else
                    WatchPage(typed, target);
            }
            finally
            {
                Monitor.Exit(browserGate);
            }
        }
    }

    // The page in the browser you shop in, as an item. With no price typed, the price the store publishes; with none
    // published, the price in the biggest type near the top of the page, where it shows. With a price typed, the
    // element on the page that shows it
    static void WatchPage(string typed, string target)
    {
        PageRead page = ReadPage(shopping);
        // the address of the page that was read; the browser's CurrentUrl is where GPAL last went, not where your
        // clicks have taken it since. A #part names a place on the same page, so it is left off
        string url = page?.Href.Split('#')[0];

        if (null == page)
            SetStatus("The page could not be read. Let it finish loading, then press Watch This Page again.");
        else if (0 < page.Blocked.Length)
            SetStatus($"The store is asking whether you are a person ([{page.Blocked}]). Answer it in the browser, then press Watch This Page again.");
        else if (0 == typed.Length && null != PriceOf(page.Price, 0))
            WatchItem(RowOf(page, url, PriceOf(page.Price, 0).Value, null, target), $"read from {page.Source}. If that is not the price you pay, type the one you see and press Watch This Page again");
        else if (0 == typed.Length)
        {
            // no price in the store's data: the price in the biggest type near the top of the page is watched, where
            // it shows, and a wrong one is put right by typing the price you see
            Spot spot = 0 < page.Guess.Length ? FindOnPage(shopping, page.Guess) : null;

            if (null == spot)
                SetStatus($"[{page.Name}] has no price in the store's data. Type the price you see, as the page shows it, and press Watch This Page again.");
            else
                WatchItem(RowOf(page, url, PriceOf(spot.Text, spot.Decimals) ?? PriceOf(page.Guess, 0).Value, spot, target), "the price in the biggest type near the top of the page. If that is not the price you pay, type the one you see and press Watch This Page again");
        }
        else
        {
            Spot spot = FindOnPage(shopping, typed);

            if (null == spot)
                SetStatus($"[{typed}] is not on the page. Type the price as the page shows it, such as $24.99, once the page has loaded.");
            else
                WatchItem(RowOf(page, url, PriceOf(spot.Text, spot.Decimals) ?? PriceOf(typed, 0).Value, spot, target), "found where it shows on the page");
        }
    }

    // A new item from what the page showed
    static ItemRow RowOf(PageRead page, string url, decimal price, Spot spot, string target)
    {
        string now = NowText();
        string number = PriceText(price);
        string host = Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ? uri.Host : url;

        return new ItemRow
        {
            Name = 200 < page.Name.Length ? page.Name.Substring(0, 200) : page.Name,
            Store = 0 < page.Site.Length ? page.Site : Regex.Replace(host, "^www[0-9]*\\.", string.Empty),
            Url = url,
            Price = number,
            Lowest = number,
            Target = 0 == target.Length ? string.Empty : PriceText(PriceOf(target, 0).Value),
            Currency = page.Currency,
            Stock = page.Stock,
            Status = true == OutOfStock(page.Stock) ? outOfStock : watching,
            Summary = $"{Money(number, page.Currency)} when added",
            Source = null == spot ? page.Source : "where it shows on the page",
            Css = spot?.Css ?? string.Empty,
            CssIndex = spot?.Index.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Decimals = spot?.Decimals.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Added = now,
            Checked = now,
            Changed = now,
            History = $"{now} {number}",
        };
    }

    // The item on the list, or in place of the one with its address, else of the one Show Price Again opened. One
    // replaced keeps when it was added, and its target when none is given. One never checked since it was added is a
    // correction, so the price read then is dropped; otherwise its lowest price and its history are kept, and a price
    // that has not changed keeps when it last changed and the price before it
    static void WatchItem(ItemRow row, string how)
    {
        string reshown = reshowing;
        bool added;

        lock (items)
        {
            int at = items.FindIndex(item => item.Url == row.Url);

            // the item Show Price Again opened, when the page is still that product: the same site, and the same
            // address but for its query, or the same name
            if (0 > at)
                at = items.FindIndex(item => item.Url == reshown
                    && DomainOf(item.Url) == DomainOf(row.Url)
                    && (PathOf(item.Url) == PathOf(row.Url) || item.Name == row.Name));

            added = 0 > at;

            if (true == added)
                items.Add(row);
            else
            {
                ItemRow old = items[at];
                bool corrected = old.Checked == old.Added;

                row.Added = old.Added;
                row.Target = 0 == row.Target.Length ? old.Target : row.Target;

                if (false == corrected && old.Price == row.Price)
                {
                    row.Was = old.Was;
                    row.Changed = old.Changed;
                    row.History = old.History;
                    row.Lowest = old.Lowest;
                }
                else if (false == corrected)
                {
                    row.Was = old.Price;
                    row.History = $"{row.History}; {old.History}";
                    row.Lowest = PriceText(Math.Min(ParseDecimal(old.Lowest) ?? ParseDecimal(row.Price).Value, ParseDecimal(row.Price).Value));
                }

                if (watching == row.Status && 0 < row.Was.Length)
                    row.Status = ParseDecimal(row.Price) < ParseDecimal(row.Was) ? down : up;

                items[at] = row;
            }
        }

        reshowing = null;
        SaveItems();
        ShowItems();

        priceInput.Text = string.Empty;
        targetInput.Text = string.Empty;

        string targetText = 0 == row.Target.Length ? string.Empty : $", alert at or under [{Money(row.Target, row.Currency)}]";

        SetStatus((true == added
                ? $"Added [{row.Name}] at [{Money(row.Price, row.Currency)}]{targetText}: {how}."
                : $"Updated [{row.Name}], already on the list: now [{Money(row.Price, row.Currency)}]{targetText}: {how}.")
            + " Go to the next product, or Close Browser when you are done.");
    }

    // Where the price you typed shows on the page. The XPath matches the innermost element whose digits are the digits
    // you typed, whatever lies between them, so $49.99 is found when the page writes $49 and a raised 99. Only small
    // elements, short of text, are read for their digits, which keeps it quick on the biggest store pages, and none
    // inside a link, since a price in a link is another product's. Of the elements shown, the one in the tallest type
    // wins, as the product's own price is the biggest on its page. Null when it is not on the page, or GPAL could not
    // give the element a selector
    static Spot FindOnPage(IBrowser browser, string typed)
    {
        Spot retVal = null;
        string digits = new string(typed.Where(char.IsDigit).ToArray());
        string whole = new string(typed.Split('.')[0].Where(char.IsDigit).ToArray());
        string onlyDigits = "translate(normalize-space(.), translate(normalize-space(.), '0123456789', ''), '')";

        // typed with no cents it may show .00, and typed with .00 it may show none
        List<string> forms = new List<string> { digits };

        if (false == typed.Contains("."))
            forms.Add(digits + "00");
        else if (true == Regex.IsMatch(typed, @"\.0+\s*$"))
            forms.Add(whole);

        string match = string.Join(" or ", forms.Select(form => $"{onlyDigits} = '{form}'"));

        browser
            .WithSelector((Selector)GPAL.Selector
                .WithXPath($"//body//*[not(*/*/*/*)][40 > string-length(normalize-space(.))][not(self::script or self::style or self::noscript or ancestor::a)][({match}) and not(*[{match}])]")
                .WithSelectorName("the price you typed"))
            .GetElements(out List<GPALElement> found);

        GPALElement best = found
            .Where(element => true == element.Displayed && false == string.IsNullOrEmpty(element.Css))
            .OrderByDescending(element => element.BoundingRect?.Height ?? 0)
            .FirstOrDefault();

        if (null != best)
        {
            // the selector may match more than the one element, so which match it is is kept too
            browser
                .WithSelector((Selector)GPAL.Selector
                    .WithCSS(best.Css)
                    .WithSelectorName("where the price is"))
                .GetElements(out List<GPALElement> same);

            string text = best.Text ?? string.Empty;
            int shownDigits = text.Count(char.IsDigit);

            retVal = new Spot
            {
                Css = best.Css,
                Index = Math.Max(0, same.FindIndex(element => element.Location == best.Location)),
                Text = text,
                // with no point on the page, the digits past the dollars are cents
                Decimals = true == Regex.IsMatch(text, @"\d\s*\.\s*\d") ? 0 : Math.Max(0, shownDigits - whole.Length),
            };
        }

        return retVal;
    }

    // -- Watching -------------------------------------------------------------

    // The At box is used only by Every day at and A cron. A time becomes its daily cron when A cron is picked, and a
    // daily cron becomes its time when Every day at is picked
    static void OnEveryChanged(object s, EventArgs e)
    {
        string every = everies[Math.Max(0, everyCombo.SelectedIndex)];
        string at = TextOf(atInput);
        Match daily = Regex.Match(at, @"^([0-5]?\d)\s+(1?\d|2[0-3])\s+\*\s+\*\s+\*$");

        if (byCron == every && true == DateTime.TryParse(at, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out DateTime time))
            atInput.Text = $"{time.Minute} {time.Hour} * * *";
        else if (dailyAt == every && true == daily.Success)
            atInput.Text = $"{daily.Groups[2].Value}:{int.Parse(daily.Groups[1].Value, CultureInfo.InvariantCulture):00}";

        atInput.Enabled = dailyAt == every || byCron == every;
    }

    // Start Watching closes the browser you shop in, once you say you are done in it, since each check opens the
    // same profile out of sight; then it starts and goes to the tray, which says it is watching
    static void OnStart(object s, EventArgs e)
    {
        ReadForm();

        // what would stop watching from starting is said first, so the browser is never closed for nothing
        string problem = Unready(true);
        bool open = null != shopping && true == shopping.IsAlive;
        bool go = null == problem && (false == open || DialogResult.OK == MessageBox.Show(
            "Start Watching closes PriceWatcher's browser, since each check opens it out of sight with the same sign-ins." + Environment.NewLine + Environment.NewLine
                + "Finish what you are doing in it, then press OK.",
            "Start Watching", MessageBoxButtons.OKCancel, MessageBoxIcon.Information));

        if (null != problem)
            SetStatus(problem);
        else if (false == go)
            SetStatus("Not watching yet. Press Start Watching when you are done in the browser.");
        else
        {
            // a browser whose window you closed is let go here too, so it cannot hold up the start
            if (null != shopping)
                OnCloseBrowser(s, e);

            // Watch This Page or Open Browser still had the browser, so it could not be closed
            if (null != shopping)
                SetStatus("Watch This Page is still reading the page. Press Start Watching when it finishes.");
            else
            {
                StartWatching(true);

                if (true == scheduleRunning)
                    ((Control)s).FindForm().WindowState = FormWindowState.Minimized;
            }
        }
    }

    // The schedule, started: every so many hours, or by a cron for Every day at and A cron. With checkNow it checks at
    // once too
    static void StartWatching(bool checkNow)
    {
        string problem = Unready(true);
        int hours;
        string cron;

        lock (settings)
        {
            hours = HoursBetweenChecks(settings.Every);
            cron = CronFor(settings.Every, settings.At);
        }

        if (null != problem)
            SetStatus(problem);
        else
        {
            // a check still running from before a Stop carries on to its end, since the first check here is skipped while it runs
            stopRequested = false;
            schedule?.Stop();

            schedule = (0 < hours ? GPAL.Schedule.WithEvery(TimeSpan.FromHours(hours)) : GPAL.Schedule.WithCron(cron))
                .WithRunAtStart(checkNow)
                .WithCallback((s, e) => RunCheck(s))
                .ToGPALObject();

            // set before Start, since the first check can begin on its own thread before Start returns, and the
            // Items tab line it writes must say watching
            lock (settings)
                watchingHow = dailyAt == settings.Every ? $"every day at {settings.At}"
                    : byCron == settings.Every ? $"by the cron {settings.At}"
                    : settings.Every.ToLowerInvariant();
            scheduleRunning = true;

            schedule.Start();

            if (null == schedule.NextRun)
            {
                scheduleRunning = false;
                ShowWatching();
                SetStatus($"[{cron}] is not a cron PriceWatcher can use. Five fields: minute, hour, day of the month, month, day of the week, such as 0 8 * * *.");
            }
            else
            {
                startBtn.Enabled = false;
                stopBtn.Enabled = true;
                ShowWatching();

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
        scheduleRunning = false;
        ShowWatching();

        SetStatus("Stopped watching. A check already running ends before its next item.");
    }

    static void CheckNow()
    {
        ReadForm();

        string problem = Unready(false);

        if (null != problem)
            SetStatus(problem);
        else
            RunCheck(null);
    }

    // what is missing before a check can run, with the schedule too when one is to start, or null
    static string Unready(bool withSchedule)
    {
        string retVal = null;
        int count;

        lock (items)
            count = items.Count;

        lock (settings)
        {
            if (0 == count)
                retVal = "Add an item first: Open Browser, go to the product, then Watch This Page.";
            else if (true == withSchedule && 0 == HoursBetweenChecks(settings.Every) && null == CronFor(settings.Every, settings.At))
                retVal = dailyAt == settings.Every
                    ? $"Every day at [{settings.At}] is not a time. Give one such as 8:00 or 18:30."
                    : "A cron needs one in the At box: minute, hour, day of the month, month, day of the week, such as 0 8 * * *.";
        }

        return retVal;
    }

    // the hours between checks, or 0 when the checks go by a cron
    static int HoursBetweenChecks(string every) => 0 > Array.IndexOf(everies, every) ? 0 : hoursOf[Array.IndexOf(everies, every)];

    // The cron for Every day at, from its time, or for A cron, as given; null for the other choices, or when the time
    // is not one
    static string CronFor(string every, string at)
    {
        string retVal = null;

        if (dailyAt == every && true == DateTime.TryParse(at, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out DateTime time))
            retVal = $"{time.Minute} {time.Hour} * * *";
        else if (byCron == every && 0 < at.Length)
            retVal = at;

        return retVal;
    }

    // One check: every item's page, then one alert for every item that changed. The schedule, Check Now and the tray
    // all come here. A check is skipped while another runs or while the browser you shop in is open
    // From is the schedule that started the check, or null for Check Now. A check from a schedule since stopped does
    // not write the Items tab line, which belongs to the schedule running now
    static void RunCheck(object from)
    {
        bool current = null == from || ReferenceEquals(from, schedule);

        // the schedule has already moved on to the next check, which the Items tab shows while this one runs
        if (true == current)
            ShowWatching();

        if (false == Monitor.TryEnter(browserGate))
            SetStatus("A check is already running, or the browser is busy.");
        else
        {
            try
            {
                // a browser whose window you closed is let go, so the checks carry on without Close Browser
                if (null != shopping && false == shopping.IsAlive)
                {
                    shopping.Close();
                    shopping = null;
                }

                if (null != shopping)
                    SetStatus($"Skipped the check at [{DateTime.Now:HH:mm}]: PriceWatcher's browser is open, and the checks use the same sign-ins. Press Close Browser when you are done in it.");
                else
                    CheckItems();
            }
            finally
            {
                Monitor.Exit(browserGate);
            }
        }

        // a skipped check has moved the next one on too
        if (true == current)
            ShowWatching();
    }

    static void CheckItems()
    {
        stopRequested = false;

        bool alertOnRise;
        List<ItemRow> before;
        List<ItemRow> found = new List<ItemRow>();
        List<Tuple<ItemRow, string>> changed = new List<Tuple<ItemRow, string>>();
        // the address of every page read this check
        List<string> seen = new List<string>();

        lock (settings)
            alertOnRise = settings.AlertOnRise;

        lock (items)
            before = items.ToList();

        // One browser for the whole check, on a hidden desktop: a real window, so the stores see a browser like
        // yours, on a desktop nobody is looking at, so nothing opens on your screen
        IBrowser browser = GPAL.Browser
            .WithBrowserType(BrowserType.Chrome)
            .WithAutomationEngine(AutomationEngine.PuppeteerPort)
            .WithUseStealth(StealthType.PatchDriver | StealthType.GoogleReferrer)
            .WithHiddenDesktop(true)
            .WithProfileDataDirectory(profileFolder)
            .WithWaitOnDocumentReady(20_000)
            .WithWindowSize(new Rectangle(0, 0, 1280, 960))
            .ToGPALObject();

        checkBrowser = browser;

        try
        {
            foreach (ItemRow was in before.TakeWhile(item => false == stopRequested))
            {
                SetStatus($"Checking [{found.Count + 1}] of [{before.Count}]: [{was.Name}]");

                ItemRow row = CheckItem(browser, was, seen);
                string why = WhyAlert(was, row, alertOnRise);

                found.Add(row);

                if (null != why)
                    changed.Add(Tuple.Create(row, why));
            }
        }
        finally
        {
            browser.Close();
            checkBrowser = null;
        }

        // What was read replaces each item, keeping the target as it is now, in case it was set during the check. An
        // item removed during the check stays removed, and one the check did not reach stays as it was
        Dictionary<string, ItemRow> byUrl = found.GroupBy(row => row.Url).ToDictionary(group => group.Key, group => group.First());

        lock (items)
            items = items
                .Select(item => true == byUrl.ContainsKey(item.Url) ? SetTarget(byUrl[item.Url], item.Target) : item)
                .ToList();

        SaveItems();
        ShowItems();

        List<string> problemsFound = new List<string>();

        if (0 < changed.Count)
            AlertChanges(changed, problemsFound);

        string next = null == schedule?.NextRun ? string.Empty : $" Next check at [{schedule.NextRun:ddd HH:mm}].";
        int downs = found.Count(row => down == row.Status && row.Changed == row.Checked);
        int troubled = found.Count(row => true == problems.Contains(row.Status));

        SetStatus((found.Count < before.Count ? "Stopped partway. " : string.Empty)
            + $"Checked [{found.Count}] items at [{DateTime.Now:HH:mm:ss}]: [{downs}] dropped, [{troubled}] with a problem; [{changed.Count}] alerted."
            + (0 < problemsFound.Count ? " " + string.Join(" ", problemsFound.Distinct()) : string.Empty)
            + next);

        tray.WithText($"PriceWatcher: [{found.Count}] items, [{downs}] dropped, last check [{DateTime.Now:HH:mm}]");
    }

    static ItemRow SetTarget(ItemRow row, string target)
    {
        row.Target = target;
        return row;
    }

    // What one item's page says now. A price that moved goes in its history; a problem keeps the last price read. Seen
    // is the address of every page read this check, and this page's is added to it
    static ItemRow CheckItem(IBrowser browser, ItemRow was, List<string> seen)
    {
        ItemRow retVal = was.Copy();

        retVal.Checked = NowText();

        // many stores write the price in after the page itself has loaded, so the read waits for it
        browser.GoTo(was.Url).WaitFor(4_000);

        // A page that did not open, or has not yet, leaves the last item's page in the browser, so a page from another
        // site, or one already read this check, counts as no page
        PageRead read = ReadPage(browser);
        PageRead page = null != read && DomainOf(read.Href) == DomainOf(was.Url) && false == seen.Contains(read.Href) ? read : null;

        if (null != read)
            seen.Add(read.Href);
        int decimals = int.TryParse(was.Decimals, out int places) ? places : 0;
        decimal? price = null == page || 0 < page.Blocked.Length ? null
            : 0 < was.Css.Length ? PriceOf(ShownText(browser, was), decimals)
            : PriceOf(page.Price, 0);

        if (null == page)
        {
            retVal.Status = unreachable;
            retVal.Summary = $"the page did not load; last read {Money(was.Price, was.Currency)}";
        }
        else if (0 < page.Blocked.Length)
        {
            retVal.Status = blocked;
            retVal.Summary = $"the store asked whether you are a person ([{page.Blocked}]); Show Price Again and answer it";
        }
        else if (null == price)
        {
            retVal.Status = notFound;
            retVal.Summary = 0 < was.Css.Length
                ? "the price is no longer where it showed on the page; Show Price Again"
                : "the store's data has no price now; Show Price Again";
        }
        else
        {
            string number = PriceText(price.Value);

            if (number != was.Price)
            {
                retVal.Was = was.Price;
                retVal.Price = number;
                retVal.Changed = retVal.Checked;
                retVal.History = string.Join("; ", new[] { $"{retVal.Checked} {number}" }.Concat(was.History.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries)).Take(50));
            }

            retVal.Lowest = PriceText(Math.Min(ParseDecimal(was.Lowest) ?? price.Value, price.Value));
            retVal.Stock = page.Stock;
            retVal.Currency = 0 < page.Currency.Length ? page.Currency : was.Currency;
            retVal.Status = true == OutOfStock(page.Stock) ? outOfStock
                : 0 == retVal.Was.Length ? watching
                : ParseDecimal(retVal.Price) < ParseDecimal(retVal.Was) ? down
                : up;
            retVal.Summary = Money(retVal.Price, retVal.Currency)
                + (0 == retVal.Was.Length ? string.Empty : $", {(down == retVal.Status || ParseDecimal(retVal.Price) < ParseDecimal(retVal.Was) ? "down" : "up")} from {Money(retVal.Was, retVal.Currency)}")
                + (retVal.Lowest == retVal.Price ? string.Empty : $", lowest {Money(retVal.Lowest, retVal.Currency)}")
                + (true == OutOfStock(page.Stock) ? ", out of stock" : string.Empty);
        }

        return retVal;
    }

    // The text of the element where the price showed, or null when it is gone
    static string ShownText(IBrowser browser, ItemRow item)
    {
        int index = int.TryParse(item.CssIndex, out int at) ? at : 0;

        browser
            .WithSelector((Selector)GPAL.Selector
                .WithCSS(item.Css)
                .WithSelectorName("where the price is"))
            .GetElements(out List<GPALElement> found);

        // a match that is no longer there is a lost price, never the next match's
        return index < found.Count ? found[index].Text : null;
    }

    // Why an item alerts after a check, or null when it does not
    static string WhyAlert(ItemRow was, ItemRow row, bool alertOnRise)
    {
        List<string> why = new List<string>();
        decimal? before = ParseDecimal(was.Price);
        decimal? now = ParseDecimal(row.Price);
        decimal? target = ParseDecimal(row.Target);

        if (true == problems.Contains(row.Status))
        {
            if (was.Status != row.Status)
                why.Add(row.Summary);
        }
        else
        {
            if (now < before)
                why.Add($"dropped from {Money(was.Price, row.Currency)} to {Money(row.Price, row.Currency)}");
            else if (now > before && true == alertOnRise)
                why.Add($"went up from {Money(was.Price, row.Currency)} to {Money(row.Price, row.Currency)}");

            if (null != target && now <= target && false == (before <= target))
                why.Add($"is at or under your target of {Money(row.Target, row.Currency)}");

            // by the stock last read, which a check with a problem keeps, so a problem between does not hide the change
            if (true == OutOfStock(row.Stock) && false == OutOfStock(was.Stock))
                why.Add("is out of stock");
            else if (true == OutOfStock(was.Stock) && false == OutOfStock(row.Stock))
                why.Add($"is back in stock at {Money(row.Price, row.Currency)}");
        }

        return 0 == why.Count ? null : string.Join(", ", why);
    }

    // -- Reading a page -------------------------------------------------------

    // What the page in the browser shows, or null when the script could not run on it, as on the browser's own page
    // for a site that did not load
    static PageRead ReadPage(IBrowser browser)
    {
        browser.ExecuteJavaScriptStr(readScript);

        string[] fields = (browser.JavaScriptResultStr ?? string.Empty).Split('\t');

        return 9 != fields.Length || true == fields[8].StartsWith("chrome-error:", StringComparison.OrdinalIgnoreCase)
            ? null
            : new PageRead
            {
                Name = fields[0],
                Price = fields[1],
                Currency = fields[2],
                Stock = fields[3],
                Source = fields[4],
                Blocked = fields[5],
                Guess = fields[6],
                Site = fields[7],
                Href = fields[8],
            };
    }

    // The first number in the text, as a price. With a point it is read as written; with none, the last digits are
    // the cents when the page wrote them small with no point, as decimals says. Null when the text has no number
    static decimal? PriceOf(string text, int decimals)
    {
        Match number = Regex.Match(Regex.Replace(text ?? string.Empty, @"\s+", string.Empty), @"\d[\d,]*(\.\d+)?");
        decimal? retVal = null;

        if (true == number.Success && true == decimal.TryParse(number.Value.Replace(",", string.Empty), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value))
            retVal = true == number.Value.Contains(".") ? value : value / (decimal)Math.Pow(10, decimals);

        return retVal;
    }

    // an address's host without its www, such as walmart.com, or empty when it is not an address
    static string DomainOf(string url) => true == Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out Uri uri)
        ? Regex.Replace(uri.Host.ToLowerInvariant(), "^www[0-9]*\\.", string.Empty)
        : string.Empty;

    // an address's path, without its query, or empty when it is not an address
    static string PathOf(string url) => true == Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out Uri uri) ? uri.AbsolutePath : string.Empty;

    static bool OutOfStock(string stock) => true == Regex.IsMatch(stock ?? string.Empty, "OutOfStock|SoldOut|Discontinued", RegexOptions.IgnoreCase);

    static decimal? ParseDecimal(string number) => true == decimal.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value) ? value : (decimal?)null;

    static string PriceText(decimal price) => price.ToString("0.00", CultureInfo.InvariantCulture);

    // a price as the list shows it: dollars with a $, any other currency after the number
    static string Money(string number, string currency) => null == ParseDecimal(number) ? string.Empty
        : true == string.IsNullOrEmpty(currency) || "USD" == currency.ToUpperInvariant() ? "$" + ParseDecimal(number).Value.ToString("#,0.00", CultureInfo.InvariantCulture)
        : $"{ParseDecimal(number).Value.ToString("#,0.00", CultureInfo.InvariantCulture)} {currency}";

    // A name short enough for an alert's headline, which the tray balloon, the webhook post and the mail subject show;
    // status messages and the mail's detail take the whole name
    static string ShortName(string name) => 60 < (name ?? string.Empty).Length ? name.Substring(0, 57) + "..." : name ?? string.Empty;

    static string NowText() => DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // -- Alerts ---------------------------------------------------------------

    // one line for an item, as a balloon, a webhook and a mail show it
    static string Headline(ItemRow row, string why) => $"{ShortName(row.Name)} {why}";

    // Every change one check found, as one balloon, one webhook post and one mail; what could not go out is a problem
    static void AlertChanges(List<Tuple<ItemRow, string>> changed, List<string> failed)
    {
        string headline = 1 == changed.Count
            ? Headline(changed[0].Item1, changed[0].Item2)
            : $"{changed.Count} prices changed: " + string.Join("; ", changed.Take(3).Select(change => $"{ShortName(change.Item1.Name)} {Money(change.Item1.Price, change.Item1.Currency)}")) + (3 < changed.Count ? " and more" : string.Empty);
        string list = string.Join(Environment.NewLine, changed.Take(20).Select(change => $"{Headline(change.Item1, change.Item2)}{Environment.NewLine}{change.Item1.Url}"))
            + (20 < changed.Count ? $"{Environment.NewLine}and {changed.Count - 20} more on the Items tab" : string.Empty);

        lastAlertUrl = changed[0].Item1.Url;

        SendAlert(headline, list, string.Join(Environment.NewLine + Environment.NewLine, changed.Select(change => Detail(change.Item1))), failed);
    }

    // The balloon, the webhook and the mail, each when the Alerts tab sets it up. Returns what it went out by; what
    // could not go out is added to failed
    static List<string> SendAlert(string headline, string list, string body, List<string> failed)
    {
        PriceWatcherSettings alerts;
        List<string> sent = new List<string>();

        lock (settings)
            alerts = new PriceWatcherSettings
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
                failed.Add($"Environment variable [{alerts.WebhookVariable}] is empty, so no webhook post was sent. Set it at the bottom of the Alerts tab.");
            else
            {
                int before = problemsHere;
                // Discord takes 2000 characters and Telegram 4096, so the post is the first lines, cut under 1900
                string post = $"PriceWatcher: {list}";

                GPAL.Notify
                    .WithWebhook(GPAL.CredentialsFor(CredentialServiceType.StaticKey).WithKeyFromEnv(alerts.WebhookVariable).ToGPALObject())
                    .Send(1900 < post.Length ? post.Substring(0, 0 < post.LastIndexOf(Environment.NewLine, 1850, StringComparison.Ordinal) ? post.LastIndexOf(Environment.NewLine, 1850, StringComparison.Ordinal) : 1850) + Environment.NewLine + "and more on the Items tab" : post);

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
                    .WithSubject("PriceWatcher: " + headline)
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

        lastAlertUrl = "https://gpal.sditx.com/docs/botw";

        List<string> failed = new List<string>();
        List<string> sent = SendAlert("Test alert: this is how a price change reaches you",
            "PriceWatcher test alert. A change comes like this, with a line for each item and its address." + Environment.NewLine + lastAlertUrl,
            "Sent by Send Test Alert on the Alerts tab.", failed);

        SetStatus((0 == sent.Count ? "No test alert went out." : $"Test alert sent at [{DateTime.Now:HH:mm:ss}] by [{string.Join(", ", sent)}].")
            + (0 < failed.Count ? " " + string.Join(" ", failed) : string.Empty)
            + (0 == sent.Count && 0 == failed.Count ? " Nothing is set up: check the balloon box, name a webhook variable, or fill in the mail." : string.Empty));
    }

    // -- Items tab ------------------------------------------------------------

    // The list, in the order added. No lock is held while the rows go in: adding a row from a worker waits for the
    // form's thread, which must not be waiting on the lock
    static void ShowItems()
    {
        List<ItemRow> rows;

        lock (items)
            rows = items.ToList();

        // swapped in first: the rows go in in order, so row i is always rows[i], even while the rest are still going in
        shown = rows;

        itemsList.ClearItems();

        foreach (ItemRow row in rows)
            itemsList.AddItem(row.Name, row.Store, Money(row.Price, row.Currency), Money(row.Was, row.Currency), Money(row.Lowest, row.Currency), row.Status);

        watchCountLabel.Text = 0 == rows.Count ? "No items yet. Watch This Page adds the product the browser shows."
            : 1 == rows.Count ? "1 item on the list. The Items tab shows it."
            : $"{rows.Count} items on the list. The Items tab shows them.";
    }

    // everything about an item, for the pane under the list and the mail
    static string Detail(ItemRow row)
    {
        StringBuilder detail = new StringBuilder();

        detail.AppendLine(row.Name);
        detail.AppendLine($"{row.Store}    {row.Status}    {row.Summary}");
        detail.AppendLine();
        detail.AppendLine($"Price:          {Money(row.Price, row.Currency)}" + (0 == row.Was.Length ? string.Empty : $", was {Money(row.Was, row.Currency)}") + $", lowest {Money(row.Lowest, row.Currency)}");
        detail.AppendLine($"Alert at:       {(0 == row.Target.Length ? "no target" : "at or under " + Money(row.Target, row.Currency))}");
        detail.AppendLine($"Stock:          {(0 == row.Stock.Length ? "the store's data does not say" : row.Stock)}");
        detail.AppendLine($"Read from:      {row.Source}");
        detail.AppendLine($"Added:          {row.Added}");
        detail.AppendLine($"Checked:        {row.Checked}");
        detail.AppendLine($"Price changed:  {row.Changed}");
        detail.AppendLine();
        detail.AppendLine("Every price it has had, newest first:");
        foreach (string price in row.History.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries))
            detail.AppendLine($"    {price.Substring(0, Math.Max(0, price.LastIndexOf(' ')))}    {Money(price.Substring(price.LastIndexOf(' ') + 1), row.Currency)}");
        detail.AppendLine();
        detail.AppendLine(row.Url);

        return detail.ToString();
    }

    static ItemRow SelectedItem()
    {
        int index = itemsList.SelectedIndex;
        List<ItemRow> rows = shown;

        return 0 <= index && index < rows.Count ? rows[index] : null;
    }

    static void OnItemSelected(object s, EventArgs e)
    {
        ItemRow row = SelectedItem();

        if (null != row)
        {
            detailArea.Text = Detail(row).Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            itemTargetInput.Text = row.Target;
        }
    }

    static void OnSetTarget(object s, EventArgs e)
    {
        ItemRow row = SelectedItem();
        string target = TextOf(itemTargetInput);

        if (null == row)
            SetStatus("Pick an item first.");
        else if (0 < target.Length && null == PriceOf(target, 0))
            SetStatus($"[{target}] is not a price. Give one such as 20 or 19.99, or leave it empty for no target.");
        else
        {
            lock (items)
                foreach (ItemRow item in items.Where(item => item.Url == row.Url))
                    item.Target = 0 == target.Length ? string.Empty : PriceText(PriceOf(target, 0).Value);

            SaveItems();
            ShowItems();

            SetStatus(0 == target.Length
                ? $"[{row.Name}] has no target now."
                : $"[{row.Name}] alerts when its price is at or under [{Money(PriceText(PriceOf(target, 0).Value), row.Currency)}].");
        }
    }

    // The item in the browser you shop in, so its price can be shown again; what Watch This Page adds replaces it
    static void OnShowAgain(object s, EventArgs e)
    {
        ItemRow row = SelectedItem();

        if (null == row)
            SetStatus("Pick an item first.");
        else
            OpenBrowser(row.Url, row.Url);
    }

    static void OnRemove(object s, EventArgs e)
    {
        ItemRow row = SelectedItem();

        if (null == row)
            SetStatus("Pick an item first.");
        else
        {
            lock (items)
                items = items.Where(item => item.Url != row.Url).ToList();

            SaveItems();
            ShowItems();
            detailArea.Text = string.Empty;

            SetStatus($"Stopped watching [{row.Name}].");
        }
    }

    // The name and value in your Windows user environment variables, where Windows keeps them, and in this run, so it
    // is used at once; an empty value removes the variable. The value is cleared from the box and saved nowhere
    static void OnSetEnvironmentVariable(object s, EventArgs e)
    {
        string name = TextOf(envNameInput);
        string value = envValueInput.Text ?? string.Empty;

        if (0 == name.Length || true == name.Contains("="))
            SetStatus("Give the environment variable a name, such as GPAL_SLACK_WEBHOOK, with no = in it.");
        else
        {
            try
            {
                // the user's setting tells every open window, which can take a few seconds
                Environment.SetEnvironmentVariable(name, 0 == value.Length ? null : value, EnvironmentVariableTarget.User);
                Environment.SetEnvironmentVariable(name, 0 == value.Length ? null : value, EnvironmentVariableTarget.Process);

                envValueInput.Text = string.Empty;

                SetStatus(0 == value.Length
                    ? $"Removed [{name}] from your Windows user environment variables."
                    : $"Set [{name}] in your Windows user environment variables. PriceWatcher did not save the value.");
            }
            catch (Exception ex)
            {
                SetStatus($"Windows did not set [{name}]: {ex.Message}");
            }
        }
    }

    // an item in the default browser
    static void OpenUrl(string url)
    {
        if (false == string.IsNullOrEmpty(url))
            GPAL.Launcher
                .WithExecutable("explorer.exe")
                .WithArgument(url)
                .Launch();
    }

    // Every item, in the format picked, with the column names on the first line
    static void OnSaveReport(object s, EventArgs e)
    {
        List<ItemRow> rows;

        lock (items)
            rows = items.ToList();

        if (0 < rows.Count)
        {
            string format = reportFormats[Math.Max(0, formatCombo.SelectedIndex)];
            string folder = true == string.IsNullOrWhiteSpace(reportFolderSelector.SelectedPath) ? reportsFolder : reportFolderSelector.SelectedPath.Trim();
            string path = Path.Combine(folder, $"pricewatcher-{DateTime.Now:yyyy-MM-dd_HHmmss}.{format}");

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
                ? $"[{rows.Count}] items saved to [{path}]."
                : $"The report was not written to [{path}].");
        }
        else
            SetStatus("No items yet. Open Browser, go to a product, then Watch This Page.");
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
            ? "Asked Windows not to start PriceWatcher by itself."
            : $"Asked Windows to start PriceWatcher at [{runAt}]; it starts watching by itself. Task Scheduler lists the task as GPAL PriceWatcher and your user name.");

        form.WithRunAt(runAt);
    }

    static void OnAbout(object s, EventArgs e)
    {
        GPAL.Form
            .WithTitle("About PriceWatcher")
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

    // on the status bar, and in full on the Watch tab, since a long one runs past the status bar's edge
    static void SetStatus(string message)
    {
        statusBar.Text = message;
        messageArea.Text = message;
    }

    // On the Items tab: whether the schedule is running, how often, and when the next check is
    static void ShowWatching()
    {
        watchStateLabel.Text = true == scheduleRunning && null != schedule?.NextRun
            ? $"Watching {watchingHow}. Next check at {schedule.NextRun:ddd HH:mm}."
            : "Not watching. Start Watching is on the Watch tab.";
    }
}
