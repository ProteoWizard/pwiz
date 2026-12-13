# HeapReport

Writes what a running .NET process holds on its managed heap, as text. It answers the question a
dotMemory workspace (`.dmw`) is opened to answer - what makes up the memory held at this point -
without the GUI, so the answer can be read from a script, compared between builds and checked
against a goal.

```
HeapReport <pid> [--label <text>] [--out <file>] [--top <rows>] [--types-only] [--roots <Type>[,<Type>...]]
```

The report has three tables:

* **By segment kind** - generations, the large object heap, the pinned heap.
* **By type** - each type's own bytes and instance count.
* **By holder** - for each `Type.field -> ReferencedType`, the bytes of the objects that field
  references directly (`Type[] -> Element` for array elements). This is the table that says what
  to shrink: `FdrEntry.Features -> Double[]` is a line in it. An object two kinds of holder
  reference is counted under both; a large object many holders of one kind share (an array every
  closure of a loop captures) is counted once for that kind.

The by-holder table is most of the time a report takes: 5 to 10 minutes for 30 to 50 million
objects. `--types-only` leaves it out.

`--roots` adds root chains to the first instances of the named types (simple names, as
`GcRootReporter` in `TestRunnerLib` prints for leaks).

The process is read through a snapshot (ClrMD), so it keeps running. The heap is reported as it
stands, garbage included: have the target collect first when only live objects should count.

## Build

```
pwsh -File ai/scripts/Skyline/Build-Skyline.ps1 -Target HeapReport -Configuration Release
```

The executable is `bin\x64\Release\net10.0-windows\HeapReport.exe`.

## With Osprey

Osprey calls the tool at its memory probe boundaries (`OSPREY_LOG_MEMORY=1`, each just after a
forced collection) when `OSPREY_HEAP_REPORT_EXE` names the built `HeapReport.exe`. Reports are
written to `OSPREY_HEAP_REPORT_DIR` (default: the current directory), one file per boundary,
numbered in order. `OSPREY_HEAP_REPORT_AT` limits them to boundaries whose label contains one of
its comma-separated values.

A boundary report shows what is held between phases, after a collection. To see what a phase
holds while it works, set `OSPREY_HEAP_REPORT_DELAY` to a number of seconds: each memory phase
(`[MEM phase ...]` in the log) whose label passes the filter then writes a report that long
after it starts, without holding the phase up. One such report runs at a time, so name one phase
per run: `OSPREY_HEAP_REPORT_AT="model train"` with `OSPREY_HEAP_REPORT_DELAY=15` is how the
second copy of a run's feature rows during model training was found.
