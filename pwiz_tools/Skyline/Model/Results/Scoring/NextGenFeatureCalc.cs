/*
 * Original author: Dario Amodei <jegertso .at .u.washington.edu>,
 *                  Mallick Lab, Department of Radiology, Stanford
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.Linq;
using System.Runtime.CompilerServices;
using pwiz.Common.Collections;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.Results.Scoring
{
   /// <summary>
    /// Calculates the average mass error for one particular type of ion 
    /// </summary>
    public abstract class MassErrorCalc : SummaryPeakFeatureCalculator
    {
        protected MassErrorCalc(string headerName) : base(headerName) { }

        protected override float Calculate(PeakScoringContext context,
                                           IPeptidePeakData<ISummaryPeakData> summaryPeakData)
        {
            bool noTransitions = true;
            bool allZeroWeights = true;
            // Use running mean calculation to avoid allocations which show up in a profiler
            double weightedMeanMassError = 0;
            double totalWeight = 0;
            double unweightedMeanMassError = 0;
            int totalSeen = 0;
            foreach (var pdTran in GetIonTypes(GetTransitionGroups(summaryPeakData)))
            {
                noTransitions = false;
                var peakData = pdTran.PeakData;
                double? massError = peakData.MassError;
                if (massError.HasValue)
                {
                    double error = MassErrorFunction(massError.Value);
                    double weight = GetWeight(peakData);
                    if (weight != 0)
                    {
                        allZeroWeights = false;
                        totalWeight += weight;
                        weightedMeanMassError += (error - weightedMeanMassError) * weight / totalWeight;
                    }
                    totalSeen++;
                    unweightedMeanMassError += (error - unweightedMeanMassError) / totalSeen;
                }
            }

            // If there are no qualifying transitions, return NaN
            if (noTransitions)
                return float.NaN;
            // If there are qualifying tranistions but they all have null mass error,
            // then return maximum possible mass error
            if (totalSeen == 0)
                return (float) MaximumValue(context);
            if (allZeroWeights)
                return (float) unweightedMeanMassError;
            return (float) weightedMeanMassError;
        }

        protected double GetWeight(ISummaryPeakData peakData)
        {
            return peakData.Area;
        }

        public override bool IsReversedScore { get { return true; } }

        protected abstract double MassErrorFunction(double massError);

        protected abstract IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData);

        protected abstract IList<ITransitionPeakData<TData>> GetIonTypes<TData>(IList<ITransitionGroupPeakData<TData>> tranGroupPeakDatas);

        protected abstract double MaximumValue(PeakScoringContext context);
    }

    /// <summary>
    /// Calculates the average mass error over product ions 
    /// </summary>
    public class NextGenProductMassErrorCalc : MassErrorCalc
    {
        public NextGenProductMassErrorCalc() : base(@"Product mass error") {}

        public override string Name
        {
            get { return ScoringResources.NextGenProductMassErrorCalc_NextGenProductMassErrorCalc_Product_mass_error; }
        }

        protected override double MassErrorFunction(double massError)
        {
            return Math.Abs(massError);
        }

        protected override IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData)
        {
            return MQuestHelpers.GetAnalyteGroups(summaryPeakData);
        }

        protected override IList<ITransitionPeakData<TData>> GetIonTypes<TData>(IList<ITransitionGroupPeakData<TData>> tranGroupPeakDatas)
        {
            return MQuestHelpers.GetMs2IonTypes(tranGroupPeakDatas);
        }

        protected override double MaximumValue(PeakScoringContext context)
        {
            return MQuestHelpers.GetMaximumProductMassError(context);
        }
    }

    /// <summary>
    /// Calculates the average mass error over product ions for the standard isotope label
    /// </summary>
    public class NextGenStandardProductMassErrorCalc : MassErrorCalc
    {
        public NextGenStandardProductMassErrorCalc() : base(@"Standard product mass error") { }

        public override string Name
        {
            get { return ScoringResources.NextGenStandardProductMassErrorCalc_Name_Standard_product_mass_error; }
        }

        protected override double MassErrorFunction(double massError)
        {
            return Math.Abs(massError);
        }

        protected override IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData)
        {
            return MQuestHelpers.GetStandardGroups(summaryPeakData);
        }

        protected override IList<ITransitionPeakData<TData>> GetIonTypes<TData>(IList<ITransitionGroupPeakData<TData>> tranGroupPeakDatas)
        {
            return MQuestHelpers.GetMs2IonTypes(tranGroupPeakDatas);
        }

        protected override double MaximumValue(PeakScoringContext context)
        {
            return MQuestHelpers.GetMaximumProductMassError(context);
        }

        public override bool IsReferenceScore { get { return true; } }
    }

    /// <summary>
    /// Calculates the average mass error over product ions 
    /// </summary>
    public class NextGenProductMassErrorSquaredCalc : MassErrorCalc
    {
        public NextGenProductMassErrorSquaredCalc() : base(@"Product mass error squared") { }

        public override string Name
        {
            get { return ScoringResources.NextGenProductMassErrorCalc_NextGenProductMassErrorCalc_Product_mass_error; }
        }

        protected override double MassErrorFunction(double massError)
        {
            return massError * massError;
        }

        protected override IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData)
        {
            return MQuestHelpers.GetAnalyteGroups(summaryPeakData);
        }

        protected override IList<ITransitionPeakData<TData>> GetIonTypes<TData>(IList<ITransitionGroupPeakData<TData>> tranGroupPeakDatas)
        {
            return MQuestHelpers.GetMs2IonTypes(tranGroupPeakDatas);
        }

        protected override double MaximumValue(PeakScoringContext context)
        {
            return MQuestHelpers.GetMaximumProductMassError(context);
        }
    }

    /// <summary>
    /// Calculates the average mass error over precursor ions 
    /// </summary>
    public class NextGenPrecursorMassErrorCalc : MassErrorCalc
    {
        public NextGenPrecursorMassErrorCalc() : base(@"Precursor mass error") {}

        public override string Name
        {
            get { return ScoringResources.NextGenPrecursorMassErrorCalc_NextGenPrecursorMassErrorCalc_Precursor_mass_error; }
        }

        protected override double MassErrorFunction(double massError)
        {
            return Math.Abs(massError);
        }

        protected override IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData)
        {
            return MQuestHelpers.GetAnalyteGroups(summaryPeakData);
        }

        protected override IList<ITransitionPeakData<TData>> GetIonTypes<TData>(IList<ITransitionGroupPeakData<TData>> tranGroupPeakDatas)
        {
            return MQuestHelpers.GetMs1IonTypes(tranGroupPeakDatas);
        }

        protected override double MaximumValue(PeakScoringContext context)
        {
            return MQuestHelpers.GetMaximumPrecursorMassError(context);
        }

        public override bool IsMs1Score { get { return true; } }
    }

    /// <summary>
    /// Calculates the isotope dot product (idotp) of the MS1 transitions.
    /// If there is more than one transition group in the peptide,
    /// computes the average of the idotp of the transition groups
    /// </summary>
    public class NextGenIsotopeDotProductCalc : SummaryPeakFeatureCalculator
    {
        public NextGenIsotopeDotProductCalc() : base(@"Precursor isotope dot product") { }

        public override string Name
        {
            get { return ScoringResources.NextGenIsotopeDotProductCalc_NextGenIsotopeDotProductCalc_Precursor_isotope_dot_product; }
        }

        protected override float Calculate(PeakScoringContext context, IPeptidePeakData<ISummaryPeakData> summaryPeakData)
        {
            return MQuestHelpers.CalculateIdotp(context, summaryPeakData);
        }

        public override bool IsReversedScore { get { return false; } }

        public override bool IsMs1Score { get { return true; } }
    }


    /// <summary>
    /// Calculates the shape correlation score between MS1 ions and MS2 ions
    /// </summary>
    public class NextGenCrossWeightedShapeCalc : AbstractMQuestWeightedShapeCalc<NextGenCrossCorrelations>
    {
        public NextGenCrossWeightedShapeCalc() : base(@"Precursor-product shape score") { }

        public override string Name
        {
            get { return ScoringResources.NextGenCrossWeightedShapeCalc_NextGenCrossWeightedShapeCalc_Precursor_product_shape_score; }
        }

        public override bool IsMs1Score { get { return true; } }

        protected override IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData)
        {
            return MQuestHelpers.GetBestAvailableGroups(summaryPeakData);
        }

        protected override IList<ITransitionPeakData<IDetailedPeakData>> FilterIons(IList<ITransitionGroupPeakData<IDetailedPeakData>> tranGroupPeakDatas)
        {
            return GetMaxAreaIon(MQuestHelpers.GetMs2IonTypes(tranGroupPeakDatas));
        }

        protected override IList<ITransitionPeakData<IDetailedPeakData>> FilterCrossIons(IList<ITransitionGroupPeakData<IDetailedPeakData>> tranGroupPeakDatas)
        {
            return GetMaxAreaIon(MQuestHelpers.GetMs1IonTypes(tranGroupPeakDatas));
        }

        private ITransitionPeakData<IDetailedPeakData>[] GetMaxAreaIon(IEnumerable<ITransitionPeakData<IDetailedPeakData>> tranPeakDatas)
        {
            float maxArea = float.MinValue;
            ITransitionPeakData<IDetailedPeakData> maxTran = null;
            foreach (var tran in tranPeakDatas)
            {
                if (tran.PeakData.Area > maxArea)
                {
                    maxTran = tran;
                    maxArea = tran.PeakData.Area;
                }
            }
            return maxTran != null ? new[] {maxTran} : new ITransitionPeakData<IDetailedPeakData>[0];
        }


        /// <summary>
        /// No score caching for this calculator
        /// </summary>
        protected override float? GetCachedScore(PeakScoringContext context,
            IList<ITransitionGroupPeakData<IDetailedPeakData>> tranGroups)
        {
            return null;
        }

        /// <summary>
        /// No score caching for this calculator
        /// </summary>
        protected override float SetCachedScore(PeakScoringContext context,
            IList<ITransitionGroupPeakData<IDetailedPeakData>> tranGroups, float score)
        {
            return score;
        }
    }

    public class NextGenCrossCorrelations : MQuestAnalyteCrossCorrelations
    {
    }

    /// <summary>
    /// Calculates the signal to noise ratio in chromatographic space at the position of interest 
    /// </summary>
    public abstract class AbstractNextGenSignalNoiseCalc : DetailedPeakFeatureCalculator
    {
        /// <summary>
        /// Each chromatogram's intensities in sorted order, shared by all of its candidate peaks, and
        /// released along with the intensities
        /// </summary>
        private static readonly ConditionalWeakTable<ArrayBackedImmutableList<float>, float[]> _sortedIntensities =
            new ConditionalWeakTable<ArrayBackedImmutableList<float>, float[]>();

        protected AbstractNextGenSignalNoiseCalc(string headerName) : base(headerName) { }

        protected override float Calculate(PeakScoringContext context,
                                           IPeptidePeakData<IDetailedPeakData> summaryPeakData)
        {
            var tranGroupPeakDatas = GetTransitionGroups(summaryPeakData);
            if (tranGroupPeakDatas.Count == 0)
                return float.NaN;
            var snValues = new List<double>();
            var weights = new List<double>();
            foreach (var pdTran in GetIonTypes(tranGroupPeakDatas))
            {
                var peakData = pdTran.PeakData;
                if (peakData == null || peakData.Intensities == null || peakData.Intensities.Count == 0)
                    continue;
                double? snValue = GetSnValue(peakData);
                if (snValue.HasValue)
                {
                    snValues.Add(Math.Abs(snValue.Value));
                    weights.Add(GetWeight(peakData));
                }
            }
            if (snValues.Count == 0)
                return float.NaN;
            var snStats = new Statistics(snValues);
            var weightsStats = new Statistics(weights);
            if (weights.All(weight => weight == 0))
                return 0;
            return (float)snStats.Mean(weightsStats);
        }

        protected double GetWeight(ISummaryPeakData peakData)
        {
            return peakData.Area;
        }

        protected double? GetSnValue(IDetailedPeakData peakData)
        {
            const int halfRange = 500;
            int startNoiseCalc = Math.Max(peakData.StartIndex - halfRange, 0);
            int endNoiseCalc = Math.Min(peakData.EndIndex + halfRange, peakData.Intensities.Count);
            if (peakData.StartIndex > peakData.Intensities.Count || peakData.StartIndex == -1 || peakData.EndIndex == -1)
                return null;
            int intensityCount = (endNoiseCalc - peakData.EndIndex) + (peakData.StartIndex - startNoiseCalc);
            if (intensityCount == 0)
                return 0;
            double peakHeight = Math.Max(peakData.Intensities[peakData.TimeIndex], 1);
            // If there is no medianNoise, set it to 1.0
            double medianNoise = Math.Max(GetNoiseMedian(peakData.Intensities, peakData.StartIndex,
                peakData.EndIndex, startNoiseCalc, endNoiseCalc), 1);
            if (peakHeight == 0)
                return 0;
            return Math.Log10(peakHeight / medianNoise);
        }

        public override bool IsReversedScore { get { return false; } }

        protected abstract IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData);

        protected virtual IList<ITransitionPeakData<TData>> GetIonTypes<TData>(IList<ITransitionGroupPeakData<TData>> tranGroupPeakDatas)
        {
            return MQuestHelpers.GetDefaultIonTypes(tranGroupPeakDatas);
        }

        /// <summary>
        /// Returns the upper median of the intensities from the start of the noise range up to, but not
        /// including, the peak start, and from the peak end up to, but not including, the end of the noise range
        /// </summary>
        public static double GetNoiseMedian(IList<float> intensityValues, int peakStart, int peakEnd,
            int noiseStart, int noiseEnd)
        {
            // An ArrayBackedImmutableList, as chromatogram intensities are, gives a span without copying
            // and a key for the shared sort. Any other list takes the general path below.
            var intensityList = intensityValues as ArrayBackedImmutableList<float>;
            int beforeCount = Math.Max(peakStart - noiseStart, 0);
            int afterCount = Math.Max(noiseEnd - peakEnd, 0);
            int noiseCount = beforeCount + afterCount;
            if (noiseCount == 0)
                return double.NaN;

            // When the noise range covers the whole chromatogram, the noise is everything outside the
            // peak. Every candidate peak of a transition then shares one sort of its intensities, and
            // only the peak's own few intensities are sorted here.
            if (intensityList != null && noiseStart == 0 && noiseEnd == intensityList.Count &&
                0 <= peakStart && peakStart <= peakEnd && peakEnd <= intensityList.Count)
            {
                var intensities = intensityList.AsSpan();
                var sortedIntensities = _sortedIntensities.GetValue(intensityList, SortIntensities);
                int peakWidth = peakEnd - peakStart;
                if (peakWidth == 0)
                    return ArrayUtil.NthItemExcluding(sortedIntensities, ReadOnlySpan<float>.Empty, noiseCount / 2);
                var peakBuffer = System.Buffers.ArrayPool<float>.Shared.Rent(peakWidth);
                try
                {
                    var peakIntensities = peakBuffer.AsSpan(0, peakWidth);
                    intensities.Slice(peakStart, peakWidth).CopyTo(peakIntensities);
                    peakIntensities.Sort();
                    return ArrayUtil.NthItemExcluding(sortedIntensities, peakIntensities, noiseCount / 2);
                }
                finally
                {
                    System.Buffers.ArrayPool<float>.Shared.Return(peakBuffer);
                }
            }

            // A buffer from the shared pool, since this runs for every transition of every candidate peak
            var noiseBuffer = System.Buffers.ArrayPool<float>.Shared.Rent(noiseCount);
            try
            {
                var noise = noiseBuffer.AsSpan(0, noiseCount);
                CopyIntensities(intensityValues, noiseStart, noise.Slice(0, beforeCount));
                CopyIntensities(intensityValues, peakEnd, noise.Slice(beforeCount, afterCount));
                return ArrayUtil.QNthItemOfSpan(noise, noiseCount / 2);
            }
            finally
            {
                System.Buffers.ArrayPool<float>.Shared.Return(noiseBuffer);
            }
        }

        /// <summary>
        /// Copies as many intensities as the destination holds, from the given start, without copying the
        /// rest of the list
        /// </summary>
        private static void CopyIntensities(IList<float> intensityValues, int start, Span<float> destination)
        {
            if (destination.Length == 0)
                return;
            if (intensityValues is ArrayBackedImmutableList<float> intensityList)
                intensityList.AsSpan().Slice(start, destination.Length).CopyTo(destination);
            else if (intensityValues is float[] intensityArray)
                intensityArray.AsSpan(start, destination.Length).CopyTo(destination);
            else
            {
                for (int i = 0; i < destination.Length; i++)
                    destination[i] = intensityValues[start + i];
            }
        }

        private static float[] SortIntensities(ArrayBackedImmutableList<float> intensities)
        {
            var sorted = intensities.ToArray();
            Array.Sort(sorted);
            return sorted;
        }
    }

    public class NextGenSignalNoiseCalc : AbstractNextGenSignalNoiseCalc
    {
        public NextGenSignalNoiseCalc() : base(@"Signal to noise") { }

        public override string Name
        {
            get { return ScoringResources.NextGenSignalNoiseCalc_NextGenSignalNoiseCalc_Signal_to_noise; }
        }

        protected override IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData)
        {
            return MQuestHelpers.GetAnalyteGroups(summaryPeakData);
        }
    }

    public class NextGenStandardSignalNoiseCalc : AbstractNextGenSignalNoiseCalc
    {
        public NextGenStandardSignalNoiseCalc() : base(@"Standard signal to noise") { }

        public override string Name
        {
            get { return ScoringResources.NextGenStandardSignalNoiseCalc_Name_Standard_signal_to_noise; }
        }

        protected override IList<ITransitionGroupPeakData<TData>> GetTransitionGroups<TData>(
            IPeptidePeakData<TData> summaryPeakData)
        {
            return MQuestHelpers.GetStandardGroups(summaryPeakData);
        }

        public override bool IsReferenceScore { get { return true; } }
    }
}
