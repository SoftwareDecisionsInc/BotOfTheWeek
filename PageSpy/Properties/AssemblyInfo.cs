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

using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("PageSpy")]
[assembly: AssemblyDescription("GPAL Bot of the Week #3 - Scan any web page and inspect its element structure")]
[assembly: AssemblyCompany("Software Decisions, Inc.")]
[assembly: AssemblyProduct("PageSpy")]
[assembly: AssemblyCopyright("Copyright 2026 Software Decisions, Inc.")]
[assembly: ComVisible(false)]
[assembly: AssemblyVersion("1.0.0.3")]
[assembly: AssemblyFileVersion("1.0.0.3")]
#if NET
// Windows only; the SDK would write this attribute itself if GenerateAssemblyInfo were on
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows7.0")]
#endif
