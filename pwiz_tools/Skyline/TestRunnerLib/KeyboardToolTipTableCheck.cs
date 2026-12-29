/*
 * Original author: Brian Pratt <bspratt .at. proteinms.net>,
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
using System.Reflection;
using System.Windows.Forms;

namespace TestRunnerLib
{
    /// <summary>
    /// Watches the table WinForms keeps for keyboard tooltips on the current thread.
    ///
    /// Every DataGridViewCell, ToolStripItem and TreeNode that WinForms creates is entered in a
    /// per-thread ConditionalWeakTable owned by the internal KeyboardToolTipStateMachine. That
    /// table frees a slot, and the GC handle behind it, only when it next has to grow, and it
    /// never shrinks, so every later garbage collection in the process scans every slot it has
    /// ever reached. A bound DataGridView filled with one ItemAdded notification per row gives
    /// every row its own cells, and a grid of 40,000 rows took the table to 4 million slots and
    /// made every test after it run 30-75% slower. A user doing the same thing leaves their
    /// Skyline equally slow until they close it.
    ///
    /// <para>In a functional test Skyline's UI thread is the thread that runs the tests, so the
    /// table this reads after a test is the one that test filled. The check fails a test that
    /// took the table past <see cref="MaxCapacity"/> (or the test's own limit), then clears the
    /// table so the next test starts from an empty one. It reports before it clears: clearing
    /// alone would hide the growth, and the user's Skyline has no TestRunner to clear it.</para>
    ///
    /// <para>The table is reached by reflection on WinForms internals. If a WinForms update
    /// renames any of the fields, the check logs that once and turns itself off.</para>
    /// </summary>
    public static class KeyboardToolTipTableCheck
    {
        /// <summary>
        /// Table capacity a single test may reach before it fails, unless the test sets its own
        /// limit with the MaxToolTipTableCapacity attribute.
        /// </summary>
        public static int MaxCapacity { get; set; } = 65536;

        /// <summary>
        /// Tests whose table reached at least this capacity are logged even when under the limit,
        /// so a run shows how close ordinary tests come to it.
        /// </summary>
        public const int LOG_CAPACITY = 8192;

        private const BindingFlags INSTANCE_FIELD = BindingFlags.NonPublic | BindingFlags.Instance;

        // Why the check stopped, kept until a call with a logger has reported it.
        private static Exception _disabledBy;
        private static bool _disabledReported;

        /// <summary>
        /// Call after a test, on the thread that ran it. Returns a failure message when the test
        /// took the table past its limit, otherwise null. The limit is maxCapacity when the test
        /// sets one (the MaxToolTipTableCapacity test attribute), otherwise <see cref="MaxCapacity"/>.
        /// The table is cleared either way.
        /// </summary>
        public static string CheckAfterTest(string testName, Action<string, object[]> log, int? maxCapacity = null)
        {
            var table = GetTable(log);
            if (table == null)
                return null;

            var size = ReadSize(table, log);
            ClearTable(table);
            int limit = maxCapacity ?? MaxCapacity;
            if (size.Capacity < LOG_CAPACITY && size.Capacity <= limit)
                return null;

            // One summary line: "#" when only logged, "!!!" when the test fails, in which case the
            // full explanation follows in TestRunner's FAILED block.
            bool fail = size.Capacity > limit;
            log("{0} {1} GC-COST keyboard tooltip table {2} slots ({3} in use), limit {4}\n",
                new object[] { fail ? @"!!!" : @"#", testName, size.Capacity, size.InUse, limit });
            if (!fail)
                return null;

            return string.Format(
                @"The WinForms keyboard tooltip table on the UI thread grew to {0} slots ({1} in use) during this test, " +
                @"over the limit of {2}. This is not a leak: the objects it tracks are collected. It is a cost: WinForms " +
                @"enters every DataGridViewCell, ToolStripItem and TreeNode it creates in this table, which holds a GC " +
                @"handle per slot, frees a slot only when it next has to grow, and never shrinks. Every later garbage " +
                @"collection in the process, gen0 included, scans all of those handles. This is not only a test-run " +
                @"problem: a user who does what this test did puts their Skyline in the same condition, with every " +
                @"garbage collection slower, and so everything they do after it, until they close Skyline. TestRunner " +
                @"clears the table after reporting this; nothing clears it in the user's Skyline. " +
                @"The usual cause is a bound DataGridView filled with one ItemAdded notification per row (clearing the " +
                @"bound list and calling Add for each item), which gives every row its own row object and cells instead " +
                @"of sharing one. Fill the list with RaiseListChangedEvents off and call ResetBindings once, as " +
                @"SimpleGridViewDriver.Populate does. To find the grid, look for one whose Rows.SharedRow(i) objects " +
                @"are all distinct. If the test's UI legitimately needs this many entries (a document with tens of " +
                @"thousands of proteins puts two SequenceTree nodes per protein in the table), raise this test's own " +
                @"limit instead by adding [MaxToolTipTableCapacity({0}, ""<what the test creates>"")] to the test " +
                @"method. The capacity only doubles, so {0} is the smallest limit this test passes.",
                size.Capacity, size.InUse, limit);
        }

        /// <summary>
        /// Capacity and slots in use of the current thread's table, or (0, 0) when the thread has
        /// none yet or the table cannot be read.
        /// </summary>
        public static TableSize GetSize()
        {
            var table = GetTable(null);
            return table == null ? new TableSize(0, 0) : ReadSize(table, null);
        }

        /// <summary>
        /// Empties the current thread's table, releasing its slots and their GC handles.
        /// </summary>
        public static void Clear()
        {
            var table = GetTable(null);
            if (table != null)
                ClearTable(table);
        }

        public struct TableSize
        {
            public TableSize(int capacity, int inUse)
            {
                Capacity = capacity;
                InUse = inUse;
            }

            /// <summary>
            /// Slots allocated. Grows by doubling and never shrinks until the table is cleared.
            /// </summary>
            public int Capacity { get; }

            /// <summary>
            /// Slots holding an entry or not yet freed since the entry died. Each one holds a GC handle.
            /// </summary>
            public int InUse { get; }
        }

        private static object GetTable(Action<string, object[]> log)
        {
            if (_disabledBy != null)
            {
                ReportDisabled(log);
                return null;
            }
            try
            {
                var stateMachineType = typeof(Control).Assembly.GetType(@"System.Windows.Forms.KeyboardToolTipStateMachine", true);
                var instanceField = stateMachineType.GetField(@"s_instance", BindingFlags.NonPublic | BindingFlags.Static);
                if (instanceField == null)
                    throw new MissingFieldException(stateMachineType.Name, @"s_instance");
                // A [ThreadStatic] field: null until this thread first creates a tooltip-capable item.
                var stateMachine = instanceField.GetValue(null);
                if (stateMachine == null)
                    return null;
                var toolToTip = GetField(stateMachine, @"_toolToTip");
                return GetField(toolToTip, @"_table");
            }
            catch (Exception x)
            {
                Disable(log, x);
                return null;
            }
        }

        private static TableSize ReadSize(object table, Action<string, object[]> log)
        {
            try
            {
                var container = GetField(table, @"_container");
                var entries = (Array)GetField(container, @"_entries");
                var inUse = (int)GetField(container, @"_firstFreeEntry");
                return new TableSize(entries.Length, inUse);
            }
            catch (Exception x)
            {
                Disable(log, x);
                return new TableSize(0, 0);
            }
        }

        private static void ClearTable(object table)
        {
            // ConditionalWeakTable.Clear() replaces the container, which frees every slot.
            table.GetType().GetMethod(@"Clear", Type.EmptyTypes)?.Invoke(table, null);
        }

        private static void Disable(Action<string, object[]> log, Exception x)
        {
            _disabledBy = x;
            ReportDisabled(log);
        }

        private static void ReportDisabled(Action<string, object[]> log)
        {
            if (log == null || _disabledReported)
                return;
            _disabledReported = true;
            log("# GC-COST check disabled, WinForms internals not found ({0}: {1})\n",
                new object[] { _disabledBy.GetType().Name, _disabledBy.Message });
        }

        private static object GetField(object target, string name)
        {
            var field = target.GetType().GetField(name, INSTANCE_FIELD);
            if (field == null)
                throw new MissingFieldException(target.GetType().Name, name);
            return field.GetValue(target);
        }
    }
}
