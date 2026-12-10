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

// ToolInstaller predates nullable annotations
#nullable disable

using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Databinding;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Installs a tool from its zip file the way Skyline's Tools > External Tools > Add > From File does,
/// with the answers Skyline's dialogs default to: a newer version of a tool replaces the installed one,
/// along with its reports and annotations. Tools that need R or another program installed are not
/// supported yet.
/// </summary>
internal sealed class ZipToolInstaller : IUnpackZipToolSupport
{
    /// <summary>
    /// Installs the tool and saves the tool list. Returns the tools installed and the messages the
    /// installation produced.
    /// </summary>
    public (IList<ToolDescription> Tools, IList<string> Messages) Install(string zipPath)
    {
        var toolListStart = ToolList.CopyTools(Settings.Default.ToolList);
        try
        {
            var result = ToolInstaller.UnpackZipTool(zipPath, this);
            Settings.Default.Save();
            return (result.ValidToolsFound, result.MessagesThrown);
        }
        catch
        {
            Settings.Default.ToolList = toolListStart;
            throw;
        }
    }

    /// <summary>
    /// Downloads the .NET runtimes newly installed tools need, and removes those that the tools they
    /// replaced needed and no tool needs now, as Skyline's ToolInstallUI does. Downloads, so it is
    /// called off the UI thread. A tool whose runtime could not be downloaded stays installed:
    /// <see cref="ToolLauncher"/> tries again when it is run.
    /// </summary>
    public static void UpdateDotNetRuntimes(IList<ToolDescription> installedTools, IProgressMonitor progressMonitor)
    {
        var runtimes = new ToolDotNetRuntimes();
        runtimes.RemoveUnneeded(Settings.Default.ToolList);
        runtimes.DownloadFor(installedTools, progressMonitor);
    }

    public bool? ShouldOverwriteAnnotations(List<AnnotationDef> annotations)
    {
        return true;
    }

    public bool? ShouldOverwrite(string toolCollectionName, string toolCollectionVersion,
        List<ReportOrViewSpec> reportList, string foundVersion, string newCollectionName)
    {
        return true;
    }

    public string InstallProgram(ProgramPathContainer ppc, ICollection<ToolPackage> packages, string pathToInstallScript)
    {
        throw new NotSupportedException("Installing " + ppc.ProgramName + " for a tool is not supported in this version of Skyline yet.");
    }
}
