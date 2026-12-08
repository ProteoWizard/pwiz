/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using Avalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// The rows of one report, as Skyline previews a report in a DocumentGridForm of its own: the grid without its
/// Reports drop-down, so it shows only the report it was given.
/// </summary>
internal sealed class ReportPreviewForm : Window, IFormType
{
    public ReportPreviewForm(ReportChoice report, string title)
    {
        Title = title;
        Width = 900;
        Height = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var grid = new ReportGridView { ShowReportsMenu = false, DataGridTitle = title, DefaultOwner = this };
        Content = grid;
        grid.SetReports(new[] { report });
    }

    string IFormType.FormType => @"DocumentGridForm";

    string? IFormType.FormSubType => null;
}
