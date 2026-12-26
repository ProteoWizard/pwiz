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

using System.Globalization;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.SkylineAvalonia.SettingsUI.IonMobility;

/// <summary>
/// Import Spectral Library, as Skyline's ImportIonMobilityFromSpectralLibraryDlg: the library whose ion mobilities
/// an ion mobility library takes. Closes with the library, or null when cancelled.
/// </summary>
internal sealed class ImportIonMobilityFromSpectralLibraryDlg : AddIrtSpectralLibrary
{
    public ImportIonMobilityFromSpectralLibraryDlg(IReadOnlyList<LibrarySpec> librarySpecs)
        : base(librarySpecs, "Import Spectral Library", "Import peptide collisional cross section values from:")
    {
        if (librarySpecs.Count == 1)
            LibraryChoices.SelectedIndex = 0;
    }

    protected override string? ValidateLibraryType(string path)
    {
        if (path.EndsWith(BiblioSpecLiteSpec.EXT))
            return null;
        return TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} is not a BiblioSpec library.", path),
            "Only BiblioSpec libraries contain enough ion mobility information to support this operation.");
    }
}
