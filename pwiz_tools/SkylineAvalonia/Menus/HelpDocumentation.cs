/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using System.Net;
using System.Text;
using Avalonia.Controls;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Documentation;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.SkylineAvalonia.Reports;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// The pages of Help > Documentation that Skyline makes itself: the columns of reports, the command line and the
/// keyboard shortcuts of the menus. Each is written to the temporary folder, for the web browser to show.
/// </summary>
internal static class HelpDocumentation
{
    /// <summary>Writes the documentation of the report columns, and returns the path of the page.</summary>
    public static string WriteReports(SrmDocument document, ISkylineDocumentWindow window, SrmDocument.DOCUMENT_TYPE modeUI)
    {
        var dataSchema = new WindowDataSchema(document, window, SkylineDataSchema.GetLocalizedSchemaLocalizer());
        var generator = new DocumentationGenerator(ColumnDescriptor.RootColumn(dataSchema, typeof(SkylineDocument), modeUI.ToString()))
        {
            IncludeHidden = false
        };
        return WritePage("Reports", generator.GetDocumentationHtmlPage());
    }

    /// <summary>Writes the documentation of the command line, and returns the path of the page.</summary>
    public static string WriteCommandLine() => WritePage("CommandLine", CommandArgs.GenerateUsageHtml());

    /// <summary>Writes the shortcuts of the items of a menu bar, and returns the path of the page.</summary>
    public static string WriteKeyboardShortcuts(Menu menu)
    {
        var html = new StringBuilder();
        html.AppendLine("<html><head>");
        html.AppendLine("<meta charset=\"utf-8\">");
        html.AppendLine(DocumentationGenerator.GetStyleSheetHtml());
        html.AppendLine("</head><body>");
        html.AppendLine("<h2>Keyboard Shortcuts</h2>");
        html.AppendLine("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\">");
        html.AppendLine("<thead><tr><th>Menu</th><th>Shortcut</th></tr></thead><tbody>");
        foreach (var (path, shortcut) in GetShortcuts(menu, string.Empty))
        {
            html.Append("<tr><td>").Append(WebUtility.HtmlEncode(path)).Append("</td><td>")
                .Append(WebUtility.HtmlEncode(shortcut)).AppendLine("</td></tr>");
        }
        html.AppendLine("</tbody></table></body></html>");
        return WritePage("KeyboardShortcuts", html.ToString());
    }

    private static IEnumerable<(string Path, string Shortcut)> GetShortcuts(ItemsControl parent, string parentPath)
    {
        foreach (var item in parent.Items.OfType<MenuItem>())
        {
            string path = parentPath + (item.Header as string)?.Replace("_", string.Empty).TrimEnd('.');
            if (item.InputGesture is { } gesture)
                yield return (path, gesture.ToString());
            foreach (var child in GetShortcuts(item, path + " \u2192 "))
                yield return child;
        }
    }

    private static string WritePage(string name, string html)
    {
        string path = Path.Combine(Path.GetTempPath(), "Skyline" + name + ".html");
        File.WriteAllText(path, html, Encoding.UTF8);
        return path;
    }
}
