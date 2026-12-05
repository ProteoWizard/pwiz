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
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using pwiz.SkylineAlgorithms.Formats.Sky.Proto;
using ProtoIonType = pwiz.SkylineAlgorithms.Formats.Sky.Proto.SkylineDocumentProto.Types.IonType;
using ProtoOptionalBool = pwiz.SkylineAlgorithms.Formats.Sky.Proto.SkylineDocumentProto.Types.OptionalBool;
using ProtoTransition = pwiz.SkylineAlgorithms.Formats.Sky.Proto.SkylineDocumentProto.Types.Transition;
using ProtoTransitionPeak = pwiz.SkylineAlgorithms.Formats.Sky.Proto.SkylineDocumentProto.Types.TransitionPeak;

namespace pwiz.SkylineAlgorithms.Formats.Sky
{
    /// <summary>
    /// Turns one &lt;peptide&gt; element into a <see cref="SkyPeptide"/>. Walks the element with
    /// an <see cref="XmlReader"/>, as Skyline's DocumentReader does. Each instance is used once,
    /// by one thread; the settings are shared, read only.
    /// </summary>
    internal sealed class SkyPeptideParser
    {
        private readonly XmlReader _reader;
        private readonly SkyDocumentSettings _settings;

        public SkyPeptideParser(XElement peptide, SkyDocumentSettings settings)
        {
            _reader = peptide.CreateReader();
            // Read() puts the reader on the element's start tag
            _reader.Read();
            _settings = settings;
        }

        public SkyPeptide Parse(SkyPeptideGroup group)
        {
            var reader = _reader;
            var peptide = new SkyPeptide
            {
                Group = group,
                Sequence = reader.GetAttribute(@"sequence") ?? string.Empty,
                ModifiedSequence = reader.GetAttribute(@"modified_sequence"),
                Start = SkyXml.ParseInt(reader.GetAttribute(@"start")),
                End = SkyXml.ParseInt(reader.GetAttribute(@"end")),
                IsDecoy = SkyXml.ParseBool(reader.GetAttribute(@"decoy")) ?? false,
            };
            var explicitModifications = new List<SkyExplicitModification>();
            var precursors = new List<SkyPrecursor>();
            if (SkyXml.EnterElement(reader))
            {
                while (SkyXml.NextChild(reader))
                {
                    switch (reader.LocalName)
                    {
                        case @"variable_modifications":
                            ReadExplicitModifications(explicitModifications);
                            break;
                        case @"explicit_modifications":
                            ReadExplicitModificationsElement(peptide, explicitModifications);
                            break;
                        case @"precursor":
                            precursors.Add(ReadPrecursor(peptide));
                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }
            }
            peptide.ExplicitModifications = explicitModifications.ToArray();
            peptide.Precursors = precursors.ToArray();
            return peptide;
        }

        private void ReadExplicitModificationsElement(SkyPeptide peptide, List<SkyExplicitModification> modifications)
        {
            if (!SkyXml.EnterElement(_reader))
                return;
            while (SkyXml.NextChild(_reader))
            {
                if (_reader.LocalName == @"explicit_static_modifications")
                {
                    peptide.HasExplicitStaticModifications = true;
                    ReadExplicitModifications(modifications);
                }
                else
                {
                    _reader.Skip();
                }
            }
        }

        private void ReadExplicitModifications(List<SkyExplicitModification> modifications)
        {
            if (!SkyXml.EnterElement(_reader))
                return;
            while (SkyXml.NextChild(_reader))
            {
                if (_reader.LocalName == @"variable_modification" || _reader.LocalName == @"explicit_modification")
                {
                    int? indexAa = SkyXml.ParseInt(_reader.GetAttribute(@"index_aa"));
                    string name = _reader.GetAttribute(@"modification_name");
                    if (indexAa.HasValue && name != null)
                        modifications.Add(new SkyExplicitModification(indexAa.Value, name));
                }
                _reader.Skip();
            }
        }

        private SkyPrecursor ReadPrecursor(SkyPeptide peptide)
        {
            var reader = _reader;
            var precursor = new SkyPrecursor
            {
                Peptide = peptide,
                Charge = SkyXml.ParseInt(reader.GetAttribute(@"charge")) ?? 0,
                IsotopeLabel = reader.GetAttribute(@"isotope_label"),
                PrecursorMz = SkyXml.ParseDouble(reader.GetAttribute(@"precursor_mz")),
            };
            var peaks = new List<SkyPrecursorPeak>();
            var transitions = new List<SkyTransition>();
            if (SkyXml.EnterElement(reader))
            {
                while (SkyXml.NextChild(reader))
                {
                    switch (reader.LocalName)
                    {
                        case @"precursor_results":
                            ReadPrecursorPeaks(peaks);
                            break;
                        case @"transition_data":
                            var data = SkylineDocumentProto.Types.TransitionData.Parser.ParseFrom(
                                Convert.FromBase64String(reader.ReadElementContentAsString()));
                            foreach (var transition in data.Transitions)
                                transitions.Add(FromProto(precursor, transition));
                            break;
                        case @"transition":
                            transitions.Add(ReadTransition(precursor));
                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }
            }
            precursor.Peaks = peaks.ToArray();
            precursor.Transitions = transitions.ToArray();
            return precursor;
        }

        private void ReadPrecursorPeaks(List<SkyPrecursorPeak> peaks)
        {
            var reader = _reader;
            if (!SkyXml.EnterElement(reader))
                return;
            while (SkyXml.NextChild(reader))
            {
                if (reader.LocalName != @"precursor_peak")
                {
                    reader.Skip();
                    continue;
                }
                var key = _settings.GetResultKey(reader.GetAttribute(@"replicate"), reader.GetAttribute(@"file"), reader.GetAttribute(@"step"));
                // Skyline leaves out the peak values of a file where it found no peak
                var peak = new SkyPrecursorPeak
                {
                    Area = SkyXml.ParseFloat(reader.GetAttribute(@"area")),
                    Background = SkyXml.ParseFloat(reader.GetAttribute(@"background")),
                    Height = SkyXml.ParseFloat(reader.GetAttribute(@"height")),
                    RetentionTime = SkyXml.ParseFloat(reader.GetAttribute(@"retention_time")),
                    StartTime = SkyXml.ParseFloat(reader.GetAttribute(@"start_time")),
                    EndTime = SkyXml.ParseFloat(reader.GetAttribute(@"end_time")),
                    IsotopeDotProduct = SkyXml.ParseFloat(reader.GetAttribute(@"isotope_dotp")),
                    QValue = SkyXml.ParseFloat(reader.GetAttribute(@"qvalue")),
                };
                // Older documents kept the q-value as an annotation, which takes precedence
                if (SkyXml.EnterElement(reader))
                {
                    while (SkyXml.NextChild(reader))
                    {
                        if (reader.LocalName == @"annotation" && reader.GetAttribute(@"name") == @"annotation_QValue")
                        {
                            if (double.TryParse(reader.ReadElementContentAsString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double qValue))
                                peak.QValue = qValue;
                        }
                        else
                        {
                            reader.Skip();
                        }
                    }
                }
                if (key.HasValue)
                {
                    peak.Key = key.Value;
                    peaks.Add(peak);
                }
            }
        }

        private SkyTransition ReadTransition(SkyPrecursor precursor)
        {
            var reader = _reader;
            var transition = new SkyTransition
            {
                Precursor = precursor,
                FragmentType = reader.GetAttribute(@"fragment_type") ?? string.Empty,
                Ordinal = SkyXml.ParseInt(reader.GetAttribute(@"fragment_ordinal")) ?? 0,
                MassIndex = SkyXml.ParseInt(reader.GetAttribute(@"mass_index")) ?? 0,
                ProductCharge = SkyXml.ParseInt(reader.GetAttribute(@"product_charge")) ?? precursor.Charge,
                CustomIonName = reader.GetAttribute(@"measured_ion_name") ?? reader.GetAttribute(@"custom_ion_name"),
            };
            double? lossMass = SkyXml.ParseDouble(reader.GetAttribute(@"loss_neutral_mass"));
            var peaks = new List<SkyTransitionPeak>();
            if (SkyXml.EnterElement(reader))
            {
                while (SkyXml.NextChild(reader))
                {
                    switch (reader.LocalName)
                    {
                        case @"product_mz":
                            transition.ProductMz = double.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
                            break;
                        case @"losses":
                            transition.LostMass = lossMass ?? 0;
                            reader.Skip();
                            break;
                        case @"transition_results":
                            ReadTransitionPeaks(peaks);
                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }
            }
            transition.Peaks = peaks.ToArray();
            return transition;
        }

        private void ReadTransitionPeaks(List<SkyTransitionPeak> peaks)
        {
            var reader = _reader;
            if (!SkyXml.EnterElement(reader))
                return;
            while (SkyXml.NextChild(reader))
            {
                if (reader.LocalName != @"transition_peak")
                {
                    reader.Skip();
                    continue;
                }
                var key = _settings.GetResultKey(reader.GetAttribute(@"replicate"), reader.GetAttribute(@"file"), reader.GetAttribute(@"step"));
                string truncated = reader.GetAttribute(@"truncated");
                var peak = new SkyTransitionPeak
                {
                    Truncated = truncated != null ? XmlConvert.ToBoolean(truncated) : null,
                };
                double endTime = SkyXml.ParseFloat(reader.GetAttribute(@"end_time")) ?? 0;
                if (endTime != 0)
                {
                    peak.Area = Math.Max(0, SkyXml.ParseFloat(reader.GetAttribute(@"area")) ?? 0);
                    peak.Background = SkyXml.ParseFloat(reader.GetAttribute(@"background")) ?? 0;
                    peak.Height = SkyXml.ParseFloat(reader.GetAttribute(@"height")) ?? 0;
                    peak.RetentionTime = SkyXml.ParseFloat(reader.GetAttribute(@"retention_time")) ?? 0;
                    peak.StartTime = SkyXml.ParseFloat(reader.GetAttribute(@"start_time")) ?? 0;
                    peak.EndTime = endTime;
                    double fwhm = SkyXml.ParseFloat(reader.GetAttribute(@"fwhm")) ?? 0;
                    peak.Fwhm = double.IsNaN(fwhm) ? 0 : fwhm;
                    // Skyline reads the peak shape values only from an empty <transition_peak/>: when
                    // the peak has a note or annotations, it reads them after moving past the start
                    // tag, and loses them. Reproduced here so that the values match Skyline's.
                    if (reader.IsEmptyElement && reader.GetAttribute(@"std_dev") != null &&
                        reader.GetAttribute(@"skewness") != null && reader.GetAttribute(@"kurtosis") != null)
                    {
                        peak.ShapeCorrelation = SkyXml.ParseFloat(reader.GetAttribute(@"shape_correlation")) ?? 1;
                    }
                }
                reader.Skip();
                if (key.HasValue)
                {
                    peak.Key = key.Value;
                    peaks.Add(peak);
                }
            }
        }

        private SkyTransition FromProto(SkyPrecursor precursor, ProtoTransition proto)
        {
            var transition = new SkyTransition
            {
                Precursor = precursor,
                FragmentType = GetFragmentType(proto.FragmentType),
                Ordinal = proto.FragmentOrdinal,
                MassIndex = proto.MassIndex,
                // A charge of 0 means the same as the precursor's
                ProductCharge = proto.Charge != 0 ? proto.Charge : precursor.Charge,
                LostMass = proto.Losses.Count > 0 ? proto.LostMass : null,
                CustomIonName = proto.MeasuredIonName ?? proto.CustomIonName,
                ProductMz = Math.Round(proto.ProductMz, 6),
            };
            var peaks = new List<SkyTransitionPeak>();
            if (proto.Results != null)
            {
                foreach (var protoPeak in proto.Results.Peaks)
                {
                    var peak = FromProto(protoPeak);
                    if (peak != null)
                        peaks.Add(peak);
                }
            }
            transition.Peaks = peaks.ToArray();
            return transition;
        }

        private SkyTransitionPeak FromProto(ProtoTransitionPeak proto)
        {
            if (proto.ReplicateIndex < 0 || proto.ReplicateIndex >= _settings.Replicates.Count ||
                proto.FileIndexInReplicate < 0 || proto.FileIndexInReplicate >= _settings.Replicates[proto.ReplicateIndex].Files.Count)
            {
                return null;
            }
            var peak = new SkyTransitionPeak
            {
                Key = new SkyResultKey(proto.ReplicateIndex, proto.FileIndexInReplicate, proto.OptimizationStep),
                Truncated = proto.Truncated == ProtoOptionalBool.True ? true : proto.Truncated == ProtoOptionalBool.False ? false : null,
            };
            if (proto.EndRetentionTime != 0)
            {
                peak.Area = Math.Max(0, proto.Area);
                peak.Background = proto.BackgroundArea;
                peak.Height = proto.Height;
                peak.RetentionTime = proto.RetentionTime;
                peak.StartTime = proto.StartRetentionTime;
                peak.EndTime = proto.EndRetentionTime;
                peak.Fwhm = float.IsNaN(proto.Fwhm) ? 0 : proto.Fwhm;
                peak.ShapeCorrelation = proto.PeakShapeValues?.ShapeCorrelation;
            }
            return peak;
        }

        private static string GetFragmentType(ProtoIonType ionType)
        {
            return ionType switch
            {
                ProtoIonType.A => @"a",
                ProtoIonType.B => @"b",
                ProtoIonType.C => @"c",
                ProtoIonType.X => @"x",
                ProtoIonType.Y => @"y",
                ProtoIonType.Z => @"z",
                ProtoIonType.ZH => @"zh",
                ProtoIonType.ZHh => @"zhh",
                ProtoIonType.Precursor => @"precursor",
                _ => @"custom",
            };
        }
    }
}
