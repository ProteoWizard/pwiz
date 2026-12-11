//
// $Id$
//
//
// Original author: Jay Holman <jay.holman .@. vanderbilt.edu>
//
// Copyright 2011 Vanderbilt University - Nashville, TN 37232
//
// Licensed under the Apache License, Version 2.0 (the "License"); 
// you may not use this file except in compliance with the License. 
// You may obtain a copy of the License at 
//
// http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software 
// distributed under the License is distributed on an "AS IS" BASIS, 
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. 
// See the License for the specific language governing permissions and 
// limitations under the License.
//

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MSConvertGUI
{
    static class Program
    {
        public static MainForm MainWindow { get; private set; }

        /// <summary>Raised for each piece of text written to <see cref="Console.Error"/>. The sender is
        /// the <see cref="ProgressForm.JobInfo"/> of the conversion that wrote it, or null when it
        /// was written outside one.</summary>
        public static event EventHandler<string> StderrCaptured;
        internal static void OnStderrCaptured(string e) => StderrCaptured?.Invoke(CurrentJob.Value, e);

        /// <summary>
        /// The job whose conversion is running in this flow of execution. <see cref="MainLogic"/>
        /// sets it around each conversion, and it flows into the tasks the conversion starts, so a
        /// --continueOnError skip message is shown in the log of the file it is about rather than
        /// in every running job's log. Threads the conversion did not start, such as a vendor
        /// SDK's own, do not carry it.
        /// </summary>
        internal static readonly AsyncLocal<ProgressForm.JobInfo> CurrentJob = new AsyncLocal<ProgressForm.JobInfo>();

        /// <summary>
        /// Sends everything written to <see cref="Console.Error"/> to <see cref="StderrCaptured"/>,
        /// which the progress window adds to the log of the job that wrote it. The library writes
        /// its --continueOnError skip messages there, and vendor SDKs their errors; a WinForms app
        /// has no console, so without this they are lost. The cpp/CLI build did the same through
        /// pwiz_bindings_cli.dll's SetCerrCallback().
        /// </summary>
        /// <remarks>
        /// The forwarder is not wrapped in <see cref="TextWriter.Synchronized"/>. It keeps no state,
        /// and the progress window locks its own line buffers. A synchronized writer would hold its
        /// lock while the progress window waits for the UI thread, so a write to stderr from the UI
        /// thread at that moment would deadlock.
        /// </remarks>
        internal static void CaptureStderr() => Console.SetError(new StderrForwarder());

        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            // Before a file dialog can load a shell extension that brings its own older msvcp140.
            Pwiz.Util.Misc.AppLocalCrt.Pin();

            // Hook the vendor SDK assembly resolver before any Reader_* type is touched.
            // Without this, opening a Thermo / Bruker / Waters file fails with TypeLoadException
            // because the SDK DLLs aren't shipped in the installer — they get downloaded into
            // %LOCALAPPDATA%\ProteoWizard\vendor\<Vendor>-<Version>\ on first use.
            Pwiz.Vendor.Common.VendorSdkLoader.RegisterAssemblyResolver();


            // single instance code taken from
            // http://forge.fenchurch.mc.vanderbilt.edu/scm/viewvc.php/branches/IDPicker-3/Program.cs?revision=431&root=idpicker&view=markup

            var singleInstanceHandler = new SingleInstanceHandler(Application.ExecutablePath) { Timeout = 200 };

            singleInstanceHandler.Launching += (sender, e) =>
            {
                CaptureStderr();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                MSConvertRemoteAccountServices.Initialize();
                var singleInstanceArgs = e.Args.ToList();
                MainWindow = new MainForm(singleInstanceArgs);
                Application.Run(MainWindow);
            };
            try
            {
                singleInstanceHandler.Connect(args);
            }
            catch (Exception e)
            {
                HandleException(e);
            }
        }
        #region Exception handling
        public static void HandleException (Exception e)
        {
            MessageBox.Show(e.ToString(), "Error");
            return;
        }
        #endregion

        /// <summary>Forwards each write to <see cref="OnStderrCaptured"/>. The progress window
        /// buffers the pieces until a line ends.</summary>
        private sealed class StderrForwarder : TextWriter
        {
            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value) => Write(value.ToString());

            public override void Write(string value)
            {
                if (string.IsNullOrEmpty(value))
                    return;
                // The caller is often a writer mid-conversion; a log that cannot be shown
                // (a closing window, say) must not abort it, whatever the display throws.
                try { OnStderrCaptured(value); }
                // ReSharper disable once EmptyGeneralCatchClause
                catch (Exception) { }
            }

            public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

            // The base class writes the text and the line end separately, and another thread's
            // text could land between them.
            public override void WriteLine(string value) => Write(value + NewLine);
        }
    }
}
