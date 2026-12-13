# HeapReport

Writes what a running .NET process holds on its managed heap, as text. It answers the question a
dotMemory workspace (`.dmw`) is opened to answer - what makes up the memory held at this point -
without the GUI, so the answer can be read from a script, compared between builds and checked
against a goal.

```
HeapReport <pid> [--label <text>] [--out <file>] [--top <rows>] [--roots <Type>[,<Type>...]]
```

The report has three tables:

* **By segment kind** - generations, the large object heap, the pinned heap.
* **By type** - each type's own bytes and instance count.
* **By holder** - for each `Type.field -> ReferencedType`, the bytes of the objects that field
  references directly (`Type[] -> Element` for array elements). This is the table that says what
  to shrink: `FdrEntry.Features -> Double[]` is a line in it. An object referenced from two
  places is counted under both.

`--roots` adds root chains to the first instances of the named types (simple names, as
`GcRootReporter` in `TestRunnerLib` prints for leaks).

The process is read through a snapshot (ClrMD), so it keeps running. The heap is reported as it
stands, garbage included: have the target collect first when only live objects should count.

## Build

```
dotnet build -c Release pwiz_tools/Skyline/Executables/DevTools/HeapReport/HeapReport.csproj
```

## With Osprey

Osprey calls the tool at its memory probe boundaries (`OSPREY_LOG_MEMORY=1`, each just after a
forced collection) when `OSPREY_HEAP_REPORT_EXE` names the built `HeapReport.exe`. Reports are
written to `OSPREY_HEAP_REPORT_DIR` (default: the current directory), one file per boundary,
numbered in order. `OSPREY_HEAP_REPORT_AT` limits them to boundaries whose label contains one of
its comma-separated values.
