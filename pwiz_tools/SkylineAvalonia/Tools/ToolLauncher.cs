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

// ToolDescription and the macro classes predate nullable annotations
#nullable disable

using System.Diagnostics;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.Reports;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Starts an external tool from the Tools menu, its command and arguments expanded with Skyline's
/// macros ($(SkylineConnection), $(ToolDir), $(DocumentPath), ...). Tools that take an input report
/// are not supported yet.
/// </summary>
internal sealed class ToolLauncher
{
    private readonly Func<LiveReportState> _getState;

    public ToolLauncher(Func<LiveReportState> getState)
    {
        _getState = getState;
    }

    public void Run(ToolDescription tool)
    {
        if (!string.IsNullOrEmpty(tool.ReportTitle))
            throw new NotSupportedException(tool.DisplayTitle + " takes a report as input, which this version of Skyline cannot give it yet.");

        var state = _getState();
        var macroProvider = new MacroProvider(state);
        var progressMonitor = new SilentProgressMonitor();
        string command = ToolMacros.ReplaceMacrosCommand(state?.Document, macroProvider, tool, progressMonitor);
        if (tool.IsWebPage)
        {
            Process.Start(new ProcessStartInfo(command) { UseShellExecute = true });
            return;
        }
        string arguments = ToolMacros.ReplaceMacrosArguments(state?.Document, macroProvider, tool, progressMonitor);
        Process.Start(CreateStartInfo(command, arguments, tool.ToolDirPath));
    }

    /// <summary>
    /// Where there are no exe files, a .NET tool's "MyTool.exe" is started as its MyTool.dll with the
    /// dotnet this Skyline runs on. Either way the tool is given Skyline's runtime, so a .NET tool needs
    /// no runtime installed of its own.
    /// </summary>
    private static ProcessStartInfo CreateStartInfo(string command, string arguments, string toolDir)
    {
        string dotnetRoot = DotnetRoot;
        string dotnet = dotnetRoot == null ? null : Path.Combine(dotnetRoot, OperatingSystem.IsWindows() ? @"dotnet.exe" : @"dotnet");
        string dll = Path.ChangeExtension(command, @".dll");
        ProcessStartInfo startInfo;
        if (!OperatingSystem.IsWindows() && command.EndsWith(@".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(dll))
            startInfo = new ProcessStartInfo(dotnet ?? @"dotnet", Quote(dll) + @" " + arguments);
        else
            startInfo = new ProcessStartInfo(command, arguments);
        startInfo.UseShellExecute = false;
        if (!string.IsNullOrEmpty(toolDir) && Directory.Exists(toolDir))
            startInfo.WorkingDirectory = toolDir;
        if (dotnetRoot != null)
            startInfo.Environment[@"DOTNET_ROOT"] = dotnetRoot;
        return startInfo;
    }

    /// <summary>
    /// The folder of the .NET runtime this process runs on: three levels above its core library
    /// (dotnet/shared/Microsoft.NETCore.App/&lt;version&gt;/), or null if that is not a dotnet folder.
    /// </summary>
    private static string DotnetRoot
    {
        get
        {
            string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
            string root = string.IsNullOrEmpty(runtimeDir) ? null : Directory.GetParent(runtimeDir)?.Parent?.Parent?.FullName;
            return root != null && Directory.Exists(Path.Combine(root, @"shared")) ? root : null;
        }
    }

    private static string Quote(string path)
    {
        return path.Contains(' ') ? @"""" + path + @"""" : path;
    }

    /// <summary>
    /// What the macros read from the main window: the document, the first selected node and its
    /// ancestors, and the replicate chosen in the toolbar.
    /// </summary>
    private sealed class MacroProvider : IToolMacroProvider
    {
        private readonly LiveReportState _state;

        public MacroProvider(LiveReportState state)
        {
            _state = state;
        }

        public string DocumentFilePath => _state?.DocumentPath;

        public string SelectedProteinName => (SelectedNode(SrmDocument.Level.MoleculeGroups) as PeptideGroupDocNode)?.Name;

        public string SelectedPeptideSequence => (SelectedNode(SrmDocument.Level.Molecules) as PeptideDocNode)?.Peptide.Target.ToString();

        public string SelectedPrecursor => (SelectedNode(SrmDocument.Level.TransitionGroups) as TransitionGroupDocNode)?.PrecursorMz.ToString();

        public string ResultNameCurrent
        {
            get
            {
                var chromatograms = _state?.Document.Settings.MeasuredResults?.Chromatograms;
                return chromatograms != null && _state.ReplicateIndex < chromatograms.Count
                    ? chromatograms[_state.ReplicateIndex].Name
                    : null;
            }
        }

        public string FindProgramPath(ProgramPathContainer programPathContainer)
        {
            return null;
        }

        private DocNode SelectedNode(SrmDocument.Level level)
        {
            var path = _state?.Selection.FirstOrDefault();
            if (path == null || path.Length <= (int)level)
                return null;
            return _state.Document.FindNode(path.GetPathTo((int)level));
        }
    }
}
