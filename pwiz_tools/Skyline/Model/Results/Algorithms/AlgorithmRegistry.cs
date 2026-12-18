/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using pwiz.Algorithms;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// The algorithm libraries that are available to this process: Skyline's own, and those of
    /// the plug-ins that have been loaded. Documents refer to algorithms by name
    /// (<see cref="AlgorithmReference"/>), and this is where a name gets resolved.
    /// </summary>
    public static class AlgorithmRegistry
    {
        private static readonly object LOCK = new object();
        private static ImmutableList<LibraryEntry> _libraries =
            ImmutableList.Singleton(new LibraryEntry(BuiltInAlgorithmLibrary.INSTANCE));
        private static ConcurrentDictionary<AlgorithmReference, IPeakIntegrator> _peakIntegrators =
            new ConcurrentDictionary<AlgorithmReference, IPeakIntegrator>();

        private static ConcurrentDictionary<AlgorithmReference, IPeakDetector> _peakDetectors =
            new ConcurrentDictionary<AlgorithmReference, IPeakDetector>();

        private static ConcurrentDictionary<AlgorithmReference, AlgorithmPeakFeatureCalculator> _peakFeatureCalculators =
            new ConcurrentDictionary<AlgorithmReference, AlgorithmPeakFeatureCalculator>();

        private static ConcurrentDictionary<AlgorithmReference, IBackgroundEstimator> _backgroundEstimators =
            new ConcurrentDictionary<AlgorithmReference, IBackgroundEstimator>();

        public static IEnumerable<IAlgorithmLibrary> Libraries
        {
            get { return _libraries.Select(entry => entry.Library); }
        }

        /// <summary>
        /// Makes the algorithms of a library available, replacing any library of the same name.
        /// </summary>
        public static void Register(IAlgorithmLibrary library)
        {
            if (library.ContractMajorVersion != AlgorithmContract.MAJOR)
            {
                throw new InvalidDataException(string.Format(
                    ResultsResources.AlgorithmRegistry_Register_The_algorithm_library___0___was_built_for_version__1__of_the_algorithm_interface__but_this_version_of_Skyline_uses_version__2__,
                    library.Name, library.ContractMajorVersion, AlgorithmContract.MAJOR));
            }
            var entry = new LibraryEntry(library);
            lock (LOCK)
            {
                _libraries = ImmutableList.ValueOf(_libraries
                    .Where(existing => existing.Library.Name != library.Name).Append(entry));
                ClearCaches();
            }
        }

        /// <summary>
        /// Removes a library that was added with <see cref="Register"/>.
        /// </summary>
        public static bool Unregister(string libraryName)
        {
            lock (LOCK)
            {
                var libraries = ImmutableList.ValueOf(_libraries.Where(existing =>
                    existing.Library.Name != libraryName ||
                    ReferenceEquals(existing.Library, BuiltInAlgorithmLibrary.INSTANCE)));
                if (libraries.Count == _libraries.Count)
                    return false;
                _libraries = libraries;
                ClearCaches();
                return true;
            }
        }

        /// <summary>
        /// Returns the algorithm of the given kind with the given names, or null if there is none.
        /// </summary>
        public static T FindAlgorithm<T>(string libraryName, string algorithmName) where T : class, IAlgorithm
        {
            var entry = _libraries.FirstOrDefault(library => library.Library.Name == libraryName);
            return entry?.Algorithms.OfType<T>().FirstOrDefault(algorithm => algorithm.Name == algorithmName);
        }

        /// <summary>
        /// Returns the algorithm that a document refers to, or throws an exception which says
        /// that it is missing.
        /// </summary>
        public static T GetAlgorithm<T>(AlgorithmReference reference) where T : class, IAlgorithm
        {
            var algorithm = FindAlgorithm<T>(reference.Library, reference.Algorithm);
            if (algorithm == null)
            {
                throw new InvalidDataException(string.Format(
                    ResultsResources.AlgorithmRegistry_GetAlgorithm_The_algorithm___0___from___1___is_not_available__Install_the_tool_that_provides_it_,
                    reference.Algorithm, reference.Library));
            }
            return algorithm;
        }

        /// <summary>
        /// Returns the configured peak integrator that a document refers to.
        /// </summary>
        public static IPeakIntegrator GetPeakIntegrator(AlgorithmReference reference,
            out IPeakIntegrationAlgorithm algorithm)
        {
            var peakIntegrators = _peakIntegrators;
            algorithm = GetAlgorithm<IPeakIntegrationAlgorithm>(reference);
            if (!peakIntegrators.TryGetValue(reference, out var peakIntegrator))
            {
                peakIntegrator = algorithm.CreateIntegrator(GetParameterValues(algorithm, reference));
                peakIntegrators[reference] = peakIntegrator;
            }
            return peakIntegrator;
        }

        /// <summary>
        /// Returns a reference, with no parameter values, to each algorithm of the given kind
        /// in the libraries which are available.
        /// </summary>
        public static IList<AlgorithmReference> ListAlgorithms<T>() where T : class, IAlgorithm
        {
            return _libraries.SelectMany(entry => entry.Algorithms.OfType<T>()
                .Select(algorithm => new AlgorithmReference(entry.Library.Name, algorithm.Name))).ToList();
        }

        /// <summary>
        /// Returns the algorithm of the given kind that a reference names, after checking that
        /// every parameter the reference gives a value to is a parameter of the algorithm.
        /// </summary>
        /// <exception cref="InvalidDataException">The algorithm is not available, or has no such parameter</exception>
        public static T ValidateReference<T>(AlgorithmReference reference) where T : class, IAlgorithm
        {
            var algorithm = GetAlgorithm<T>(reference);
            var parameterNames = new HashSet<string>((algorithm.Parameters ?? Array.Empty<AlgorithmParameter>())
                .Select(parameter => parameter.Name));
            foreach (var parameter in reference.Parameters)
            {
                if (!parameterNames.Contains(parameter.Key))
                {
                    throw new InvalidDataException(string.Format(
                        ResultsResources.AlgorithmRegistry_ValidateReference_The_algorithm___0___has_no_parameter_named___1___,
                        reference.Algorithm, parameter.Key));
                }
            }
            return algorithm;
        }

        /// <summary>
        /// Returns the configured background estimator that a document refers to.
        /// </summary>
        public static IBackgroundEstimator GetBackgroundEstimator(AlgorithmReference reference,
            out IBackgroundAlgorithm algorithm)
        {
            var backgroundEstimators = _backgroundEstimators;
            algorithm = GetAlgorithm<IBackgroundAlgorithm>(reference);
            if (!backgroundEstimators.TryGetValue(reference, out var backgroundEstimator))
            {
                backgroundEstimator = algorithm.CreateEstimator(GetParameterValues(algorithm, reference));
                backgroundEstimators[reference] = backgroundEstimator;
            }
            return backgroundEstimator;
        }

        /// <summary>
        /// Returns the configured peak detector that a document refers to.
        /// </summary>
        public static IPeakDetector GetPeakDetector(AlgorithmReference reference,
            out IPeakDetectionAlgorithm algorithm)
        {
            var peakDetectors = _peakDetectors;
            algorithm = GetAlgorithm<IPeakDetectionAlgorithm>(reference);
            if (!peakDetectors.TryGetValue(reference, out var peakDetector))
            {
                peakDetector = algorithm.CreateDetector(GetParameterValues(algorithm, reference));
                peakDetectors[reference] = peakDetector;
            }
            return peakDetector;
        }

        /// <summary>
        /// Returns the peak score that a document refers to, as a peak feature calculator.
        /// </summary>
        public static AlgorithmPeakFeatureCalculator GetPeakFeatureCalculator(AlgorithmReference reference)
        {
            var peakFeatureCalculators = _peakFeatureCalculators;
            if (!peakFeatureCalculators.TryGetValue(reference, out var calculator))
            {
                var algorithm = GetAlgorithm<IPeakScoreAlgorithm>(reference);
                calculator = new AlgorithmPeakFeatureCalculator(reference, algorithm,
                    algorithm.CreateScorer(GetParameterValues(algorithm, reference)));
                peakFeatureCalculators[reference] = calculator;
            }
            return calculator;
        }

        /// <summary>
        /// Returns the peak score with the given name (see <see cref="AlgorithmPeakFeatureCalculator.MakeName"/>),
        /// with the default values of its parameters, or null if no library that is available
        /// has a score of that name.
        /// </summary>
        public static AlgorithmPeakFeatureCalculator FindPeakFeatureCalculator(string name)
        {
            var reference = AlgorithmPeakFeatureCalculator.ParseName(name);
            if (reference == null ||
                FindAlgorithm<IPeakScoreAlgorithm>(reference.Library, reference.Algorithm) == null)
            {
                return null;
            }
            return GetPeakFeatureCalculator(reference);
        }

        /// <summary>
        /// Returns the values of all of the parameters of an algorithm: the values in the
        /// reference, and the default values of the parameters which it does not mention.
        /// </summary>
        public static IReadOnlyDictionary<string, string> GetParameterValues(IAlgorithm algorithm,
            AlgorithmReference reference)
        {
            var values = new Dictionary<string, string>();
            foreach (var parameter in algorithm.Parameters)
            {
                values[parameter.Name] = parameter.DefaultValue;
            }
            foreach (var parameter in reference.Parameters)
            {
                values[parameter.Key] = parameter.Value;
            }
            return values;
        }

        private static void ClearCaches()
        {
            _peakIntegrators = new ConcurrentDictionary<AlgorithmReference, IPeakIntegrator>();
            _peakDetectors = new ConcurrentDictionary<AlgorithmReference, IPeakDetector>();
            _backgroundEstimators = new ConcurrentDictionary<AlgorithmReference, IBackgroundEstimator>();
            _peakFeatureCalculators = new ConcurrentDictionary<AlgorithmReference, AlgorithmPeakFeatureCalculator>();
        }

        private class LibraryEntry
        {
            public LibraryEntry(IAlgorithmLibrary library)
            {
                Library = library;
                Algorithms = ImmutableList.ValueOf(library.GetAlgorithms());
            }

            public IAlgorithmLibrary Library { get; }
            public ImmutableList<IAlgorithm> Algorithms { get; }
        }
    }
}
