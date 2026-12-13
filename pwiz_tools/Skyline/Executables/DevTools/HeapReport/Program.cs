/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Diagnostics.Runtime;

namespace HeapReport
{
    /// <summary>
    /// Writes what a running .NET process holds on its managed heap, as text: bytes by type, and
    /// bytes by the type and field that hold them. It is the question a dotMemory workspace is
    /// opened to answer, without the GUI, so a held-memory figure can be read, compared between
    /// builds and checked against a goal from a script.
    ///
    /// <para>The process is read through a snapshot of it (ClrMD, as
    /// <c>TestRunnerLib.GcRootReporter</c> does for leaks), so it need not be stopped. The heap
    /// is reported as it stands: collect in the target first if only live objects should count.</para>
    /// </summary>
    internal static class Program
    {
        private const int DEFAULT_TOP = 40;
        private const int MAX_ROOT_PATHS = 3;
        private const int MAX_CHAIN = 24;
        // Objects this large are few, and one shared by many holders of the same kind (an array
        // every closure of a loop captures) would otherwise be counted once for each of them.
        private const ulong LARGE_OBJECT_BYTES = 85000;

        public static int Main(string[] args)
        {
            int pid = 0;
            string? label = null;
            string? outPath = null;
            int top = DEFAULT_TOP;
            bool holders = true;
            var rootTypes = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--label" && i + 1 < args.Length)
                    label = args[++i];
                else if (arg == "--out" && i + 1 < args.Length)
                    outPath = args[++i];
                else if (arg == "--top" && i + 1 < args.Length)
                    top = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (arg == "--types-only")
                    holders = false;
                else if (arg == "--roots" && i + 1 < args.Length)
                    rootTypes.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries));
                else if (pid == 0 && int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
                    pid = parsed;
                else
                    return Usage();
            }
            if (pid == 0)
                return Usage();

            var report = new StringBuilder();
            int exitCode = 0;
            try
            {
                WriteReport(report, pid, label, top, holders, rootTypes);
            }
            catch (Exception x)
            {
                // A snapshot can fail for reasons outside the target: no access, a collection in
                // progress. Say so in the report so the caller's log shows why it is short.
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "unavailable: {0}: {1}", x.GetType().Name, x.Message));
                exitCode = 1;
            }

            if (outPath == null)
                Console.Out.Write(report.ToString());
            else
                File.WriteAllText(outPath, report.ToString());
            return exitCode;
        }

        private static int Usage()
        {
            Console.Error.WriteLine("Usage: HeapReport <pid> [--label <text>] [--out <file>] [--top <rows>] [--types-only] [--roots <Type>[,<Type>...]]");
            Console.Error.WriteLine("  Writes the managed heap of the process by type and by the fields that hold it.");
            Console.Error.WriteLine("  --types-only leaves out the by-holder table, which is most of the time a report takes.");
            Console.Error.WriteLine("  --roots prints root chains to the first instances of the named types (simple names).");
            return 2;
        }

        private static void WriteReport(StringBuilder report, int pid, string? label, int top, bool holders, List<string> rootTypes)
        {
            var watch = Stopwatch.StartNew();
            using var dataTarget = DataTarget.CreateSnapshotAndAttach(pid);
            var clrInfo = dataTarget.ClrVersions.FirstOrDefault();
            if (clrInfo == null)
                throw new InvalidOperationException("no CLR found in the process");
            using var runtime = clrInfo.CreateRuntime();
            var heap = runtime.Heap;
            if (!heap.CanWalkHeap)
                throw new InvalidOperationException("the heap is not walkable (a collection may be in progress)");

            var byType = new Dictionary<string, Tally>();
            var byHolder = new Dictionary<string, Tally>();
            var largeCredited = new HashSet<(string, ulong)>();
            var bySegment = new SortedDictionary<string, Tally>();
            var rootTargets = new Dictionary<string, List<ulong>>();
            var total = new Tally();
            var free = new Tally();
            foreach (var segment in heap.Segments)
            {
                string kind = segment.Kind.ToString();
                if (!bySegment.TryGetValue(kind, out var segmentTally))
                    bySegment[kind] = segmentTally = new Tally();
                foreach (var obj in segment.EnumerateObjects())
                {
                    var type = obj.Type;
                    if (type == null)
                        continue;
                    ulong size = obj.Size;
                    if (type.IsFree)
                    {
                        free.Add(size);
                        continue;
                    }
                    string typeName = type.Name ?? "?";
                    total.Add(size);
                    segmentTally.Add(size);
                    Add(byType, typeName, size);
                    if (rootTypes.Count > 0)
                    {
                        string simple = SimpleName(typeName);
                        if (rootTypes.Contains(simple))
                        {
                            if (!rootTargets.TryGetValue(simple, out var addresses))
                                rootTargets[simple] = addresses = new List<ulong>();
                            if (addresses.Count < MAX_ROOT_PATHS)
                                addresses.Add(obj.Address);
                        }
                    }
                    if (!holders || !type.ContainsPointers)
                        continue;
                    // Credit each object this one references to the field that references it. An
                    // object referenced from two places is credited to both, but a large one only
                    // once to any one kind of holder.
                    foreach (var reference in obj.EnumerateReferencesWithFields(false, false))
                    {
                        var child = reference.Object;
                        var childType = child.Type;
                        if (childType == null)
                            continue;
                        string via = reference.Field != null ? "." + reference.Field.Name : "[]";
                        string holder = SimpleName(typeName) + via + " -> " + SimpleName(childType.Name ?? "?");
                        ulong childSize = child.Size;
                        if (childSize >= LARGE_OBJECT_BYTES && !largeCredited.Add((holder, child.Address)))
                            continue;
                        Add(byHolder, holder, childSize);
                    }
                }
            }

            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "HeapReport pid {0}{1}  {2:yyyy-MM-dd HH:mm:ss}",
                pid, label == null ? string.Empty : "  " + label, DateTime.Now));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "objects {0:N0} in {1}; free space {2}; walked in {3:F0} s",
                total.Count, Gb(total.Bytes), Gb(free.Bytes), watch.Elapsed.TotalSeconds));
            report.AppendLine();
            report.AppendLine("By segment kind");
            foreach (var pair in bySegment)
                report.AppendLine(Row(pair.Value, pair.Key));
            report.AppendLine();
            report.AppendLine("By type (own bytes)");
            WriteTop(report, byType, top);
            if (holders)
            {
                report.AppendLine();
                report.AppendLine("By holder (bytes of the objects each field or array references directly; an object two kinds of holder reference counts under both)");
                WriteTop(report, byHolder, top);
            }

            foreach (string typeName in rootTypes)
            {
                report.AppendLine();
                if (!rootTargets.TryGetValue(typeName, out var addresses))
                {
                    report.AppendLine(typeName + ": no instance on the heap");
                    continue;
                }
                report.AppendLine("Roots of " + typeName);
                var gcRoot = new GCRoot(heap, addresses);
                int paths = 0;
                foreach (var (root, chain) in gcRoot.EnumerateRootPaths())
                {
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture, "  root {0}: {1}", root.RootKind, FormatChain(heap, chain)));
                    if (++paths >= MAX_ROOT_PATHS)
                        break;
                }
                if (paths == 0)
                    report.AppendLine("  no root path found (garbage not yet collected)");
            }
        }

        private static void WriteTop(StringBuilder report, Dictionary<string, Tally> tallies, int top)
        {
            foreach (var pair in tallies.OrderByDescending(p => p.Value.Bytes).Take(top))
                report.AppendLine(Row(pair.Value, pair.Key));
        }

        private static string Row(Tally tally, string name)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0,10}  {1,13:N0}  {2}", Gb(tally.Bytes), tally.Count, name);
        }

        private static string Gb(ulong bytes)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:F3} GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }

        private static void Add(Dictionary<string, Tally> tallies, string key, ulong size)
        {
            if (!tallies.TryGetValue(key, out var tally))
                tallies[key] = tally = new Tally();
            tally.Add(size);
        }

        private static string FormatChain(ClrHeap heap, GCRoot.ChainLink chain)
        {
            var parts = new List<string>();
            for (var link = chain; link != null && parts.Count < MAX_CHAIN; link = link.Next)
                parts.Add(SimpleName(heap.GetObjectType(link.Object)?.Name ?? "?"));
            if (parts.Count >= MAX_CHAIN)
                parts.Add("...");
            return string.Join(" -> ", parts);
        }

        /// <summary>
        /// A type name without its namespaces, generic arguments included:
        /// <c>System.Collections.Generic.List&lt;pwiz.Osprey.Core.FdrEntry&gt;</c> reads
        /// <c>List&lt;FdrEntry&gt;</c>.
        /// </summary>
        private static string SimpleName(string typeName)
        {
            var result = new StringBuilder(typeName.Length);
            int start = 0;
            for (int i = 0; i <= typeName.Length; i++)
            {
                char c = i < typeName.Length ? typeName[i] : '\0';
                if (c == '.')
                {
                    start = i + 1;
                }
                else if (c == '<' || c == '>' || c == ',' || c == '[' || c == ']' || c == ' ' || c == '+' || c == '\0')
                {
                    result.Append(typeName, start, i - start);
                    if (c != '\0')
                        result.Append(c);
                    start = i + 1;
                }
            }
            return result.ToString();
        }

        private sealed class Tally
        {
            public ulong Bytes { get; private set; }
            public long Count { get; private set; }

            public void Add(ulong size)
            {
                Bytes += size;
                Count++;
            }
        }
    }
}
