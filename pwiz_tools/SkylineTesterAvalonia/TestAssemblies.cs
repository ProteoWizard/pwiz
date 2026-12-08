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

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace pwiz.SkylineTesterAvalonia;

/// <summary>One test: a [TestMethod] of a [TestClass] in a test assembly.</summary>
internal sealed record TestCase(string AssemblyName, string ClassName, string MethodName)
{
    /// <summary>The name "dotnet test" filters on.</summary>
    public string FullyQualifiedName => ClassName + "." + MethodName;

    /// <summary>Names the test among those of every assembly, for remembering which are checked.</summary>
    public string Id => AssemblyName + ":" + FullyQualifiedName;
}

/// <summary>A built test assembly and the tests in it.</summary>
internal sealed record TestAssembly(string Name, string Path, IReadOnlyList<TestCase> Tests);

/// <summary>
/// Finds the built test assemblies in the source tree this program was built in, and reads the tests
/// in them from their metadata. Nothing is loaded, so reading does not lock a build or need the
/// assemblies the tests depend on.
/// </summary>
internal static class TestAssemblies
{
    /// <summary>The test projects that build on every platform, so the tests this program runs.</summary>
    public static readonly string[] NAMES = { @"Test", @"TestPortable" };

    private const string SOLUTION_FILE = @"Skyline.sln";

    /// <summary>pwiz_tools/Skyline of the source tree <paramref name="startDir"/> is in, or null.</summary>
    public static string? FindSkylineDir(string startDir)
    {
        for (var dir = new DirectoryInfo(startDir); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, SOLUTION_FILE)))
                return dir.FullName;
            var skylineDir = Path.Combine(dir.FullName, @"Skyline");
            if (File.Exists(Path.Combine(skylineDir, SOLUTION_FILE)))
                return skylineDir;
        }
        return null;
    }

    /// <summary>The configuration this program was built as, Debug or Release, or null.</summary>
    public static string? OwnConfiguration()
    {
        var segments = AppContext.BaseDirectory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.LastOrDefault(segment => segment is @"Debug" or @"Release");
    }

    /// <summary>
    /// The most recently built <paramref name="name"/>.dll in the project's bin folder, preferring the
    /// configuration this program was built as; null when the project has not been built.
    /// </summary>
    public static string? FindBuilt(string skylineDir, string name, string? configuration)
    {
        var binDir = Path.Combine(skylineDir, name, @"bin");
        if (!Directory.Exists(binDir))
            return null;
        return Directory.EnumerateFiles(binDir, name + @".dll", SearchOption.AllDirectories)
                        // Built to run, not a copy beside something else
                        .Where(path => File.Exists(Path.ChangeExtension(path, @".deps.json")))
                        .OrderByDescending(path => configuration != null && IsInConfiguration(path, configuration))
                        .ThenByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
    }

    private static bool IsInConfiguration(string path, string configuration)
    {
        return path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(configuration);
    }

    /// <summary>Reads the tests in the assembly at <paramref name="path"/>, sorted by test name.</summary>
    public static TestAssembly Read(string name, string path)
    {
        using var stream = File.OpenRead(path);
        using var peReader = new PEReader(stream);
        var metadata = peReader.GetMetadataReader();
        var tests = new List<TestCase>();
        foreach (var typeHandle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(typeHandle);
            if ((type.Attributes & TypeAttributes.Abstract) != 0 || !type.GetDeclaringType().IsNil ||
                !HasAttribute(metadata, type.GetCustomAttributes(), @"TestClassAttribute"))
            {
                continue;
            }
            var typeNamespace = metadata.GetString(type.Namespace);
            var className = metadata.GetString(type.Name);
            if (typeNamespace.Length > 0)
                className = typeNamespace + @"." + className;
            foreach (var methodHandle in type.GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                if (HasAttribute(metadata, method.GetCustomAttributes(), @"TestMethodAttribute"))
                    tests.Add(new TestCase(name, className, metadata.GetString(method.Name)));
            }
        }
        return new TestAssembly(name, path, tests.OrderBy(test => test.MethodName, StringComparer.Ordinal).ToList());
    }

    private static bool HasAttribute(MetadataReader metadata, CustomAttributeHandleCollection attributes, string attributeName)
    {
        return attributes.Any(handle => Equals(AttributeTypeName(metadata, metadata.GetCustomAttribute(handle)), attributeName));
    }

    private static string? AttributeTypeName(MetadataReader metadata, CustomAttribute attribute)
    {
        var typeHandle = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
            HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
            _ => default(EntityHandle),
        };
        return typeHandle.Kind switch
        {
            HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)typeHandle).Name),
            HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)typeHandle).Name),
            _ => null,
        };
    }
}
