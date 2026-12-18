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
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using pwiz.Algorithms;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// Loads algorithm libraries from assemblies which are not part of Skyline.
    /// </summary>
    public static class AlgorithmLibraryLoader
    {
        /// <summary>
        /// Loads the algorithm library in an assembly and makes its algorithms available.
        /// <para>The assembly gets a load context of its own, so that the assemblies it depends
        /// on (found in the same folder) cannot be confused with those of Skyline or of another
        /// library. Only the assembly which defines the algorithm interfaces is shared with
        /// Skyline. Assemblies are read into memory, so the files can be replaced or deleted
        /// while Skyline is running.</para>
        /// </summary>
        /// <param name="assemblyPath">The path to an assembly with an <see cref="AlgorithmLibraryAttribute"/></param>
        /// <returns>The library, which has been given to <see cref="AlgorithmRegistry.Register"/></returns>
        public static IAlgorithmLibrary Load(string assemblyPath)
        {
            assemblyPath = Path.GetFullPath(assemblyPath);
            Type libraryType;
            IAlgorithmLibrary library = null;
            try
            {
                var loadContext = new LibraryLoadContext(assemblyPath);
                var assembly = loadContext.LoadAssembly(assemblyPath);
                libraryType = assembly.GetCustomAttribute<AlgorithmLibraryAttribute>()?.LibraryType;
                if (libraryType != null && typeof(IAlgorithmLibrary).IsAssignableFrom(libraryType))
                {
                    library = (IAlgorithmLibrary)Activator.CreateInstance(libraryType);
                }
            }
            catch (Exception exception) when (exception is IOException || exception is BadImageFormatException ||
                                              exception is TypeLoadException || exception is MissingMethodException ||
                                              exception is TargetInvocationException ||
                                              exception is UnauthorizedAccessException ||
                                              exception is InvalidOperationException)
            {
                throw new InvalidDataException(string.Format(
                    ResultsResources.AlgorithmLibraryLoader_Load_Failed_to_load_the_algorithm_library___0___,
                    assemblyPath), exception);
            }
            if (library == null)
            {
                throw new InvalidDataException(string.Format(
                    ResultsResources.AlgorithmLibraryLoader_Load_The_file___0___is_not_an_algorithm_library_,
                    assemblyPath));
            }
            AlgorithmRegistry.Register(library);
            return library;
        }

        private class LibraryLoadContext : AssemblyLoadContext
        {
            private static readonly string CONTRACT_ASSEMBLY_NAME = typeof(IAlgorithmLibrary).Assembly.GetName().Name;
            private readonly AssemblyDependencyResolver _resolver;

            public LibraryLoadContext(string assemblyPath) : base(Path.GetFileNameWithoutExtension(assemblyPath))
            {
                _resolver = new AssemblyDependencyResolver(assemblyPath);
            }

            public Assembly LoadAssembly(string assemblyPath)
            {
                using var stream = new MemoryStream(File.ReadAllBytes(assemblyPath));
                return LoadFromStream(stream);
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                // The library and Skyline must agree on what the algorithm interfaces are, so the
                // library gets the assembly that Skyline has
                if (assemblyName.Name == CONTRACT_ASSEMBLY_NAME)
                    return null;
                string assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
                // Anything not found beside the library comes from Skyline, such as the .NET assemblies
                return assemblyPath == null ? null : LoadAssembly(assemblyPath);
            }

            protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            {
                string libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
                return libraryPath == null ? IntPtr.Zero : LoadUnmanagedDllFromPath(libraryPath);
            }
        }
    }
}
