/*
 * Original author: Rita Chupalov <ritach .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2025 University of Washington - Seattle, WA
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
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model
{
    public class FullScanProperties : GlobalizedObject
    {
        [TypeConverter(typeof(ExpandableObjectConverter))]
        public class InstrumentInfo : GlobalizedObject
        {
            [TypeConverter(typeof(ExpandableObjectConverter))]
            public class InstrumentComponentsInfo : GlobalizedObject
            {
                protected override ResourceManager GetResourceManager()
                {
                    return FullScanPropertiesRes.ResourceManager;
                }
                [NotifyParentProperty(true)][Category("InstrumentInfo")] public string Ionization { get; set; }
                [NotifyParentProperty(true)][Category("InstrumentInfo")] public string Analyzer { get; set; }
                [NotifyParentProperty(true)][Category("InstrumentInfo")] public string Detector { get; set; }

                public override string ToString()
                {
                    return Analyzer;
                }
            }

            protected override ResourceManager GetResourceManager()
            {
                return FullScanPropertiesRes.ResourceManager;
            }
            [NotifyParentProperty(true)][Category("InstrumentInfo")] public string InstrumentSerialNumber { get; set; }
            [NotifyParentProperty(true)][Category("InstrumentInfo")] public string InstrumentModel { get; set; }
            [NotifyParentProperty(true)][Category("InstrumentInfo")] public string InstrumentManufacturer { get; set; }
            [NotifyParentProperty(true)][Category("InstrumentInfo")] public InstrumentComponentsInfo InstrumentComponents { get; set; }

            public override string ToString()
            {
                if(InstrumentModel != null || InstrumentManufacturer != null)
                    return TextUtil.SpaceSeparate(InstrumentManufacturer, InstrumentModel);
                return base.ToString();
            }
        } 
        protected override ResourceManager GetResourceManager()
        {
            return FullScanPropertiesRes.ResourceManager;
        }

        public static FullScanProperties CreateProperties(MsDataSpectrum spectrum)
        {
            if(spectrum == null)
                return null;
            var res = new FullScanProperties();
            res.FilePath = spectrum.SourceFilePath;
            res.FileName = Path.GetFileName(spectrum.SourceFilePath);
            if (spectrum.PrecursorsByMsLevel.Any())
            {
                var precursor = spectrum.Precursors.FirstOrDefault();
                res.PrecursorMz = precursor.PrecursorMz.HasValue ? precursor.PrecursorMz.Value.Value.ToString(Formats.Mz) : null;
                if(precursor.ChargeState != null)
                    res.Charge = spectrum.NegativeCharge ? @"-" : @"+" + precursor.ChargeState;
                if(precursor.IsolationMz != null && precursor.IsolationWindowLower != null && precursor.IsolationWindowUpper != null)
                    res.IsolationWindow = string.Format(@"{0}:{1} (-{2}:+{3})", 
                        (precursor.IsolationMz - precursor.IsolationWindowLower).Value.RawValue.ToString(Formats.Mz),
                        (precursor.IsolationMz + precursor.IsolationWindowUpper).Value.RawValue.ToString(Formats.Mz),
                        precursor.IsolationWindowLower.Value.ToString(Formats.Mz), 
                        precursor.IsolationWindowUpper.Value.ToString(Formats.Mz));
                res.DissociationMethod = precursor.DissociationMethod;
            }

            res.RetentionTime = spectrum.RetentionTime.HasValue ? spectrum.RetentionTime.Value.ToString(Formats.RETENTION_TIME) : null;

            res.MSLevel = spectrum.Level.ToString();
            res.ScanId = spectrum.Id;

            res.Instrument = new InstrumentInfo();
            res.Instrument.InstrumentManufacturer = spectrum.InstrumentVendor;
            if (spectrum.InstrumentInfo != null)
            {
                res.Instrument.InstrumentModel = spectrum.InstrumentInfo.Model;
                if (new[]
                    {
                        spectrum.InstrumentInfo.Ionization, 
                        spectrum.InstrumentInfo.Analyzer,
                        spectrum.InstrumentInfo.Detector
                    }.Any( s => !string.IsNullOrEmpty(s)))
                {
                    res.Instrument.InstrumentComponents = new InstrumentInfo.InstrumentComponentsInfo();
                    res.Instrument.InstrumentComponents.Ionization = spectrum.InstrumentInfo.Ionization;
                    res.Instrument.InstrumentComponents.Analyzer = spectrum.InstrumentInfo.Analyzer;
                    res.Instrument.InstrumentComponents.Detector = spectrum.InstrumentInfo.Detector;
                }
            }
            res.Instrument.InstrumentSerialNumber = spectrum.InstrumentSerialNumber;

            res.IsCentroided = spectrum.Centroided ? FullScanPropertiesRes.True : FullScanPropertiesRes.False;

            res.Polarity = spectrum.NegativeCharge
                ? FullScanPropertiesRes.Polarity_Negative
                : FullScanPropertiesRes.Polarity_Positive;

            if (spectrum.Metadata.ConstantNeutralLoss.HasValue)
            {
                res.ConstantNeutralLoss = spectrum.Metadata.ConstantNeutralLoss.Value.ToString(Formats.Mz);
            }

            if (spectrum.WindowGroup > 0)
            {
                res.WindowGroup = spectrum.WindowGroup.ToString(CultureInfo.CurrentCulture); // For Bruker PASEF MS2
            }

            if (spectrum.Metadata.SourceOffsetVoltage != 0)
            {
                res.SourceOffsetVoltage = spectrum.Metadata.SourceOffsetVoltage.ToString(Formats.OPT_PARAMETER, CultureInfo.CurrentCulture);
            }

            var otherMetadata = new OtherMetadataInfo(spectrum.Metadata.OtherParams);
            if (otherMetadata.Any)
            {
                res.OtherMetadata = otherMetadata;
            }
            return res;
        }
        [Category("FileInfo")] public string FileName { get; set; }
        // need to exclude the file path from test assertions because it is machine-dependent
        [UseToCompare(false)] [Category("FileInfo")] public string FilePath { get; set; }
        [Category("FileInfo")] public string ReplicateName { get; set; }
        [Category("PrecursorInfo")] public string PrecursorMz { get; set; }
        [Category("PrecursorInfo")] public string Charge { get; set; }
        [Category("PrecursorInfo")] public string Label { get; set; }
        // RetentionTime is an attribute of the current scan, not the precursor -
        // categorized under Acquisition. The PEAK retention time for the current
        // target (independent of which scan is being viewed) is exposed separately
        // as PeakRetentionTime below.
        [Category("AcquisitionInfo")] public string RetentionTime { get; set; }
        [Category("PrecursorInfo")] public string CCS { get; set; }
        // Per-peak observed CCS for the current target in the active replicate,
        // with percent error vs the target CCS rendered inline. Mirrors what the
        // dotted observed-IM line tooltip shows. Null when no peak / no converter.
        [Category("PrecursorInfo")] public string ObservedCCS { get; set; }
        [Category("PrecursorInfo")] public string IonMobility { get; set; }
        // Per-peak observed IM for the current target in the active replicate,
        // with percent error vs the target IM rendered inline. Mirrors the dotted
        // observed-IM line tooltip. Null when no peak picked / IM tracking off.
        [Category("PrecursorInfo")] public string ObservedIonMobility { get; set; }
        [Category("PrecursorInfo")] public string IsolationWindow { get; set; }
        // Apex retention time of the current target's peak in the active replicate,
        // independent of which scan is being viewed.
        [Category("PrecursorInfo")] public string PeakRetentionTime { get; set; }
        [Category("PrecursorInfo")] public string DissociationMethod { get; set; }
        [Category("AcquisitionInfo")] public string IonMobilityRange { get; set; }
        [Category("AcquisitionInfo")] public string IonMobilityFilterRange { get; set; }
        [Category("PrecursorInfo")] public string HighEnergyOffset { get; set; }
        [Category("AcquisitionInfo")] public string ScanId { get; set; }
        [Category("AcquisitionInfo")] public string CE { get; set; }
        [Category("AcquisitionInfo")] public string MSLevel { get; set; }
        [Category("AcquisitionInfo")] public string ConstantNeutralLoss { get; set; }
        [Category("AcquisitionInfo")] public InstrumentInfo Instrument { get; set; }
        [Category("AcquisitionInfo")] public string DataPoints { get; set; }
        [Category("AcquisitionInfo")] public string MzCount { get; set; }
        [Category("AcquisitionInfo")] public string IonMobilityCount { get; set; }
        [Category("AcquisitionInfo")] public string TotalIonCurrent { get; set; }
        [Category("AcquisitionInfo")] public string InjectionTime { get; set; }
        [Category("AcquisitionInfo")] public string IsCentroided { get; set; }
        [Category("AcquisitionInfo")] public string Polarity { get; set; }
        [Category("AcquisitionInfo")] public string WindowGroup { get; set; } // For Bruker PASEF
        [Category("AcquisitionInfo")] public string SourceOffsetVoltage { get; set; }
        [Category("MatchInfo")] public string dotp { get; set; }
        [Category("MatchInfo")] public string idotp { get; set; }
        [Category("MatchInfo")] public string rdotp { get; set; }

        public void SetFileName(string fileName)
        {
            if (string.IsNullOrEmpty(Path.GetDirectoryName(fileName)))
                FileName = fileName;
            else
            {
                FilePath = fileName;
                FileName = Path.GetFileName(fileName);
            }
        }

        /// <summary>
        /// The displayed scan's uninterpreted mzML CV/user parameters, shown as an expandable
        /// "Other Metadata" node (in the Acquisition category) whose children are the terms. Null when
        /// the scan reports none. Excluded from the property-sheet comparison/serialization (its terms
        /// are file-specific and covered by their own test); this only affects comparison, not display.
        /// </summary>
        [UseToCompare(false)]
        [Category("AcquisitionInfo")]
        [TypeConverter(typeof(ExpandableObjectConverter))]
        public OtherMetadataInfo OtherMetadata { get; set; }
    }
}
