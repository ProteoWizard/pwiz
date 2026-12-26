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
using System.ComponentModel;
using System.Text;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Reports;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Starts an external tool from the Tools menu, its command and arguments expanded with Skyline's
/// macros ($(SkylineConnection), $(ToolDir), $(DocumentPath), ...). A tool's input report is given it in a file, or
/// else on its standard input. Tools that collect their arguments in a WinForms dialog of their own are not supported.
/// </summary>
internal sealed class ToolLauncher
{
    private readonly Func<LiveReportState> _getState;
    private readonly Func<ProgramPathContainer, string> _findProgramPath;
    private readonly TextBoxStreamWriterHelper _output;

    /// <param name="getState">The document and selection the macros read</param>
    /// <param name="findProgramPath">Asks for the path to a program a tool runs in, such as R; null cancels the tool</param>
    /// <param name="output">Where the output goes of tools that write to the Immediate Window</param>
    public ToolLauncher(Func<LiveReportState> getState, Func<ProgramPathContainer, string> findProgramPath, TextBoxStreamWriterHelper output)
    {
        _getState = getState;
        _findProgramPath = findProgramPath;
        _output = output;
    }

    /// <summary>
    /// Starts the tool. It may export a report and first download the .NET runtime the tool needs, so it is called off
    /// the UI thread, with <paramref name="progressMonitor"/> showing them.
    /// </summary>
    public void Run(ToolDescription tool, IProgressMonitor progressMonitor)
    {
        if (!string.IsNullOrEmpty(tool.ArgsCollectorDllPath) && !string.IsNullOrEmpty(tool.ArgsCollectorClassName))
            throw new ToolExecutionException(tool.DisplayTitle + " asks for its settings in a dialog which this version of Skyline cannot show.");

        var state = _getState();
        var document = state?.Document;
        if (document != null && tool.Annotations != null && tool.Annotations.Count != 0)
            ToolDescriptionHelpers.VerifyAnnotations(tool, document);
        bool hasReport = !string.IsNullOrEmpty(tool.ReportTitle);
        var macroProvider = new MacroProvider(state, _findProgramPath);
        if (tool.IsWebPage)
        {
            string url = tool.GetUrl(document, macroProvider, progressMonitor);
            if (!string.IsNullOrEmpty(url))
                OpenInShell(hasReport ? SavePostPage(url, GetReport(tool, document, progressMonitor)) : url);
            return;
        }
        string command = ToolMacros.ReplaceMacrosCommand(document, macroProvider, tool, progressMonitor);
        if (string.IsNullOrEmpty(command))
            return;
        string arguments = ToolMacros.ReplaceMacrosArguments(document, macroProvider, tool, progressMonitor);
        string initialDirectory = ToolMacros.ReplaceMacrosInitialDirectory(document, macroProvider, tool, progressMonitor);
        // The report is in the file its macro stands for, or else the tool reads it as its input
        string input = hasReport && !tool.Arguments.Contains(ToolMacros.INPUT_REPORT_TEMP_PATH)
            ? GetReport(tool, document, progressMonitor)
            : null;
        string dotnetRoot = new ToolDotNetRuntimes().GetDotNetRoot(command, progressMonitor);
        var startInfo = CreateStartInfo(command, arguments, string.IsNullOrEmpty(initialDirectory) ? tool.ToolDirPath : initialDirectory, dotnetRoot);
        startInfo.RedirectStandardInput = input != null;
        Start(tool, startInfo, input);
    }

    private static string GetReport(ToolDescription tool, SrmDocument document, IProgressMonitor progressMonitor)
    {
        var report = new StringWriter();
        ToolDescriptionHelpers.GetReport(document, tool.ReportTitle, tool.Title, progressMonitor, report);
        return report.ToString();
    }

    private static string SavePostPage(string url, string report)
    {
        string path = Path.GetTempFileName() + @".html";
        File.WriteAllText(path, ToolDescriptionHelpers.GetPostPage(url, report));
        return path;
    }

    private static void OpenInShell(string pathOrUrl)
    {
        Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true });
    }

    private void Start(ToolDescription tool, ProcessStartInfo startInfo, string input)
    {
        var process = new Process { StartInfo = startInfo };
        if (tool.OutputToImmediateWindow)
        {
            startInfo.RedirectStandardOutput = startInfo.RedirectStandardError = true;
            startInfo.StandardOutputEncoding = startInfo.StandardErrorEncoding = Encoding.UTF8;
            startInfo.CreateNoWindow = true;
            process.EnableRaisingEvents = true;
            process.OutputDataReceived += (_, e) => WriteOutput(process, e.Data);
            process.ErrorDataReceived += (_, e) => WriteOutput(process, e.Data);
            process.Exited += (_, _) => _output.HandleProcessExit(process.Id);
            _output.AddFileForDeleteOnExit(tool.ReportTempPath_toDelete);
            tool.ReportTempPath_toDelete = null;
            _output.WriteLine(@"""" + startInfo.FileName + @""" " + startInfo.Arguments);
        }
        try
        {
            process.Start();
        }
        catch (Win32Exception x)
        {
            throw new ToolExecutionException(TextUtil.LineSeparate(SkylineResources.ToolDescription_RunTool_File_not_found_,
                startInfo.FileName, SkylineResources.ToolDescription_RunTool_Please_check_the_command_location_is_correct_for_this_tool_), x);
        }
        if (tool.OutputToImmediateWindow)
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        if (input == null)
            return;
        try
        {
            using var writer = process.StandardInput;
            writer.Write(input);
        }
        catch (IOException)
        {
            // The tool ended, or closed its input, without reading all of the report
        }
    }

    private void WriteOutput(Process process, string line)
    {
        // Null marks the end of the output
        if (line != null)
            _output.WriteLineWithIdentifier(process.Id, line);
    }

    /// <summary>
    /// Where there are no exe files, a .NET tool's "MyTool.exe" is started as its MyTool.dll with the
    /// dotnet host of the runtime it runs on: Skyline's own when the tool accepts it, otherwise one
    /// Skyline downloaded for it (<see cref="ToolDotNetRuntimes"/>), so a .NET tool needs no runtime
    /// installed of its own.
    /// </summary>
    private static ProcessStartInfo CreateStartInfo(string command, string arguments, string toolDir, string dotnetRoot)
    {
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
            startInfo.Environment[PrivateDotNetRuntime.DOTNET_ROOT] = dotnetRoot;
        return startInfo;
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
        private readonly Func<ProgramPathContainer, string> _findProgramPath;

        public MacroProvider(LiveReportState state, Func<ProgramPathContainer, string> findProgramPath)
        {
            _state = state;
            _findProgramPath = findProgramPath;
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
            return _findProgramPath(programPathContainer);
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
