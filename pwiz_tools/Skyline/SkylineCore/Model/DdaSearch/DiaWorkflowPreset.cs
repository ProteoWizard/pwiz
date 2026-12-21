/*
 * Original author: Matt Chambers <matt.chambers42 .at. gmail.com>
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

using System.Collections.Generic;
using System.Linq;
using System.Xml;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.DdaSearch
{
    /// <summary>
    /// The DIA Workflow page of a DIA search preset: whether DIA-Umpire makes pseudo-DDA spectra for the
    /// engine and with what settings, and whether the DIA spectra MSFragger searches directly are gas
    /// phase fractions.
    /// </summary>
    public sealed class DiaWorkflowPreset : Immutable
    {
        public DiaWorkflowPreset(bool useDiaUmpire, bool isGpf, DiaUmpire.Config.InstrumentPreset instrumentPreset,
            bool estimateBackground, IEnumerable<KeyValuePair<string, string>> diaUmpireSettings = null)
        {
            UseDiaUmpire = useDiaUmpire;
            IsGpf = isGpf;
            InstrumentPreset = instrumentPreset;
            EstimateBackground = estimateBackground;
            DiaUmpireSettings = ImmutableList.ValueOf((diaUmpireSettings ?? Enumerable.Empty<KeyValuePair<string, string>>())
                .OrderBy(setting => setting.Key));
        }

        /// <summary>
        /// MSFragger's choice; engines of DDA spectra alone always use DIA-Umpire, DIA-NN never.
        /// </summary>
        public bool UseDiaUmpire { get; private set; }

        /// <summary>
        /// The DIA spectra MSFragger searches without DIA-Umpire are gas phase fractions.
        /// </summary>
        public bool IsGpf { get; private set; }

        public DiaUmpire.Config.InstrumentPreset InstrumentPreset { get; private set; }
        public bool EstimateBackground { get; private set; }

        /// <summary>
        /// The DIA-Umpire settings changed from the instrument preset's defaults, by name, their values
        /// written in the invariant culture.
        /// </summary>
        public ImmutableList<KeyValuePair<string, string>> DiaUmpireSettings { get; private set; }

        #region XML

        public const string ELEMENT = @"dia_workflow";

        private enum ATTR
        {
            use_dia_umpire,
            gas_phase_fractionation,
            instrument_preset,
            estimate_background,
            name,
            value
        }

        private enum EL
        {
            dia_umpire_setting
        }

        public static DiaWorkflowPreset ReadXml(XmlReader reader)
        {
            bool useDiaUmpire = reader.GetBoolAttribute(ATTR.use_dia_umpire, false);
            bool isGpf = reader.GetBoolAttribute(ATTR.gas_phase_fractionation, false);
            var instrumentPreset = reader.GetEnumAttribute(ATTR.instrument_preset, DiaUmpire.Config.InstrumentPreset.TripleTOF);
            bool estimateBackground = reader.GetBoolAttribute(ATTR.estimate_background, false);
            var settings = new List<KeyValuePair<string, string>>();
            if (reader.IsEmptyElement)
            {
                reader.Read();
            }
            else
            {
                reader.ReadStartElement();
                while (reader.IsStartElement())
                {
                    if (reader.IsStartElement(EL.dia_umpire_setting))
                    {
                        settings.Add(new KeyValuePair<string, string>(reader.GetAttribute(ATTR.name), reader.GetAttribute(ATTR.value)));
                        reader.Read();
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                reader.ReadEndElement();
            }
            return new DiaWorkflowPreset(useDiaUmpire, isGpf, instrumentPreset, estimateBackground, settings);
        }

        public void WriteXml(XmlWriter writer)
        {
            writer.WriteStartElement(ELEMENT);
            writer.WriteAttribute(ATTR.use_dia_umpire, UseDiaUmpire);
            writer.WriteAttribute(ATTR.gas_phase_fractionation, IsGpf);
            writer.WriteAttribute(ATTR.instrument_preset, InstrumentPreset);
            writer.WriteAttribute(ATTR.estimate_background, EstimateBackground);
            foreach (var setting in DiaUmpireSettings)
            {
                writer.WriteStartElement(EL.dia_umpire_setting);
                writer.WriteAttribute(ATTR.name, setting.Key);
                writer.WriteAttribute(ATTR.value, setting.Value);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        #endregion

        #region object overrides

        private bool Equals(DiaWorkflowPreset other)
        {
            return UseDiaUmpire == other.UseDiaUmpire &&
                   IsGpf == other.IsGpf &&
                   InstrumentPreset == other.InstrumentPreset &&
                   EstimateBackground == other.EstimateBackground &&
                   DiaUmpireSettings.SequenceEqual(other.DiaUmpireSettings);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            return obj is DiaWorkflowPreset other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = UseDiaUmpire.GetHashCode();
                hashCode = (hashCode * 397) ^ IsGpf.GetHashCode();
                hashCode = (hashCode * 397) ^ (int) InstrumentPreset;
                hashCode = (hashCode * 397) ^ EstimateBackground.GetHashCode();
                hashCode = (hashCode * 397) ^ DiaUmpireSettings.GetHashCode();
                return hashCode;
            }
        }

        #endregion
    }
}
