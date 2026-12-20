/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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

using System.Collections.Generic;
using System.Linq;
using Pwiz.Analysis;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Processing;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.DemuxTool
{
    /// <summary>
    /// What the output mzML says about how it was made, as mzML asks of any program that writes one: this program and
    /// its version in the software list, and in the spectra's data processing one method for each step the program
    /// ran (demultiplexing, centroiding, remultiplexing), in the order they ran, ending with the conversion to mzML
    /// and the command line, as msconvert records its own.
    /// </summary>
    internal sealed class MzmlProvenance
    {
        public const string SOFTWARE_NAME = @"Osprey.DemuxTool";

        private readonly Software _software;
        private readonly string _commandLine;
        // The data processing of each peak picker that centroids with one of this program's detectors: a spectrum
        // carrying one was centroided here, so the summary of its peaks is this program's to write.
        private readonly List<DataProcessing> _picked = new List<DataProcessing>();

        /// <summary>Adds this program to the software of <paramref name="msd"/>, as read from the input.</summary>
        public MzmlProvenance(MSData msd, string[] args)
        {
            _commandLine = CommandLine(args);
            string version = OspreyVersion.InformationalVersion;
            _software = msd.Software.FirstOrDefault(s => s.Version == version &&
                s.CvParam(CVID.MS_custom_unreleased_software_tool).Value == SOFTWARE_NAME);
            if (_software != null)
                return;
            // An input this program wrote at another version already holds the plain id.
            string id = msd.Software.Any(s => s.Id == SOFTWARE_NAME) ? SOFTWARE_NAME + @"_" + version : SOFTWARE_NAME;
            _software = new Software(id) { Version = version };
            // The controlled vocabulary has no term for this program: the term for software without one, which names it.
            _software.Set(CVID.MS_custom_unreleased_software_tool, SOFTWARE_NAME);
            msd.Software.Add(_software);
        }

        public Software Software
        {
            get { return _software; }
        }

        /// <summary>
        /// The arguments as one string, without the program's name, each quoted where msconvert quotes its own.
        /// </summary>
        public static string CommandLine(IEnumerable<string> args)
        {
            var needsQuotes = new[] { ' ', '\t', ',', ';', '&', '=' };
            return string.Join(@" ", args.Select(a => a.IndexOfAny(needsQuotes) >= 0 ? '"' + a + '"' : a));
        }

        /// <summary>
        /// The data processing of a spectrum list that adds a step of this program's to <paramref name="inner"/>'s: its
        /// methods, then the step, named and with its settings. It keeps the inner id, as ProteoWizard's own
        /// filters do, so a spectrum's reference to it stays good.
        /// </summary>
        public DataProcessing Extend(DataProcessing inner, string step, bool centroids, params UserParam[] settings)
        {
            var dataProcessing = new DataProcessing(inner?.Id ?? SOFTWARE_NAME + @"_processing");
            if (inner != null)
                dataProcessing.ProcessingMethods.AddRange(inner.ProcessingMethods);
            var method = new ProcessingMethod { Order = dataProcessing.ProcessingMethods.Count, Software = _software };
            method.Set(CVID.MS_data_processing);
            if (centroids)
                method.Set(CVID.MS_peak_picking);
            method.UserParams.Add(new UserParam(step));
            method.UserParams.AddRange(settings);
            dataProcessing.ProcessingMethods.Add(method);
            return dataProcessing;
        }

        /// <summary>
        /// Records a peak picker that centroids with one of this program's detectors as this program's step, with its
        /// settings: the picker credits its method to the software of the first step, which read the file.
        /// </summary>
        public void Claim(SpectrumList_PeakPicker picker, params UserParam[] settings)
        {
            var method = picker.DataProcessing.ProcessingMethods.Last();
            method.Software = _software;
            method.UserParams.AddRange(settings);
            _picked.Add(picker.DataProcessing);
        }

        /// <summary>
        /// Before the output is written: the spectra this program centroided get the summary of their own peaks, and
        /// the spectrum list's data processing, with the conversion to mzML and the command line as its last method,
        /// replaces the input's of the same id in the document, which is what the writer lists. Methods of that id the
        /// input recorded, as when the input is this program's own output, are kept ahead of it.
        /// </summary>
        public void Finish(MSData msd)
        {
            var spectra = msd.Run.SpectrumList;
            if (spectra != null && _picked.Count > 0)
            {
                spectra = new PickedSummarySpectrumList(spectra, _picked);
                msd.Run.SpectrumList = spectra;
            }

            var final = spectra?.DataProcessing ?? new DataProcessing(SOFTWARE_NAME + @"_processing");
            var methods = new List<ProcessingMethod>();
            foreach (var recorded in msd.DataProcessings.Where(d => d.Id == final.Id).Append(final))
            {
                foreach (var method in recorded.ProcessingMethods.Where(m => !methods.Any(kept => ReferenceEquals(kept, m))))
                    methods.Add(method);
            }
            var conversion = new ProcessingMethod { Software = _software };
            conversion.Set(CVID.MS_Conversion_to_mzML);
            conversion.Set(CVID.MS_command_line_parameters, _commandLine);
            methods.Add(conversion);
            for (int i = 0; i < methods.Count; i++)
                methods[i].Order = i;
            final.ProcessingMethods.Clear();
            final.ProcessingMethods.AddRange(methods);

            int place = msd.DataProcessings.FindIndex(d => d.Id == final.Id);
            msd.DataProcessings.RemoveAll(d => d.Id == final.Id);
            msd.DataProcessings.Insert(place < 0 ? msd.DataProcessings.Count : place, final);
        }
    }
}
