# GPAL Bot of the Week

A new GPAL bot every week: a working program built on [GPAL](https://gpal.sditx.com/), the Generally Positive
Automation Library, with its full source and a walkthrough of how it works.

| Bot | What it does | Published | Program | Video | Walkthrough |
|---|---|---|---|---|---|
| [CastManager](./CastManager) | Keeps a list of favorites, websites, local files, videos and movies, and casts the one you pick to a named Cast device. Tab or desktop. The browser runs on a hidden desktop, so the stream plays on the TV while your screen, mouse and keyboard stay yours. The list is saved as YAML through GPAL.Converter, and the first entry is loaded in the browser on startup so the first cast is instant. | 2026-10-19 | [Download](https://gpal.sditx.com/download/botw/castmanager) | [Watch](https://www.youtube.com/watch?v=qflCUNZxpH4) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-castmanager) |
| [PageSpy](./PageSpy) | Navigate to any url and scan it. Every element found is grouped by type in a tree, each one showing its text, placeholder, value, link and css, so a selector can be read off a page rather than guessed at. The filter re-renders from what was already found, so narrowing costs nothing. | 2026-10-26 | [Download](https://gpal.sditx.com/download/botw/pagespy) | [Watch](https://www.youtube.com/watch?v=e9SHgeGr_Xc) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-pagespy) |
| [CallSpy](./CallSpy) | PageSpy's sibling. PageSpy tells you what is on a page; CallSpy tells you what the page asks for. Every request the browser makes is recorded with its method, url, type, body and headers. Filter to XHR and Fetch and you are looking at the site's own API. | 2026-11-02 | [Download](https://gpal.sditx.com/download/botw/callspy) | [Watch](https://www.youtube.com/watch?v=m-aUReoPQWo) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-callspy) |
| [SessionRelay](./SessionRelay) | Earn a session in a browser, then call the site's own API with it. GPAL does that two ways, in the page and outside it, and this bot runs both against the same session so you can see which wall you are at rather than guessing. | 2026-11-09 | [Download](https://gpal.sditx.com/download/botw/sessionrelay) | [Watch](https://www.youtube.com/watch?v=bfNSq52LYZs) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-sessionrelay) |
| [InboxWatcher](./InboxWatcher) | Watches a mailbox and does the work its mail asks for. Each rule names the mail it wants by sender, subject and attachment, then saves the attachments, takes files out of an archive, converts them, and posts to Slack, Teams or any webhook when it is done. | 2026-11-16 | [Download](https://gpal.sditx.com/download/botw/inboxwatcher) | [Watch](https://www.youtube.com/playlist?list=PLNAxd-4mdRs_272uxvAetn6EWT8CENurF) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-inboxwatcher) |
| [ChannelManager](./ChannelManager) | Lists every video and playlist on each YouTube channel you run, and replaces a video with a new file while keeping its title, description, tags, category, privacy, thumbnail and its place in every playlist. Uploads new videos, with titles and descriptions an AI can write. Adds to and removes from playlists, clears deleted videos out of them, deletes, exports each video's chapters, and exports the list in six formats. | 2026-11-23 | [Download](https://gpal.sditx.com/download/botw/channelmanager) | [Watch](https://www.youtube.com/playlist?list=PLNAxd-4mdRs_272uxvAetn6EWT8CENurF) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-channelmanager) |
| [DomainSpy](./DomainSpy) | Give it a list of domains, websites or email addresses, and it reads each domain's mail records: SPF, DKIM and DMARC. Every lookup asks two resolvers over DNS over HTTPS, SPF is followed through every include and its lookups counted, and DKIM is looked for under every key name you give it. Each problem comes with its fix, and the report saves as xlsx, csv, json, yaml, xml or html. | 2026-11-30 | [Download](https://gpal.sditx.com/download/botw/domainspy) | [Watch](https://www.youtube.com/playlist?list=PLNAxd-4mdRs_272uxvAetn6EWT8CENurF) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-domainspy) |
| [FilingWatcher](./FilingWatcher) | Name the companies, by ticker or SEC number, check the forms you care about, and FilingWatcher watches SEC EDGAR for you: 8-K current reports with every item named, Form 4 insider trades read from the filing itself, 10-K and 10-Q reports, 13D and 13G stakes over 5% and S-1 registrations. It runs on a schedule from the tray, starts when you log on, and tells you at the next check when a filing comes in, by balloon, webhook or mail. | 2026-12-07 | [Download](https://gpal.sditx.com/download/botw/filingwatcher) | [Watch](https://www.youtube.com/playlist?list=PLNAxd-4mdRs_272uxvAetn6EWT8CENurF) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-filingwatcher) |
| [PriceWatcher](./PriceWatcher) | Shop your way to a product in a browser PriceWatcher drives, press Watch This Page, and it watches the price for you at whatever store sells it. It checks on a schedule from the tray, out of sight, starts when you log on, and tells you when a price drops, reaches the price you want or comes back in stock, by balloon, webhook or mail. | 2026-12-14 | [Download](https://gpal.sditx.com/download/botw/pricewatcher) | [Watch](https://www.youtube.com/playlist?list=PLNAxd-4mdRs_272uxvAetn6EWT8CENurF) | [Walkthrough](https://gpal.sditx.com/docs/botw/botw-pricewatcher) |

## Build

Open `BotOfTheWeek.sln` in Visual Studio 2026, or run `dotnet build` in this folder with the .NET 10 SDK. The
projects are SDK-style and build both .NET Framework 4.8 and .NET 10, each into its own folder under bin; Visual
Studio 2022 cannot build the .NET 10 half. The released exes are the 4.8 build, so they run on any Windows 10/11
without installing .NET. Every bot builds against the GPAL package on nuget.org, version 1.3.0, which
carries both builds and is restored the first time. Each bot also opens on its own through its project file.

The Program link is each bot ready to run: unzip anywhere and start its exe, signed by Software Decisions, Inc.

## This repository

This is the read-only public release mirror of the Bot of the Week programs. Development happens privately, and
pull requests are not accepted here. Every video: https://www.youtube.com/playlist?list=PLNAxd-4mdRs_272uxvAetn6EWT8CENurF

## License

Open source under the **Apache License, Version 2.0**, the same as GPAL. Full terms:
[LICENSE.md](./LICENSE.md). Privacy: [privacy.md](./privacy.md).

Copyright (c) 2026 Software Decisions, Inc.